using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace AlongDesk;

internal sealed partial class MainForm
{
    private readonly ToolStripButton _compareButton = new();
    private CancellationTokenSource? _comparison;
    private string? _trialMode;
    private bool EffectiveViewOnly => _settings.ViewOnly || _comparison != null;
    private static readonly string[] AllModes = ["rdp", .. HostSettings.PreviewModes];

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint state);

    private async Task<object?> CompareFromApiAsync(JsonElement p, CancellationToken token)
    {
        string[] modes = p.TryGetProperty("modes", out var list) ? list.Deserialize<string[]>() ?? [] : AllModes;
        try { return await CompareAsync(p.Int("fps") ?? 144, modes, token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && _stoppedByUser)
        {
            throw new ApiException("operation_cancelled", "Viewer benchmark stopped.");
        }
    }

    private async Task<Comparison> CompareAsync(int fps, string[] modes, CancellationToken token)
    {
        RequireReady();
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "AlongDesk.Preview.dll")))
            throw new ApiException("benchmark_unavailable", UiText.Choose("此版本未包含画面对比组件。", "This build lacks the preview benchmark module."));
        if (fps is not (60 or 120 or 144 or 240) || modes.Length == 0 ||
            modes.Distinct().Count() != modes.Length || modes.Except(AllModes).Any())
            throw new ArgumentException("Use 60/120/144/240 fps and distinct modes: rdp, wgc, dxgi, dxgiSync, eco.");
        if (_comparison != null || _manualTakeoverActive || _worker.Current != null || _computers.State != null)
            throw new ApiException("benchmark_busy", UiText.Choose("请先结束接管、自动化或当前测试。", "End takeover, automation or the current test first."));
        if (!Visible || WindowState == FormWindowState.Minimized || _viewerCrop.HasValue || !_smartSizing ||
            _viewerMode == "ghost" || Opacity < .99)
            throw new ApiException("viewer_required", UiText.Choose("请打开无裁切、不透明且启用智能缩放的普通窗口或画中画。",
                "Show an opaque normal or PiP viewer without cropping and enable smart sizing."));
        uint child = _childSessionId!.Value;
        Size desktop = new(_actualWidth ?? _width, _actualHeight ?? _height);
        var handle = _viewport.Handle;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        token = limit.Token;
        _comparison = limit;
        _stoppedByUser = false;
        // All continuations return to the Host UI thread. Release the display request there too.
        uint previousPower = SetThreadExecutionState(0x80000002);
        try
        {
            _trialMode = "rdp";
            StopGpu();
            UpdateButtons();
            var size = _viewport.ClientSize;
            string channel = Guid.NewGuid().ToString("N");
            using var pipe = PipeApiServer.CreateSameUserPipe("AlongDesk-Preview-" + channel);
            string worker = ManagedWorkerPath();
            ChildSessionProcessLauncher.Launch(Target(), worker, $"--rdp-preview {_parentSessionId} {child} {channel}",
                Path.GetDirectoryName(worker)!);
            using var startup = CancellationTokenSource.CreateLinkedTokenSource(token);
            startup.CancelAfter(TimeSpan.FromSeconds(8));
            await pipe.WaitForConnectionAsync(startup.Token);
            if (!PipeApiServer.GetNamedPipeClientSessionId(pipe.SafePipeHandle, out uint session) || session != child)
                throw new InvalidOperationException("Unexpected benchmark session.");
            byte[] request = new byte[9];
            BitConverter.TryWriteBytes(request, (long)fps);
            request[8] = 2;
            await pipe.WriteAsync(request, startup.Token);
            var info = new byte[4];
            await pipe.ReadExactlyAsync(info, startup.Token);
            int hz = BitConverter.ToInt32(info);
            List<FrameSample> samples = [];
            foreach (string mode in modes)
            {
                token.ThrowIfCancellationRequested();
                _trialMode = mode;
                StopGpu();
                SyncGpu();
                UpdateButtons();
                var sample = new FrameSample(mode);
                samples.Add(sample);
                for (int i = 0; i < 80 && _gpu is { Active: false }; i++) await Task.Delay(75, token);
                await Task.Delay(800, token);
                bool Matches() => mode == "rdp" ? _gpu == null : _gpu?.Active == true && _gpu.Mode == mode;
                if (!Matches()) { sample.Error = _gpuError ?? "unavailable"; continue; }
                if (_viewport.ClientSize != size) throw new ApiException("viewer_changed", "Viewer size changed.");
                await Task.Run(() => sample.Read(handle, desktop, token), token);
                if (!Matches()) sample.Error = "fallback";
            }
            await pipe.WriteAsync(new byte[] { 1 }, token);
            byte[] header = new byte[8];
            await pipe.ReadExactlyAsync(header, token);
            Marshal.ThrowExceptionForHR(BitConverter.ToInt32(header));
            int count = BitConverter.ToInt32(header, 4);
            if (count < 1 || count > 65 * fps) throw new InvalidDataException("Invalid frame count.");
            byte[] data = new byte[count * sizeof(double)];
            await pipe.ReadExactlyAsync(data, token);
            double[] source = new double[count];
            Buffer.BlockCopy(data, 0, source, 0, data.Length);
            var scores = samples.Select(s => s.Score(source)).ToArray();
            return new(fps, hz, _refresh.Requested, FrameBuffer, desktop.Width, desktop.Height, size.Width, size.Height,
                scores);
        }
        finally
        {
            if (previousPower != 0) SetThreadExecutionState(previousPower | 0x80000000);
            _trialMode = null;
            _comparison = null;
            if (!IsDisposed && !_exiting)
            {
                StopGpu();
                SyncGpu();
                UpdateButtons();
            }
        }
    }

    private bool _stoppedByUser;
    private void StopComparison()
    {
        if (_comparison == null) return;
        _stoppedByUser = true;
        _comparison.Cancel();
    }

    private async Task CompareFromToolbarAsync()
    {
        if (_comparison != null) { StopComparison(); return; }
        Comparison? result = null;
        while (Visible && _ready)
        {
            using var dialog = new ComparisonForm(result);
            switch (dialog.ShowDialog(this))
            {
                case DialogResult.Retry:
                    result = await CompareAsync(dialog.Rate, AllModes, CancellationToken.None);
                    break;
                case DialogResult.OK when dialog.SelectedMode is string mode:
                    ApplySettings(_settings with {
                        GpuPreview = mode != "rdp", GpuPreviewMode = mode == "rdp" ? _settings.GpuPreviewMode : mode,
                        ViewOnly = mode == "eco" || _settings.ViewOnly
                    });
                    return;
                default: return;
            }
        }
    }
}
