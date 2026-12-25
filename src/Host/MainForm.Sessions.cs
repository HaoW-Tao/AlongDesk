using System.Text.Json;

namespace AlongDesk;

internal sealed partial class MainForm
{
    private readonly RdpSessionBackend _rdpBackend = new();
    private readonly FullSessionBackend _full = new();
    private readonly SessionCoordinator _sessions;
    private bool Full => _sessions.IsFull;
    private IViewerInput ViewerInput => Full ? _full : _viewerInput;
    private string? _lastAudioStatus;
    private bool _choosingExit;
    private Task? _fullExit;

    private void SelectRoute(string route)
    {
        if (_sessions.Active.Route == route) return;
        _sessions.Select(route, _full.Active || _endingSession || _promptingCredential ||
            _state is "connecting" or "initializing" || _computers.State != null);
        CancelSetup();
        RetireControl();
        if (!_repairing) CloseDiagnostics();
        _lastError = null;
        _connectionFailure = null;
        _actualWidth = _actualHeight = null;
        _ready = false;
        RefreshChild();
        ApplyLanguage();
        SetState("disconnected");
    }

    private void Wake(JsonElement p)
    {
        ShowViewer();
        if (OptionalText(p, "route") is not string route) return;
        UiAction(() =>
        {
            SelectRoute(route);
            if (IsConnected() || _state is "connecting" or "initializing") return;
            if (_full.Active)
            {
                if (p.Field("connect")?.GetBoolean() == true) BeginInvoke(async () => await UiActionAsync(ConnectAsync));
                return;
            }
            var next = _settings with
            {
                ViewOnly = p.Field("viewOnly")?.GetBoolean() ?? _settings.ViewOnly,
                StartupPolicy = p.Field("suppressStartup")?.GetBoolean() switch { true => "suppress", false => "normal", _ => _settings.StartupPolicy },
                FullRefreshHz = p.Field("fullRefreshHz")?.GetInt32() ?? _settings.FullRefreshHz,
                FullCaptureMode = OptionalText(p, "fullCaptureMode") ?? _settings.FullCaptureMode,
                FullAudioMode = p.Field("nativeAudio")?.GetBoolean() == true ? "native" : _settings.FullAudioMode,
                FullKeepAudio = p.Field("keepAudio")?.GetBoolean() == true || _settings.FullKeepAudio,
                FullRecoverAudioOnExit = p.Field("skipRecovery")?.GetBoolean() != true && _settings.FullRecoverAudioOnExit
            };
            next.Validate();
            _settings = next;
            UpdateButtons();
            if (p.Field("connect")?.GetBoolean() == true) BeginInvoke(async () => await UiActionAsync(ConnectAsync));
        });
    }

    private async Task StartFullAsync(string password, int cycle, CancellationToken token, string? audioOverride)
    {
        int support = FullNative.Probe();
        if (support != 0)
        {
            _connectionFailure = ConnectionFailure.Full(support, stage: "preflight");
            throw _connectionFailure.Error("full_unsupported", UiText.Language);
        }
        _pendingFullDisplay = false;
        var settings = audioOverride == null ? _settings : _settings with { FullAudioMode = audioOverride };
        try { await _full.ConnectAsync(ManagedWorkerPath(), settings, password, token); }
        catch
        {
            if (cycle != _connectCycle) throw;
            _connectionFailure = _full.LastFailure;
            if (_full.Completion is { IsCompletedSuccessfully: true } completed &&
                (completed.Result.Created && !completed.Result.Confirmed || completed.Result.ExitCode is >= 33 and <= 36 or 117 or 118))
                _fullSignOutUncertain = true;
            _lastAudioStatus = _full.AudioStatus;
            if (_usingSavedCredential && _full.Completion is { IsCompletedSuccessfully: true } done && done.Result.CredentialRejected)
                ClearCredential();
            throw;
        }
        _fullExit = ObserveFullExitAsync(_full.Completion!);
        if (cycle != _connectCycle || token.IsCancellationRequested) { _full.Disconnect(); RefreshChild(); return; }
        await FullReadyAsync(token);
        if (cycle != _connectCycle || token.IsCancellationRequested) return;
        if (_pendingCredentialToSave is { } saved)
        {
            _pendingCredentialToSave = null;
            try
            {
                SessionAuth.SavePassword(saved.Sid, saved.UserName, saved.Password);
                _account = _account with { HasSavedCredential = true };
                AddEvent("auth.saved", new { });
            }
            catch (Exception) { AddEvent("auth.save_failed", new { }); }
        }
        _usingSavedCredential = false;
    }

    private async Task FullReadyAsync(CancellationToken token)
    {
        RefreshChild();
        if (!_settings.InputMethodPolicy.Equals("preserve", StringComparison.OrdinalIgnoreCase))
        {
            SetState("initializing");
            await ApplyInputPolicyAsync(token);
            if (token.IsCancellationRequested) return;
        }
        if (_pendingFullDisplay && !_full.Display.Matches(_width, _height, _settings.FullRefreshHz))
        {
            await _full.ResizeAsync(new(_width, _height, _settings.FullRefreshHz));
            if (token.IsCancellationRequested) return;
        }
        _pendingFullDisplay = false;
        _actualWidth = _full.Display.Width;
        _actualHeight = _full.Display.Height;
        if (_viewerCrop is { } crop && !new Rectangle(0,0,_full.Display.Width,_full.Display.Height).Contains(crop)) _viewerCrop = null;
        if (_guard != null) _startupRestoreDue = DateTimeOffset.UtcNow + StartupSuppression.ReadyHold("full");
        _ready = true;
        SetState("ready");
        if (Visible && !_customViewerBounds && !_viewerCrop.HasValue && _viewerMode != "pip")
            FitViewerToDesktop(desktopWidth: _actualWidth, desktopHeight: _actualHeight);
    }

    private async Task ObserveFullExitAsync(Task<BrokerResult> lifetime)
    {
        BrokerResult? result = null;
        try { result = await lifetime; }
        catch (Exception) { Trace("host.error"); }
        if (IsDisposed || _exiting || _full.Completion != lifetime) return;
        _lastAudioStatus = _full.AudioStatus;
        AddEvent("session.full_exit", new { result, audio = _lastAudioStatus });
        bool reveal = !ManagedTaskActive; // RefreshChild releases the lost session's worker.
        _full.Finish();
        CancelSetup();
        RefreshChild();
        _fullSignOutUncertain = result?.Confirmed != true;
        if (result is { ExitCode: not 0 }) RecordFailure(result.Failure, reveal);
        if (_fullSignOutUncertain)
        {
            if (result is null or { ExitCode: 0 })
                RecordFailure(_full.LastFailure ?? new("full", "logoff", "full_logoff_unconfirmed"), reveal);
            _lastError = UiText.Choose("未确认 Full 注销，请检查 Windows 会话。", "Full sign-out unconfirmed. Check Windows sessions.");
            SetState("error");
        }
    }
}
