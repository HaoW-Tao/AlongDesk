using System.Diagnostics;
using System.Text.Json;
using static AlongDesk.UiText;

namespace AlongDesk;

internal sealed class RecordingPanel : Form
{
    private sealed record Source(string Id, string Caption)
    {
        public override string ToString() => Caption;
    }

    private readonly ComboBox _source = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly ComboBox _fps = new() { Width = 86, DropDownStyle = ComboBoxStyle.DropDown };
    private readonly ComboBox _height = new() { Width = 108, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly CheckBox _cursor = new() { Checked = true, AutoSize = true, Text = Choose("录入鼠标指针", "Capture Cursor") };
    private readonly TextBox _folder = new() { Text = RecordingOptions.DefaultDirectory, Dock = DockStyle.Fill };
    private readonly TextBox _note = new() { Dock = DockStyle.Fill };
    private readonly Label _status = new() { AutoSize = true, Font = new Font(SystemFonts.MessageBoxFont!, FontStyle.Bold) };
    private readonly Label _stats = new() { AutoSize = true };
    private readonly Button _start = ActionButton("开始录制", "Start recording");
    private readonly Button _stop = ActionButton("停止录制", "Stop recording");
    private readonly Button _review = ActionButton("回看上次录制", "Review last recording");
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 250 };
    private readonly Func<JsonElement> _read;
    private readonly TableLayoutPanel _options = new() { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3 };
    private string? _reviewPath, _activeDirectory;

    private static Button ActionButton(string zh, string en) => new()
    {
        Text = Choose(zh, en), AutoSize = true, Padding = new(6, 2, 6, 2), UseVisualStyleBackColor = true
    };
    private static FlowLayoutPanel Row(params Control[] controls)
    {
        FlowLayoutPanel line = new() { AutoSize = true, WrapContents = false, Dock = DockStyle.Top, Margin = Padding.Empty };
        line.Controls.AddRange(controls);
        return line;
    }

    public RecordingPanel(Func<Task<object?>> sources, Func<RecordingOptions, Task<object?>> start,
        Func<Task<object?>> stop, Func<JsonElement> read)
    {
        _read = read;
        Text = Choose("伴随桌面 · 录制", "AlongDesk · Record");
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        Padding = new(16);
        var refresh = ActionButton("刷新窗口", "Refresh Windows");
        var browse = ActionButton("选择目录…", "Browse…");
        var open = ActionButton("打开目录", "Open folder");
        var desktop = new Source("desktop", Choose("伴随桌面整屏", "Entire companion desktop"));
        _source.Items.Add(desktop);
        _source.SelectedIndex = 0;
        _source.DropDownWidth = 660;
        _fps.Items.AddRange(["15", "24", "30", "60", "120"]);
        _fps.Text = "60";
        _height.Items.AddRange([Choose("原始尺寸", "Original"), "1080p", "720p"]);
        _height.SelectedIndex = 0;

        _options.ColumnStyles.Add(new(SizeType.AutoSize));
        _options.ColumnStyles.Add(new(SizeType.Percent, 100));
        _options.ColumnStyles.Add(new(SizeType.AutoSize));
        static Label Caption(string zh, string en) => new() { Text = Choose(zh, en), Anchor = AnchorStyles.Left, AutoSize = true, Margin = new(3, 8, 8, 8) };
        void Field(int row, Label label, Control value, Control? button = null)
        {
            _options.Controls.Add(label, 0, row);
            _options.Controls.Add(value, 1, row);
            value.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            if (button != null) _options.Controls.Add(button, 2, row);
            else _options.SetColumnSpan(value, 2);
        }
        Field(0, Caption("录制范围", "Source"), _source, refresh);
        Field(1, Caption("帧率", "FPS"), Row(_fps, Caption("高度上限", "Max height"), _height, _cursor));
        Field(2, Caption("备注", "Note"), _note);
        Field(3, Caption("输出目录", "Save to"), _folder, browse);
        var body = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(580, 0), Location = new Point(Padding.Left, Padding.Top) };
        body.ColumnStyles.Add(new(SizeType.Percent, 100));
        body.Controls.Add(Row(_status, _stats));
        body.Controls.Add(_options);
        body.Controls.Add(Row(_start, _stop, open, _review));
        Controls.Add(body);

        refresh.Click += async (_, _) => await RunAsync(refresh, async () =>
        {
            var result = (JsonElement)(await sources())!;
            if (IsDisposed) return;
            string? previous = (_source.SelectedItem as Source)?.Id;
            _source.Items.Clear();
            _source.Items.Add(desktop);
            foreach (var w in result.GetProperty("windows").EnumerateArray())
            {
                var rect = w.GetProperty("bounds");
                var name = Path.GetFileName(w.GetProperty("executable").GetString());
                _source.Items.Add(new Source(w.GetProperty("windowId").GetString()!,
                    $"{w.GetProperty("title")}  ·  {name}  ·  {rect.GetProperty("width")} × {rect.GetProperty("height")}"));
            }
            _source.SelectedItem = _source.Items.Cast<Source>().FirstOrDefault(x => x.Id == previous) ?? desktop;
        });
        browse.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { InitialDirectory = _folder.Text };
            if (dialog.ShowDialog(this) == DialogResult.OK) _folder.Text = dialog.SelectedPath;
        };
        open.Click += async (_, _) => await RunAsync(open, () =>
        {
            var path = _activeDirectory ?? _folder.Text;
            Directory.CreateDirectory(path);
            return OpenAsync(path);
        });
        _review.Click += async (_, _) => await RunAsync(_review, () => OpenAsync(_reviewPath!));
        _start.Click += async (_, _) => await RunAsync(_start, () =>
        {
            if (!int.TryParse(_fps.Text, out int fps) || fps is < 1 or > 240)
                throw new ArgumentException(Choose("帧率须为 1 至 240 的整数。", "Enter a whole frame rate from 1 to 240."));
            return start(new(((Source)_source.SelectedItem!).Id, fps, _height.SelectedIndex switch { 1 => 1080, 2 => 720, _ => 0 },
                _cursor.Checked, Path.GetFullPath(_folder.Text), _note.Text));
        });
        _stop.Click += async (_, _) => await RunAsync(_stop, stop);
        _timer.Tick += (_, _) => RefreshState();
        RefreshState();
        _timer.Start();
    }

    private static Task OpenAsync(string path)
    {
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        return Task.CompletedTask;
    }

    private async Task RunAsync(Button button, Func<Task> action)
    {
        button.Enabled = false;
        try { await action(); }
        catch (Exception error) { if (!IsDisposed) MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        finally { if (!IsDisposed) { button.Enabled = true; RefreshState(); } }
    }

    private void RefreshState()
    {
        var data = _read();
        bool active = data.GetProperty("active").GetBoolean();
        var last = data.GetProperty("last");
        var take = active ? data.GetProperty("current") : last;
        string? state = take.ValueKind == JsonValueKind.Object ? take.GetProperty("status").GetString() : null;
        _options.Enabled = _start.Enabled = !active;
        _stop.Enabled = active && state != "finalizing";
        _status.ForeColor = active ? Color.Firebrick : SystemColors.ControlText;
        _status.Text = data.GetProperty("error").GetString() ?? state switch
        {
            "starting" => Choose("正在准备", "Starting"),
            "recording" => Choose("● 录制中", "● Recording"),
            "finalizing" => Choose("正在保存", "Saving"),
            "completed" => Choose("已完成", "Completed"),
            _ => Choose("未录制", "Idle")
        };
        _stats.Text = state != null && take.TryGetProperty("durationSeconds", out var seconds)
            ? $"{TimeSpan.FromSeconds(seconds.GetDouble()):hh\\:mm\\:ss}    {take.GetProperty("frames")} {Choose("帧", "frames")}    {take.GetProperty("events")} {Choose("个事件", "events")}"
            : "";
        _activeDirectory = active && take.TryGetProperty("directory", out var directory) ? directory.GetString() : null;
        _reviewPath = last.ValueKind == JsonValueKind.Object && last.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Object
            && files.TryGetProperty("review.html", out var page) ? page.GetString() : null;
        _review.Enabled = _reviewPath != null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }
}
