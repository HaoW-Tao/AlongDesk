using System.Text.Json;
using static AlongDesk.UiText;

namespace AlongDesk;

internal sealed partial class MainForm
{
    private readonly Panel _workspace = new() { Dock = DockStyle.Fill };
    private readonly ToolStripButton _diagnose = new();
    private readonly ToolStripMenuItem _trayDiagnose = new();
    private DiagnosticCenter? _diagnosticPanel;
    private CancellationTokenSource? _diagnosticRead;
    private bool _repairing;
    private int _alertCount;
    private object? _lastIndicators;
    private Guid? _audioGeneration;
    private AudioPluginStatus? _audioCheck;
    private string _receipt = "";

    private void InstallDiagnostics(ContextMenuStrip menu)
    {
        _toolbar.Items.Insert(1, _diagnose);
        menu.Items.Insert(4, _trayDiagnose);
        _diagnose.Click += (_, _) => OpenDiagnostics();
        _trayDiagnose.Click += (_, _) => { ShowViewer(); OpenDiagnostics(); };
        _workspace.Resize += (_, _) => _diagnosticPanel?.Arrange(_ready);
    }

    private void UpdateDiagnosticLanguage()
    {
        SetDiagnosticCount(_ready ? _alertCount : 0);
        if (!_repairing && _diagnosticPanel != null) OpenDiagnostics();
    }

    private void SetDiagnosticCount(int count)
    {
        _alertCount = count;
        _diagnose.Text = _trayDiagnose.Text = Choose("诊断与修复", "Diagnose and repair") + (count > 0 ? $" ({count})" : "");
    }

    private void OpenFailureDiagnostics()
    {
        bool Allowed() => !_exiting && !_repairing && !IsDisposed && Visible && _hostDesktopInteractive &&
            WindowState != FormWindowState.Minimized && _viewerMode != "ghost" && _comparison == null &&
            !ManagedTaskActive && !_promptingCredential && !_ready;
        if (!Allowed()) return;
        var failure = _connectionFailure;
        BeginInvoke(() => { if (Allowed() && _connectionFailure == failure) OpenDiagnostics(); });
    }

    private void OpenDiagnostics()
    {
        if (_exiting || IsDisposed || _comparison != null) return;
        ExitRelative();
        CloseDiagnostics();
        var panel = _diagnosticPanel = new(() => _ = ScanDiagnosticsAsync(), () => _ = ExportDiagnosticsAsync(), CloseDiagnostics);
        _workspace.Controls.Add(panel);
        panel.Arrange(_ready);
        if (_repairing) panel.Feedback(Choose("正在处理…", "Working…"), true);
        else _ = ScanDiagnosticsAsync();
    }

    private void CloseDiagnostics()
    {
        _diagnosticRead?.Cancel();
        _diagnosticRead = null;
        _diagnosticPanel?.Dispose();
        _diagnosticPanel = null;
        _receipt = "";
    }

    private (int Cycle, Guid? Login, long Preview, string Route, string State, string Language) DiagnosticStamp =>
        (_connectCycle, _sessions.Snapshot?.Generation, _previewGeneration, _sessions.Active.Route, _state, UiText.Language);

    private string DiagnosticState => _state switch
    {
        "ready" => Choose("已就绪", "Ready"), "error" => Choose("连接失败", "Failed"),
        "connecting" or "initializing" => Choose("连接中", "Connecting"), _ => Choose("未连接", "Disconnected")
    };

    private ConnectionReport QuickReport(JsonElement snapshot)
    {
        var facts = new DiagnosticFacts(_sessions.Active.Route, UiText.Language, _full.AppliedAudioMode ?? _settings.FullAudioMode,
            snapshot, null, null, null, null, _audioCheck) { Interactive = true };
        return new ConnectionDiagnosis(new([], default, new(null, null, null, null, null), new(), false, false, null), facts)
            .Build(runtimeOnly: true);
    }

    // The one-second Host tick compares cached indicators. No registry or service queries on the UI thread.
    private object DiagnosticIndicators => new { DiagnosticStamp, _connectionFailure, _recoveryCode, _gpuError, _gpu?.Active, _gpu?.Cpu,
        _pendingFullDisplay, _full.Display, _full.AudioRouter, _audioCheck, FrameBuffer, _refresh.State, Visible };

    private void UpdateDiagnosticStatus()
    {
        if (_exiting || _repairing || _comparison != null) return;
        if (!_ready && _alertCount > 0) SetDiagnosticCount(0);
        if (Full && _ready && _sessions.Snapshot?.Generation is Guid id && _audioGeneration != id)
        {
            _audioGeneration = id;
            _audioCheck = null;
            _ = ReadAudioAsync(id);
        }
        if (!_ready && _diagnosticPanel == null) { _lastIndicators = null; return; }
        var indicators = DiagnosticIndicators;
        if (indicators.Equals(_lastIndicators)) return;
        if (_diagnosticRead == null) _lastIndicators = indicators;
        if (_ready)
        {
            var report = QuickReport(JsonSerializer.SerializeToElement(Status(), Protocol.Json));
            SetDiagnosticCount(report.Issues.Count(i => i.Severity != "info"));
        }
        if (_diagnosticPanel != null && _diagnosticRead == null) _ = ScanDiagnosticsAsync();
    }

    private async Task ReadAudioAsync(Guid generation)
    {
        try
        {
            var audio = await Task.Run(() => DesktopAudioInstaller.Status(new WindowsAudioMachine(DesktopAudioInstaller.BuildDirectory)));
            if (_sessions.Snapshot?.Generation == generation) _audioCheck = audio;
        }
        catch (Exception) { /* The complete scan reports unavailable audio evidence. */ }
    }

    private async Task ScanDiagnosticsAsync()
    {
        if (_diagnosticPanel is not { } panel || _repairing) return;
        _diagnosticRead?.Cancel();
        using var read = _diagnosticRead = new();
        var token = read.Token;
        try
        {
            panel.Arrange(_ready);
            var runtime = JsonSerializer.SerializeToElement(Status(), Protocol.Json);
            var stamp = DiagnosticStamp;
            bool Current() => !token.IsCancellationRequested && !_exiting && _diagnosticPanel == panel && stamp == DiagnosticStamp;
            void Show(ConnectionReport report) => panel.Render(report, DiagnosticState, action =>
            {
                if (_repairing || _diagnosticPanel != panel) return;
                if (stamp != DiagnosticStamp) { _ = ScanDiagnosticsAsync(); return; }
                _ = RunRemediationAsync(action);
            });
            panel.Feedback(_receipt + "  " + Choose("正在检查本机…", "Checking this PC…"));
            Show(QuickReport(runtime));
            var (baseline, facts) = await Task.Run(() =>
            {
                var data = ConnectionDiagnostics.Collect(stamp.Route, stamp.Language, runtime, token);
                return (ConnectionDiagnostics.Check(Environment.ProcessId, token), data);
            }, token);
            if (!Current()) { if (!token.IsCancellationRequested) _lastIndicators = null; return; }
            if (Full) _audioCheck = facts.Audio;
            var fresh = JsonSerializer.SerializeToElement(Status(), Protocol.Json);
            if (!Current()) { if (!token.IsCancellationRequested) _lastIndicators = null; return; }
            var report = new ConnectionDiagnosis(baseline, facts with { Interactive = true, Runtime = fresh }).Build();
            Show(report);
            _lastIndicators = DiagnosticIndicators;
            if (_ready) SetDiagnosticCount(QuickReport(fresh).Issues.Count(i => i.Severity != "info"));
            panel.Feedback(_receipt.Length == 0 ? Choose("检查完成", "Check complete") : _receipt);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!token.IsCancellationRequested && !panel.IsDisposed)
                panel.Feedback(Choose("检查未完成，请重新检查。", "Check incomplete. Try again."));
        }
        finally
        {
            if (_diagnosticRead == read) _diagnosticRead = null;
        }
    }

    private async Task ExportDiagnosticsAsync()
    {
        if (_repairing || _diagnosticPanel is not { } panel) return;
        using var picker = new SaveFileDialog { Filter = "ZIP (*.zip)|*.zip", DefaultExt = "zip", AddExtension = true,
            FileName = $"AlongDesk-{DateTime.Now:yyyyMMdd-HHmmss}.zip", OverwritePrompt = false };
        if (picker.ShowDialog(this) != DialogResult.OK || panel.IsDisposed) return;
        var target = JsonSerializer.SerializeToElement(new { outputPath = picker.FileName });
        panel.Feedback(Choose("正在导出…", "Exporting…"));
        try
        {
            await Task.Run(() => DiagnosticBundle.Export(target, CancellationToken.None));
            if (!panel.IsDisposed) panel.Feedback(Choose("已导出脱敏诊断包。", "Sanitized ZIP saved."));
        }
        catch (Exception)
        {
            if (!panel.IsDisposed) panel.Feedback(Choose("导出失败，请选择可写入的新文件名。", "Export failed. Choose a new writable file name."));
        }
    }
}
