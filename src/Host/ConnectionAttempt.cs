namespace AlongDesk;

internal sealed class ConnectionAttempt(int cycle, bool enabledNow, uint? existing)
{
    public const int RetryDelayMs = 400;
    public bool Connected { get; private set; }
    public bool Retried { get; private set; }
    public Action? Retry { get; set; }

    public bool Current(int active, bool sameControl, bool exiting) =>
        active == cycle && sameControl && !exiting;

    public void MarkConnected()
    {
        Connected = true;
        Retry = null;
    }

    public bool TakeRetry(int reason, bool cancelled)
    {
        if (!enabledNow || existing.HasValue || Connected || Retried || cancelled || reason != 516) return false;
        return Retried = true;
    }

    // Negative arbitration notices and password-expiry warnings are not rejections.
    public static bool PasswordRejected(int code) => code is 0 or unchecked((int)0xC000006A);
}
