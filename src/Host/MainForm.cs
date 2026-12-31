using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using AxMSTSCLib;
using MSTSCLib;

namespace AlongDesk;

internal sealed partial class MainForm : Form
{
    private const int WmHotKey = 0x0312, WmSysCommand = 0x0112, ScMinimize = 0xF020;
    private const int WmWtsSessionChange = 0x02B1, HotKeyId = 0x424447, TakeoverHotKeyId = 0x424448;
    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x00000020L, WsExLayered = 0x00080000L, WsExNoActivate = 0x08000000L;
    private HostSettings _settings;
    private readonly uint _parentSessionId;
    private readonly ComputerSessions _computers;
    private bool _closingComputer;
    private readonly string _hostDesktopName;
    private readonly bool _hostDesktopInteractive;
    private readonly string _instanceId = Guid.NewGuid().ToString("N");
    private AxMsRdpClient10NotSafeForScripting? _rdp { get => _rdpBackend.Control; set => _rdpBackend.Control = value; }
    private AccountSnapshot _account = SessionAuth.InspectCurrentAccount();
    private ConnectionAttempt? _attempt;
    private bool _draining;
    private readonly RdpFrameBuffer _frameBuffer = new();
    private FrameBufferStatus FrameBuffer => _frameBuffer.Status(_settings.EnableFrameBufferRedirection);
    private readonly Panel _viewport = new() { Dock = DockStyle.Fill, BackColor = Color.Black };
    private readonly ToolStrip _toolbar = new() { GripStyle = ToolStripGripStyle.Hidden, LayoutStyle = ToolStripLayoutStyle.Flow };
    private readonly StatusStrip _statusBar = new() { ShowItemToolTips = true };
    private readonly ToolStripButton _connect = new();
    private readonly ToolStripButton _fullDesktop = new();
    private readonly ToolStripButton _disconnect = new();
    private readonly ToolStripButton _endSession = new(), _applications = new();
    private readonly ToolStripButton _pauseWorker = new(), _resumeWorker = new(), _stopWorker = new();
    private readonly ToolStripSplitButton _launch = new();
    private readonly ToolStripMenuItem _launchElevated = new();
    private readonly ToolStripButton _inputMethod = new();
    private readonly ToolStripButton _viewOnly = new();
    private readonly ToolStripButton _restore = new();
    private readonly ToolStripButton _hide = new(), _fullScreenButton = new(), _settingsButton = new();
    private readonly ToolStripStatusLabel _status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripMenuItem _trayShow = new(), _trayHide = new(), _trayConnect = new(),
        _trayDisconnect = new(), _trayEnd = new(), _trayApplications = new(), _trayExit = new();
    private readonly NotifyIcon _tray = new() { Icon = SystemIcons.Application, Text = UiText.AppName, Visible = true };
    private readonly MessageRelay _relay = new();
    private readonly WorkerRegistration _worker;
    private readonly RdpInput _rdpInput;
    private readonly RdpInput _viewerInput;
    private RdpRefresh _refresh => _rdpBackend.Refresh;
    private readonly bool _previewTest;
    private GpuPreview? _gpu;
    private string? _gpuError;
    private bool _outputPauseRequested;
    private DateTimeOffset? _intervalDeadline;
    private readonly ProcessLaunchService _launches = new();
    private readonly SessionInputMethods _inputMethods = new();
    private readonly System.Windows.Forms.Timer _workerTimer = new() { Interval = 1000 };
    private readonly EventBuffer _events;
    private readonly HostShortcutFilter _shortcuts;
    private readonly PipeApiServer _api;
    private readonly System.Windows.Forms.Timer _quitTimer = new() { Interval = 250 };
    private readonly System.Windows.Forms.Timer _connectionTimer = new() { Interval = 500 };
    private CancellationTokenSource? _setup;
    private StartupSuppression? _guard;
    private (string Sid, string UserName, string Password)? _pendingCredentialToSave;
    private bool _usingSavedCredential, _promptingCredential, _systemCredentialPromptSeen;
    private HashSet<int> _baselineCredentialBrokers = [];
    private DateTimeOffset? _startupRestoreDue;
    private static readonly TimeSpan LoginHoldLimit = TimeSpan.FromMinutes(3);
    private bool _recovering, _endingSession;
    private SessionTarget Target() => _sessions.Target(_childSessionId ?? throw SessionCoordinator.Changed());
    private uint? _childSessionId;
    private uint? _reconnectingSession;
    private int _width, _height;
    private int? _actualWidth, _actualHeight;
    private int _connectCycle;
    private bool _ready, _initializing, _exiting, _fullScreen, _hotKeyRegistered, _takeoverHotKeyRegistered, _wtsRegistered;
    private bool _smartSizing = true;
    private string _viewerMode = "normal";
    private bool _viewerTopMost;
    private double _viewerOpacity = 1.0;
    private bool _viewerClickThrough;
    private Rectangle? _viewerCrop;
    private bool _customViewerBounds, _pendingViewerFit;
    private Size _fittedDesktopSize;
    private bool _manualTakeoverActive;
    private bool _workerScopedInputMethod;
    private bool _audioRedirectionActive;
    private bool? _lastAppliedAudioMute;
    private bool? _appliedRedirectClipboard;
    private bool? _appliedRedirectAudio;
    private Rectangle _savedBounds;
    private string _state = "disconnected";
    private string? _lastError, _restoreError, _settingsError, _appliedStartupPolicy;
    private DateTimeOffset? _connectionStartedAt;
    private bool _connectionTimedOut;
    private string? _operationMessage;
    private DateTimeOffset _operationMessageUntil;

    public MainForm(HostOptions options, uint parentSessionId)
    {
        _sessions = new(_rdpBackend, _full);
        if (!_account.HasSavedCredential && !_account.IsBlankPassword)
        {
            try
            {
                if (SessionAuth.ImportLegacy(_account, Path.Combine(Path.GetDirectoryName(FullNative.Source)!, "Private")))
                    _account = _account with { HasSavedCredential = true };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Trace("auth.import_failed"); }
        }
        _hostDesktopInteractive = InteractiveDesktopLauncher.IsInteractiveDefaultDesktop(out _hostDesktopName);
        _events = new(_instanceId);
        _worker = new(_relay, parentSessionId, _instanceId);
        _rdpInput = new(GetRdpControl, () => (_hostDesktopName, _hostDesktopInteractive));
        _viewerInput = new(GetRdpControl) { Extra = SendExtra };
        _relative = new(ReleaseManual);
        _full.ManualFailed += () =>
        {
            try { if (IsHandleCreated) BeginInvoke(() => { if (Full) { ExitRelative(); _full.ReleaseAll(); } }); }
            catch (InvalidOperationException) { } // Host handle is closing.
        };
        _computers = new(parentSessionId, _instanceId, ManagedWorkerPath(), channel =>
            IsDisposed ? Task.FromResult(false) : (Task<bool>)Invoke(() =>
                _worker.Current is { } other && other.Channel != channel ? Task.FromResult(false) : ReleaseForwardedAsync()),
            () =>
            {
                if (!IsDisposed && IsHandleCreated)
                {
                    try { BeginInvoke(UpdateButtons); }
                    catch (ObjectDisposedException) { }
                    catch (InvalidOperationException) { }
                }
            }, () => _sessions.Snapshot);
        _previewTest = options.PreviewTest;
        try { _settings = _previewTest ? new(InputMethodPolicy: "plainLayout") : HostSettings.Load(HostSettings.FilePath); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            _settings = new();
            _settingsError = UiText.Choose($"设置读取失败，已使用默认值：{error.Message}", $"Could not read settings; using defaults: {error.Message}");
        }
        _settings = _settings with
        {
            StartupPolicy = options.SuppressStartup.HasValue ? (options.SuppressStartup.Value ? "suppress" : "normal") : _settings.StartupPolicy,
            ViewOnly = options.ViewOnly ?? _settings.ViewOnly,
            RedirectAudio = options.RedirectAudio ?? _settings.RedirectAudio,
            ConnectTimeoutSeconds = options.ConnectTimeoutSeconds ?? _settings.ConnectTimeoutSeconds,
            FullCaptureMode = options.Capture ?? _settings.FullCaptureMode,
            FullRefreshHz = options.FullHz ?? _settings.FullRefreshHz,
            FullKeepAudio = options.KeepAudio || _settings.FullKeepAudio,
            FullAudioMode = options.NativeAudio ? "native" : _settings.FullAudioMode,
            FullRecoverAudioOnExit = !options.SkipRecovery && _settings.FullRecoverAudioOnExit,
            Language = options.Language ?? _settings.Language
        };
        _settings = _settings with { DesktopWidth = options.Width ?? _settings.DesktopWidth,
            DesktopHeight = options.Height ?? _settings.DesktopHeight };
        _settings.Validate();
        bool routeBlocked = false;
        try { _sessions.Select(options.Route ?? _settings.SessionRoute, false); }
        catch (ApiException error) when (error.Code == "session_route_busy")
        {
            routeBlocked = true;
            _operationMessage = error.Message;
            _operationMessageUntil = DateTimeOffset.UtcNow.AddSeconds(30);
        }
        _parentSessionId = parentSessionId;
        _width = _settings.DesktopWidth;
        _height = _settings.DesktopHeight;
        _smartSizing = _settings.SmartSizing;
        _viewerMode = _settings.DefaultViewerMode;
        _viewerOpacity = _viewerMode == "normal" ? 1.0 : _settings.GhostOpacityPercent / 100.0;
        _viewerTopMost = _viewerMode != "normal";
        _viewerClickThrough = _viewerMode == "ghost";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1280, 760);
        MinimumSize = new Size(200, 120);
        _viewOnly.Checked = _settings.ViewOnly;
        _viewport.Resize += (_, _) => { if (_gpu != null) SyncGpu(); };
        _toolbar.Items.AddRange([_connect, _fullDesktop, _disconnect, _endSession, _hide, _recordButton, _applications, _launch, _inputMethod,
            _pauseWorker, _resumeWorker, _stopWorker, _fullScreenButton, _relativeButton, _viewOnly, _settingsButton, _compareButton, _restore]);
        _statusBar.Items.Add(_status);
        _workspace.Controls.Add(_viewport);
        Controls.Add(_workspace);
        Controls.Add(_toolbar);
        Controls.Add(_statusBar);

        _connect.Click += async (_, _) => await UiActionAsync(ConnectAsync);
        _fullDesktop.Click += (_, _) => UiAction(() => SelectRoute(Full ? "rdp" : "full"));
        _disconnect.Click += async (_, _) => await UiActionAsync(DisconnectAndStatusAsync);
        _recordButton.Click += (_, _) => UiAction(ShowRecordingPanel);
        _endSession.Click += async (_, _) => await UiActionAsync(ConfirmEndSessionAsync);
        _applications.Click += (_, _) => UiAction(ChooseApplications);
        _launch.ButtonClick += async (_, _) => await UiActionAsync(() => ChooseProgramAsync());
        _launch.DropDownItems.Add(_launchElevated);
        _launchElevated.Click += async (_, _) => await UiActionAsync(() => ChooseProgramAsync(elevated: true));
        _inputMethod.Click += async (_, _) => await UiActionAsync(ChooseInputMethodAsync);
        _pauseWorker.Click += async (_, _) => await UiActionAsync(() => ControlWorkerAsync("worker.pause"));
        _resumeWorker.Click += async (_, _) => await UiActionAsync(() => ControlWorkerAsync("worker.resume"));
        _stopWorker.Click += async (_, _) => await UiActionAsync(() => ControlWorkerAsync("worker.stop"));
        _relativeButton.Click += (_, _) => UiAction(() => SetRelative(!_relative.Active));
        LocationChanged += (_, _) => ExitRelative();
        VisibleChanged += (_, _) => { if (!Visible) ExitRelative(); };
        _viewOnly.Click += async (_, _) => await UiActionAsync(() => ApplySettingsAsync(_settings with { ViewOnly = !_settings.ViewOnly }));
        _settingsButton.Click += async (_, _) => await UiActionAsync(ChooseSettingsAsync);
        _compareButton.Click += async (_, _) => await UiActionAsync(CompareFromToolbarAsync);
        _restore.Click += (_, _) => OpenDiagnostics();
        _hide.Click += (_, _) => HideViewer();
        _fullScreenButton.Click += (_, _) => ToggleFullScreen();
        ContextMenuStrip menu = new();
        menu.Items.AddRange([_trayShow, _trayHide, new ToolStripSeparator(), _trayConnect, _trayDisconnect,
            _trayEnd, _trayApplications, new ToolStripSeparator(), _trayExit]);
        _trayShow.Click += (_, _) => ShowViewer();
        _trayHide.Click += (_, _) => HideViewer();
        _trayConnect.Click += async (_, _) => await UiActionAsync(ConnectAsync);
        _trayDisconnect.Click += async (_, _) => await UiActionAsync(DisconnectAndStatusAsync);
        _trayEnd.Click += async (_, _) => await UiActionAsync(ConfirmEndSessionAsync);
        _trayApplications.Click += (_, _) => UiAction(ChooseApplications);
        _trayExit.Click += async (_, _) => await UiActionAsync(ChooseQuitAsync);
        menu.Opening += (_, _) => { RefreshChild(); UpdateButtons(); };
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => ShowViewer();

        InstallDiagnostics(menu);
        Activated += (_, _) => { RegisterShortcut(); SetInputGate(true); };
        Deactivate += (_, _) => { UnregisterShortcut(); SetInputGate(false); };
        _shortcuts = new HostShortcutFilter(this);
        Application.AddMessageFilter(_shortcuts);
        _api = new PipeApiServer(Protocol.PipeName(parentSessionId), DispatchPipeAsync, DiagnosticLog.Host);
        _quitTimer.Tick += (_, _) => { _quitTimer.Stop(); if (!_full.Active) Quit(); };
        _connectionTimer.Tick += (_, _) =>
        {
            if (!Full) ObserveSystemCredentialPrompt();
            if (_connectionTimedOut || _connectionStartedAt is null ||
                DateTimeOffset.UtcNow - _connectionStartedAt < TimeSpan.FromSeconds(_settings.ConnectTimeoutSeconds)) return;
            _connectionTimedOut = true;
            _connectionTimer.Stop();
            AddEvent("session.wait_timeout", new { state = _state, sessionId = _childSessionId,
                timeoutSeconds = _settings.ConnectTimeoutSeconds });
            UpdateButtons();
        };
        _workerTimer.Tick += async (_, _) =>
        {
            _computers.Tick();
            UpdateDiagnosticStatus();
            if (_refresh.Held && _intervalDeadline <= DateTimeOffset.UtcNow) _refresh.Restore();
            // Reattaching to an existing desktop may not raise OnLoginComplete.
            if (_reconnectingSession.HasValue && !_ready && _state != "error") await InitializeChildAsync();
            if (_startupRestoreDue is { } due && DateTimeOffset.UtcNow >= due && _guard is { } held)
            {
                _startupRestoreDue = null;
                await RestoreInBackgroundAsync(held);
                if (IsDisposed || _exiting) return;
            }
            if (_worker.Current is not { } ownerWorker || !ownerWorker.Owner.IsAlive())
            {
                await ReleaseForwardedAsync();
                if (IsDisposed || _exiting) return;
                if (_worker.Current is null && _workerScopedInputMethod)
                {
                    _workerScopedInputMethod = false;
                    _inputMethods.Dispose();
                }
            }
            SyncAudioMute();
            UpdateButtons();
        };
        _workerTimer.Start();
        Shown += async (_, _) =>
        {
            _ = _api.RunAsync();
            ApplyViewerLayout();
            if (!_customViewerBounds && !_viewerCrop.HasValue && _viewerMode != "pip")
                FitViewerToDesktop(centerOnScreen: true);
            SyncTakeoverHotkey();
            if (!HostSettings.Portable) _ = Task.Run(() => InteractiveDesktopLauncher.SyncOnDemandTask(_settings.EnableOnDemandLaunch));
            await UiActionAsync(RecoverStartupAsync);
            UiAction(RefreshChild);
            if (options.Hidden && !routeBlocked) HideViewer();
            if (options.Connect && !routeBlocked)
                await UiActionAsync(() => ConnectAsync(options.Hidden ? JsonSerializer.SerializeToElement(new { prompt = false }) : null));
        };
        ApplyLanguage();
        UpdateButtons();
        AddEvent("host.started", new { hostSessionId = parentSessionId, instanceId = _instanceId, hostDesktop = _hostDesktopName, interactive = _hostDesktopInteractive });
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _wtsRegistered = WTSRegisterSessionNotification(Handle, 1);
        if (!_wtsRegistered) Trace("windows.notifications_unavailable");
        ApplyViewerLayout();
        SyncTakeoverHotkey();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        if (!_customViewerBounds && !_viewerCrop.HasValue && _viewerMode != "pip")
            FitViewerToDesktop(centerOnScreen: true);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        ExitRelative();
        UnregisterShortcut();
        UnregisterTakeoverHotkey();
        if (_wtsRegistered) WTSUnRegisterSessionNotification(Handle);
        _wtsRegistered = false;
        base.OnHandleDestroyed(e);
    }

    private static string ManagedWorkerPath()
    {
        string beside = Path.Combine(AppContext.BaseDirectory, "alongdesk-worker.exe");
        if (File.Exists(beside)) return beside;
        // Development builds only. Never search PATH or unrelated ancestors for an elevated Worker.
        var config = new DirectoryInfo(AppContext.BaseDirectory).Parent;
        if (config?.Parent?.Name == "bin" && config.Parent.Parent?.Name == "Host" && config.Parent.Parent.Parent?.Name == "src")
            return Path.Combine(config.Parent.Parent.Parent.FullName, "Worker", "bin", config.Name,
                "net10.0-windows10.0.19041.0", "alongdesk-worker.exe");
        return beside;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        ExitRelative();
        if (!_exiting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            if (_full.Active && !_endingSession) BeginInvoke(async () => await UiActionAsync(ChooseQuitAsync));
            else HideViewer();
        }
        else
        {
            _exiting = true;
            if (_recording != null)
            {
                e.Cancel = true;
                BeginInvoke(async () => { await FinishRecordingAsync(); if (!IsDisposed) Close(); });
                return;
            }
            StopGpu();
            var drain = Task.WhenAll(_api.StopAsync(), _gpuClosed);
            if (!_closingComputer && _computers.CloseCurrent() is { } close && !close.IsCompleted &&
                e.CloseReason != CloseReason.WindowsShutDown)
            {
                e.Cancel = true;
                _closingComputer = true;
                BeginInvoke(async () => { await Task.WhenAny(close, Task.Delay(10000)); Close(); });
                return;
            }
            _computers.Interrupt(shutdown: true);
            if (!drain.IsCompleted && e.CloseReason != CloseReason.WindowsShutDown)
            {
                e.Cancel = true;
                if (!_draining)
                {
                    _draining = true;
                    BeginInvoke(async () => { await drain; if (!IsDisposed) Close(); });
                }
                return;
            }
            CloseDiagnostics();
            _api.Dispose();
            Disconnect();
            _tray.Visible = false;
        }
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        Application.RemoveMessageFilter(_shortcuts);
        _tray.Dispose();
        _quitTimer.Dispose();
        _connectionTimer.Dispose();
        _workerTimer.Dispose();
        _launches.Dispose();
        _inputMethods.Dispose();
        ReleaseBlankPasswordGuard();
        base.OnFormClosed(e);
    }

    private void AttachRdpControl(AxMsRdpClient10NotSafeForScripting control)
    {
        ((ISupportInitialize)control).BeginInit();
        control.Dock = DockStyle.Fill;
        _viewport.Controls.Add(control);
        ((ISupportInitialize)control).EndInit();

        var attempt = _attempt!;
        bool Current() => attempt.Current(_connectCycle, control == _rdp, _exiting || _endingSession);
        void HandleEvent(Action action)
        {
            if (!Current()) return;
            try { action(); }
            catch (Exception e) { if (Current()) RuntimeFault(e); }
        }

        control.OnConnecting += (_, _) => HandleEvent(() => SetState("connecting"));
        control.OnConnected += (_, _) => HandleEvent(() =>
        {
            attempt.MarkConnected();
            _frameBuffer.ReadAfterConnect(ReadFrameBuffer);
            SyncAudioMute();
            AddEvent("transport.connected", new { frameBufferRedirection = FrameBuffer });
        });
        control.OnLoginComplete += (_, _) => HandleEvent(() =>
        {
            attempt.MarkConnected();
            _ = InitializeChildAsync();
        });
        control.OnDisconnected += (_, e) => HandleEvent(() =>
        {
            AddEvent("transport.disconnected", new { reason = e.discReason });
            if (attempt.TakeRetry(e.discReason, _setup?.IsCancellationRequested != false))
            {
                _rdp = null; // quarantine any late callbacks before returning to ActiveX
                _connectionTimer.Stop();
                _ = RetryTransportAsync(control, attempt, _setup!.Token);
                return;
            }
            FailConnection("disconnected", e.discReason);
        });
        control.OnFatalError += (_, e) => HandleEvent(() => FailConnection("fatal", e.errorCode));
        control.OnLogonError += (_, e) => HandleEvent(() =>
        {
            if (ConnectionAttempt.PasswordRejected(e.lError))
            {
                RecordFailure(new("rdp", "logon", "credential_rejected", e.lError));
                InvalidateRejectedPassword("logon_error");
            }
            AddEvent("transport.logon_notice", new { code = e.lError });
        });
        control.OnRequestContainerMinimize += (_, _) => HandleEvent(HideViewer);
        control.OnRequestGoFullScreen += (_, _) => HandleEvent(() => SetFullScreen(true));
        control.OnRequestLeaveFullScreen += (_, _) => HandleEvent(() => SetFullScreen(false));
        control.OnRemoteDesktopSizeChange += (_, e) => HandleEvent(() =>
        {
            bool changed = (_actualWidth ?? _width) != e.width || (_actualHeight ?? _height) != e.height;
            _actualWidth = e.width;
            _actualHeight = e.height;
            if (changed && _ready)
            {
                StopGpu();
                // The ActiveX may keep reporting SmartSizing=true while drawing
                // 1:1 after a live display switch. Reapply once after its event.
                BeginInvoke(() => HandleEvent(() =>
                {
                    if (!Current() || !_ready || !_smartSizing || _viewerCrop.HasValue) return;
                    var settings = control.AdvancedSettings9;
                    settings.SmartSizing = false;
                    settings.SmartSizing = true;
                }));
                SyncGpu();
            }
            if (_viewerCrop.HasValue) ApplyViewportLayout();
            else if (!_customViewerBounds && _viewerMode != "pip" && _fittedDesktopSize != new Size(e.width, e.height))
                FitViewerToDesktop(desktopWidth: e.width, desktopHeight: e.height);
            AddEvent("display.changed", new { width = e.width, height = e.height });
        });
    }

    private object? ReadFrameBuffer() =>
        ((IMsRdpExtendedSettings)GetRdpControl()).get_Property(RdpFrameBuffer.Property);

    private void WriteFrameBuffer(bool enabled)
    {
        object value = enabled;
        ((IMsRdpExtendedSettings)GetRdpControl()).set_Property(RdpFrameBuffer.Property, ref value);
    }

    private void ConfigureRdp(bool fresh, string userName)
    {
        _rdpBackend.Configure(fresh, userName, _settings, AttachRdpControl);
        _appliedRedirectClipboard = _settings.RedirectClipboard;
        _appliedRedirectAudio = _settings.RedirectAudio;
        _audioRedirectionActive = _settings.RedirectAudio || _settings.EnableAudioTap;
        if (fresh && _viewerCrop.HasValue) ApplyViewportLayout();
    }

    private Task ConnectAsync() => ConnectAsync(null);

    private async Task ConnectCoreAsync(JsonElement? connectParams)
    {
        if (_exiting || _quitTimer.Enabled) throw PipeApiServer.StoppingError();
        string? audioOverride = null;
        if (connectParams is { ValueKind: JsonValueKind.Object } request)
        {
            var route = Protocol.Route(request);
            if (request.Field("fullAudioMode") != null)
            {
                audioOverride = request.Text("fullAudioMode");
                if (audioOverride is not ("native" or "relay") || (route ?? _sessions.Active.Route) != "full")
                    throw new ArgumentException("fullAudioMode requires Full and must be native or relay.");
                if (_full.Active && audioOverride != _full.AppliedAudioMode)
                    throw new ApiException("session_route_busy", "Sign out of Full before changing the audio mode.");
            }
            if (request.Text("expectedInstance") is string expected &&
                (expected != _instanceId || _full.Active || _fullSignOutUncertain || _childSessionId != null ||
                 IsConnected() || _state is "connecting" or "initializing" || _computers.State != null ||
                 _promptingCredential || _endingSession || _recovering || _guard != null || !_hostDesktopInteractive ||
                 _restoreError != null || ChildSessionNative.GetCurrentChildSessionId() != null))
                throw new ApiException("session_not_idle", "The desktop changed or is already in use.");
            if (route != null) SelectRoute(route);
        }
        if (_connectionTimedOut && !_ready && _setup != null) Disconnect();
        if (IsConnected() || _promptingCredential || _state is "connecting" or "initializing") return;
        if (_recovering || _endingSession) throw new ApiException("busy", "Wait for the current session operation.");
        if (_restoreError is not null) throw new ApiException("recovery_required", _restoreError);
        if (!_repairing) CloseDiagnostics();
        _connectionFailure = null;
        if (connectParams is { ValueKind: JsonValueKind.Object } cp &&
            cp.TryGetProperty("clearSavedPassword", out JsonElement clearEl) && clearEl.GetBoolean())
        {
            if (ClearCredential()) AddEvent("auth.cleared", new { reason = "connect_param" });
        }
        string? explicitPassword = connectParams is { ValueKind: JsonValueKind.Object } cpPw ? OptionalText(cpPw, "password") : null;
        bool rememberExplicit = connectParams is not { ValueKind: JsonValueKind.Object } cpRem ||
            !cpRem.TryGetProperty("remember", out JsonElement remEl) || remEl.GetBoolean();
        bool allowPrompt = _hostDesktopInteractive && (connectParams is not { ValueKind: JsonValueKind.Object } cpPr ||
            !cpPr.TryGetProperty("prompt", out JsonElement prEl) || prEl.GetBoolean());

        if (Full && _full.Current != null)
        {
            _full.Reconnect();
            _setup = new();
            _lastError = null;
            await FullReadyAsync(_setup.Token);
            return;
        }
        if (_full.Active) throw new ApiException("busy", "Full login pending.");
        AccountSnapshot account = _account = SessionAuth.InspectCurrentAccount();
        if (Full) FullSessionBackend.ValidateAccount(account);
        string? resolvedPassword;
        _usingSavedCredential = false;
        _pendingCredentialToSave = null;
        ReleaseBlankPasswordGuard();

        if (explicitPassword is not null)
        {
            if (Full && explicitPassword.Length == 0) throw new ApiException("full_password_required", "Empty credential.");
            resolvedPassword = explicitPassword;
            if (rememberExplicit && explicitPassword.Length > 0)
                _pendingCredentialToSave = (account.UserSid, account.WindowsUserName, explicitPassword);
        }
        else if (account.IsBlankPassword)
        {
            resolvedPassword = "";
        }
        else if (SessionAuth.TryLoadPassword(account, out string savedPassword, verifyAgainstOs: !Full))
        {
            resolvedPassword = savedPassword;
            _usingSavedCredential = true;
        }
        else
        {
            _account = _account with { HasSavedCredential = false };
            if (!allowPrompt)
            {
                throw new ApiException("credential_required", UiText.Choose(
                    "首次连接有密码账户需提供登录密码：请在伴随桌面窗口点击“连接桌面”输入一次密码（支持本机加密记住），或向 session.connect 传入 password。",
                    "A sign-in password is required on first connection: click Connect desktop in AlongDesk to enter and remember it, or pass password to session.connect."));
            }
            PromptedCredential? prompted;
            _promptingCredential = true;
            try
            {
                prompted = SessionAuth.PromptPassword(Visible ? this : null, account);
            }
            finally
            {
                _promptingCredential = false;
            }
            if (prompted is null) return;
            resolvedPassword = prompted.Password;
            if (prompted.Remember)
                _pendingCredentialToSave = (account.UserSid, account.WindowsUserName, prompted.Password);
        }

        _lastError = null;
        CancelSetup();
        _setup = new CancellationTokenSource();
        _ready = false;
        _connectionStartedAt = DateTimeOffset.UtcNow;
        _connectionTimedOut = false;
        _appliedStartupPolicy = null;
        CancellationToken preparation = _setup.Token;
        int cycle = _connectCycle;
        try
        {
            bool enabledNow = !Full && _rdpBackend.Enable();
            RefreshChild();
            uint? existingSession = _childSessionId;
            SetState("connecting");
            if (!Full && resolvedPassword.Length == 0 && account.IsBlankPassword)
                _rdpBackend.AcquireBlank();
            if (!_childSessionId.HasValue) _appliedStartupPolicy = _settings.StartupPolicy;
            if (!_childSessionId.HasValue && _settings.StartupPolicy == "suppress")
            {
                StartupSuppression? selection;
                try { selection = await Task.Run(StartupSuppression.Acquire, preparation); }
                catch (Exception error) when (error is not OperationCanceledException)
                { RecoveryFailed("startup", "startup_suppression_failed"); throw; }
                if (preparation.IsCancellationRequested)
                {
                    selection?.Restore();
                    preparation.ThrowIfCancellationRequested();
                }
                if (selection is { Count: > 0 })
                {
                    _guard = selection;
                    _startupRestoreDue = DateTimeOffset.UtcNow + LoginHoldLimit;
                    AddEvent("startup.active", new { count = _guard.Count, restoreDue = _startupRestoreDue });
                }
            }
            preparation.ThrowIfCancellationRequested();
            if (Full)
            {
                _lastAudioStatus = null;
                _connectionTimer.Start();
                await StartFullAsync(resolvedPassword, cycle, preparation, audioOverride);
                return;
            }
            var attempt = _attempt = new(cycle, enabledNow, existingSession);
            void StartTransport()
            {
                _frameBuffer.Prepare(_settings.EnableFrameBufferRedirection,
                    fresh => ConfigureRdp(fresh || _rdp == null, account.WindowsUserName),
                    ReadFrameBuffer, WriteFrameBuffer);
                // Only the final control receives credentials, once per attempt.
                preparation.ThrowIfCancellationRequested();
                _rdp!.AdvancedSettings9.ClearTextPassword = resolvedPassword;
                if (_audioRedirectionActive && !_settings.RedirectAudio)
                    ProcessAudioMute.SetProcessMute(Environment.ProcessId, true);
                SetInputGate(ContainsFocus && Visible);
                _systemCredentialPromptSeen = false;
                _baselineCredentialBrokers = CurrentSessionCredentialBrokers();
                SetState("connecting");
                _connectionTimer.Start();
                _intervalDeadline = DateTimeOffset.UtcNow.AddSeconds(20);
                _refresh.Begin(_settings.RdpFrameIntervalMs, _settings.RdpRefreshHz);
                // Replacing a hidden ActiveX can pump UI timers. Arm the reconnect
                // check only after the final control has been initialized.
                _reconnectingSession = existingSession;
                preparation.ThrowIfCancellationRequested();
                _rdp.Connect();
                if (preparation.IsCancellationRequested) return;
                ObserveSystemCredentialPrompt();
                SyncAudioMute();
            }
            if (enabledNow && existingSession == null) attempt.Retry = StartTransport;
            StartTransport();
        }
        catch (OperationCanceledException) when (preparation.IsCancellationRequested)
        {
            if (cycle == _connectCycle) ReleaseBlankPasswordGuard();
        }
        catch (Exception error)
        {
            if (cycle != _connectCycle) return;
            if (Full)
            {
                _pendingCredentialToSave = null;
                _usingSavedCredential = false;
                CancelSetup();
                RestoreGuard();
                var failure = _connectionFailure ?? new ConnectionFailure("full", "initialize",
                    _recoveryCode ?? (error as ApiException)?.DiagnosticCode ?? "full_login_failed", HResult: error.HResult);
                RecordFailure(failure);
                var safe = failure.Error(error is ApiException api ? api.Code : "full_login_failed", UiText.Language);
                _lastError = safe.Message;
                SetState("error");
                throw safe;
            }
            FailConnection("connect", error.HResult);
            throw new ApiException("connection_failed", _lastError ?? ConnectionText.FailureText("connect", error.HResult))
                { DiagnosticCode = _connectionFailure?.Code, DiagnosticStage = _connectionFailure?.Stage };
        }
    }

    private async Task ApplyInputPolicyAsync(CancellationToken cancellation)
    {
        if (_settings.InputMethodPolicy.Equals("preserve", StringComparison.OrdinalIgnoreCase)) return;
        try { await _inputMethods.QueryAsync(Target(), _settings.InputMethodPolicy, locked: true, cancellation); }
        catch { /* Optional policy is best-effort during connection setup. */ }
    }

    private async Task InitializeChildAsync()
    {
        if (_initializing || _ready || _setup is null) return;
        _initializing = true;
        int cycle = _connectCycle;
        CancellationToken cancellation = _setup.Token;
        try
        {
            if (_reconnectingSession is { } original && !_rdpBackend.Reattached(original))
                return;
            SetState("initializing");
            for (int attempt = 0; attempt < 20; attempt++)
            {
                cancellation.ThrowIfCancellationRequested();
                RefreshChild();
                if (_sessions.Snapshot is { LogonTime: > 0 }) break;
                await Task.Delay(250, cancellation);
            }
            uint sessionId = _childSessionId ?? throw new InvalidOperationException(UiText.Choose("已登录，但 Windows 未返回子会话编号。", "Signed in, but Windows did not return a child session ID."));
            cancellation.ThrowIfCancellationRequested();
            RefreshChild();
            if (_sessions.Snapshot is not { LogonTime: > 0 } || _childSessionId != sessionId || !IsConnected() || _reconnectingSession is { } expected && expected != sessionId)
                throw new InvalidOperationException(UiText.Choose("初始化期间会话已改变。", "The session changed during initialization."));
            ReleaseBlankPasswordGuard();
            ObserveSystemCredentialPrompt();
            if (!_systemCredentialPromptSeen && _pendingCredentialToSave is { } toSave)
            {
                _pendingCredentialToSave = null;
                SessionAuth.SavePassword(toSave.Sid, toSave.UserName, toSave.Password);
                _account = _account with { HasSavedCredential = true };
                AddEvent("auth.saved", new { });
            }
            else
            {
                _pendingCredentialToSave = null;
            }
            _usingSavedCredential = false;
            // Reattaching can reach ready via the timer. Take the final readback
            // here as some controls cannot answer during OnConnected.
            _frameBuffer.ReadAfterConnect(ReadFrameBuffer);
            _refresh.Restore();
            await ApplyInputPolicyAsync(cancellation);
            if (cycle != _connectCycle || cancellation.IsCancellationRequested) return;
            if (_childSessionId != sessionId || !IsConnected()) throw new InvalidOperationException();
            SyncAudioMute();
            _ready = true;
            if (_guard is not null && _startupRestoreDue.HasValue)
                _startupRestoreDue = DateTimeOffset.UtcNow + StartupSuppression.ReadyHold("rdp");
            SetState("ready");
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (cycle == _connectCycle)
            {
                FailConnection("initialize", error.HResult);
            }
        }
        finally
        {
            if (cycle == _connectCycle) _initializing = false;
            UpdateButtons();
        }
    }

    private void CancelSetup()
    {
        _recording?.Stop();
        _connectCycle++;
        _attempt = null;
        StopGpu();
        _refresh.Restore();
        _reconnectingSession = null;
        _inputMethods.Dispose();
        StopPointer();
        _setup?.Cancel();
        _setup?.Dispose();
        _setup = null;
        _initializing = false;
    }

    private Task<bool> ReleaseForwardedAsync() =>
        Full ? _full.ReleaseWorkerAsync() : Task.FromResult(_rdpInput.ReleaseAll());

    private bool ForwardedReleased => Full ? _full.WorkerReleased : _rdpInput.Released;

    private void Disconnect()
    {
        _computers.Interrupt(lost: true);
        _ = ReleaseForwardedAsync();
        CancelSetup();
        _ready = false;
        _pendingCredentialToSave = null;
        try { _sessions.Active.Disconnect(); }
        catch (Exception error) when (IsControlError(error)) { Trace("host.error"); }
        finally
        {
            RetireControl();
            _actualWidth = _actualHeight = null;
            _appliedRedirectClipboard = _appliedRedirectAudio = null;
            _audioRedirectionActive = false;
            _usingSavedCredential = false;
            RestoreGuard();
            SetState("disconnected");
        }
    }

    private void ReleaseBlankPasswordGuard()
    {
        try { _rdpBackend.ReleaseBlank(); }
        catch { RecoveryFailed("auth", "blank_policy_restore_failed"); }
    }

    private HashSet<int> CurrentSessionCredentialBrokers()
    {
        HashSet<int> pids = [];
        foreach (var proc in System.Diagnostics.Process.GetProcessesByName("CredentialUIBroker"))
        {
            try { if ((uint)proc.SessionId == _parentSessionId) pids.Add(proc.Id); }
            catch { }
            finally { proc.Dispose(); }
        }
        return pids;
    }

    private void ObserveSystemCredentialPrompt()
    {
        if (_systemCredentialPromptSeen) return;
        foreach (int pid in CurrentSessionCredentialBrokers())
        {
            if (!_baselineCredentialBrokers.Contains(pid))
            {
                _systemCredentialPromptSeen = true;
                InvalidateRejectedPassword("credential_ui_prompted");
                break;
            }
        }
    }

    private void InvalidateRejectedPassword(string reason)
    {
        _pendingCredentialToSave = null;
        if (_usingSavedCredential)
        {
            _usingSavedCredential = false;
            if (ClearCredential())
                AddEvent("auth.cleared", new { reason });
        }
    }

    private void RestoreGuard()
    {
        ReleaseBlankPasswordGuard();
        if (_guard is null) return;
        _startupRestoreDue = null;
        try { _guard.Restore(); _guard = null; Recovered("startup"); AddEvent("startup.restored", new { }); }
        catch (Exception)
        {
            RecoveryFailed("startup", "startup_restore_failed");
            AddEvent("startup.restore_failed", new { message = _restoreError });
        }
    }

    private async Task RestoreInBackgroundAsync(StartupSuppression held)
    {
        try
        {
            await Task.Run(held.Restore);
            if (!ReferenceEquals(_guard, held)) return;
            _guard = null;
            Recovered("startup");
            AddEvent("startup.restored", new { });
        }
        catch (Exception)
        {
            if (!ReferenceEquals(_guard, held)) return;
            RecoveryFailed("startup", "startup_restore_failed");
            AddEvent("startup.restore_failed", new { message = _restoreError });
        }
    }

    private async Task RecoverStartupAsync()
    {
        if (_recovering) throw new ApiException("busy", "Startup recovery is already running.");
        _recovering = true;
        string domain = "rdp", code = "rdp_interval_restore_failed";
        try
        {
            _refresh.Restore(recover: true);
            if (_refresh.Held) throw new IOException();
            RestoreGuard();
            if (_guard != null || _rdpBackend.BlankLease != null) throw new InvalidOperationException(_restoreError);
            await Task.Run(() =>
            {
                (domain, code) = ("display", "display_defaults_restore_failed");
                using (new DisplayDefaults()) { }
                (domain, code) = ("auth", "auth_policy_restore_failed");
                ConnectionPolicy.Recover();
                (domain, code) = ("startup", "startup_restore_failed");
                StartupSuppression.Recover();
            });
            Recovered();
            // Recovery can finish after initialization failed. Recheck this connection before allowing work.
            if (!Full && IsConnected() && _childSessionId.HasValue && _setup is not null && !_initializing)
                _ = InitializeChildAsync();
        }
        catch (Exception)
        {
            if (_guard == null && _rdpBackend.BlankLease == null) RecoveryFailed(domain, code);
            throw new ApiException("recovery_required", _restoreError!)
                { DiagnosticCode = _recoveryCode, DiagnosticStage = "recovery" };
        }
        finally { _recovering = false; UpdateButtons(); }
    }

    private void RefreshChild()
    {
        var before = _sessions.Snapshot;
        var identity = _sessions.Refresh();
        if (before == identity && identity?.SessionId == _childSessionId) return;
        _recording?.Stop();
        uint? current = identity?.SessionId;
        StopGpu();
        StopPointer();
        _computers.Interrupt(lost: true);
        uint? previous = _childSessionId;
        _inputMethods.Dispose();
        _workerScopedInputMethod = false;
        if (previous.HasValue && (previous != current || before?.LogonTime > 0)) RestoreGuard();
        _childSessionId = current;
        _ready = false;
        _worker.Clear();
        int discarded = _relay.Clear();
        AddEvent("session.changed", new { previous, current, discardedMessages = discarded });
        if (previous.HasValue && !current.HasValue) SetState("disconnected");
        else UpdateButtons();
    }

    private object Status()
    {
        if (!_ready) RefreshChild();
        bool audioReconnect = !Full && IsConnected() && (_appliedRedirectAudio != _settings.RedirectAudio) &&
            !(_settings.EnableAudioTap && _audioRedirectionActive);
        return new
        {
            instanceId = _instanceId, hostProcessId = Environment.ProcessId, hostSessionId = _parentSessionId,
            sessionRoute = _sessions.Active.Route, sessionGeneration = _sessions.Snapshot?.Generation,
            fullDisplay = Full && _full.Current != null ? (FullDisplay?)_full.Display : null,
            connectionFailure = _connectionFailure, recoveryCode = _recoveryCode, recoveryDomain = _recoveryDomain,
            fullSessionActive = _full.Active, fullSignOutUncertain = _fullSignOutUncertain,
            fullAudioMode = _settings.FullAudioMode, appliedFullAudioMode = _full.AppliedAudioMode,
            fullAudioRouter = _full.AudioRouter, fullAudioStatus = _lastAudioStatus,
            fullAudioRebindRequired = _full.AudioRebindRequired,
            hostDesktop = _hostDesktopName, hostDesktopInteractive = _hostDesktopInteractive,
            childSessionId = _childSessionId, state = _state,
            ready = _ready && IsConnected(),
            connected = IsConnected(), visible = Visible, pipeName = Protocol.PipeName(_parentSessionId),
            display = new { width = _width, height = _height, actualWidth = _actualWidth, actualHeight = _actualHeight, refreshHz = Full ? _settings.FullRefreshHz : _settings.RdpRefreshHz > 0 ? _settings.RdpRefreshHz : (int?)null,
                actualRefreshHz = Full && _full.Current != null ? _full.Display.RefreshHz : _gpu?.RefreshHz,
                pending = Full && _pendingFullDisplay,
                modeMatched = Full && _full.Current != null ? _full.Display.Matches(_width, _height, _settings.FullRefreshHz) : (bool?)null,
                smartSizing = _smartSizing },
            viewer = ViewerSnapshot(),
            auth = _account.ToPublicStatus(),
            startupPolicy = _settings.StartupPolicy, appliedStartupPolicy = _appliedStartupPolicy,
            startupSettling = _guard is not null, startupRestoreDue = _startupRestoreDue, viewOnly = EffectiveViewOnly,
            redirectClipboard = _settings.RedirectClipboard, appliedRedirectClipboard = _appliedRedirectClipboard,
            clipboardReconnectRequired = !Full && IsConnected() && _appliedRedirectClipboard != _settings.RedirectClipboard,
            redirectAudio = _settings.RedirectAudio, appliedRedirectAudio = _appliedRedirectAudio,
            enableAudioTap = _settings.EnableAudioTap,
            enableOnDemandLaunch = _settings.EnableOnDemandLaunch,
            enableFrameStream = _settings.EnableFrameStream,
            enableFrameBufferRedirection = _settings.EnableFrameBufferRedirection,
            frameBufferRedirection = FrameBuffer,
            preview = PreviewStatus(),
            audioReconnectRequired = audioReconnect,
            inputMethodPolicy = _settings.InputMethodPolicy,
            connectTimeoutSeconds = _settings.ConnectTimeoutSeconds, connectionStartedAt = _connectionStartedAt,
            connectionTimedOut = _connectionTimedOut, settingsError = _settingsError, language = _settings.Language,
            lastError = _lastError, recoveryError = _restoreError, latestEvent = _events.Latest,
            worker = _worker.Snapshot()
        };
    }

    private async Task<object?> DispatchPipeAsync(ApiRequest request, uint caller, CancellationToken cancellation)
    {
        if (request.Method.StartsWith("computer.", StringComparison.Ordinal))
        {
            if (caller != _parentSessionId) throw new ApiException("wrong_session", "Computer calls require the main Windows session.");
            if (request.Method == "computer.open" && !_settings.AllowUnrestrictedWorker && request.Params.Field("allowedExecutables") == null)
                throw new ApiException("app_not_allowed", "Host requires allowedExecutables. Provide the full paths of the target applications.");
            return await _computers.DispatchAsync(request, cancellation).ConfigureAwait(false);
        }
        int publishedChild = (int?)_sessions.Snapshot?.SessionId ?? -1;
        bool knownCaller = caller == _parentSessionId || (publishedChild > 0 && caller == (uint)publishedChild);
        if (knownCaller)
        {
            JsonElement p = request.Params;
            switch (request.Method)
            {
                case "event.read":
                    return await _events.ReadAsync(p.Clone()).ConfigureAwait(false);
                case "process.get":
                    return await _launches.GetAsync(p.Clone(), false, cancellation).ConfigureAwait(false);
                case "process.wait":
                    return await _launches.GetAsync(p.Clone(), true, cancellation).ConfigureAwait(false);
                case "message.receive":
                    return await _relay.ReceiveAsync(RequiredText(p, "channel"), caller,
                        p.TryGetProperty("waitMs", out JsonElement waitMs) ? waitMs.GetInt32() : 0, cancellation).ConfigureAwait(false);
                case "message.ack":
                    string[] ids = p.GetProperty("ids").EnumerateArray().Select(id => id.GetString()!).ToArray();
                    return new { acknowledged = _relay.Ack(RequiredText(p, "channel"), caller, ids) };
                case "message.send":
                    string target = RequiredText(p, "to");
                    if (target == "main" || (target == "child" && publishedChild > 0))
                    {
                        uint recipient = target == "main" ? _parentSessionId : (uint)publishedChild;
                        if (recipient == caller)
                            throw new ArgumentException(UiText.Choose("请将跨桌面消息发送给另一会话。", "Send cross-desktop messages to the other session."));
                        if (!p.TryGetProperty("payload", out JsonElement payload))
                            throw new ArgumentException(UiText.Choose("缺少 payload。", "Missing payload."));
                        return _relay.Send(RequiredText(p, "channel"), caller, recipient, payload,
                            p.TryGetProperty("control", out JsonElement control) && control.GetBoolean());
                    }
                    break;
            }
        }
        return await DispatchOnUiAsync(request, caller, cancellation).ConfigureAwait(false);
    }

    private Task<object?> DispatchOnUiAsync(ApiRequest request, uint caller, CancellationToken cancellation) =>
        UiDispatch.PostAsync(action => BeginInvoke(action), () =>
        {
            try { return Dispatch(request, caller, cancellation); }
            catch (Exception error) when (IsControlError(error))
            {
                RuntimeFault(error);
                throw new ApiException("connection_failed", ConnectionText.FailureText("runtime", error.HResult));
            }
        }, _api.Stopping, cancellation);

    private object? Dispatch(ApiRequest request, uint caller, CancellationToken cancellation)
    {
        if (request.Method is not ("input.forward" or "worker.register" or "worker.unregister" or "session.status" or "host.capabilities"))
            RefreshChild();
        if (caller != _parentSessionId && caller != _childSessionId)
            throw new ApiException("wrong_session", UiText.Choose("调用者不在此宿主的主会话或子会话内。", "The caller is not in this host's parent or child session."));
        string method = request.Method;
        JsonElement p = request.Params;
        if (caller != _parentSessionId && method is not ("session.status" or "host.capabilities" or "event.read" or
            "message.send" or "message.receive" or "message.ack" or "worker.register" or "worker.unregister" or
            "process.launch" or "process.get" or "process.wait" or "input.forward"))
            throw new ApiException("parent_only", UiText.Choose("桌面控制操作须由主会话调用。", "Desktop control operations must be called from the parent session."));
        if (_resizing && method is "settings.set" or "viewer.benchmark") throw new ApiException("busy", "Display in use.");
        if (_comparison != null && method is "settings.set" or "viewer.set" or "display.set" or "worker.register")
            throw new ApiException("benchmark_busy", UiText.Choose("请先停止画面对比。", "Stop the viewer benchmark first."));
        switch (method)
        {
            case "host.capabilities":
                return new { hostVersion = Capabilities.AssemblyVersion, protocolVersion = Protocol.Version,
                    sessionRoutes = SessionCoordinator.Routes, connectFullAudioMode = true,
                    fullSession = SessionCoordinator.FullCapabilities(FullRunDirectory.Installed && File.Exists(ManagedWorkerPath()), FullNative.Probe() == 0),
                    computerProtocol = ComputerProtocol.Version, computerObservationModes = new[] { "auto", "tree", "image", "both" },
                    computerFeatures = ComputerProtocol.AllFeatures,
                    allowUnrestrictedWorker = _settings.AllowUnrestrictedWorker,
                    methods = Capabilities.HostMethods, workerMethods = Capabilities.WorkerMethods,
                    workerMethodsScope = "bundled_worker_not_live_probe", cliMethods = Capabilities.CliMethods,
                    rdpInput = Full ? new { keyboard = true, mouse = true, absoluteMove = true, verticalWheel = true,
                        relativeMove = true, horizontalWheel = true, sideButtons = true, unicode = false, api = "SendInput", verification = "seat_receipt" } : _rdpInput.Capabilities(),
                    limits = new { connectedChildSessions = 1, eventHistory = EventBuffer.Capacity,
                        eventPage = EventBuffer.PageSize, eventWaitMs = EventBuffer.MaxWaitMs,
                        messagePayloadCharacters = 16384, pendingMessages = MessageRelay.Capacity,
                        controlMessages = MessageRelay.ControlCapacity, messageWaitMs = MessageRelay.MaxWaitMs, messagePage = 8,
                        requestCharacters = Protocol.MaxLineCharacters },
                    session = Status(), requirements = new { worker = "ready_child_session_and_allowed_executables",
                        windowCapture = "worker.status_then_per_window_capture", elements = "target_UIA_provider",
                        processTracking = "host_and_worker_initial_processes", environment = "per_launch" } };
            case "session.status":
                if (OptionalText(p, "previewChannel") is string channel &&
                    (caller != _childSessionId || _gpu?.Authorize(channel, request.PeerProcessId) != true))
                    throw new ApiException("preview_expired", "Preview authorization expired.");
                return Status();
            case "inputMethod.list":
            case "inputMethod.set":
                RequireSession(p);
                bool clearIme = p.TryGetProperty("clear", out JsonElement clr) && clr.GetBoolean();
                string? requestedIme = method.EndsWith(".set", StringComparison.Ordinal)
                    ? (clearIme ? "none" : OptionalText(p, "id") ?? throw new ArgumentException(UiText.Choose("缺少 id。", "Missing id.")))
                    : null;
                bool lockIme = !p.TryGetProperty("locked", out JsonElement lockVal) || lockVal.GetBoolean();
                string? imeScope = OptionalText(p, "scope");
                return InputMethodAsync(requestedIme, lockIme, imeScope, cancellation);
            case "settings.get": return SettingsStatus();
            case "settings.set":
                bool? frameBufferPreference = _settings.FrameBufferPreference(p);
                if (p.TryGetProperty("clearSavedPassword", out JsonElement clearSaved) && clearSaved.GetBoolean())
                {
                    if (ClearCredential()) AddEvent("auth.cleared", new { reason = "settings" });
                }
                return ApplySettingsAsync(_settings with
                {
                    SessionRoute = OptionalText(p, "sessionRoute") ?? _settings.SessionRoute,
                    FullRefreshHz = p.Field("fullRefreshHz")?.GetInt32() ?? _settings.FullRefreshHz,
                    FullCaptureMode = OptionalText(p, "fullCaptureMode") ?? _settings.FullCaptureMode,
                    FullAudioMode = OptionalText(p, "fullAudioMode") ?? _settings.FullAudioMode,
                    FullKeepAudio = p.Field("fullKeepAudio")?.GetBoolean() ?? _settings.FullKeepAudio,
                    FullRecoverAudioOnExit = p.Field("fullRecoverAudioOnExit")?.GetBoolean() ?? _settings.FullRecoverAudioOnExit,
                    StartupPolicy = OptionalText(p, "startupPolicy") ?? _settings.StartupPolicy,
                    Language = OptionalText(p, "language") ?? _settings.Language,
                    ViewOnly = p.TryGetProperty("viewOnly", out JsonElement view) ? view.GetBoolean() : _settings.ViewOnly,
                    RedirectClipboard = p.TryGetProperty("redirectClipboard", out JsonElement clipboard) ? clipboard.GetBoolean() : _settings.RedirectClipboard,
                    RedirectAudio = p.TryGetProperty("redirectAudio", out JsonElement audio) ? audio.GetBoolean() : _settings.RedirectAudio,
                    DesktopWidth = p.TryGetProperty("desktopWidth", out JsonElement width) ? width.GetInt32() : _settings.DesktopWidth,
                    DesktopHeight = p.TryGetProperty("desktopHeight", out JsonElement height) ? height.GetInt32() : _settings.DesktopHeight,
                    SmartSizing = p.TryGetProperty("smartSizing", out JsonElement smart) ? smart.GetBoolean() : _settings.SmartSizing,
                    ConnectTimeoutSeconds = p.TryGetProperty("connectTimeoutSeconds", out JsonElement seconds) ? seconds.GetInt32() : _settings.ConnectTimeoutSeconds,
                    InputMethodPolicy = OptionalText(p, "inputMethodPolicy") ?? _settings.InputMethodPolicy,
                    DefaultViewerMode = OptionalText(p, "defaultViewerMode") ?? _settings.DefaultViewerMode,
                    GhostOpacityPercent = p.TryGetProperty("ghostOpacityPercent", out JsonElement ghostOp) ? ghostOp.GetInt32() : _settings.GhostOpacityPercent,
                    EnableTakeoverHotkey = p.TryGetProperty("enableTakeoverHotkey", out JsonElement enableHot) ? enableHot.GetBoolean() : _settings.EnableTakeoverHotkey,
                    TakeoverHotkey = OptionalText(p, "takeoverHotkey") ?? _settings.TakeoverHotkey,
                    AllowUnrestrictedWorker = p.TryGetProperty("allowUnrestrictedWorker", out JsonElement allowUnres) ? allowUnres.GetBoolean() : _settings.AllowUnrestrictedWorker,
                    EnableFrameStream = p.TryGetProperty("enableFrameStream", out JsonElement enableFrame) ? enableFrame.GetBoolean() : _settings.EnableFrameStream,
                    EnableFrameBufferRedirection = frameBufferPreference,
                    GpuPreview = p.Bool("gpuPreview") ?? _settings.GpuPreview,
                    GpuPreviewMode = OptionalText(p, "gpuPreviewMode") ?? _settings.GpuPreviewMode,
                    RdpRefreshHz = p.Int("rdpRefreshHz") ?? (p.TryGetProperty("rdpFrameIntervalMs", out _) ? 0 : _settings.RdpRefreshHz),
                    RdpFrameIntervalMs = p.Int("rdpFrameIntervalMs") ?? (p.TryGetProperty("rdpRefreshHz", out _) ? 0 : _settings.RdpFrameIntervalMs),
                    AllowProfileIsolation = p.TryGetProperty("allowProfileIsolation", out JsonElement allowProf) ? allowProf.GetBoolean() : _settings.AllowProfileIsolation,
                    EnableFlightRecorder = p.TryGetProperty("enableFlightRecorder", out JsonElement enableRec) ? enableRec.GetBoolean() : _settings.EnableFlightRecorder,
                    FlightRecorderCapacity = p.TryGetProperty("flightRecorderCapacity", out JsonElement recCap) ? recCap.GetInt32() : _settings.FlightRecorderCapacity,
                    EnableAudioTap = p.TryGetProperty("enableAudioTap", out JsonElement enableAudio) ? enableAudio.GetBoolean() : _settings.EnableAudioTap,
                    EnableOnDemandLaunch = p.TryGetProperty("enableOnDemandLaunch", out JsonElement enableWake) ? enableWake.GetBoolean() : _settings.EnableOnDemandLaunch
                });
            case "profile.list":
                if (!_settings.AllowProfileIsolation) throw new ApiException("profile_disabled", "Per-app profile isolation is disabled in Host settings.");
                return ProfileSandbox.List();
            case "profile.delete":
                if (!_settings.AllowProfileIsolation) throw new ApiException("profile_disabled", "Per-app profile isolation is disabled in Host settings.");
                object deletedProfile = ProfileSandbox.Delete(RequiredText(p, "name"));
                AddEvent("profile.deleted", deletedProfile);
                return deletedProfile;
            case "session.connect": return ConnectAndStatusAsync(p.Clone());
            case "session.disconnect":
                if (_setup != null && !_ready && _childSessionId == null && !p.TryGetProperty("sessionId", out _))
                {
                    Disconnect();
                    return Status();
                }
                if (_endingSession) throw new ApiException("busy", "Wait for the current session operation.");
                RequireSession(p);
                return Full || IsConnected() ? DisconnectAndStatusAsync() : DisconnectSessionAsync(_childSessionId!.Value);
            case "session.logoff":
                RequireSession(p);
                return EndAndStatusAsync();
            case "application.list":
                RequireSession(p);
                var listedSession = Target();
                return Task.Run<object?>(() => new { applications = ChildSessionApplications.List(listedSession) });
            case "application.terminate":
                RequireSession(p);
                var terminatedSession = Target();
                ChildApplication application = JsonSerializer.Deserialize<ChildApplication>(p.GetProperty("application"), Protocol.Json)
                    ?? throw new ArgumentException("application is required.");
                return Task.Run<object?>(() => ChildSessionApplications.Terminate(terminatedSession, application, cancellation), cancellation);
            case "process.launch":
                RequireSession(p);
                RequireReady();
                string executable = Path.GetFullPath(Environment.ExpandEnvironmentVariables(RequiredText(p, "executable")));
                string arguments = OptionalText(p, "arguments") ?? "";
                string working = OptionalText(p, "workingDirectory") ?? Path.GetDirectoryName(executable)!;
                return LaunchAsync(executable, arguments, working, p,
                    p.TryGetProperty("allowExistingInstance", out JsonElement allow) && allow.GetBoolean(),
                    p.TryGetProperty("elevated", out JsonElement elevated) && elevated.GetBoolean(), requestCancellation: cancellation);
            case "process.get": return _launches.GetAsync(p.Clone(), false, cancellation);
            case "process.wait": return _launches.GetAsync(p.Clone(), true, cancellation);
            case "worker.register":
                RequireReady();
                if (p.GetProperty("process").GetProperty("processId").GetInt32() != request.PeerProcessId ||
                    p.Field("sessionGeneration") is { } login && login.GetGuid() != _sessions.Snapshot?.Generation)
                    throw SessionCoordinator.Changed();
                if (_worker.Current == null) Target().Require();
                if (caller != _childSessionId) throw new ApiException("wrong_session", "Worker must register from the child session.");
                if (p.Flag("managedComputer") && !_computers.Accepts(RequiredText(p, "channel")))
                    throw new ApiException("session_changed", "Managed Worker context expired.");
                if (_worker.Current is { } existingWorker && existingWorker.Channel != RequiredText(p, "channel"))
                    throw new ApiException("busy", "A worker is already running in this child session.");
                if (p.TryGetProperty("allowAnyExecutable", out JsonElement allowAny) && allowAny.ValueKind == JsonValueKind.True &&
                    !_settings.AllowUnrestrictedWorker)
                    throw new ApiException("app_not_allowed", "Unrestricted Workers (--allow-any-exe) are disabled in Host settings.");
                if (_worker.Current is null && (!ViewerInput.ReleaseAll() || !(Full ? _full.WorkerReleased : _rdpInput.ReleaseAll())))
                    throw new ApiException("input_release_unconfirmed", "Previous forwarded input must be released before registering another Worker.");
                RequestOutputPause(false);
                object registration = _worker.Register(p, caller);
                if (_worker.Current is { } changed) _computers.WorkerChanged(changed);
                UpdateButtons();
                return registration;
            case "worker.unregister":
                if (caller != _childSessionId) throw new ApiException("wrong_session", "Worker must unregister from the child session.");
                if (_worker.Current is { } registered && registered.Channel != RequiredText(p, "channel"))
                    return new { removed = false };
                if (_worker.Current is { } removing && removing.Process.ProcessId != request.PeerProcessId)
                    throw SessionCoordinator.Changed();
                var cleanup = ReleaseForwardedAsync();
                _worker.Remove(RequiredText(p, "channel"), p.TryGetProperty("clear", out JsonElement clear) && clear.GetBoolean());
                if (_worker.Current is null && _workerScopedInputMethod)
                {
                    _workerScopedInputMethod = false;
                    _inputMethods.Dispose();
                }
                _manualTakeoverActive = false;
                _computers.Interrupt(takeover: false);
                UpdateButtons();
                return UnregisterAsync(cleanup);
            case "input.forward":
                RequireReady();
                RegisteredWorker forwarder = _worker.Current ?? throw new ApiException("worker_stopped", "No registered Worker.");
                if (p.Field("sessionGeneration") is { } forwardedLogin && forwardedLogin.GetGuid() != _sessions.Snapshot?.Generation)
                    throw SessionCoordinator.Changed();
                if (request.PeerProcessId != forwarder.Process.ProcessId || caller != _childSessionId || p.GetProperty("sessionId").GetUInt32() != caller ||
                    RequiredText(p, "instanceId") != _instanceId || RequiredText(p, "channel") != forwarder.Channel)
                    throw new ApiException("wrong_session", "Input forwarding belongs to the registered child Worker.");
                if (p.TryGetProperty("prepareKeyboardFor", out JsonElement keyboardTarget))
                {
                    if (forwarder.Paused) throw new ApiException("worker_paused", "Resume automation before preparing a key.");
                    return _inputMethods.PrepareKeyboardAsync(keyboardTarget.GetInt64(),
                        p.TryGetProperty("refocused", out JsonElement refocused) && refocused.GetBoolean(), cancellation);
                }
                if (Full)
                {
                    if (p.Flag("releaseAll")) return _full.ForwardAsync([]);
                    return _full.ForwardAsync(RdpInput.SeatBatch(p, forwarder.Paused, _full.Display.Width, _full.Display.Height));
                }
                return _rdpInput.Forward(p, forwarder.Paused, _actualWidth ?? _width, _actualHeight ?? _height);
            case "worker.status": return _worker.Snapshot();
            case "worker.pause":
            case "worker.resume":
            case "worker.cancel":
            case "worker.stop":
                if (method == "worker.resume") SetInputGate(false);
                return _worker.ControlAsync(method, cancellation, _computers.Interrupt());
            case "recording.sources": return RecordingSourcesAsync(cancellation);
            case "recording.start": return StartRecordingAsync(RecordingOptions.Parse(p));
            case "recording.status": return RecordingStatus();
            case "recording.stop": return StopRecordingAsync();
            case "viewer.get": return ViewerSnapshot();
            case "viewer.benchmark": return CompareFromApiAsync(p, cancellation);
            case "viewer.set": return SetViewerAsync(p, cancellation);
            case "viewer.show":
                if (p.Flag("selectOnly")) SelectRoute(Protocol.Route(p) ?? throw new ArgumentException("Missing route."));
                else Wake(p);
                return Status();
            case "viewer.hide": HideViewer(); return Status();
            case "display.set": return SetDisplayAsync(p);
            case "event.read":
                return _events.ReadAsync(p.Clone());
            case "message.send":
                string target = RequiredText(p, "to");
                uint recipient = target switch
                {
                    "main" => _parentSessionId,
                    "child" => _childSessionId ?? throw new ApiException("no_session", UiText.Choose("子会话不存在。", "No child session exists.")),
                    _ => throw new ArgumentException(UiText.Choose("to 只能是 main 或 child。", "to must be main or child."))
                };
                if (recipient == caller) throw new ArgumentException(UiText.Choose("请将跨桌面消息发送给另一会话。", "Send cross-desktop messages to the other session."));
                if (!p.TryGetProperty("payload", out JsonElement payload)) throw new ArgumentException(UiText.Choose("缺少 payload。", "Missing payload."));
                return _relay.Send(RequiredText(p, "channel"), caller, recipient, payload,
                    p.TryGetProperty("control", out JsonElement control) && control.GetBoolean());
            case "message.receive": return _relay.ReceiveAsync(RequiredText(p, "channel"), caller,
                p.TryGetProperty("waitMs", out JsonElement waitMs) ? waitMs.GetInt32() : 0, cancellation);
            case "message.ack":
                string[] ids = p.GetProperty("ids").EnumerateArray().Select(id => id.GetString()!).ToArray();
                return new { acknowledged = _relay.Ack(RequiredText(p, "channel"), caller, ids) };
            case "startup.restore":
                if (_state is "connecting" or "initializing") throw new ApiException("busy", UiText.Choose("当前连接正在初始化。", "The connection is initializing."));
                return RecoverAndStatusAsync();
            case "host.quit": SessionCoordinator.RequireQuit(_full.Active || Full && _state is "connecting" or "initializing"); _quitTimer.Start(); return new { accepted = true };
            default: throw new ApiException("unknown_method", UiText.Choose($"未知接口：{method}", $"Unknown method: {method}"));
        }
    }

    private async Task<object?> LaunchAsync(string executable, string arguments, string workingDirectory, JsonElement parameters,
        bool allowExistingInstance = false, bool elevated = false, CancellationToken requestCancellation = default)
    {
        RequireReady();
        string? profileName = OptionalText(parameters, "profileName");
        string? profileRoot = null;
        bool redirectTemp = !parameters.TryGetProperty("profileRedirectTemp", out JsonElement redirTemp) || redirTemp.GetBoolean();
        bool redirectUserProfile = parameters.TryGetProperty("redirectUserProfile", out JsonElement redirUser) && redirUser.GetBoolean();
        if (!string.IsNullOrWhiteSpace(profileName))
        {
            if (!_settings.AllowProfileIsolation)
                throw new ApiException("profile_disabled", "Per-app profile isolation is disabled in Host settings.");
            profileRoot = ProfileSandbox.Prepare(profileName);
        }
        bool captureOutput = parameters.TryGetProperty("captureOutput", out JsonElement capOut) && capOut.GetBoolean();
        int waitSeconds = 15;
        if (parameters.TryGetProperty("waitSeconds", out JsonElement ws))
        {
            waitSeconds = ws.GetInt32();
            if (waitSeconds is < 1 or > 45) throw new ArgumentException("waitSeconds must be 1..45.");
        }
        LaunchRequest request = new(executable, arguments, workingDirectory, parameters.Clone(), _childSessionId!.Value,
            profileName, profileRoot, redirectTemp, redirectUserProfile, captureOutput, waitSeconds);
        using CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(_setup!.Token, requestCancellation);
        var target = Target();
        return await Task.Run(() => _launches.LaunchAsync(target, request, elevated, allowExistingInstance, lifetime.Token), lifetime.Token);
    }

    private static async Task<object?> UnregisterAsync(Task<bool> cleanup) =>
        new { removed = true, inputReleased = await cleanup };

    private void RequireSession(JsonElement parameters)
    {
        if (!parameters.TryGetProperty("sessionId", out JsonElement id) || id.GetUInt32() != _childSessionId)
            throw new ApiException("session_changed", UiText.Choose("sessionId 必须与当前子会话编号一致，请重新读取状态。", "sessionId must match the current child session. Read the status again."));
        _sessions.Target(id.GetUInt32(), parameters.Field("sessionGeneration")?.GetGuid());
    }

    private void RequireReady()
    {
        if (!_ready || !IsConnected() || !_childSessionId.HasValue)
            throw new ApiException("not_ready", UiText.Choose("子会话尚未就绪，请读取 session.status。", "The child session is not ready. Read session.status."));
    }

    private async Task<object?> SetDisplayAsync(JsonElement p)
    {
        int width = p.TryGetProperty("width", out JsonElement w) ? w.GetInt32() : _width;
        int height = p.TryGetProperty("height", out JsonElement h) ? h.GetInt32() : _height;
        bool smart = p.TryGetProperty("smartSizing", out JsonElement s) ? s.GetBoolean() : _smartSizing;
        int hz = p.Int("refreshHz") ?? (Full ? p.Int("fullRefreshHz") ?? _settings.FullRefreshHz : _settings.RdpRefreshHz);
        await SetDisplayAsync(width, height, smart, p.Flag("live"), hz);
        return Status();
    }

    private bool _resizing, _pendingFullDisplay;
    private async Task SetDisplayAsync(int width, int height, bool smart, bool live, int hz)
    {
        HostOptions.ValidateSize(width, height);
        if (hz < 0 || Full && hz == 0) throw new ArgumentException("Invalid refreshHz.");
        if (_resizing || _comparison != null) throw new ApiException("busy", "Display in use.");
        bool resized = width != _width || height != _height;
        if (_state is "connecting" or "initializing") throw new ApiException("busy", UiText.Choose("连接初始化期间不能调整显示。", "Display settings cannot change during connection initialization."));
        if (Full && _full.Current != null && !live && (resized || hz != _settings.FullRefreshHz)) _pendingFullDisplay = true;
        if (Full && live && _full.Current != null)
        {
            var login = _full.Current;
            _resizing = true;
            StopGpu();
            try
            {
                await _gpuClosed;
                if (_full.Current != login) throw SessionCoordinator.Changed();
                var actual = await _full.ResizeAsync(new(width, height, hz));
                _pendingFullDisplay = false;
                _actualWidth = actual.Width;
                _actualHeight = actual.Height;
                if (_viewerCrop is { } part && !new Rectangle(0,0,actual.Width,actual.Height).Contains(part)) _viewerCrop = null;
                AddEvent("display.changed", actual);
            }
            finally
            {
                _resizing = false;
                SyncGpu();
            }
        }
        if (!Full && resized && IsConnected())
        {
            RequireReady();
            if (!live)
                throw new ApiException("live_resize_required", UiText.Choose("在线改分辨率需显式传 live:true，或先断开再设置。", "Pass live:true to resize a connected session, or disconnect first."));
            ((IMsRdpClient9)GetRdpControl()).UpdateSessionDisplaySettings((uint)width, (uint)height, 0, 0, 0, 100, 100);
        }
        if (_rdp?.IsHandleCreated == true) _rdp.AdvancedSettings9.SmartSizing = smart && !_viewerCrop.HasValue;
        _width = width;
        _height = height;
        _smartSizing = smart;
        SyncGpu();
        _settings = _settings with { DesktopWidth = width, DesktopHeight = height, SmartSizing = smart };
        if (Full) _settings = _settings with { FullRefreshHz = hz };
        else if (hz != _settings.RdpRefreshHz) _settings = _settings with { RdpRefreshHz = hz, RdpFrameIntervalMs = 0 };
        if (resized && (!Full || live) && !_fullScreen && !_viewerCrop.HasValue && !_customViewerBounds && _viewerMode != "pip")
            FitViewerToDesktop(desktopWidth: Full ? _actualWidth ?? width : width, desktopHeight: Full ? _actualHeight ?? height : height);
        if (Full) UpdateButtons();
        AddEvent("display.requested", new { width, height, smartSizing = smart, refreshHz = hz, live });
    }

    private async Task ChooseProgramAsync(bool elevated = false)
    {
        RequireReady();
        using OpenFileDialog dialog = new() { Title = UiText.Choose("选择在子会话中启动的程序", "Choose a program to launch in the child session"), Filter = UiText.Choose("Windows 程序 (*.exe)|*.exe", "Windows programs (*.exe)|*.exe") };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            try { ShowLaunchResult(await LaunchAsync(dialog.FileName, "", Path.GetDirectoryName(dialog.FileName)!, JsonSerializer.SerializeToElement(new { }), elevated: elevated)); }
            catch (ApiException error) when (error.Code == "application_conflict")
            {
                if (MessageBox.Show(this, error.Message + UiText.Choose("\n仍要尝试启动？", "\nTry launching anyway?"),
                    UiText.Choose("已有应用实例", "Existing application instance"), MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                    ShowLaunchResult(await LaunchAsync(dialog.FileName, "", Path.GetDirectoryName(dialog.FileName)!, JsonSerializer.SerializeToElement(new { }), allowExistingInstance: true, elevated: elevated));
            }
        }
    }

    private async Task<object?> InputMethodAsync(string? id, bool locked, string? scope, CancellationToken cancellation)
    {
        RequireReady();
        if (id is not null && _worker.Current is { } worker && !worker.InputReleased)
            throw new ApiException("busy", "Wait for held Worker inputs to release before changing the child input method.");
        if (id is not null && !ForwardedReleased)
            throw new ApiException("busy", "Release held RDP inputs before changing the child input method.");
        if (scope is not (null or "session" or "worker"))
            throw new ArgumentException("scope must be session or worker.");
        uint child = _childSessionId!.Value;
        using CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(_setup!.Token, cancellation);
        var target = Target();
        SessionInputMethodState result = await _inputMethods.QueryAsync(target, id, locked, lifetime.Token);
        RefreshChild();
        if (_sessions.Snapshot != target.Identity || !_ready) throw new ApiException("session_changed", "The child session changed while selecting its input method.");
        if (id is not null)
        {
            _workerScopedInputMethod = scope == "worker" && result.Locked;
            AddEvent("inputMethod.changed", new { sessionId = child, id = result.ActiveId, locked = result.Locked, scope = scope ?? "session" });
        }
        return result;
    }

    private async Task ChooseInputMethodAsync()
    {
        var state = (SessionInputMethodState)(await InputMethodAsync(null, false, null, CancellationToken.None))!;
        using Form dialog = new() { Text = UiText.Choose("子桌面输入法", "Child desktop input method"),
            StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(540, 185),
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, AutoScaleMode = AutoScaleMode.Dpi };
        Label description = new() { Dock = DockStyle.Top, Height = 72, Padding = new Padding(12),
            Text = UiText.Choose("游戏或自动化可选纯英文键盘布局，日常输入可选微软拼音。\n选择仅作用于当前子桌面会话。",
                "Choose a plain keyboard layout for games/automation or Microsoft Pinyin for Chinese input.\nThis selection only affects the active child session.") };
        ComboBox choices = new() { Left = 12, Top = 78, Width = 510, DropDownStyle = ComboBoxStyle.DropDownList,
            DisplayMember = nameof(SessionInputMethod.Name), DataSource = state.Methods.Where(m => m.Enabled).ToArray() };
        for (int i = 0; i < choices.Items.Count; i++) if (choices.Items[i] is SessionInputMethod item && item.Id == state.ActiveId) choices.SelectedIndex = i;
        Button apply = new() { Text = UiText.Choose("应用", "Apply"), Left = 350, Top = 133, Width = 80, DialogResult = DialogResult.OK, Enabled = choices.Items.Count > 0 };
        Button cancel = new() { Text = UiText.Choose("取消", "Cancel"), Left = 440, Top = 133, Width = 80, DialogResult = DialogResult.Cancel };
        dialog.Controls.AddRange([description, choices, apply, cancel]); dialog.AcceptButton = apply; dialog.CancelButton = cancel;
        if (dialog.ShowDialog(this) == DialogResult.OK && choices.SelectedItem is SessionInputMethod selected)
            await InputMethodAsync(selected.Id, true, "session", CancellationToken.None);
    }

    private object SettingsStatus() => new { settings = _settings, settingsPath = _previewTest ? null : HostSettings.FilePath,
        preview = PreviewStatus(),
        frameBufferRedirection = FrameBuffer,
        settingsError = _settingsError, appliedStartupPolicy = _appliedStartupPolicy,
        appliedRedirectClipboard = _appliedRedirectClipboard,
        clipboardReconnectRequired = !Full && IsConnected() && _appliedRedirectClipboard != _settings.RedirectClipboard,
        clipboardAppliesTo = "next_connection",
        appliedRedirectAudio = _appliedRedirectAudio,
        audioReconnectRequired = !Full && IsConnected() && (_appliedRedirectAudio != _settings.RedirectAudio) && !(_settings.EnableAudioTap && _audioRedirectionActive),
        audioAppliesTo = (_settings.EnableAudioTap && _audioRedirectionActive) ? "immediate_host_mute" : "next_connection",
        startupPolicyAppliesTo = "next_new_session" };

    private async Task ChooseSettingsAsync()
    {
        using SettingsForm dialog = new(_settings);
        if (dialog.ShowDialog(this) == DialogResult.OK) await ApplySettingsAsync(dialog.Settings);
        _account = _account with { HasSavedCredential = File.Exists(SessionAuth.CredentialFilePath) };
    }

    private async Task<object?> ApplySettingsAsync(HostSettings settings)
    {
        settings.Validate();
        if (settings.SessionRoute != _settings.SessionRoute) SelectRoute(settings.SessionRoute);
        bool resized = settings.DesktopWidth != _width || settings.DesktopHeight != _height;
        if (resized || settings.SmartSizing != _smartSizing || Full && settings.FullRefreshHz != _settings.FullRefreshHz)
            await SetDisplayAsync(settings.DesktopWidth, settings.DesktopHeight, settings.SmartSizing,
                !Full || resized || settings.FullRefreshHz != _settings.FullRefreshHz, Full ? settings.FullRefreshHz : settings.RdpRefreshHz);
        bool viewerModeChanged = settings.DefaultViewerMode != _settings.DefaultViewerMode ||
            settings.GhostOpacityPercent != _settings.GhostOpacityPercent;
        if (!_previewTest) settings.Save(HostSettings.FilePath);
        if (settings.GpuPreviewMode != _settings.GpuPreviewMode || settings.FullCaptureMode != _settings.FullCaptureMode) StopGpu();
        _settings = settings;
        _settingsError = null;
        if (viewerModeChanged && !_fullScreen)
        {
            _viewerMode = settings.DefaultViewerMode;
            _viewerOpacity = _viewerMode == "normal" ? 1.0 : settings.GhostOpacityPercent / 100.0;
            _viewerTopMost = _viewerMode != "normal";
            _viewerClickThrough = _viewerMode == "ghost";
            ApplyViewerLayout();
        }
        SyncTakeoverHotkey();
        if (_previewTest) ApplyViewerStyles();
        if (!HostSettings.Portable) _ = Task.Run(() => InteractiveDesktopLauncher.SyncOnDemandTask(settings.EnableOnDemandLaunch));
        SyncGpu();
        SyncAudioMute();
        ApplyLanguage();
        if ((resized || viewerModeChanged) && !_fullScreen && !_customViewerBounds && !_viewerCrop.HasValue && _viewerMode != "pip")
            FitViewerToDesktop(desktopWidth: _actualWidth ?? _width, desktopHeight: _actualHeight ?? _height);
        _viewOnly.Checked = settings.ViewOnly;
        SetInputGate(ContainsFocus && Visible);
        AddEvent("settings.changed", new { settings, startupPolicyAppliesTo = "next_new_session" });
        UpdateButtons();
        return SettingsStatus();
    }

    private void ApplyLanguage()
    {
        UiText.Language = _settings.Language;
        Text = UiText.AppName + " — " + UiText.Tagline;
        _tray.Text = UiText.AppName + " · " + UiText.Tagline;
        _connect.Text = UiText.Choose("连接桌面", "Connect desktop") + (Full ? " · Full" : " · RDP");
        _connect.ToolTipText = Full ? UiText.Choose("登录 Full 可能暂时中断声音。", "Full login may interrupt audio.") :
            UiText.Choose("连接 RDP 子会话", "Connect an RDP child session");
        UpdateDiagnosticLanguage();
        _fullDesktop.Text = Full ? UiText.Choose("切换到 RDP", "Switch to RDP") : UiText.Choose("切换到 Full（实验）", "Switch to Full (experimental)");
        _fullDesktop.ToolTipText = UiText.Choose("仅切换当前路线，不修改默认设置。", "Switch route without changing the saved default.");
        _disconnect.Text = UiText.Choose("断开（保留应用）", "Disconnect (keep apps)");
        UpdateRecordButton();
        _endSession.Text = UiText.Choose("结束子桌面", "End child desktop");
        _applications.Text = UiText.Choose("子桌面应用…", "Child apps…");
        _endSession.ToolTipText = UiText.Choose("注销子会话，结束其中所有应用并释放资源。", "Sign out of the child session, end its apps and release resources.");
        _disconnect.ToolTipText = UiText.Choose("只断开画面连接，应用继续占用资源；需要释放资源请用“结束子桌面”。", "Disconnect the viewer; apps keep using resources. Use End child desktop to stop them.");
        _launch.Text = UiText.Choose("启动程序…", "Launch app…");
        _launchElevated.Text = UiText.Choose("以管理员身份启动…", "Launch as administrator…");
        _inputMethod.Text = UiText.Choose("子桌面输入法…", "Child input method…");
        _pauseWorker.Text = UiText.Choose("暂停并接管", "Pause and take over");
        _resumeWorker.Text = UiText.Choose("恢复自动化", "Resume automation");
        _stopWorker.Text = UiText.Choose("停止自动化", "Stop automation");
        _viewOnly.Text = UiText.Choose("仅查看", "View only");
        _restore.Text = UiText.Choose("重试恢复", "Retry recovery");
        _hide.Text = UiText.Choose("隐藏窗口", "Hide window");
        _hide.ToolTipText = UiText.Choose("隐藏到托盘并保持桌面连接。", "Hide to tray and keep the desktop connected.");
        _fullScreenButton.Text = UiText.Choose("全屏 F11", "Full screen F11");
        _settingsButton.Text = UiText.Choose("设置 / Settings…", "Settings / 设置…");
        _trayShow.Text = UiText.Choose("显示窗口", "Show window");
        _trayHide.Text = _hide.Text;
        _trayConnect.Text = _connect.Text;
        _trayDisconnect.Text = _disconnect.Text;
        _trayEnd.Text = UiText.Choose("结束子桌面（关闭其中应用）", "End child desktop (close its apps)");
        _trayApplications.Text = _applications.Text;
        _trayExit.Text = UiText.Choose("退出伴随桌面…", "Exit AlongDesk…");
    }

    private void HideViewer()
    {
        StopComparison();
        StopGpu();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        SetInputGate(false);
        Hide();
        AddEvent("viewer.hidden", new { connected = IsConnected() });
    }

    protected override bool ShowWithoutActivation => !_manualTakeoverActive &&
        ((_viewerMode == "ghost" && _viewerClickThrough) || (_previewTest && _settings.ViewOnly));

    private void ShowViewer(bool summon = true)
    {
        bool passiveOverlay = ShowWithoutActivation;
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        if (summon) VirtualDesktopHelper.SummonToCurrentDesktop(this, noActivate: passiveOverlay);
        if (passiveOverlay && TopMost)
            SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0013); // HWND_TOPMOST, keep focus and bounds
        if (_pendingViewerFit && !_fullScreen && !_customViewerBounds && !_viewerCrop.HasValue && _viewerMode != "pip")
            FitViewerToDesktop();
        if (!passiveOverlay) Activate();
        SyncGpu();
        AddEvent("viewer.shown", new { passiveOverlay });
    }

    private void ChooseApplications()
    {
        RefreshChild();
        if (!_childSessionId.HasValue) throw new ApiException("no_session", UiText.Choose("没有子桌面。", "No child desktop exists."));
        using ApplicationsForm dialog = new(Target());
        dialog.ShowDialog(this);
    }

    private async Task EndSessionAsync()
    {
        if (_endingSession) throw new ApiException("busy", "The child session is already ending.");
        RefreshChild();
        if (!_childSessionId.HasValue) return;
        if (_state is "connecting" or "initializing")
            throw new ApiException("busy", UiText.Choose("请等启动恢复完成后再结束子桌面。", "Wait for startup recovery to finish before ending the child desktop."));
        var target = Target();
        target.Require();
        uint session = target.Id;
        bool wasReady = _ready;
        _endingSession = true;
        _ready = false;
        StopGpu();
        RestoreGuard();
        UpdateButtons();
        try
        {
            await FinishRecordingAsync();
            try { await _sessions.Active.LogoffAsync(session); }
            finally { if (Full && _fullExit != null) await _fullExit; }
        }
        finally
        {
            _endingSession = false;
            RefreshChild();
            _ready = wasReady && _sessions.Snapshot == target.Identity && IsConnected();
            if (!_ready) { CancelSetup(); RetireControl(); }
            if (!Full || _state != "error") SetState(_ready ? "ready" : "disconnected");
        }
    }

    private async Task ConfirmEndSessionAsync()
    {
        if (MessageBox.Show(this, UiText.Choose("结束子桌面会注销其中的 Windows 会话，关闭所有应用并释放占用。\n未保存的工作会丢失；主桌面应用不受影响。继续？",
                "Ending the child desktop signs it out, closes its apps and releases their resources.\nUnsaved work will be lost. Main-desktop apps are not affected. Continue?"),
            UiText.Choose("结束子桌面", "End child desktop"), MessageBoxButtons.OKCancel,
            MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.OK) await EndSessionAsync();
    }

    private async Task ChooseQuitAsync()
    {
        RefreshChild();
        if (_choosingExit) return;
        if (!_childSessionId.HasValue) { if (_full.Active || Full && _state == "connecting") HideViewer(); else Quit(); return; }
        _choosingExit = true;
        try
        {
            TaskDialogButton end = new(UiText.Choose("结束子桌面并退出", "End child desktop and exit"));
            TaskDialogButton keep = new(Full ? UiText.Choose("隐藏并保留桌面", "Hide and keep desktop") : UiText.Choose("保留应用，仅退出管理窗口", "Keep apps and exit the manager"));
            TaskDialogButton selected = TaskDialog.ShowDialog(this, new TaskDialogPage
            {
                Caption = UiText.AppName, Heading = UiText.Choose("子桌面中仍有运行环境", "A child desktop still exists"),
                Text = UiText.Choose("结束子桌面会关闭其中所有应用，未保存工作会丢失。\n保留应用则继续占用资源，也可能影响主桌面启动同一应用。",
                    "Ending it closes all child apps and loses unsaved work.\nKeeping apps retains their resource usage and may prevent launching the same app on the main desktop."),
                Buttons = { end, keep, TaskDialogButton.Cancel }, DefaultButton = TaskDialogButton.Cancel, AllowCancel = true
            });
            if (selected == end) { await EndSessionAsync(); Quit(); }
            else if (selected == keep) { if (Full) HideViewer(); else Quit(); }
        }
        finally { _choosingExit = false; }
    }

    private void Quit() { _exiting = true; Close(); }
    private bool IsAutomationShieldActive(RegisteredWorker? worker) =>
        !_manualTakeoverActive &&
        (_computers.State is not (null or "paused") || (worker is not null && (!worker.Paused || !worker.InputReleased)));

    private object PreviewStatus() => new
    {
        benchmarkMode = _trialMode,
        gpuRequested = Full || _settings.GpuPreview,
        gpuPreviewMode = Full ? _settings.FullCaptureMode : _settings.GpuPreviewMode,
        previewGeneration = _previewGeneration, cpuFallback = _gpu?.Cpu == true,
        activeMode = _gpu?.Active == true ? _gpu.Mode : null,
        rdpPauseRequested = _outputPauseRequested,
        path = _gpu?.Active == true ? "gpu" : Full ? "none" : "rdp",
        starting = _gpu is { Active: false },
        fallback = _gpuError,
        outputLuid = _gpu?.OutputLuid, captureLuid = _gpu?.CaptureLuid, viewerLuid = _gpu?.ViewerLuid,
        presentedFrames = _gpu?.Frames ?? 0,
        refreshHz = _gpu?.RefreshHz,
        pacing = _gpu?.Pacing,
        rdpFrameIntervalMs = _settings.RdpFrameIntervalMs,
        rdpRefreshHz = _settings.RdpRefreshHz,
        interval = _refresh,
        inputReleased = _viewerInput.Released
    };

    private Task _gpuClosed = Task.CompletedTask;
    private long _previewGeneration;
    private void StopGpu()
    {
        ExitRelative();
        _gpuError = null;
        if (_gpu == null) return;
        var old = _gpu;
        _gpu = null;
        RequestOutputPause(false);
        ViewerInput.ReleaseAll();
        _gpuClosed = old.StopAsync();
        if (_rdp != null) _rdp.Visible = true;
        SetInputGate(ContainsFocus && Visible);
    }

    private void SyncGpu()
    {
        if (_exiting || _resizing || !_ready || _state != "ready" || !Visible || !_childSessionId.HasValue ||
            _trialMode == "rdp" || !Full && _trialMode == null && !_settings.GpuPreview)
        {
            StopGpu();
            return;
        }
        Size size = new(_actualWidth ?? _width, _actualHeight ?? _height);
        var layout = ViewportTransform.Create(size, _viewport.ClientSize, _viewerCrop, _smartSizing);
        bool layered = _viewerMode == "ghost" || Opacity < 1;
        if (layout.Draw.IsEmpty) { StopGpu(); return; }
        if (_gpu is { } live)
        {
            if (live.Source == layout.Source && live.Layered == layered)
            {
                if (live.Bounds != layout.Draw) ExitRelative();
                live.Bounds = layout.Draw;
                return;
            }
            StopGpu();
        }
        _gpuError = null;
        if (!_hostDesktopInteractive || !Full && !_viewerInput.Available)
        {
            _gpuError = "rdp_input_unavailable";
            return;
        }
        var target = Target();
        string worker = ManagedWorkerPath();
        long generation = ++_previewGeneration;
        string mode = _trialMode ?? (Full ? _settings.FullCaptureMode : _settings.GpuPreviewMode);
        GpuPreview? panel = null;
        panel = new(ViewerInput, size, layout.Source, mode, layered, () =>
        {
            if (_gpu != panel || generation != _previewGeneration) return;
            if (panel!.DxgiError != null)
                AddEvent("preview.dxgiFailed", new { mode, error = panel.DxgiError });
            panel.BringToFront();
            if (_rdp != null) _rdp.Visible = false;
            _gpuError = panel.Fallback;
            UpdateButtons();
            AddEvent("preview.started", PreviewStatus());
        }, () => { if (_gpu == panel) ExitRelative(); }, error =>
        {
            if (_gpu != panel) return;
            StopGpu();
            _gpuError = error;
            UpdateButtons();
            AddEvent("preview.fallback", PreviewStatus());
        }) { Bounds = layout.Draw, TabStop = false };
        _gpu = panel;
        _viewport.Controls.Add(panel);
        panel.SendToBack();
        SetInputGate(ContainsFocus && Visible);
        _ = panel.RunAsync(_parentSessionId, target, worker, _gpuClosed);
    }

    // The notification goes only to our own hidden RDP control. A request
    // cannot prove that the server stopped sending frames on this OS.
    private void RequestOutputPause(bool pause)
    {
        if (pause == _outputPauseRequested) return;
        _outputPauseRequested = pause;
        if (_rdp == null || !_rdp.IsHandleCreated || _rdp.IsDisposed) return;
        var size = _rdp.ClientSize;
        SendMessage(_rdp.Handle, 5 /* WM_SIZE */, pause ? 1 : 0,
            pause ? 0 : (size.Width & 0xffff) | (size.Height << 16));
    }

    private void SetInputGate(bool enabled)
    {
        RegisteredWorker? worker = _worker.Current;
        bool manualAllowed = _comparison == null && (_manualTakeoverActive || (!_settings.ViewOnly && !IsAutomationShieldActive(worker)));
        bool allow = enabled && manualAllowed && ForwardedReleased &&
            (worker is null || (worker.Paused && worker.InputReleased));
        if (_relative.Active) _relative.ExitIfBlocked(CanCapture(allow));
        if (!allow) { ViewerInput.ReleaseAll(); StopPointer(); }
        RequestOutputPause(_gpu is { Active: true, Mode: "eco" } && EffectiveViewOnly &&
            !_manualTakeoverActive && worker == null && _rdpInput.Released && _viewerInput.Released);
        if (_gpu != null) _gpu.AcceptInput = allow;
        if (_rdp is { IsDisposed: false }) _rdp.Enabled = allow && _gpu?.Active != true;
        _viewerInput.GateChanged?.Invoke();
    }
    private object ViewerSnapshot()
    {
        bool known = VirtualDesktopHelper.TryGetStatus(IsHandleCreated ? Handle : IntPtr.Zero, out bool here, out var id);
        return new
        {
            onCurrentVirtualDesktop = known ? here : (bool?)null,
            virtualDesktopId = id?.ToString(),
            mode = _viewerMode, relativeMouse = _relative.Active,
            visible = Visible,
            fullScreen = _fullScreen,
            topMost = _viewerTopMost || _viewerMode == "ghost",
            opacity = _viewerOpacity,
            clickThrough = _viewerClickThrough && _viewerMode == "ghost" && !_manualTakeoverActive,
            takeoverActive = _manualTakeoverActive,
            viewerProtected = IsAutomationShieldActive(_worker.Current),
            bounds = new { x = Left, y = Top, width = Width, height = Height },
            crop = _viewerCrop is { } c ? new { x = c.X, y = c.Y, width = c.Width, height = c.Height } : null
        };
    }
    private async Task<object?> SetViewerAsync(JsonElement p, CancellationToken cancellation)
    {
        bool? relative = p.Bool("relativeMouse");
        if (relative == false) ExitRelative();
        bool modeSpecified = p.TryGetProperty("mode", out JsonElement m) && m.ValueKind == JsonValueKind.String;
        if (modeSpecified)
        {
            string mode = m.GetString()!;
            if (mode is not ("normal" or "pip" or "ghost"))
                throw new ArgumentException("mode must be normal, pip, or ghost.");
            if (mode == "ghost") ExitRelative();
            _viewerMode = mode;
            if (mode == "normal")
            {
                _viewerOpacity = 1.0;
                _viewerTopMost = false;
                _viewerClickThrough = false;
            }
            else if (mode == "pip")
            {
                if (!p.TryGetProperty("topMost", out _)) _viewerTopMost = true;
                if (!p.TryGetProperty("opacity", out _)) _viewerOpacity = 1.0;
                if (!p.TryGetProperty("clickThrough", out _)) _viewerClickThrough = false;
            }
            else
            {
                _viewerTopMost = true;
                if (!p.TryGetProperty("opacity", out _)) _viewerOpacity = _settings.GhostOpacityPercent / 100.0;
                if (!p.TryGetProperty("clickThrough", out _)) _viewerClickThrough = true;
            }
        }
        if (p.TryGetProperty("topMost", out JsonElement top)) _viewerTopMost = top.GetBoolean();
        if (p.TryGetProperty("opacity", out JsonElement op))
        {
            double val = op.GetDouble();
            if (!double.IsFinite(val) || val < 0.2 || val > 1.0)
                throw new ArgumentException("opacity must be between 0.2 and 1.0.");
            _viewerOpacity = val;
        }
        if (p.TryGetProperty("clickThrough", out JsonElement ct)) _viewerClickThrough = ct.GetBoolean();
        bool cropCleared = p.TryGetProperty("clearCrop", out JsonElement clearCrop) && clearCrop.GetBoolean();
        if (cropCleared) _viewerCrop = null;
        if (p.TryGetProperty("crop", out JsonElement cropObj) && cropObj.ValueKind == JsonValueKind.Object)
        {
            int cx = cropObj.GetProperty("x").GetInt32(), cy = cropObj.GetProperty("y").GetInt32();
            int cw = cropObj.GetProperty("width").GetInt32(), ch = cropObj.GetProperty("height").GetInt32();
            if (cw < 64 || ch < 64 || cx < 0 || cy < 0)
                throw new ArgumentException("crop must have x >= 0, y >= 0, width >= 64, height >= 64.");
            if (cw > (_actualWidth ?? _width) - cx || ch > (_actualHeight ?? _height) - cy) throw new ArgumentException("Crop exceeds desktop.");
            _viewerCrop = new Rectangle(cx, cy, cw, ch);
        }
        bool hasBounds = p.TryGetProperty("bounds", out JsonElement b) && b.ValueKind == JsonValueKind.Object;
        Rectangle? explicitBounds = null;
        if (hasBounds)
        {
            int bx = b.GetProperty("x").GetInt32(), by = b.GetProperty("y").GetInt32();
            int bw = b.GetProperty("width").GetInt32(), bh = b.GetProperty("height").GetInt32();
            if (bw < 120 || bh < 90) throw new ArgumentException("viewer bounds must be at least 120x90.");
            explicitBounds = new Rectangle(bx, by, bw, bh);
            _customViewerBounds = true;
        }
        else if ((modeSpecified && _viewerMode != "pip") || cropCleared)
        {
            _customViewerBounds = false;
        }
        bool? visible = p.Bool("visible"), summon = p.Bool("summonToCurrentDesktop"), takeover = p.Bool("takeover");
        if (takeover.HasValue) await SetTakeoverAsync(takeover.Value, cancellation, summon ?? true);
        if (takeover != true)
        {
            if (visible == false) HideViewer();
            else if (visible == true || summon == true) ShowViewer(summon ?? true);
        }
        ApplyViewerLayout(explicitBounds);
        if (!hasBounds && (modeSpecified || cropCleared) && !_viewerCrop.HasValue && !_customViewerBounds && _viewerMode != "pip")
            FitViewerToDesktop();
        if (relative == true) SetRelative(true);
        object snapshot = ViewerSnapshot();
        AddEvent("viewer.changed", snapshot);
        return snapshot;
    }
    private async Task SetTakeoverAsync(bool active, CancellationToken cancellation, bool summon = true)
    {
        if (_comparison != null) { StopComparison(); return; }
        string? step = _computers.Interrupt(takeover: active);
        _manualTakeoverActive = active;
        if (active)
        {
            if (_worker.Current is { Paused: false })
                await _worker.ControlAsync("worker.pause", cancellation, step);
            ApplyViewerLayout();
            ShowViewer(summon);
        }
        else
        {
            SetInputGate(false);
            ApplyViewerLayout();
            if (_worker.Current is { Paused: true })
                await _worker.ControlAsync("worker.resume", cancellation);
        }
        SetInputGate(ContainsFocus && Visible);
        UpdateButtons();
        AddEvent("takeover.changed", new { takeoverActive = _manualTakeoverActive, viewOnly = _settings.ViewOnly });
    }
    private void ApplyViewerLayout(Rectangle? explicitBounds = null)
    {
        if (IsDisposed || _fullScreen) return;
        if (_viewerMode == "ghost") ExitRelative();
        bool minimal = _viewerMode is "pip" or "ghost";
        _toolbar.Visible = !minimal;
        _statusBar.Visible = !minimal;
        FormBorderStyle desiredBorder = _viewerMode == "ghost" ? FormBorderStyle.None : FormBorderStyle.Sizable;
        if (FormBorderStyle != desiredBorder) FormBorderStyle = desiredBorder;
        bool top = _viewerTopMost || _viewerMode == "ghost";
        if (TopMost != top) TopMost = top;
        double opacity = _viewerMode == "normal" ? 1.0 : Math.Clamp(_viewerOpacity, 0.2, 1.0);
        if (Math.Abs(Opacity - opacity) > 0.001) Opacity = opacity;
        ApplyViewerStyles();
        if (explicitBounds is { } rect)
        {
            WindowState = FormWindowState.Normal;
            Bounds = rect;
        }
        ApplyViewportLayout(!explicitBounds.HasValue);
        SyncGpu();
    }
    private void ApplyViewportLayout(bool resizeFormToCrop = false)
    {
        if (Full)
        {
            if (resizeFormToCrop && _viewerCrop is { } part && WindowState == FormWindowState.Normal)
                ClientSize = new Size(part.Width, part.Height + (_viewerMode == "normal" ? _toolbar.Height + _statusBar.Height : 0));
            return;
        }
        if (IsDisposed || _rdp == null || _rdp.IsDisposed) return;
        if (_viewerCrop is { } crop)
        {
            if (_rdp.Dock != DockStyle.None) _rdp.Dock = DockStyle.None;
            if (_rdp.IsHandleCreated) _rdp.AdvancedSettings9.SmartSizing = false;
            int rw = _actualWidth ?? _width, rh = _actualHeight ?? _height;
            _rdp.Bounds = new Rectangle(-crop.X, -crop.Y, Math.Max(rw, crop.Right), Math.Max(rh, crop.Bottom));
            bool showBars = !_fullScreen && _viewerMode is not ("pip" or "ghost");
            if (resizeFormToCrop && WindowState == FormWindowState.Normal)
                ClientSize = new Size(Math.Max(160, crop.Width), Math.Max(100, crop.Height + (showBars ? _toolbar.Height + _statusBar.Height : 0)));
        }
        else
        {
            if (_rdp.Dock != DockStyle.Fill) _rdp.Dock = DockStyle.Fill;
            if (_rdp.IsHandleCreated) _rdp.AdvancedSettings9.SmartSizing = _smartSizing;
        }
    }
    private void FitViewerToDesktop(bool centerOnScreen = false, int? desktopWidth = null, int? desktopHeight = null)
    {
        if (IsDisposed || _fullScreen || _viewerCrop.HasValue || WindowState != FormWindowState.Normal) return;
        int dw = desktopWidth ?? _actualWidth ?? _width;
        int dh = desktopHeight ?? _actualHeight ?? _height;
        if (dw <= 0 || dh <= 0) return;
        Rectangle area = Screen.FromControl(this).WorkingArea;
        int frameWidth = Math.Max(0, Width - ClientSize.Width);
        int frameHeight = Math.Max(0, Height - ClientSize.Height);
        int maxClientWidth = Math.Max(200, area.Width - frameWidth);
        bool showBars = _viewerMode is not ("pip" or "ghost");
        int probeWidth = Math.Clamp(dw, 200, maxClientWidth);
        int barsHeight = showBars
            ? _toolbar.GetPreferredSize(new Size(probeWidth, 0)).Height + _statusBar.GetPreferredSize(new Size(probeWidth, 0)).Height
            : 0;
        Size targetViewport = HostOptions.FitViewportSize(dw, dh, maxClientWidth, area.Height - frameHeight - barsHeight);
        ClientSize = new Size(targetViewport.Width, targetViewport.Height + barsHeight);
        PerformLayout();
        if (Visible && showBars)
        {
            int actualBarsHeight = Math.Max(0, ClientSize.Height - _viewport.ClientSize.Height);
            if (actualBarsHeight != barsHeight)
            {
                targetViewport = HostOptions.FitViewportSize(dw, dh, maxClientWidth, area.Height - frameHeight - actualBarsHeight);
                ClientSize = new Size(targetViewport.Width, targetViewport.Height + actualBarsHeight);
                PerformLayout();
            }
        }
        _fittedDesktopSize = new Size(dw, dh);
        _pendingViewerFit = !Visible;
        Location = centerOnScreen
            ? new Point(area.Left + Math.Max(0, (area.Width - Width) / 2), area.Top + Math.Max(0, (area.Height - Height) / 2))
            : new Point(Math.Clamp(Left, area.Left, Math.Max(area.Left, area.Right - Width)),
                Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - Height)));
    }
    private void ApplyViewerStyles(bool fullScreen = false)
    {
        if (!IsHandleCreated) return;
        long exStyle = GetWindowLongPtr(Handle, GwlExStyle).ToInt64();
        long updated = !fullScreen && _viewerMode == "ghost" && _viewerClickThrough && !_manualTakeoverActive
            ? (exStyle | WsExLayered | WsExTransparent)
            : (exStyle & ~WsExTransparent);
        updated = !fullScreen && ShowWithoutActivation ? updated | WsExNoActivate : updated & ~WsExNoActivate;
        if (updated != exStyle)
        {
            SetWindowLongPtr(Handle, GwlExStyle, new IntPtr(updated));
            SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0037); // frame changed, no activation or movement
        }
    }
    private void SyncAudioMute()
    {
        if (!_audioRedirectionActive || !IsConnected()) { _lastAppliedAudioMute = null; return; }
        bool shouldMute = !_settings.RedirectAudio;
        ProcessAudioMute.SetProcessMute(Environment.ProcessId, shouldMute);
        if (_lastAppliedAudioMute != shouldMute)
        {
            _lastAppliedAudioMute = shouldMute;
            AddEvent("audio.muted", new { muted = shouldMute, enableAudioTap = _settings.EnableAudioTap });
        }
    }
    private object GetRdpControl() => _rdp?.GetOcx() ?? throw new InvalidOperationException(UiText.Choose("远程桌面控件尚未初始化。", "The Remote Desktop control is not initialized."));

    private static bool IsControlError(Exception error) =>
        error is ExternalException or InvalidComObjectException or AxHost.InvalidActiveXStateException;

    private bool IsConnected()
    {
        try { return _sessions.Active.Connected; }
        catch (Exception error) when (IsControlError(error)) { return false; }
    }
    private void SetState(string state)
    {
        if (state != "ready") StopComparison();
        if (state is "disconnected" or "error")
        {
            StopGpu();
            _refresh.Reset();
            _frameBuffer.Clear();
        }
        _state = state;
        if (state == "ready")
        {
            _connectionFailure = null;
            SyncGpu();
        }
        if (state is not ("connecting" or "initializing")) _connectionTimer.Stop();
        if (state == "ready") _connectionTimedOut = false;
        AddEvent("session.state", new { state, sessionId = _childSessionId, error = _lastError });
        UpdateButtons();
    }
    private void UpdateButtons()
    {
        _status.Text = _restoreError is not null ? UiText.Choose($"恢复失败：{_restoreError}", $"Recovery failed: {_restoreError}") : _settingsError ?? (_state switch
        {
            "ready" => UiText.Choose($"子会话 {_childSessionId} 已就绪", $"Child session {_childSessionId} ready"),
            "connecting" => UiText.Choose("正在连接", "Connecting"),
            "initializing" => UiText.Choose("正在登录", "Signing in"),
            "error" => UiText.Choose($"错误：{_lastError}", $"Error: {_lastError}"),
            _ => UiText.Choose("已断开", "Disconnected")
        });
        if (_ready && _guard is not null && _restoreError is null)
            _status.Text += UiText.Choose("（登录启动项将在后台恢复）", " (startup settings will be restored in the background)");
        if (_connectionTimedOut && _state is "connecting" or "initializing")
            _status.Text += UiText.Choose("（等待超时，仍在继续；可手动断开）", " (still waiting after timeout; you can disconnect)");
        if (!Full && IsConnected() && _appliedRedirectAudio != _settings.RedirectAudio && !(_settings.EnableAudioTap && _audioRedirectionActive))
            _status.Text += UiText.Choose("（声音设置待重连）", " (reconnect to apply audio)");
        _status.Text = (Full ? "Full · " : "RDP · ") + _status.Text;
        if (Full && _full.Current != null)
        {
            var mode = _full.Display;
            _status.Text += $" · {mode.Width}×{mode.Height} @ {mode.RefreshHz} Hz";
            if (!_pendingFullDisplay && !mode.Matches(_width, _height, _settings.FullRefreshHz))
                _status.Text += UiText.Choose("（系统未采用请求模式）", " (requested mode not applied)");
        }
        if (Full && _lastAudioStatus != null) _status.Text += UiText.Choose(" · 主桌面声音 ", " · Console audio ") + _lastAudioStatus;
        if (!Full) _status.Text += UiText.FrameBufferStatusText(FrameBuffer);
        if (_gpu?.Active == true) _status.Text += $" · {(_gpu.Cpu ? "CPU" : "GPU")} · {_gpu.Mode} · {_gpu.RefreshHz} Hz";
        if (_outputPauseRequested) _status.Text += UiText.Choose(" · 已请求暂停 RDP 画面", " · RDP display pause requested");
        if (_gpuError != null && Full && _gpu == null) _status.Text += UiText.Choose(" · 预览失败 ", " · Preview failed ") + _gpuError;
        else if (_gpuError != null) _status.Text += UiText.Choose(" · 已回退 ", " · Fallback to ") + (_gpu == null ? "RDP" : _gpu.Cpu ? "CPU" : _gpu.Mode) + $" ({_gpuError})";
        if (_refresh.Error != null) _status.Text += " · " + _refresh.Error;
        RegisteredWorker? worker = _worker.Current;
        bool shield = IsAutomationShieldActive(worker);
        _pauseWorker.Enabled = worker is { Paused: false };
        _resumeWorker.Enabled = worker is { Paused: true, InputReleased: true };
        _stopWorker.Enabled = worker is not null || _computers.State != null;
        if (_computers.State is { } managedState) _status.Text += " · Computer " + managedState;
        if (worker is not null) _status.Text += " · " + UiText.WorkerStatus(worker.Paused, worker.InputReleased, _settings.ViewOnly);
        bool offerTakeover = !shield && !_manualTakeoverActive && worker is { Paused: true, InputReleased: true } && _settings.ViewOnly;
        _viewOnly.Checked = !_manualTakeoverActive && (EffectiveViewOnly || shield);
        _viewOnly.Enabled = !shield && _comparison == null;
        _relativeButton.Text = UiText.Choose("相对鼠标", "Relative mouse");
        _relativeButton.ToolTipText = UiText.Choose("Ctrl+Alt+M 切换，Esc 退出", "Ctrl+Alt+M to toggle, Esc to exit");
        _relativeButton.Enabled = _gpu?.Active == true && !EffectiveViewOnly && !shield && _viewerMode != "ghost";
        _settingsButton.Enabled = _comparison == null;
        _compareButton.Enabled = _comparison != null || (_ready && worker == null && !_manualTakeoverActive && _computers.State == null);
        _compareButton.Text = _trialMode == null ? UiText.Choose("画面对比", "Compare previews") : UiText.Choose("停止测试", "Stop test");
        if (_trialMode != null) _status.Text = UiText.Choose("正在测试 ", "Testing ") + _trialMode + " · " + _status.Text;
        _viewOnly.Text = UiText.ViewOnlyButton(offerTakeover);
        _viewOnly.ToolTipText = shield
            ? UiText.Choose("自动化运行期间已自动启用仅查看防误触；如需人工操作请点击“暂停并接管”。",
                "View-only protection is active while automation runs. Click Pause and take over for manual control.")
            : "";
        if (_operationMessage is not null && DateTimeOffset.UtcNow < _operationMessageUntil)
            _status.Text += " · " + _operationMessage;
        _status.ToolTipText = _status.Text;
        _restore.Visible = _restoreError is not null;
        _restore.Enabled = !_recovering && _state is not ("connecting" or "initializing");
        _connect.Enabled = !_recovering && !_endingSession && _restoreError is null && (_connectionTimedOut || !IsConnected() && _state is not ("connecting" or "initializing"));
        _disconnect.Enabled = !_endingSession && (IsConnected() || _state is "connecting" or "initializing");
        _launch.Enabled = _ready && IsConnected();
        _inputMethod.Enabled = _launch.Enabled && (worker is null || worker.InputReleased);
        _endSession.Enabled = _applications.Enabled = !_endingSession && _childSessionId.HasValue && _state is not ("connecting" or "initializing");
        _trayConnect.Enabled = _connect.Enabled;
        _trayDisconnect.Enabled = _disconnect.Enabled;
        _trayEnd.Enabled = _endSession.Enabled;
        _trayApplications.Enabled = _applications.Enabled;
        SetInputGate(ContainsFocus && Visible);
    }
    private void AddEvent(string type, object data)
    {
        _events.Add(type, data);
        Trace(type);
    }
    private static void Trace(string eventName) => DiagnosticLog.Host.Write("event", eventName: eventName,
        errorCode: eventName is "host.error" or "startup.restore_failed" ? "operation_failed" : null);
    private void UiAction(Action action)
    {
        try { action(); }
        catch (Exception error) when (IsControlError(error)) { RuntimeFault(error); }
        catch (Exception error)
        {
            _lastError = error.GetBaseException().Message;
            _status.Text = _lastError;
            _operationMessage = _lastError;
            _operationMessageUntil = DateTimeOffset.UtcNow.AddSeconds(20);
            AddEvent("host.error", new { message = _lastError });
        }
    }
    private async Task UiActionAsync(Func<Task> action)
    {
        try { await action(); }
        catch (OperationCanceledException) { }
        catch (Exception error) { UiAction(() => throw error); }
    }

    private async Task<object?> ConnectAndStatusAsync(JsonElement connectParams) { await ConnectAsync(connectParams); return Status(); }
    private async Task<object?> EndAndStatusAsync() { await EndSessionAsync(); return Status(); }
    private async Task<object?> RecoverAndStatusAsync() { await RecoverStartupAsync(); return Status(); }
    private async Task<object?> DisconnectSessionAsync(uint session)
    {
        _endingSession = true;
        await FinishRecordingAsync();
        CancelSetup();
        RestoreGuard();
        _ready = false;
        UpdateButtons();
        try { await _rdpBackend.DetachAsync(session); return Status(); }
        finally { _endingSession = false; UpdateButtons(); }
    }
    private async Task ControlWorkerAsync(string method)
    {
        if (method == "worker.resume") SetInputGate(false);
        string? step = _computers.Interrupt();
        if (method == "worker.stop" && _computers.CloseCurrent() is { } close)
        {
            if (!(await close).Flag("stopped")) throw new ApiException("stop_unconfirmed", "Check input release and retry.");
        }
        else await _worker.ControlAsync(method, default, step);
        UpdateButtons();
        if (method == "worker.pause") ShowViewer();
    }
    private void ShowLaunchResult(object? result)
    {
        JsonElement launch = JsonSerializer.SerializeToElement(result, Protocol.Json);
        string state = launch.GetProperty("state").GetString()!;
        _lastError = null;
        _operationMessage = state == "exited"
            ? UiText.Choose($"启动进程已退出，退出码 {launch.GetProperty("exitCode")}；请查看应用是否已转交到其他进程。",
                $"Launch process exited with code {launch.GetProperty("exitCode")}; check whether it handed off to another process.")
            : UiText.Choose($"程序已启动，PID {launch.GetProperty("processId")}", $"Process started, PID {launch.GetProperty("processId")}");
        _operationMessageUntil = DateTimeOffset.UtcNow.AddSeconds(20);
        UpdateButtons();
    }

    private static string RequiredText(JsonElement value, string name) => OptionalText(value, name)
        ?? throw new ArgumentException(UiText.Choose($"缺少 {name}。", $"Missing {name}."));
    private static string? OptionalText(JsonElement value, string name) => value.TryGetProperty(name, out JsonElement result)
        ? result.GetString() : null;

    private void ToggleFullScreen() => SetFullScreen(!_fullScreen);
    private void SetFullScreen(bool full)
    {
        if (full == _fullScreen) return;
        if (full)
        {
            _savedBounds = Bounds;
            _toolbar.Visible = false;
            _statusBar.Visible = false;
            ApplyViewerStyles(fullScreen: true);
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Maximized;
        }
        else
        {
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.Sizable;
            Bounds = _savedBounds;
            _toolbar.Visible = true;
            _statusBar.Visible = true;
        }
        _fullScreen = full;
        if (!full) ApplyViewerLayout();
    }
    private void RegisterShortcut()
    {
        if (!_hotKeyRegistered && IsHandleCreated)
            _hotKeyRegistered = RegisterHotKey(Handle, HotKeyId, 0x4000, 0x7A);
    }
    private void UnregisterShortcut()
    {
        if (_hotKeyRegistered && IsHandleCreated) UnregisterHotKey(Handle, HotKeyId);
        _hotKeyRegistered = false;
    }
    private void SyncTakeoverHotkey()
    {
        UnregisterTakeoverHotkey();
        if (!_settings.EnableTakeoverHotkey || !IsHandleCreated) return;
        (uint mods, uint vk) = _settings.TakeoverHotkey switch
        {
            "Ctrl+Alt+Space" => (0x4003u, 0x20u),   // MOD_NOREPEAT | MOD_CONTROL | MOD_ALT + VK_SPACE
            "Ctrl+Shift+F12" => (0x4006u, 0x7Bu),   // MOD_NOREPEAT | MOD_CONTROL | MOD_SHIFT + VK_F12
            _ => (0x4006u, 0x20u)                   // MOD_NOREPEAT | MOD_CONTROL | MOD_SHIFT + VK_SPACE
        };
        _takeoverHotKeyRegistered = RegisterHotKey(Handle, TakeoverHotKeyId, mods, vk);
    }
    private void UnregisterTakeoverHotkey()
    {
        if (_takeoverHotKeyRegistered && IsHandleCreated) UnregisterHotKey(Handle, TakeoverHotKeyId);
        _takeoverHotKeyRegistered = false;
    }
    protected override void WndProc(ref Message message)
    {
        if (_relative.Active)
        {
            if (RelativeMouseCapture.ReleaseMessage(message.Msg, message.WParam)) ExitRelative();
            else if (message.Msg == 0x00FF)
            {
                try { _relative.Read(message.LParam, ViewerInput.Relative); }
                catch (ApiException error) { ExitRelative(); UiAction(() => throw error); }
            }
        }
        if (message.Msg == WmSysCommand && (message.WParam.ToInt64() & 0xFFF0) == ScMinimize)
        { HideViewer(); return; }
        if (message.Msg == WmHotKey)
        {
            int id = message.WParam.ToInt32();
            if (id == HotKeyId) { ToggleFullScreen(); return; }
            if (id == TakeoverHotKeyId) { _ = UiActionAsync(() => SetTakeoverAsync(!_manualTakeoverActive, CancellationToken.None)); return; }
        }
        if (message.Msg == WmWtsSessionChange)
        {
            uint sessionId = unchecked((uint)message.LParam.ToInt64());
            if (!_exiting && sessionId == _childSessionId)
            {
                RefreshChild();
            }
            if (sessionId == _parentSessionId || sessionId == _childSessionId)
                AddEvent("windows.session_changed", new { sessionId, reason = message.WParam.ToInt32() });
        }
        base.WndProc(ref message);
    }
    private sealed class HostShortcutFilter(MainForm owner) : IMessageFilter
    {
        public bool PreFilterMessage(ref Message message)
        {
            if (message.Msg is >= 0x020B and <= 0x020E && owner._rdp is { Visible: true, Enabled: true } rdp &&
                owner.ContainsFocus && owner._ready && Control.FromChildHandle(message.HWnd) == rdp)
            {
                int data = unchecked((short)(message.WParam.ToInt64() >> 16));
                if (message.Msg == 0x020E) owner.UiAction(() => owner._viewerInput.HorizontalWheel(data));
                else if (data is 1 or 2)
                {
                    bool up = message.Msg == 0x020C;
                    owner.UiAction(() => owner._viewerInput.MouseButton(data + 2, up));
                }
                return true;
            }
            if (message.Msg is not (0x0100 or 0x0104) || owner.IsDisposed ||
                Control.FromChildHandle(message.HWnd)?.FindForm() != owner) return false;
            Keys key = (Keys)(message.WParam.ToInt32() & 0xFFFF);
            if (owner._relative.Active && RelativeMouseCapture.ReleaseMessage(message.Msg, message.WParam)) { owner.ExitRelative(); return true; }
            if (key == Keys.M && ModifierKeys == (Keys.Control | Keys.Alt))
            {
                if ((message.LParam.ToInt64() & (1L << 30)) == 0)
                    owner.UiAction(() => owner.SetRelative(!owner._relative.Active));
                return true;
            }
            if (key == Keys.F11) { owner.ToggleFullScreen(); return true; }
            if (key == Keys.Escape && owner._fullScreen) { owner.SetFullScreen(false); return true; }
            return false;
        }
    }
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(IntPtr window, uint message, nint wParam, nint lParam);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSRegisterSessionNotification(IntPtr window, uint flags);
    [DllImport("wtsapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSUnRegisterSessionNotification(IntPtr window);
}
