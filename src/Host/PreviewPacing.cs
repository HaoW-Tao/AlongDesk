namespace AlongDesk;

internal sealed record PreviewPacingStatus(int? MonitorHz, string Mode, double? SubmittedFps);

// One controller per negotiated viewer. All times are QPC ticks. The measured
// budget includes the GPU copy submission and Present, excluding time spent
// waiting for the producer. Resolution, driver and GPU load affect that budget.
internal sealed class PreviewPacing(int childHz, long frequency)
{
    internal static bool Applies(PreviewPath path, bool full, bool layered) =>
        !full && !layered && path is { Mode: "wgc", Cpu: false };

    private const double EnterSync = .97, LeaveSync = .85;
    private int _hz, _frames, _slow, _recovery;
    private long _start;
    internal bool Synchronized { get; private set; }
    internal PreviewPacingStatus Status { get; private set; } = new(null, "immediate", null);

    internal void SetMonitor(int hz, long now)
    {
        if (hz <= 1) hz = 0;
        if (_hz == hz) return;
        _hz = hz;
        _recovery = 0;
        // Use the negotiated rate for startup only. The actual stream can be
        // much slower, or change without a new display mode notification.
        Synchronized = hz > 0 && childHz >= hz * EnterSync;
        Reset(now, null);
    }

    internal void Observe(long now, long? ready)
    {
        if (_hz == 0) return;
        if (ready.HasValue)
        {
            ++_frames;
            // Normal vsync can take a whole refresh. Count longer stalls only.
            if ((now - ready.Value) * (double)_hz > 1.5 * frequency) ++_slow;
        }

        long elapsed = now - _start;
        if (elapsed < frequency / 2) return;
        double fps = _frames * (double)frequency / elapsed;
        // Separate entry/exit thresholds avoid flapping on fractional rates
        // and isolated late frames. Back off longer after repeated stalls.
        if (_frames > 0 && _slow * 5 >= _frames)
        {
            Synchronized = false;
            _recovery = 4;
        }
        else
        {
            if (_recovery > 0) --_recovery;
            if (fps < LeaveSync * _hz) Synchronized = false;
            else if (_recovery == 0 && fps >= EnterSync * _hz) Synchronized = true;
        }
        Reset(now, Math.Round(fps, 2));
    }

    private void Reset(long now, double? fps)
    {
        _start = now;
        _frames = _slow = 0;
        Status = new(_hz == 0 ? null : _hz, Synchronized ? "synchronized" : "immediate", fps);
    }
}
