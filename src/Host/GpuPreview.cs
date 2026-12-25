using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace AlongDesk;

internal sealed class GpuPreview(IViewerInput input, Size desktop, Rectangle source, string requested, bool layered,
    Action firstFrame, Action lost, Action<string> fail) : Control
{
    private string? _mode;
    public string Mode => _mode ?? requested;
    public bool Cpu { get; private set; }
    public string? OutputLuid { get; private set; }
    public string? CaptureLuid { get; private set; }
    public string? ViewerLuid { get; private set; }

    private static string? AdapterId(long? luid) => luid == long.MinValue ? null : luid?.ToString("X16");

    public string? Fallback { get; private set; }
    internal string? DxgiError { get; private set; }
    public Rectangle Source => source;
    public bool Layered => layered;
    internal bool Relative;
    private const string Library = "AlongDesk.Preview.dll";
    private const DllImportSearchPath Search = DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32;
    [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true), DefaultDllImportSearchPaths(Search)]
    private static extern int OpenViewerOnAdapter(IntPtr window, string name, string sid, long luid, int[] spec, out IntPtr viewer);
    [DllImport(Library), DefaultDllImportSearchPaths(Search)] private static extern int PresentNext(IntPtr viewer);
    [DllImport(Library, ExactSpelling = true), DefaultDllImportSearchPaths(Search)] private static extern int ViewerRefreshHz(IntPtr window);
    [DllImport(Library, ExactSpelling = true), DefaultDllImportSearchPaths(Search)] private static extern int PresentWgc(IntPtr viewer, bool synchronized, out long ready);
    [DllImport(Library), DefaultDllImportSearchPaths(Search)] private static extern int SyncViewer(IntPtr viewer);
    [DllImport(Library), DefaultDllImportSearchPaths(Search)] private static extern int CloseViewer(IntPtr viewer);

    private readonly PreviewLifetime _life = new();
    private int _frames, _hz;
    private volatile PreviewPacingStatus? _pacing;
    public PreviewPacingStatus? Pacing => Active ? _pacing : null;
    public int Frames => Volatile.Read(ref _frames);
    public int RefreshHz => Volatile.Read(ref _hz);
    public bool Active { get; private set; }
    internal bool AcceptInput;
    private sealed record Ticket(string Name, TaskCompletionSource<int> Peer);
    private volatile Ticket? _ticket;
    internal bool Authorize(string ticket, int pid) =>
        pid > 0 && _ticket is { } current && ticket == current.Name && current.Peer.TrySetResult(pid);

    public async Task RunAsync(uint host, SessionTarget target, string worker, Task previous)
    {
        var token = _life.Token;
        try
        {
            await _life.StartAsync(previous);
            var window = Handle;
            var rejected = new HashSet<PreviewPath>();
            int retries = 0;
            while (!token.IsCancellationRequested)
            {
                var ticket = _ticket = new(Guid.NewGuid().ToString("N"), new(TaskCreationOptions.RunContinuationsAsynchronously));
                PreviewPath? selected = null;
                try
                {
                    await Task.Run(async () =>
                    {
                        using var identity = WindowsIdentity.GetCurrent();
                        using var start = CancellationTokenSource.CreateLinkedTokenSource(token);
                        start.CancelAfter(TimeSpan.FromSeconds(12));
                        using var pipe = PipeApiServer.CreateSameUserPipe("AlongDesk-Preview-" + ticket.Name);
                        string args = $"--rdp-preview {host} {target.Id} {ticket.Name} {Environment.ProcessId}";
                        await ChildSessionProcessLauncher.ConnectAsync(target, worker, args, Path.GetDirectoryName(worker)!, false, pipe,
                            SeatCommand.Preview, Guid.ParseExact(ticket.Name, "N"), start.Token);
                        if (!PipeApiServer.GetNamedPipeClientSessionId(pipe.SafePipeHandle, out uint session) || session != target.Id ||
                            !FullTransport.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out int peer) ||
                            await ticket.Peer.Task.WaitAsync(start.Token) != peer)
                            throw new IOException("Preview client changed.");
                        await PreviewNegotiation.WriteAsync(pipe, new PreviewRequest("preview"), start.Token);
                        var child = await PreviewNegotiation.ReadAsync<PreviewOffer>(pipe, start.Token);
                        if (child.Width != desktop.Width || child.Height != desktop.Height)
                            throw new IOException("Display changed.");
                        Volatile.Write(ref _hz, child.Hz);
                        var cards = PreviewNegotiation.Probe().Cards;
                        selected = PreviewNegotiation.Paths(child, cards, requested, target.Full != null)
                            .FirstOrDefault(path => !rejected.Contains(path));
                        if (selected == null)
                        {
                            Fallback ??= child.Output == null ? "dxgi_no_output" :
                                child.Orientation != 0 ? "dxgi_rotation_unsupported" : "no_common_adapter";
                            Marshal.ThrowExceptionForHR(PreviewNegotiation.Unsupported);
                        }
                        var path = selected!;
                        string? bypass = path.Cpu ? "no_common_adapter" : null;
                        if (!path.Dxgi && requested is "dxgi" or "dxgiSync")
                            bypass = child.Output == null ? "dxgi_no_output" :
                                child.Orientation != 0 ? "dxgi_rotation_unsupported" : "dxgi_adapter_unavailable";
                        string texture = @"Global\AlongDesk-" + ticket.Name;
                        int[] spec = [desktop.Width, desktop.Height, source.X, source.Y, source.Width, source.Height,
                            path.Cpu ? 1 : 0, layered ? 1 : 0];
                        Marshal.ThrowExceptionForHR(OpenViewerOnAdapter(window, texture, identity.User!.Value, path.Viewer, spec, out var viewer));
                        try
                        {
                            if (path.Mode == "dxgiSync") Marshal.ThrowExceptionForHR(SyncViewer(viewer));
                            await PreviewNegotiation.WriteAsync(pipe, new PreviewStart(path, texture), start.Token);
                            byte[] result = new byte[4];
                            var ended = pipe.ReadExactlyAsync(result, token).AsTask();
                            var pacing = PreviewPacing.Applies(path, target.Full != null, layered)
                                ? new PreviewPacing(child.Hz, Stopwatch.Frequency) : null;
                            long nextProbe = 0;
                            bool first = true;
                            while (!token.IsCancellationRequested)
                            {
                                if (ended.IsCompleted)
                                {
                                    await ended;
                                    Marshal.ThrowExceptionForHR(BitConverter.ToInt32(result));
                                    throw new IOException("Capture ended.");
                                }
                                if (first) start.Token.ThrowIfCancellationRequested();
                                int hr;
                                if (pacing == null) hr = PresentNext(viewer);
                                else
                                {
                                    long now = Stopwatch.GetTimestamp();
                                    if (now >= nextProbe)
                                    {
                                        pacing.SetMonitor(ViewerRefreshHz(window), now);
                                        nextProbe = now + Stopwatch.Frequency;
                                    }
                                    hr = PresentWgc(viewer, pacing.Synchronized, out long ready);
                                    pacing.Observe(Stopwatch.GetTimestamp(), hr == 0 ? ready : null);
                                    _pacing = pacing.Status;
                                }
                                Marshal.ThrowExceptionForHR(hr);
                                if (hr != 0) continue;
                                Interlocked.Increment(ref _frames);
                                if (!first) continue;
                                first = false;
                                BeginInvoke(() =>
                                {
                                    if (!_life.Current || ticket != _ticket) return;
                                    Fallback ??= bypass;
                                    if (!path.Dxgi && requested is "dxgi" or "dxgiSync") DxgiError ??= bypass;
                                    _mode = path.Mode;
                                    Cpu = path.Cpu;
                                    OutputLuid = AdapterId(child.Output);
                                    CaptureLuid = AdapterId(path.Capture);
                                    ViewerLuid = AdapterId(path.Viewer);
                                    Active = true;
                                    firstFrame();
                                });
                            }
                        }
                        finally { CloseViewer(viewer); }
                    }, token);
                    return;
                }
                catch (Exception error) when (!token.IsCancellationRequested)
                {
                    _ticket = null;
                    Active = false;
                    _pacing = null;
                    OutputLuid = CaptureLuid = ViewerLuid = null;
                    lost();
                    input.ReleaseAll();
                    string reason = error is OperationCanceledException ? "first_frame_timeout" : $"viewer_0x{error.HResult:X8}";
                    if (PreviewNegotiation.Reprobe(error.HResult) && retries++ < 2) continue;
                    if (selected == null) { fail(Fallback ?? reason); return; }
                    if (selected.Dxgi) DxgiError = reason;
                    Fallback = reason;
                    rejected.Add(selected);
                    if (target.Full != null && requested is "dxgi" or "dxgiSync") { fail(reason); return; }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { if (!token.IsCancellationRequested) fail($"viewer_0x{error.HResult:X8}"); }
        finally
        {
            _ticket = null;
            _life.Closed();
            Dispose();
        }
    }

    public Task StopAsync()
    {
        Task stopped = _life.StopAsync();
        if (!stopped.IsCompleted)
        {
            AcceptInput = false;
            Visible = false;
        }
        return stopped;
    }

    protected override void OnPaintBackground(PaintEventArgs e) { }
    protected override void OnLostFocus(EventArgs e)
    {
        if (_life.Current) { lost(); input.ReleaseAll(); }
        base.OnLostFocus(e);
    }
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        if (_life.Current && !Capture && MouseButtons != MouseButtons.None) input.ReleaseAll();
        base.OnMouseCaptureChanged(e);
    }
    protected override bool IsInputKey(Keys keyData) => true;

    private void Send(Action send)
    {
        if (!Active || !AcceptInput || !Enabled) return;
        try { send(); }
        catch (ApiException) { fail("input_failed"); }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x020E)
        {
            var point = PointToClient(new Point(unchecked((int)m.LParam)));
            int delta = unchecked((short)(m.WParam.ToInt64() >> 16));
            Send(() => { if (PointAt(point, false)) input.HorizontalWheel(delta); });
            return;
        }
        if (m.Msg is 0x100 or 0x101 or 0x104 or 0x105)
        {
            int bits = unchecked((int)m.LParam);
            int scan = (bits >> 16) & 255;
            if (scan != 0 && Focused)
                Send(() => input.Key(scan, (bits & (1 << 24)) != 0, bits < 0, (bits & (1 << 30)) != 0));
            return;
        }
        base.WndProc(ref m);
    }

    private bool PointAt(Point point, bool dragging)
    {
        if (Relative) return true;
        var transform = new ViewportTransform(source, ClientRectangle);
        if (transform.DesktopPoint(point, dragging) is not { } pos) return false;
        input.Move((uint)pos.X, (uint)pos.Y);
        return true;
    }

    private void Button(MouseEventArgs e, bool up)
    {
        int button = e.Button switch { MouseButtons.Left => 0, MouseButtons.Right => 1, MouseButtons.Middle => 2,
            MouseButtons.XButton1 => 3, MouseButtons.XButton2 => 4, _ => -1 };
        if (button < 0) return;
        Send(() =>
        {
            if (!up) Focus();
            if (PointAt(e.Location, up) || up) input.MouseButton(button, up);
        });
    }
    protected override void OnMouseDown(MouseEventArgs e) => Button(e, false);
    protected override void OnMouseUp(MouseEventArgs e) => Button(e, true);
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (Focused && !Relative) Send(() => PointAt(e.Location, e.Button != MouseButtons.None));
    }
    protected override void OnMouseWheel(MouseEventArgs e) => Send(() => { if (PointAt(e.Location, false)) input.Wheel(e.Delta); });
}
