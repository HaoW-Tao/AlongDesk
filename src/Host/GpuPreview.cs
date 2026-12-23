using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace AlongDesk;

internal sealed class GpuPreview(IViewerInput input, Size desktop, string mode, Action firstFrame, Action<string> fail) : Control
{
    public string Mode { get; } = mode;
    private const string Library = "AlongDesk.Preview.dll";
    private const DllImportSearchPath Search = DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32;
    [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true), DefaultDllImportSearchPaths(Search)]
    private static extern int OpenViewer(IntPtr window, string name, string sid, int width, int height, out long luid, out IntPtr viewer);
    [DllImport(Library), DefaultDllImportSearchPaths(Search)] private static extern int PresentNext(IntPtr viewer);
    [DllImport(Library), DefaultDllImportSearchPaths(Search)] private static extern int SyncViewer(IntPtr viewer);
    [DllImport(Library), DefaultDllImportSearchPaths(Search)] private static extern int CloseViewer(IntPtr viewer);

    private readonly CancellationTokenSource _stop = new();
    private int _frames, _hz;
    public int Frames => Volatile.Read(ref _frames);
    public int RefreshHz => Volatile.Read(ref _hz);
    public bool Active { get; private set; }
    internal bool AcceptInput;

    private readonly string _ticket = Guid.NewGuid().ToString("N");
    private readonly TaskCompletionSource<int> _authorized = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal bool Authorize(string ticket, int pid) =>
        pid > 0 && ticket == _ticket && _authorized.TrySetResult(pid);

    public async Task RunAsync(uint host, uint child, string worker, Func<bool>? fullLogin)
    {
        var handle = Handle;
        CancellationToken token = _stop.Token;
        try
        {
            await Task.Run(async () =>
            {
                using var identity = WindowsIdentity.GetCurrent();
                string channel = _ticket;
                using var pipe = PipeApiServer.CreateSameUserPipe("AlongDesk-Preview-" + channel);
                Marshal.ThrowExceptionForHR(OpenViewer(handle, @"Global\AlongDesk-" + channel,
                    identity.User!.Value, desktop.Width, desktop.Height, out long luid, out IntPtr viewer));
                try
                {
                    if (Mode == "dxgiSync") Marshal.ThrowExceptionForHR(SyncViewer(viewer));
                    using var start = CancellationTokenSource.CreateLinkedTokenSource(token);
                    start.CancelAfter(TimeSpan.FromSeconds(10));
                    token.ThrowIfCancellationRequested();
                    string args = $"--rdp-preview {host} {child} {channel} {Environment.ProcessId}";
                    string directory = Path.GetDirectoryName(worker)!;
                    if (fullLogin == null) ChildSessionProcessLauncher.Launch(child, worker, args, directory);
                    else
                    {
                        if (!fullLogin()) throw new IOException("Full login changed.");
                        InteractiveDesktopLauncher.LaunchInSession(child, worker, args, directory, false, "AlongDesk Full preview");
                    }
                    await pipe.WaitForConnectionAsync(start.Token);
                    if (!PipeApiServer.GetNamedPipeClientSessionId(pipe.SafePipeHandle, out uint session) || session != child)
                        throw new InvalidOperationException("Unexpected preview session.");
                    if (!FullTransport.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out int peer) ||
                        await _authorized.Task.WaitAsync(start.Token) != peer)
                        throw new IOException("Preview client changed.");
                    byte[] request = new byte[9];
                    BitConverter.TryWriteBytes(request, luid);
                    request[8] = (byte)(Mode is "dxgi" or "dxgiSync" ? 1 : 0);
                    await pipe.WriteAsync(request, start.Token);
                    byte[] info = new byte[4];
                    await pipe.ReadExactlyAsync(info, start.Token);
                    Volatile.Write(ref _hz, BitConverter.ToInt32(info));
                    var ended = pipe.ReadExactlyAsync(info, token).AsTask();
                    while (!token.IsCancellationRequested)
                    {
                        if (ended.IsCompleted)
                        {
                            await ended;
                            Marshal.ThrowExceptionForHR(BitConverter.ToInt32(info));
                            throw new IOException("Capture ended.");
                        }
                        if (Frames == 0) start.Token.ThrowIfCancellationRequested();
                        int hr = PresentNext(viewer);
                        Marshal.ThrowExceptionForHR(hr);
                        if (hr == 0 && Interlocked.Increment(ref _frames) == 1)
                            BeginInvoke(() =>
                            {
                                if (token.IsCancellationRequested) return;
                                Active = true;
                                firstFrame();
                            });
                    }
                }
                finally { CloseViewer(viewer); }
            }, token);
        }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
                fail(error is OperationCanceledException ? "first_frame_timeout" : $"viewer_0x{error.HResult:X8}");
        }
        finally { Dispose(); _stop.Dispose(); }
    }

    public void Stop()
    {
        _stop.Cancel();
        AcceptInput = false;
        Visible = false;
    }

    protected override void OnPaintBackground(PaintEventArgs e) { }
    protected override void OnLostFocus(EventArgs e) { input.ReleaseAll(); base.OnLostFocus(e); }
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        if (!Capture && MouseButtons != MouseButtons.None) input.ReleaseAll();
        base.OnMouseCaptureChanged(e);
    }
    protected override bool IsInputKey(Keys keyData) => true;

    private void Send(Action send)
    {
        if (!Active || !AcceptInput || !Enabled) return;
        try { send(); }
        catch (ApiException) { fail("rdp_input_failed"); }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg is 0x100 or 0x101 or 0x104 or 0x105) // WM_KEY* and WM_SYSKEY*
        {
            int bits = unchecked((int)m.LParam);
            int scan = (bits >> 16) & 255;
            if (scan != 0 && Focused)
                Send(() => input.Key(scan, (bits & (1 << 24)) != 0, bits < 0, (bits & (1 << 30)) != 0));
            return;
        }
        base.WndProc(ref m);
    }

    private void PointAt(MouseEventArgs e)
    {
        static uint Scale(int pos, int client, int size) =>
            (uint)Math.Clamp((long)pos * size / Math.Max(1, client), 0, size - 1);
        input.Move(Scale(e.X, ClientSize.Width, desktop.Width), Scale(e.Y, ClientSize.Height, desktop.Height));
    }

    private void Button(MouseEventArgs e, bool up)
    {
        int button = e.Button switch { MouseButtons.Left => 0, MouseButtons.Right => 1, MouseButtons.Middle => 2, _ => -1 };
        if (button < 0) return;
        Send(() => { if (!up) Focus(); PointAt(e); input.MouseButton(button, up); });
    }
    protected override void OnMouseDown(MouseEventArgs e) => Button(e, false);
    protected override void OnMouseUp(MouseEventArgs e) => Button(e, true);
    protected override void OnMouseMove(MouseEventArgs e) { if (Focused) Send(() => PointAt(e)); }
    protected override void OnMouseWheel(MouseEventArgs e) => Send(() => { PointAt(e); input.Wheel(e.Delta); });
}
