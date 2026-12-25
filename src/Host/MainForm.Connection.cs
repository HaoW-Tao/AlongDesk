using AxMSTSCLib;
using System.Text.Json;

namespace AlongDesk;

internal sealed partial class MainForm
{
    private ConnectionFailure? _connectionFailure;
    private bool _fullSignOutUncertain;
    private string? _recoveryCode, _recoveryDomain;

    private bool ManagedTaskActive => _computers.State != null || _worker.Current != null;

    private void RecordFailure(ConnectionFailure failure, bool reveal = true)
    {
        _connectionFailure = failure;
        DiagnosticLog.Host.Write(failure.Stage, errorCode: failure.Code);
        if (reveal) OpenFailureDiagnostics();
    }

    private void RecoveryFailed(string domain, string code)
    {
        _recoveryDomain = domain;
        _recoveryCode = code;
        _restoreError = ConnectionDiagnosis.Message(code, UiText.Language);
        DiagnosticLog.Host.Write("recovery", errorCode: code);
    }

    private void Recovered(string? domain = null)
    {
        if (domain != null && domain != _recoveryDomain) return;
        if (_connectionFailure != null && _connectionFailure.Code == _recoveryCode) _connectionFailure = null;
        _restoreError = _recoveryCode = _recoveryDomain = null;
    }

    private async Task ConnectAsync(JsonElement? parameters)
    {
        try { await ConnectCoreAsync(parameters); }
        catch (ApiException ex) when (ex.Code is "credential_required" or "full_password_required" or
            "auth_passwordless_restricted" or "recovery_required" or "session_changed" or "full_login_failed" or "connection_failed")
        {
            if (ex.DiagnosticCode != null) throw;
            var failure = new ConnectionFailure(_sessions.Active.Route, "preflight", _recoveryCode ?? ex.Code);
            RecordFailure(failure);
            throw failure.Error(ex.Code, UiText.Language);
        }
        catch (Exception ex) when (Full && ex is not (OperationCanceledException or ApiException or ArgumentException or JsonException))
        {
            var failure = new ConnectionFailure("full", "preflight", "full_login_failed", HResult: ex.HResult);
            RecordFailure(failure);
            throw failure.Error("full_login_failed", UiText.Language);
        }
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
        bool reveal = !ManagedTaskActive;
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
        if (!signedOut)
        {
            if (_connectionFailure?.Code != "credential_rejected" || reason == 516)
                RecordFailure(new("rdp", stage, reason == 516 ? "transport_failed" : "connection_failed", reason), reveal);
        }
    }
}
