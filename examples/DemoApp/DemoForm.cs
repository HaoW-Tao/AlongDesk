namespace AlongDesk.Examples;

internal class DemoForm : Form
{
    public DemoForm()
    {
        Text = "AlongDesk · UIA example";
        ClientSize = new(480, 280);
        Font = new("Segoe UI", 11);
        TextBox input = new() { Name = "InputText", AccessibleName = "Input", Bounds = new(20, 20, 430, 30) };
        CheckBox enabled = new() { Name = "EnableOutput", Text = "Enable output", Bounds = new(20, 65, 200, 30) };
        ListBox choice = new() { Name = "Choice", Bounds = new(20, 105, 200, 70) };
        choice.Items.AddRange(["One", "Two"]);
        Button submit = new() { Name = "Submit", Text = "Submit", Bounds = new(250, 105, 180, 40) };
        Label result = new() { Name = "Result", Text = "Waiting for automation", Bounds = new(20, 200, 440, 55) };
        submit.Click += (_, _) => result.Text = enabled.Checked
            ? $"Submitted: {input.Text} / {choice.SelectedItem}" : "Enable output first";
        Controls.AddRange([input, enabled, choice, submit, result]);
    }
}

// The painted action has no separate UIA control.
internal sealed class VisualDemoForm(bool launcher, string runId) : Form
{
    private bool _clicked, _pressed;
    private Rectangle ButtonBounds => new(ClientSize.Width / 2 - 100, ClientSize.Height / 2 - 30, 200, 60);

    protected override void OnLoad(EventArgs e)
    {
        ClientSize = new(440, 240);
        Text = $"AlongDesk {(launcher ? "launcher" : "target")} {runId}";
        BackColor = Color.FromArgb(25, 36, 49);
        KeyPreview = true;
        base.OnLoad(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.FillRectangle(_clicked ? Brushes.SeaGreen : Brushes.SteelBlue, ButtonBounds);
        TextRenderer.DrawText(e.Graphics, launcher ? "Launch target" : _clicked ? "Click received" : "Click here",
            Font, ButtonBounds, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        if (!launcher)
            TextRenderer.DrawText(e.Graphics, _pressed ? "A received" : "Press A", Font,
                new Rectangle(0, 32, ClientSize.Width, 28), Color.White, TextFormatFlags.HorizontalCenter);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || !ButtonBounds.Contains(e.Location) || _clicked) return;
        _clicked = true;
        if (launcher)
        {
            using var target = System.Diagnostics.Process.Start(Application.ExecutablePath, $"--target {runId}");
        }
        UpdateResult();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (launcher || e.KeyCode != Keys.A) return;
        _pressed = true;
        UpdateResult();
    }

    private void UpdateResult()
    {
        if (!launcher && _clicked && _pressed) Text = $"AlongDesk target {runId} verified";
        Invalidate();
    }
}
