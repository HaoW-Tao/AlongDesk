namespace AlongDesk;

// One Host UI thread, one reusable ActiveX control. A disconnected control can
// retain an override even though there is no longer a live status to report.
internal sealed class RdpFrameBuffer
{
    public const string Property = "EnableFrameBufferRedirection";
    private bool _controlWasWritten;
    private bool? _requested, _applied;
    private string _state = "idle";

    public void Clear()
    {
        _requested = _applied = null;
        _state = "idle";
    }

    // configure(fresh) applies all mandatory RDP settings, including
    // ConnectToChildSession. It never connects or logs in.
    public void Prepare(bool? preference, Action<bool> configure, Func<object?> read, Action<bool> write)
    {
        Clear();
        configure(_controlWasWritten);
        _controlWasWritten = false;
        _requested = preference;
        if (preference is not bool enabled)
        {
            _state = "default";
            return;
        }

        // Older controls can reject the key or return a non-boolean VARIANT.
        if (TryRead(read) is null)
        {
            _state = "unavailable";
            return;
        }

        _controlWasWritten = true;
        try
        {
            write(enabled);
            if (TryRead(read) == enabled)
            {
                _state = "pending";
                return;
            }
        }
        catch (Exception) { /* The optional setter may fail after mutating the control. */ }

        // Never use a possibly modified control for the fallback connection.
        configure(true);
        _controlWasWritten = false;
        _state = "fallback";
    }

    public void ReadAfterConnect(Func<object?> read)
    {
        if (_state is not ("pending" or "unknown" or "verified" or "mismatch")) return;
        _applied = TryRead(read);
        _state = _applied is null ? "unknown" : _applied == _requested ? "verified" : "mismatch";
    }

    private static bool? TryRead(Func<object?> read)
    {
        try { return read() as bool?; }
        catch (Exception) { return null; }
    }

    public FrameBufferStatus Status(bool? preference) =>
        new(_state, _requested, _applied, _state != "idle" && preference != _requested);
}

internal sealed record FrameBufferStatus(string State, bool? Requested, bool? Applied, bool ReconnectRequired);
