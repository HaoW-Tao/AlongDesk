using AxMSTSCLib;

namespace AlongDesk;

internal sealed partial class MainForm
{
    private bool EnsureSignIn(AccountSnapshot account)
    {
        if (!SessionAuth.EnsurePasswordSignInAllowed(account)) return false;
        _account = account with { PasswordlessBuildVersion = 0 };
        return true;
    }

    private bool ClearCredential()
    {
        bool cleared = SessionAuth.ClearSavedPassword();
        _account = _account with { HasSavedCredential = false };
        return cleared;
    }

    private async Task RetryTransportAsync(AxMsRdpClient10NotSafeForScripting old, ConnectionAttempt attempt, CancellationToken token)
    {
        try
        {
            await Task.Yield(); // leave the ActiveX callback before releasing its COM object
            old.Dispose();
            await Task.Delay(ConnectionAttempt.RetryDelayMs, token);
            if (_exiting || _attempt != attempt || token.IsCancellationRequested) return;
            AddEvent("transport.retry", new { reason = 516, delayMs = ConnectionAttempt.RetryDelayMs });
            var retry = attempt.Retry;
            attempt.Retry = null;
            retry?.Invoke();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e) { if (attempt == _attempt) RuntimeFault(e); }
    }

    private void RetireControl()
    {
        var old = _rdp;
        _rdp = null;
        if (old == null) return;
        void Release()
        {
            try { old.Dispose(); }
            catch (Exception) { Trace("host.error"); }
        }
        if (_exiting || !IsHandleCreated) Release();
        else BeginInvoke(Release);
    }

    internal void RuntimeFault(Exception error)
    {
        Trace("host.error");
        if (IsDisposed || _exiting) return;
        try
        {
            if (!Full && _setup != null && (!_ready || IsControlError(error)))
                FailConnection("runtime", error.HResult);
            else _status.Text = UiText.Choose("窗口操作失败", "Viewer operation failed") + $" (0x{error.HResult:X8})";
        }
        catch { Trace("host.error"); }
    }

    private void FailConnection(string stage, int reason)
    {
        if (_exiting || _setup == null) return;
        bool signedOut = stage == "disconnected" && _ready && reason is 1 or 2 or 3;
        _computers.Interrupt(lost: true);
        _rdpInput.ReleaseAll();
        _viewerInput.ReleaseAll();
        _ready = false;
        _pendingCredentialToSave = null;
        _usingSavedCredential = false;
        _actualWidth = _actualHeight = null;
        _appliedRedirectClipboard = _appliedRedirectAudio = null;
        _audioRedirectionActive = false;
        RetireControl();
        CancelSetup();
        RestoreGuard();
        _lastError = signedOut ? null : ConnectionText.FailureText(stage, reason);
        SetState(signedOut ? "disconnected" : "error");
        if (!signedOut) _ = ShowDiagnosticsAsync(stage, reason);
    }
}
