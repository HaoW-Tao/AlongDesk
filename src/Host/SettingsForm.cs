namespace AlongDesk;

internal sealed class SettingsForm : Form
{
    private readonly ComboBox _language = new() { Name = "language", DropDownStyle = ComboBoxStyle.DropDownList, Width = 230 };
    private readonly ComboBox _resolution = new() { Name = "resolution", DropDownStyle = ComboBoxStyle.DropDownList, Width = 210 };
    private readonly NumericUpDown _width = new() { Name = "desktopWidth", Minimum = 640, Maximum = 8192, Width = 95 };
    private readonly NumericUpDown _height = new() { Name = "desktopHeight", Minimum = 480, Maximum = 8192, Width = 95 };
    private readonly CheckBox _smartSizing = new() { Name = "smartSizing", AutoSize = true };
    private readonly ComboBox _frameBuffer = new() { Name = "enableFrameBufferRedirection", DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
    private readonly Label _frameBufferLabel = new() { AutoSize = true, Padding = new Padding(0, 5, 6, 0) };
    private readonly Label _frameBufferHint = Hint();
    private readonly CheckBox _gpuPreview = new() { Name = "gpuPreview", AutoSize = true };
    private readonly ComboBox _previewMode = new() { Name = "gpuPreviewMode", DropDownStyle = ComboBoxStyle.DropDownList, Width = 244 };
    private readonly ComboBox _rdpRate = Choice("rdpRefreshHz", "Custom", "System default");
    private readonly NumericUpDown _customRdp = new() { Name = "customRdpHz", Minimum = 1, Maximum = int.MaxValue, Width = 95 };
    private readonly int _legacyInterval;
    private readonly Label _intervalLabel = new() { AutoSize = true, Padding = new Padding(0, 5, 6, 0) };
    private readonly Label _previewHint = Hint();
    private readonly ComboBox _inputMethodPolicy = new() { Name = "inputMethodPolicy", DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    private readonly ComboBox _viewerMode = new() { Name = "defaultViewerMode", DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
    private readonly NumericUpDown _ghostOpacity = new() { Name = "ghostOpacityPercent", Minimum = 20, Maximum = 100, Width = 80 };
    private readonly CheckBox _enableTakeoverHotkey = new() { Name = "enableTakeoverHotkey", AutoSize = true };
    private readonly ComboBox _takeoverHotkey = new() { Name = "takeoverHotkey", DropDownStyle = ComboBoxStyle.DropDownList, Width = 175 };
    private readonly CheckBox _allowUnrestrictedWorker = new() { Name = "allowUnrestrictedWorker", AutoSize = true };
    private readonly CheckBox _enableFrameStream = new() { Name = "enableFrameStream", AutoSize = true };
    private readonly CheckBox _allowProfileIsolation = new() { Name = "allowProfileIsolation", AutoSize = true };
    private readonly CheckBox _enableFlightRecorder = new() { Name = "enableFlightRecorder", AutoSize = true };
    private readonly NumericUpDown _recorderCapacity = new() { Name = "flightRecorderCapacity", Minimum = 8, Maximum = 128, Width = 80 };
    private readonly CheckBox _enableAudioTap = new() { Name = "enableAudioTap", AutoSize = true };
    private readonly CheckBox _enableOnDemandLaunch = new() { Name = "enableOnDemandLaunch", AutoSize = true };
    private readonly CheckBox _suppress = new() { AutoSize = true };
    private readonly CheckBox _viewOnly = new() { AutoSize = true };
    private readonly CheckBox _clipboard = new() { AutoSize = true };
    private readonly CheckBox _audio = new() { Name = "redirectAudio", AutoSize = true };
    private readonly NumericUpDown _timeout = new() { Minimum = 5, Maximum = 300, Width = 90 };
    private readonly Button _clearSavedPassword = new() { Name = "clearSavedPassword", AutoSize = true, MinimumSize = new Size(140, 28) };
    private readonly Label _languageHint = Hint(), _resolutionHint = Hint(), _startupHint = Hint(),
        _clipboardHint = Hint(), _audioHint = Hint(), _timeoutHint = Hint(), _inputMethodHint = Hint(),
        _viewerHint = Hint(), _automationHint = Hint(), _credentialHint = Hint();
    private readonly Label _resolutionLabel = new() { AutoSize = true, MaximumSize = new Size(580, 0) },
        _timeoutLabel = new() { AutoSize = true }, _inputMethodLabel = new() { AutoSize = true },
        _viewerModeLabel = new() { AutoSize = true }, _opacityLabel = new() { AutoSize = true },
        _recorderCapacityLabel = new() { AutoSize = true };
    private readonly Button _pluginStatus = new() { Name = "audioPluginStatus", AutoSize = true };
    private readonly Button _pluginReset = new() { Name = "audioPluginReset", AutoSize = true };
    private readonly Button _pluginRemove = new() { Name = "audioPluginUninstall", AutoSize = true };
    private readonly Button _save = new() { Name = "save", AutoSize = true, MinimumSize = new Size(100, 32) };
    private readonly Button _cancel = new() { DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = new Size(100, 32) };
    private static readonly Size[] Resolutions = [new(1280, 720), new(1600, 900), new(1920, 1080),
        new(1920, 1200), new(2560, 1440), new(2560, 1600), new(3440, 1440), new(3840, 2160),
        new(5120, 2880), new(7680, 4320)];
    private static readonly string[] TakeoverHotkeys = ["Ctrl+Shift+Space", "Ctrl+Alt+Space", "Ctrl+Shift+F12"];
    private readonly string? _customInputMethodId;
    private bool _updatingResolution;

    private readonly ComboBox _route = Choice("sessionRoute", "rdp", "full");
    private readonly ComboBox _fullRate = Choice("fullRefreshHz", "Custom");
    private readonly NumericUpDown _customFull = new() { Name = "customFullHz", Minimum = 1, Maximum = int.MaxValue, Width = 95 };
    private static void LoadRate(ComboBox box, NumericUpDown custom, int hz)
    {
        foreach (int rate in HostSettings.RatePresets) box.Items.Add(rate.ToString());
        custom.Value = hz > 0 ? hz : 60;
        box.SelectedIndexChanged += (_, _) => custom.Visible = box.SelectedIndex == 0;
        box.SelectedIndex = hz == 0 ? 1 : Math.Max(0, box.Items.IndexOf(hz.ToString()));
    }
    private readonly ComboBox _capture = Choice("fullCaptureMode", HostSettings.FullModes);
    private readonly ComboBox _fullAudio = Choice("fullAudioMode", "relay", "native");
    private readonly CheckBox _keep = new() { AutoSize = true }, _recover = new() { AutoSize = true };
    private readonly Label _routeLabel = new() { AutoSize = true }, _fullHint = new() { AutoSize = true };
    private static ComboBox Choice(string name, params string[] items)
    {
        var box = new ComboBox { Name = name, DropDownStyle = ComboBoxStyle.DropDownList, Width = 100 };
        box.Items.AddRange(items);
        return box;
    }

    public HostSettings Settings => new(_suppress.Checked ? "suppress" : "normal", _viewOnly.Checked, (int)_timeout.Value,
        _clipboard.Checked, _language.SelectedIndex == 1 ? "en" : "zh-CN", _audio.Checked,
        (int)_width.Value, (int)_height.Value, _smartSizing.Checked,
        _inputMethodPolicy.SelectedIndex switch { 1 => "plainLayout", 2 when _customInputMethodId is not null => _customInputMethodId, _ => "preserve" },
        _viewerMode.SelectedIndex switch { 1 => "pip", 2 => "ghost", _ => "normal" },
        (int)_ghostOpacity.Value, _enableTakeoverHotkey.Checked,
        _takeoverHotkey.SelectedItem as string ?? TakeoverHotkeys[0],
        _allowUnrestrictedWorker.Checked, _enableFrameStream.Checked, _allowProfileIsolation.Checked,
        _enableFlightRecorder.Checked, (int)_recorderCapacity.Value, _enableAudioTap.Checked,
        _enableOnDemandLaunch.Checked,
        EnableFrameBufferRedirection: _frameBuffer.SelectedIndex switch { 1 => true, 2 => false, _ => null },
        GpuPreview: _gpuPreview.Checked,
        RdpFrameIntervalMs: _rdpRate.Text == $"{_legacyInterval} ms" ? _legacyInterval : 0,
        RdpRefreshHz: _rdpRate.SelectedIndex == 0 ? (int)_customRdp.Value : int.TryParse(_rdpRate.Text, out int hz) ? hz : 0,
        GpuPreviewMode: HostSettings.PreviewModes[_previewMode.SelectedIndex],
        SessionRoute: _route.Text, FullRefreshHz: _fullRate.SelectedIndex == 0 ? (int)_customFull.Value : int.Parse(_fullRate.Text), FullCaptureMode: _capture.Text,
        FullAudioMode: _fullAudio.Text, FullKeepAudio: _keep.Checked, FullRecoverAudioOnExit: _recover.Checked);

    private static Label Hint() => new() { AutoSize = true, MaximumSize = new Size(580, 0), Margin = new Padding(0, 4, 0, 14) };

    public SettingsForm(HostSettings settings)
    {
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = MinimizeBox = false;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(670, 700);
        MinimumSize = new Size(480, 400);
        _language.Items.AddRange(["简体中文 (zh-CN)", "English (en)"]);
        _language.SelectedIndex = settings.Language == "en" ? 1 : 0;
        _resolution.Items.Add("Custom");
        foreach (Size size in Resolutions) _resolution.Items.Add($"{size.Width} × {size.Height}");
        _width.Value = settings.DesktopWidth;
        _height.Value = settings.DesktopHeight;
        _smartSizing.Checked = settings.SmartSizing;
        _frameBuffer.Items.AddRange(["default", "on", "off"]);
        _gpuPreview.Checked = settings.GpuPreview;
        _previewMode.Items.AddRange(HostSettings.PreviewModes);
        _previewMode.SelectedIndex = Array.IndexOf(HostSettings.PreviewModes, settings.GpuPreviewMode);
        _previewMode.Enabled = _gpuPreview.Checked;
        _gpuPreview.CheckedChanged += (_, _) => _previewMode.Enabled = _gpuPreview.Checked;
        LoadRate(_rdpRate, _customRdp, settings.RdpRefreshHz);
        _legacyInterval = settings.RdpFrameIntervalMs;
        if (_legacyInterval > 0 && settings.RdpRefreshHz == 0) _rdpRate.SelectedIndex = _rdpRate.Items.Add($"{_legacyInterval} ms");
        _frameBuffer.SelectedIndex = settings.EnableFrameBufferRedirection switch { true => 1, false => 2, null => 0 };
        _inputMethodPolicy.Items.AddRange(["preserve", "plainLayout"]);
        if (settings.InputMethodPolicy is not ("preserve" or "plainLayout"))
        {
            _customInputMethodId = settings.InputMethodPolicy;
            _inputMethodPolicy.Items.Add(_customInputMethodId);
            _inputMethodPolicy.SelectedIndex = 2;
        }
        else _inputMethodPolicy.SelectedIndex = settings.InputMethodPolicy == "plainLayout" ? 1 : 0;

        _viewerMode.Items.AddRange(["normal", "pip", "ghost"]);
        _viewerMode.SelectedIndex = settings.DefaultViewerMode switch { "pip" => 1, "ghost" => 2, _ => 0 };
        _ghostOpacity.Value = Math.Clamp(settings.GhostOpacityPercent, 20, 100);
        _enableTakeoverHotkey.Checked = settings.EnableTakeoverHotkey;
        foreach (string hotkey in TakeoverHotkeys) _takeoverHotkey.Items.Add(hotkey);
        int hotkeyIndex = Array.IndexOf(TakeoverHotkeys, settings.TakeoverHotkey);
        _takeoverHotkey.SelectedIndex = hotkeyIndex >= 0 ? hotkeyIndex : 0;
        _takeoverHotkey.Enabled = settings.EnableTakeoverHotkey;
        _enableTakeoverHotkey.CheckedChanged += (_, _) => _takeoverHotkey.Enabled = _enableTakeoverHotkey.Checked;

        _allowUnrestrictedWorker.Checked = settings.AllowUnrestrictedWorker;
        _enableFrameStream.Checked = settings.EnableFrameStream;
        _allowProfileIsolation.Checked = settings.AllowProfileIsolation;
        _enableFlightRecorder.Checked = settings.EnableFlightRecorder;
        _recorderCapacity.Value = Math.Clamp(settings.FlightRecorderCapacity, 8, 128);
        _enableAudioTap.Checked = settings.EnableAudioTap;
        _enableOnDemandLaunch.Checked = settings.EnableOnDemandLaunch;
        _enableOnDemandLaunch.Enabled = !HostSettings.Portable;

        _suppress.Checked = settings.StartupPolicy == "suppress";
        _viewOnly.Checked = settings.ViewOnly;
        _clipboard.Checked = settings.RedirectClipboard;
        _audio.Checked = settings.RedirectAudio;
        _timeout.Value = settings.ConnectTimeoutSeconds;
        UpdateResolutionSelection();
        _resolution.SelectedIndexChanged += (_, _) =>
        {
            if (_updatingResolution || _resolution.SelectedIndex <= 0) return;
            _updatingResolution = true;
            Size size = Resolutions[_resolution.SelectedIndex - 1];
            _width.Value = size.Width;
            _height.Value = size.Height;
            _updatingResolution = false;
        };
        _width.ValueChanged += (_, _) => UpdateResolutionSelection();
        _height.ValueChanged += (_, _) => UpdateResolutionSelection();
        _language.SelectedIndexChanged += (_, _) => ApplyLanguage();

        TableLayoutPanel content = new() { Dock = DockStyle.Top, Padding = new Padding(18), ColumnCount = 1, AutoSize = true };
        FlowLayoutPanel languageRow = new() { AutoSize = true };
        languageRow.Controls.Add(new Label { Text = "语言 / Language", AutoSize = true, Padding = new Padding(0, 5, 0, 0) });
        languageRow.Controls.Add(_language);
        content.Controls.Add(languageRow);
        content.Controls.Add(_languageHint);
        _route.SelectedItem = settings.SessionRoute;
        LoadRate(_fullRate, _customFull, settings.FullRefreshHz);
        _capture.SelectedItem = settings.FullCaptureMode;
        _fullAudio.SelectedItem = settings.FullAudioMode;
        _keep.Checked = settings.FullKeepAudio;
        _recover.Checked = settings.FullRecoverAudioOnExit;
        var routes = new FlowLayoutPanel { AutoSize = true };
        routes.Controls.AddRange([_route, _fullRate, _customFull, _capture, _fullAudio]);
        content.Controls.AddRange([_routeLabel, routes, _keep, _recover, _fullHint]);
        content.Controls.Add(_resolutionLabel);
        FlowLayoutPanel resolutionRow = new() { AutoSize = true };
        resolutionRow.Controls.AddRange([_resolution, _width, new Label { Text = "×", AutoSize = true, Padding = new Padding(0, 5, 0, 0) }, _height]);
        content.Controls.Add(resolutionRow);
        content.Controls.Add(_smartSizing);
        content.Controls.Add(_resolutionHint);
        FlowLayoutPanel frameBufferRow = new() { AutoSize = true };
        frameBufferRow.Controls.AddRange([_frameBufferLabel, _frameBuffer]);
        content.Controls.Add(frameBufferRow);
        content.Controls.Add(_frameBufferHint);
        FlowLayoutPanel previewRow = new() { AutoSize = true };
        previewRow.Controls.AddRange([_gpuPreview, _previewMode]);
        content.Controls.Add(previewRow);
        FlowLayoutPanel intervalRow = new() { AutoSize = true };
        intervalRow.Controls.AddRange([_intervalLabel, _rdpRate, _customRdp]);
        content.Controls.Add(intervalRow);
        content.Controls.Add(_previewHint);
        content.Controls.Add(_inputMethodLabel);
        content.Controls.Add(_inputMethodPolicy);
        content.Controls.Add(_inputMethodHint);
        FlowLayoutPanel viewerRow = new() { AutoSize = true };
        _viewerModeLabel.Padding = new Padding(0, 5, 6, 0);
        _opacityLabel.Padding = new Padding(10, 5, 4, 0);
        viewerRow.Controls.AddRange([_viewerModeLabel, _viewerMode, _opacityLabel, _ghostOpacity]);
        content.Controls.Add(viewerRow);
        FlowLayoutPanel hotkeyRow = new() { AutoSize = true };
        hotkeyRow.Controls.AddRange([_enableTakeoverHotkey, _takeoverHotkey]);
        content.Controls.Add(hotkeyRow);
        content.Controls.Add(_viewerHint);
        content.Controls.Add(_suppress);
        content.Controls.Add(_startupHint);
        content.Controls.Add(_viewOnly);
        _clipboard.Margin = new Padding(0, 14, 0, 0);
        content.Controls.Add(_clipboard);
        content.Controls.Add(_clipboardHint);
        content.Controls.Add(_audio);
        content.Controls.Add(_enableAudioTap);
        content.Controls.Add(_audioHint);
        var plugin = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top };
        plugin.Controls.AddRange([_pluginStatus, _pluginReset, _pluginRemove]);
        content.Controls.Add(plugin);
        _pluginStatus.Click += async (_, _) => await AudioPluginAsync("status");
        _pluginReset.Click += async (_, _) => await AudioPluginAsync("reset");
        _pluginRemove.Click += async (_, _) => await AudioPluginAsync("uninstall");
        content.Controls.Add(_allowUnrestrictedWorker);
        content.Controls.Add(_enableFrameStream);
        content.Controls.Add(_allowProfileIsolation);
        content.Controls.Add(_enableOnDemandLaunch);
        FlowLayoutPanel recorderRow = new() { AutoSize = true };
        _recorderCapacityLabel.Padding = new Padding(10, 4, 4, 0);
        recorderRow.Controls.AddRange([_enableFlightRecorder, _recorderCapacityLabel, _recorderCapacity]);
        content.Controls.Add(recorderRow);
        content.Controls.Add(_automationHint);
        FlowLayoutPanel timeoutRow = new() { AutoSize = true };
        timeoutRow.Controls.AddRange([_timeoutLabel, _timeout]);
        content.Controls.Add(timeoutRow);
        content.Controls.Add(_timeoutHint);
        content.Controls.Add(_clearSavedPassword);
        content.Controls.Add(_credentialHint);
        _clearSavedPassword.Click += (_, _) =>
        {
            SessionAuth.ClearSavedPassword();
            UpdateCredentialUi();
        };

        Panel scroll = new() { Name = "settingsScroll", Dock = DockStyle.Fill, AutoScroll = true };
        scroll.Controls.Add(content);
        FlowLayoutPanel buttons = new() { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(10),
            FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        buttons.Controls.AddRange([_save, _cancel]);
        Controls.Add(scroll);
        Controls.Add(buttons);
        _save.Click += (_, _) => { if (ValidateChildren()) DialogResult = DialogResult.OK; };
        AcceptButton = _save;
        CancelButton = _cancel;
        ApplyLanguage();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Rectangle area = Screen.FromControl(this).WorkingArea;
        Size = new Size(Math.Min(Width, area.Width - 32), Math.Min(Height, area.Height - 32));
        Location = new Point(Math.Clamp(Left, area.Left, Math.Max(area.Left, area.Right - Width)),
            Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - Height)));
    }

    private void UpdateResolutionSelection()
    {
        if (_updatingResolution) return;
        _updatingResolution = true;
        _resolution.SelectedIndex = Array.FindIndex(Resolutions, size => size.Width == _width.Value && size.Height == _height.Value) + 1;
        _updatingResolution = false;
    }

    private async Task AudioPluginAsync(string action)
    {
        string T(string zh, string en) => _language.SelectedIndex == 1 ? en : zh;
        string title = action == "reset" ? _pluginReset.Text : action == "uninstall" ? _pluginRemove.Text : _pluginStatus.Text;
        if (action != "status" && MessageBox.Show(this, T("此操作会重启 Windows 音频及其依赖服务，短暂中断播放和录音。继续？",
            "This restarts Windows Audio and its running dependents, interrupting playback and recording. Continue?"),
            title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        _pluginStatus.Enabled = _pluginReset.Enabled = _pluginRemove.Enabled = false;
        string message;
        try
        {
            var result = await Task.Run(() => DesktopAudioInstaller.Command("audioPlugin." + action,
                System.Text.Json.JsonSerializer.SerializeToElement(new { confirm = true })));
            message = result is not AudioPluginStatus s ? T("操作完成。", "Completed.") :
                s.Busy ? T("音频路由运行中。", "Audio router active.") :
                s.Legacy ? T("检测到旧版插件。", "Legacy plugin detected.") :
                !s.Installed ? T("未安装。", "Not installed.") :
                s.Ready ? T("默认播放设备已就绪。", "Default output ready.") :
                s.EnhancementsEnabled == false ? T("请先启用音频增强。", "Enable audio enhancements first.") :
                s.DefaultMatches == false ? T("默认设备已更换，下次连接时将迁移。", "Output changed. Migration will run on next connection.") :
                T("插件未就绪，请检查默认设备或重置插件。", "Check the default output or reset the plugin.");
        }
        catch (Exception error)
        {
            message = error is ApiException { Code: "busy" } ? T("请先退出 Full 音频路由。", "Close the Full audio router first.") :
                T("操作失败", "Operation failed") + $" ({Protocol.ErrorCode(error)})";
        }
        if (IsDisposed) return;
        _pluginStatus.Enabled = _pluginReset.Enabled = _pluginRemove.Enabled = true;
        MessageBox.Show(this, message, title);
    }

    private void ApplyLanguage()
    {
        string T(string zh, string en) => _language.SelectedIndex == 1 ? en : zh;
        SuspendLayout();
        Text = T("伴随桌面设置", "AlongDesk settings");
        _routeLabel.Text = T("默认路线 / Full 刷新率（可输入 Hz）/ 捕获 / 声音", "Default route / Full refresh (select or type Hz) / Capture / Audio");
        _keep.Text = T("Full 登录后保留声音（默认静音）", "Start Full with sound (muted by default)");
        _recover.Text = T("确认注销后若持续无声，恢复主桌面声音", "Recover persistent silence after confirmed sign-out");
        _fullHint.Text = T("relay 跨会话路由可能重启音频服务。native 跳过插件。", "Relay setup can restart Windows Audio. Native skips the plugin.");
        _languageHint.Text = T("本窗口立即预览所选语言；保存后应用到主窗口和托盘。不会改变 Windows 或其他应用的语言。", "Preview the selected language here. Save to apply it to the main window and tray; Windows and other apps keep their own languages.");
        _resolutionLabel.Text = T("子桌面分辨率（预设或自定义宽 × 高）", "Child desktop resolution (preset or custom width × height)");
        _resolution.Items[0] = T("自定义", "Custom");
        _smartSizing.Text = T("画面缩放适应查看窗口", "Scale the image to fit the viewer");
        _frameBufferLabel.Text = T("RDP 帧缓冲区重定向", "RDP frame buffer redirection (FBR)");
        _frameBuffer.Items[0] = T("系统默认", "System default");
        _frameBuffer.Items[1] = T("开启", "On");
        _frameBuffer.Items[2] = T("关闭", "Off");
        _gpuPreview.Text = T("RDP GPU 共享纹理预览", "RDP GPU shared texture preview");
        _previewMode.Items[0] = T("WGC · 默认", "WGC · Default");
        _previewMode.Items[1] = T("DXGI · 低延迟", "DXGI · Low latency");
        _previewMode.Items[2] = T("DXGI · 同步显示", "DXGI · Synchronized");
        _previewMode.Items[3] = T("WGC · 仅查看省电", "WGC · View-only power saving");
        _intervalLabel.Text = T("RDP 刷新率（可输入 Hz，重连生效）", "RDP refresh (select or type Hz, reconnect to apply)");
        _rdpRate.Items[0] = _fullRate.Items[0] = T("自定义", "Custom");
        _rdpRate.Items[1] = T("系统默认", "System default");
        _previewHint.Text = T("省电模式在仅查看且无自动化时请求暂停 RDP 画面，预览可能降至约 60 FPS。自定义刷新率在连接时临时修改系统设置，可能影响同时连接的其他远程会话。",
            "Power saving requests an RDP display pause during view-only preview without automation. Preview may drop to about 60 FPS. A custom refresh rate can temporarily affect concurrent remote connections.");
        _frameBufferHint.Text = T("下次连接时应用。系统默认保留原有连接方式。控件不支持或拒绝设置时按默认方式连接。连接后可在状态栏查看读回值。",
            "Applies on the next connection. System default leaves the control unchanged. Unsupported or rejected settings fall back to the default. Check the status bar for readback.");
        _resolutionHint.Text = T("保存后调整已就绪的桌面；未连接时用于下次连接。初始化期间请等待完成。范围：640～8192 × 480～8192。", "Save to resize a ready desktop, or use the size on the next connection. Wait for initialization to finish. Range: 640–8192 × 480–8192.");
        _inputMethodLabel.Text = T("新子会话输入法默认策略", "Default child-session input method policy");
        _inputMethodPolicy.Items[0] = T("保持系统默认（日常人类操作推荐）", "Preserve Windows default (best for normal interactive use)");
        _inputMethodPolicy.Items[1] = T("锁定纯英文键盘（防止中文输入法劫持游戏/自动化按键）", "Lock plain English layout (prevents IME hijacking automation keys)");
        _inputMethodHint.Text = T("保持系统默认时不自动改动子桌面输入法；游戏工具或自动化仍可随时通过 inputMethod.set 按需锁定或解除。", "Preserve keeps the user's normal IME; automation callers can still lock/unlock on demand via inputMethod.set.");
        _viewerModeLabel.Text = T("查看窗口模式", "Viewer mode");
        _viewerMode.Items[0] = T("标准管理窗口 (normal)", "Standard manager (normal)");
        _viewerMode.Items[1] = T("画中画置顶小窗 (pip)", "Picture-in-picture (pip)");
        _viewerMode.Items[2] = T("幽灵透明悬浮覆盖 (ghost)", "Ghost transparent HUD (ghost)");
        _opacityLabel.Text = T("透明度 %", "Opacity %");
        _enableTakeoverHotkey.Text = T("启用全局接管热键（暂停自动化并接管）", "Enable global takeover hotkey");
        _viewerHint.Text = T("正常模式方便管理；画中画或幽灵透明窗口适合边用主桌面边盯防子桌面状态，也可通过 viewer.set 接口动态切换。", "Normal mode shows toolbar; PIP/Ghost modes stay borderless/transparent on top, controllable via viewer.set.");
        _suppress.Text = T("新建子桌面时跳过登录自启动", "Skip sign-in startup apps on new child desktops");
        _startupHint.Text = T("临时停用常规 Run 和启动目录项目。桌面就绪即可使用，90 秒后后台恢复；期间会影响其他新登录。", "Temporarily disables regular Run and Startup folder entries. Use the desktop as soon as it is ready. Settings are restored 90 seconds later; other sign-ins can be affected meanwhile.");
        _viewOnly.Text = T("仅查看：不转发人工键鼠输入", "View only: do not forward manual input");
        _clipboard.Text = T("共享主、子桌面剪贴板（重连生效）", "Share the clipboard (applies on reconnect)");
        _clipboardHint.Text = T("双向共享复制内容。保存不会自动重连。", "Shares copied content in both directions. Saving does not reconnect automatically.");
        _audio.Text = T("播放子桌面声音（重连生效）", "Play child-session audio (applies on reconnect)");
        _enableAudioTap.Text = T("静默音频采样通道（允许工具检测声音/BGM，同时保持本机宿主静音）", "Silent child audio tap (lets tools sample child audio while host stays muted)");
        _pluginStatus.Text = T("跨会话音频插件状态", "Cross-session audio plugin status");
        _pluginReset.Text = T("重置插件", "Reset plugin");
        _pluginRemove.Text = T("卸载插件", "Uninstall plugin");
        _audioHint.Text = T("当启用静默音频采样时，取消勾选上方播放键可在不重连的情况下即时静音本机宿主输出。", "When the silent audio tap is enabled, unchecking audio playback mutes the host output immediately without reconnecting.");
        _allowUnrestrictedWorker.Text = T("允许全会话级免白名单执行器（--allow-any-exe）", "Allow unrestricted child-session Workers (--allow-any-exe)");
        _enableFrameStream.Text = T("允许零拷贝 WGC 共享内存视频流（frame.start）", "Enable zero-copy WGC shared-memory frame stream (frame.start)");
        _allowProfileIsolation.Text = T("允许按 profileName 隔离应用配置目录", "Allow per-app sandbox profile isolation (profileName)");
        _enableOnDemandLaunch.Text = T("允许同账户外部工具免 UAC 按需唤醒伴随桌面", "Allow same-account tools to wake AlongDesk without UAC prompts");
        _enableFlightRecorder.Text = T("默认开启操作飞行黑匣子（recorder.*）", "Enable action flight recorder by default (recorder.*)");
        _recorderCapacityLabel.Text = T("保留步数", "Buffer size");
        _automationHint.Text = T("这些开关为可选增强能力；关闭后对应接口会明确拒绝，不会悄悄降级。", "Optional capabilities can be toggled at any time; disabling one rejects its RPC cleanly.");
        _timeoutLabel.Text = T("连接等待提醒（秒）", "Connection reminder (seconds)");
        _timeoutHint.Text = T("超时只提醒，不自动结束会话或连接。", "A timeout is a reminder; it does not end the session or connection.");
        UpdateCredentialUi();
        _save.Text = T("保存", "Save");
        _cancel.Text = T("取消", "Cancel");
        ResumeLayout(true);
    }

    private void UpdateCredentialUi()
    {
        string T(string zh, string en) => _language.SelectedIndex == 1 ? en : zh;
        bool hasSaved = File.Exists(SessionAuth.CredentialFilePath);
        _clearSavedPassword.Enabled = hasSaved;
        _clearSavedPassword.Text = T("清除已保存的登录密码", "Clear saved sign-in password");
        _credentialHint.Text = hasSaved
            ? T("已在本机通过 Windows DPAPI 加密保存当前账户的子桌面密码；点击上方按钮可立即清除。", "A child-desktop password is encrypted locally via Windows DPAPI for this account. Click above to clear it.")
            : T("当前未保存登录密码（空密码本地账户自动免密直连；有密码账户首次连接时可选择记住）。", "No saved password (blank-password local accounts connect automatically; password accounts can save on first connect).");
    }
}
