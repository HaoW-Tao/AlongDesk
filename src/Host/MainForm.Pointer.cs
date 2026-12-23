using System.Diagnostics;
using System.Threading.Channels;

namespace AlongDesk;

internal sealed partial class MainForm
{
    private readonly ToolStripButton _relativeButton = new();
    private readonly RelativeMouseCapture _relative;
    private Channel<SeatEvent>? _pointer;
    private CancellationTokenSource? _pointerStop;

    private bool CanCapture(bool interactive) => RelativeMouseCapture.Allowed(
        Visible && ContainsFocus && WindowState != FormWindowState.Minimized, interactive,
        _gpu?.Active == true, _viewerMode == "ghost", EffectiveViewOnly, IsAutomationShieldActive(_worker.Current));

    private void StopPointer()
    {
        if (_pointer == null) return;
        _pointer = null;
        _pointerStop?.Cancel();
        _pointerStop = null;
        _viewerInput.ForgetExtra();
    }

    private void SetRelative(bool enable)
    {
        if (!enable) { ExitRelative(); return; }
        if (_relative.Active) return;
        var panel = _gpu;
        _relative.Enter(CanCapture(panel?.AcceptInput == true), () =>
        {
            if (!panel!.Focus() || !ViewerInput.ReleaseAll()) throw new ApiException("input_busy", "Viewer input unavailable.");
            var area = Rectangle.Intersect(panel.RectangleToScreen(panel.ClientRectangle), _viewport.RectangleToScreen(_viewport.ClientRectangle));
            return new RelativeMouseCapture.CursorLease(Handle, Rectangle.Intersect(area, Screen.FromRectangle(area).Bounds), () => UiAction(ExitRelative));
        });
        panel!.Relative = _viewerInput.RelativeMode = _relativeButton.Checked = true;
    }

    private void ExitRelative() => _relative.Exit();

    private void ReleaseManual()
    {
        if (_gpu != null) _gpu.Relative = false;
        ViewerInput.ReleaseAll();
        StopPointer();
        _viewerInput.RelativeMode = _relativeButton.Checked = false;
    }

    // Only manual RDP extended mouse events need an extra helper. Automation
    // already has a Worker, and Full has its own persistent Seat.
    private void SendExtra(SeatEvent e)
    {
        if (_pointer == null)
        {
            if (_setup == null || !_ready || Full) throw SessionCoordinator.Changed();
            var target = Target();
            _pointer = Channel.CreateUnbounded<SeatEvent>(new() { SingleReader = true, SingleWriter = true });
            _pointerStop = CancellationTokenSource.CreateLinkedTokenSource(_setup.Token);
            _ = PumpPointerAsync(_pointer, target, ManagedWorkerPath(), _pointerStop);
        }
        if (!_pointer.Writer.TryWrite(e)) throw SessionCoordinator.Changed();
    }

    private async Task PumpPointerAsync(Channel<SeatEvent> queue, SessionTarget target, string worker, CancellationTokenSource lifetime)
    {
        var token = lifetime.Token;
        try
        {
            await Task.Run(async () =>
            {
                string ticket = Guid.NewGuid().ToString("N");
                using var pipe = PipeApiServer.CreateSameUserPipe("AlongDesk-Pointer-" + ticket);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
                limit.CancelAfter(TimeSpan.FromSeconds(8));
                ChildSessionProcessLauncher.Launch(target, worker,
                    $"--pointer-seat {target.Id} {ticket} {Environment.ProcessId}", Path.GetDirectoryName(worker)!);
                await pipe.WaitForConnectionAsync(limit.Token);
                target.Require();
                if (!PipeApiServer.GetNamedPipeClientSessionId(pipe.SafePipeHandle, out uint id) || id != target.Id ||
                    !FullTransport.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out int pid)) throw SessionCoordinator.Changed();
                using var peer = Process.GetProcessById(pid);
                if (!string.Equals(peer.MainModule?.FileName, worker, StringComparison.OrdinalIgnoreCase))
                    throw SessionCoordinator.Changed();
                var ended = pipe.ReadAsync(new byte[1], token).AsTask();
                while (await Task.WhenAny(ended, queue.Reader.WaitToReadAsync(token).AsTask()) != ended)
                {
                    token.ThrowIfCancellationRequested();
                    while (!ended.IsCompleted && queue.Reader.TryRead(out var e))
                        await pipe.WriteAsync(FullTransport.Packet((int)e.Kind, e.A, e.B), token);
                }
            }, token);
        }
        catch (Exception) { if (!token.IsCancellationRequested) _gpuError = "pointer_channel_failed"; }
        finally
        {
            queue.Writer.TryComplete();
            if (_pointer == queue)
            {
                ExitRelative();
                StopPointer();
            }
            lifetime.Dispose();
        }
    }
}
