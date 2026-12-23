using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // No UI or input: a bounded fixture for cross-session process identity tests.
        if (args.Length == 1 && args[0] == "--lifetime-fixture") { Thread.Sleep(60000); return; }
        bool observeParent = args is [_, _, "--observe-parent"];
        if (args.Length is < 2 or > 3 || !uint.TryParse(args[1], out uint parent) ||
            (Process.GetCurrentProcess().SessionId == parent) != observeParent || !Directory.Exists(args[0])) return;
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        if (args.Length == 3 && args[2] == "--settings")
        {
            using var settings = new AlongDesk.SettingsForm(new());
            settings.ShowDialog();
            return;
        }
        Application.Run(new Probe(args[0], observeParent));
    }
}

internal sealed class Probe : Form
{
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    private readonly TextBox _text = new() { Name = "ProbeText", AccessibleName = "Probe text", Location = new(24, 42), Size = new(592, 68), Multiline = true, TabIndex = 0, ImeMode = ImeMode.Disable };
    private readonly CheckBox _enabled = new() { Location = new(24, 125), AutoSize = true, Text = "Enable output", TabIndex = 1 };
    private readonly Button _save = new() { Location = new(220, 118), Size = new(170, 40), Text = "Save result", TabIndex = 2 };
    private readonly Label _status = new() { Location = new(24, 365), Size = new(600, 62) };
    private readonly Pad _pad = new() { Name = "ProbePad", AccessibleName = "Drag pad", Location = new(24, 180), Size = new(592, 165), TabIndex = 3 };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 100 };
    private readonly ToolTip _tip = new() { InitialDelay = 250, AutoPopDelay = 10000 };
    private readonly string _directory;
    private int _saves;
    private int _menus;
    private string _lastKey = "";
    private Form? _occluder;
    private string? _lastState;
    private readonly TextBox _ime = new() { Name = "ProbeImeText", AccessibleName = "IME text", Location = new(24, 460), Size = new(580, 50), Multiline = true, ImeMode = ImeMode.On };
    private InputObservation? _inputObservation;
    private int _drops;
    private int _parentFrames;

    internal Probe(string directory, bool observeParent)
    {
        _directory = directory;
        Text = observeParent ? "沿用主会话输入法 - AlongDesk 实验" : "伴随桌面 - 输入验证";
        StartPosition = FormStartPosition.Manual;
        Location = new(90, 70);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new("Segoe UI", 11);
        ClientSize = new(650, 530);
        if (observeParent) _ime.ImeMode = ImeMode.NoControl;
        Controls.Add(_ime);
        Label dragSource = new() { Name = "ProbeDragSource", AccessibleName = "Drag source", Text = "Drag this text", BorderStyle = BorderStyle.FixedSingle, Location = new(24, 525), Size = new(170, 40) };
        Label dropTarget = new() { Name = "ProbeDropTarget", AccessibleName = "Drop target", Text = "Drop here", BorderStyle = BorderStyle.FixedSingle, Location = new(230, 525), Size = new(300, 40), AllowDrop = true };
        dragSource.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) dragSource.DoDragDrop("AlongDesk drag", DragDropEffects.Copy); };
        dropTarget.DragEnter += (_, e) => { if (e.Data?.GetDataPresent(DataFormats.Text) == true) e.Effect = DragDropEffects.Copy; };
        dropTarget.DragDrop += (_, e) => { if (e.Data?.GetData(DataFormats.Text)?.ToString() == "AlongDesk drag") { _drops++; dropTarget.Text = "Received: AlongDesk drag"; } };
        Controls.AddRange([dragSource, dropTarget]);
        Controls.AddRange([new Label { Location = new(24, 14), Text = "Text / 中文 / emoji", AutoSize = true }, _text, _enabled, _save, _pad, _status]);
        Controls.Add(new TextBox { Name = "ProbePassword", AccessibleName = "do-not-export-password-name",
            Text = "do-not-export-password-value", UseSystemPasswordChar = true, Location = new(400, 397), Size = new(190, 24) });
        _save.Click += (_, _) => { _saves++; WriteState(); };
        var menu = new ContextMenuStrip();
        menu.Items.Add("Count menu action", null, (_, _) => _menus++);
        var nested = new ToolStripMenuItem("Open submenu");
        nested.DropDownItems.Add("Count nested action", null, (_, _) => _menus += 10);
        menu.Items.Add(nested);
        _pad.ContextMenuStrip = menu;
        _tip.SetToolTip(_pad, "Base worker hover verification");
        var cover = new Button { Name = "ProbeOverlap", Text = "Overlap test", Location = new(410, 118), Size = new(170, 40) };
        cover.Click += (_, _) =>
        {
            if (_occluder is not null && !_occluder.IsDisposed) { _occluder.Activate(); return; }
            _occluder = new Form { Text = "Probe separate window", StartPosition = FormStartPosition.Manual,
                Location = new(400, 280), ClientSize = new(280, 150), TopMost = true, BackColor = Color.OrangeRed };
            _occluder.Controls.Add(new Label { Text = "Separate window: select explicitly", AutoSize = true, Location = new(15, 30) });
            _occluder.Show(this);
        };
        Controls.Add(cover);
        KeyPreview = true;
        KeyDown += (_, e) => _lastKey = e.KeyData.ToString();
        _timer.Tick += (_, _) =>
        {
            try
            {
                WriteState();
                if (observeParent && _parentFrames < 100 && File.Exists(Path.Combine(_directory, "capture-parent")))
                {
                    Rectangle bounds = SystemInformation.VirtualScreen;
                    using Bitmap frame = new(bounds.Width, bounds.Height);
                    using Graphics graphics = Graphics.FromImage(frame);
                    graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
                    frame.Save(Path.Combine(_directory, $"parent-{_parentFrames++:D3}.png"), System.Drawing.Imaging.ImageFormat.Png);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        };
        Shown += (_, _) =>
        {
            File.WriteAllText(Path.Combine(_directory, "ime-before.json"), JsonSerializer.Serialize(TextServicesProbe.Snapshot()));
            string? imeScope = Environment.GetEnvironmentVariable("ALONGDESK_TEST_MICROSOFT_IME");
            if (!observeParent && imeScope is ("1" or "session"))
                File.WriteAllText(Path.Combine(_directory, "ime-activation.json"), JsonSerializer.Serialize(new { scope = imeScope, hresult = $"0x{TextServicesProbe.UseMicrosoftPinyin(imeScope == "session"):X8}", active = TextServicesProbe.Snapshot() }));
            _inputObservation = new(this, _text, _ime, _pad);
            _timer.Start();
            if (observeParent)
            {
                _ime.Text = "parent editing sentinel";
                _ime.Focus();
                _ime.SelectionStart = _ime.Text.Length;
            }
            else _text.Focus();
            WriteState();
        };
        FormClosed += (_, _) => { _timer.Dispose(); _inputObservation?.Dispose(); };
    }

    private void WriteState()
    {
        int[] held = new[] { 1, 2, 4, 5, 6, 16, 17, 18, 91, 92 }.Where(k => GetAsyncKeyState(k) < 0).ToArray();
        string json = JsonSerializer.Serialize(new { processId = Environment.ProcessId,
            sessionId = Process.GetCurrentProcess().SessionId, text = _text.Text, enabled = _enabled.Checked,
            saves = _saves, menus = _menus, lastKey = _lastKey, wheel = _pad.Wheel, horizontalWheel = _pad.HorizontalWheel, down = _pad.Down, up = _pad.Up, moves = _pad.Moves,
            lastDown = _pad.LastDown.ToString(), lastUp = _pad.LastUp.ToString(),
            lastPoint = new { _pad.LastPoint.X, _pad.LastPoint.Y }, heldKeys = held,
            selectedText = _text.SelectedText, imeText = _ime.Text,
            foreground = Form.ActiveForm == this, cursor = new { Cursor.Position.X, Cursor.Position.Y },
            input = _inputObservation?.Snapshot(), inputProfile = TextServicesProbe.Snapshot(),
            drops = _drops,
            testEnvironment = Environment.GetEnvironmentVariable("ALONGDESK_TEST_VALUE") });
        _status.Text = $"Saved: {_saves}   Menu: {_menus}   Key: {_lastKey}   Wheel: {_pad.Wheel}\nDrag down/up/moves: {_pad.Down}/{_pad.Up}/{_pad.Moves}    Held: {string.Join(',', held)}";
        if (json == _lastState) return;
        File.WriteAllText(Path.Combine(_directory, "control-result.json.tmp"), json);
        File.Move(Path.Combine(_directory, "control-result.json.tmp"), Path.Combine(_directory, "control-result.json"), true);
        _lastState = json;
    }
}

internal sealed class Pad : Control
{
    internal int Wheel, HorizontalWheel, Down, Up, Moves;
    internal MouseButtons LastDown { get; private set; }
    internal MouseButtons LastUp { get; private set; }
    internal Point LastPoint { get; private set; }
    internal Pad() { SetStyle(ControlStyles.Selectable | ControlStyles.OptimizedDoubleBuffer, true); TabStop = true; BackColor = Color.AliceBlue; }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.DrawRectangle(Pens.SteelBlue, 0, 0, Width - 1, Height - 1);
        e.Graphics.DrawString("Scroll here; drag from left to right", Font, Brushes.Navy, 15, 15);
        if (Down > 0) e.Graphics.FillEllipse(Brushes.SteelBlue, LastPoint.X - 6, LastPoint.Y - 6, 12, 12);
    }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); Capture = true; Down++; LastDown = e.Button; LastPoint = e.Location; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); Capture = false; Up++; LastUp = e.Button; LastPoint = e.Location; Invalidate(); }
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (e.Button != MouseButtons.None) { Moves++; LastPoint = e.Location; Invalidate(); } }
    protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); Wheel += e.Delta; Invalidate(); }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x20E) HorizontalWheel += unchecked((short)((m.WParam.ToInt64() >> 16) & 0xFFFF));
        base.WndProc(ref m);
    }
}
