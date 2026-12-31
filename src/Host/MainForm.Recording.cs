using System.Text.Json;

namespace AlongDesk;

internal sealed partial class MainForm
{
    private readonly ToolStripButton _recordButton = new();
    private RecordingPanel? _recordPanel;
    private RecordingSession? _recording;
    private Task<object?>? _recordingFinished;
    private JsonElement? _lastRecording;
    private string? _recordingError;

    private Task<object?> RecordingSourcesAsync(CancellationToken token)
    {
        RequireReady();
        return new RecordingSession(Target(), ManagedWorkerPath()).RunAsync(null, token);
    }

    private Task<object?> StartRecordingAsync(RecordingOptions options)
    {
        RequireReady();
        if (_endingSession || _exiting) throw SessionCoordinator.Changed();
        if (_recording != null) throw new ApiException("recording_active", "A recording is already active.");
        var take = new RecordingSession(Target(), ManagedWorkerPath());
        _recording = take;
        _recordingError = null;
        _recordingFinished = MonitorRecordingAsync(take, options);
        UpdateRecordButton();
        return take.Ready;
    }

    private async Task<object?> MonitorRecordingAsync(RecordingSession take, RecordingOptions options)
    {
        Exception? failure = null;
        try
        {
            using var dispatch = new RecordingDispatch(take.Ticket, _rdpInput, _viewerInput,
                () => _rdp is { Enabled: true, Visible: true });
            object? result = await take.RunAsync(options);
            _lastRecording = take.Current;
            return result;
        }
        catch (Exception error)
        {
            failure = error;
            _recordingError = error.Message;
            AddEvent("recording.failed", new { code = Protocol.ErrorCode(error), message = error.Message });
            return null;
        }
        finally
        {
            _recording = null;
            take.Finish(failure);
            UpdateRecordButton();
        }
    }

    private object RecordingStatus() => new
    {
        active = _recording != null, current = _recording == null ? (JsonElement?)null :
            _recording.Current ?? JsonSerializer.SerializeToElement(new { status = "starting" }),
        last = _lastRecording, error = _recordingError
    };

    private async Task<object?> StopRecordingAsync()
    {
        if (_recording == null) throw new ApiException("recording_inactive", "No active recording.");
        _recording.Stop();
        return await _recordingFinished! ?? throw new ApiException("recording_failed", _recordingError!);
    }

    private Task FinishRecordingAsync()
    {
        if (_recording == null) return Task.CompletedTask;
        _recording.Stop();
        return _recordingFinished!;
    }

    private async Task<object?> DisconnectAndStatusAsync()
    {
        if (_recording != null)
        {
            _endingSession = true;
            try { await FinishRecordingAsync(); }
            finally { _endingSession = false; }
        }
        Disconnect();
        return Status();
    }

    private void UpdateRecordButton()
    {
        _recordButton.Text = _recording != null ? UiText.Choose("● 录制中", "● Recording") : UiText.Choose("录制", "Record");
        _recordButton.ForeColor = _recording != null ? Color.Firebrick : SystemColors.ControlText;
    }

    private void ShowRecordingPanel()
    {
        if (_recordPanel is { IsDisposed: false }) { _recordPanel.Activate(); return; }
        _recordPanel = new RecordingPanel(() => RecordingSourcesAsync(default), StartRecordingAsync, StopRecordingAsync,
            () => JsonSerializer.SerializeToElement(RecordingStatus(), Protocol.Json));
        _recordPanel.Show(this);
    }
}
