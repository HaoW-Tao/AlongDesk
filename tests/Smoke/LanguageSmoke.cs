using AlongDesk;

internal static class LanguageSmoke
{
    // Keep all forms on this STA. The async suite runner has no WinForms message pump.
    public static void Run(string? previewDirectory)
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            string original = UiText.Language;
            try
            {
                Application.EnableVisualStyles();
                foreach (string language in new[] { "zh-CN", "en" })
                {
                    UiText.Language = language;
                    CheckComparison();
                    CheckRecording(language, previewDirectory);
                    HostSettings settings = new("normal", true, 75, false, language, RedirectAudio: language == "zh-CN");
                    using SettingsForm form = new(settings);
                    // Render the real settings controls inside an off-screen, non-activating test window.
                    using PreviewHost preview = new() { ClientSize = form.Size };
                    form.TopLevel = false;
                    preview.Controls.Add(form);
                    form.Show();
                    preview.Show();
                    form.PerformLayout();
                    if (form.Settings != settings) throw new Exception("Settings form lost values: " + language);
                    ComboBox fbr = (ComboBox)form.Controls.Find("enableFrameBufferRedirection", true).Single();
                    if (fbr.Items.Count != 3 || fbr.SelectedIndex != 0) throw new Exception("Missing FBR defaults");
                    foreach (int choice in new[] { 1, 2, 0 })
                    {
                        fbr.SelectedIndex = choice;
                        bool? expected = choice == 0 ? null : choice == 1;
                        if (form.Settings != (settings with { EnableFrameBufferRedirection = expected }))
                            throw new Exception("FBR changed unrelated settings: " + language);
                    }
                    CheckBox gpu = (CheckBox)form.Controls.Find("gpuPreview", true).Single();
                    ComboBox rdpRate = (ComboBox)form.Controls.Find("rdpRefreshHz", true).Single();
                    ComboBox fullRate = (ComboBox)form.Controls.Find("fullRefreshHz", true).Single();
                    gpu.Checked = true;
                    ComboBox mode = (ComboBox)form.Controls.Find("gpuPreviewMode", true).Single();
                    for (int i = 0; i < HostSettings.PreviewModes.Length; i++)
                    {
                        mode.SelectedIndex = i;
                        if (form.Settings != (settings with { GpuPreview = true, GpuPreviewMode = HostSettings.PreviewModes[i] }))
                            throw new Exception("Preview mode changed unrelated settings: " + language);
                    }
                    mode.SelectedIndex = 0;
                    rdpRate.SelectedItem = "480";
                    fullRate.SelectedIndex = 0;
                    ((NumericUpDown)form.Controls.Find("customFullHz", true).Single()).Value = 173;
                    if (form.Settings != (settings with { GpuPreview = true, RdpRefreshHz = 480, FullRefreshHz = 173 }))
                        throw new Exception("Refresh preset or custom rate did not roundtrip");
                    rdpRate.SelectedIndex = 0;
                    ((NumericUpDown)form.Controls.Find("customRdpHz", true).Single()).Value = 137;
                    if (form.Settings.RdpRefreshHz != 137) throw new Exception("Custom RDP rate did not roundtrip");
                    gpu.Checked = false;
                    rdpRate.SelectedIndex = 1;
                    fullRate.Text = settings.FullRefreshHz.ToString();
                    CheckBox audio = (CheckBox)form.Controls.Find("redirectAudio", true).Single();
                    audio.Checked = !settings.RedirectAudio;
                    if (form.Settings != (settings with { RedirectAudio = !settings.RedirectAudio }))
                        throw new Exception("Audio toggle changed unrelated settings: " + language);
                    audio.Checked = settings.RedirectAudio;
                    if (!form.Text.StartsWith(UiText.AppName)) throw new Exception("Wrong localized title");
                    ComboBox selector = (ComboBox)form.Controls.Find("language", true).Single();
                    if (selector.Items.Count != 2) throw new Exception("Unexpected UI language count");
                    selector.SelectedIndex = language == "en" ? 0 : 1;
                    if (form.Settings.Language == language) throw new Exception("Language selection did not change");
                    if (UiText.Language != language) throw new Exception("Unsaved language changed active UI");
                    if (form.Text != (language == "en" ? "伴随桌面设置" : "AlongDesk settings"))
                        throw new Exception("Language preview did not translate current settings dialog");
                    selector.SelectedIndex = language == "en" ? 1 : 0;
                    ComboBox resolution = (ComboBox)form.Controls.Find("resolution", true).Single();
                    NumericUpDown width = (NumericUpDown)form.Controls.Find("desktopWidth", true).Single();
                    NumericUpDown height = (NumericUpDown)form.Controls.Find("desktopHeight", true).Single();
                    if (!resolution.Items.Contains("7680 × 4320")) throw new Exception("Missing 8K preset");
                    resolution.SelectedIndex = 2;
                    if (form.Settings != (settings with { DesktopWidth = 1600, DesktopHeight = 900 }))
                        throw new Exception("Preset did not apply dimensions or changed unrelated settings");
                    width.Value = 1680; height.Value = 1050;
                    if (resolution.SelectedIndex != 0 || form.Settings.DesktopWidth != 1680 || form.Settings.DesktopHeight != 1050)
                        throw new Exception("Custom dimensions did not roundtrip");
                    width.Value = settings.DesktopWidth; height.Value = settings.DesktopHeight;
                    if (form.Settings != settings) throw new Exception("Resolution edit lost unrelated settings");
                    if (previewDirectory is not null)
                    {
                        Directory.CreateDirectory(previewDirectory);
                        using Bitmap bitmap = new(form.Width, form.Height);
                        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                        bitmap.Save(Path.Combine(previewDirectory, "settings-" + language + ".png"));
                    }
                }
            }
            catch (Exception error) { failure = error; }
            finally { UiText.Language = original; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(15))) throw new Exception("Settings UI smoke timed out");
        if (failure is not null) throw new Exception("Settings UI smoke failed", failure);
    }

    private static void CheckRecording(string language, string? previewDirectory)
    {
        RecordingOptions? request = null;
        using var panel = new RecordingPanel(() => throw new Exception("Unexpected refresh"),
            options => Task.FromResult<object?>(request = options), () => throw new Exception("Unexpected stop"),
            () => System.Text.Json.JsonSerializer.SerializeToElement(new { active = false, current = (object?)null,
                last = (object?)null, error = (string?)null }));
        using PreviewHost preview = new() { ClientSize = new Size(900, 450) };
        panel.TopLevel = false;
        preview.Controls.Add(panel);
        panel.Show();
        preview.Show();
        panel.PerformLayout();
        var body = panel.Controls.OfType<TableLayoutPanel>().Single();
        if (!panel.ClientRectangle.Contains(body.Bounds)) throw new Exception("Recording controls clipped");
        var start = body.Controls.OfType<FlowLayoutPanel>().SelectMany(row => row.Controls.OfType<Button>())
            .Single(b => b.Text == (language == "en" ? "Start recording" : "开始录制"));
        start.PerformClick();
        if (request is not { Target: "desktop", Fps: 60, MaxHeight: 0, CaptureCursor: true })
            throw new Exception("Incorrect recording panel defaults");
        if (previewDirectory == null) return;
        Directory.CreateDirectory(previewDirectory);
        using Bitmap image = new(panel.Width, panel.Height);
        panel.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
        image.Save(Path.Combine(previewDirectory, "recording-" + language + ".png"));
    }

    private static void CheckComparison()
    {
        static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
        }
        PreviewScore[] results = [new("rdp", null, 60, 3, 5), new("wgc", null, 144, 7, 11),
            new("dxgi", null, 144, 5, 8), new("dxgiSync", "fallback", 240, 1, 2), new("eco", null, 30, 2, 5)];
        Comparison comparison = new(240, 250, 4, new("verified", true, true, false), 1920, 1080, 640, 360, results);
        using var initial = new ComparisonForm(null);
        Check(initial.Rate == 144, "Default benchmark rate");
        using var form = new ComparisonForm(comparison);
        Check(form.Rate == 240 && form.SelectedMode == null, "Retest rate and no preselection");
        var rows = form.Controls.OfType<TableLayoutPanel>().Single().Controls.OfType<ListView>().Single().Items;
        Check(rows.Count == 5 && rows[0].Tag as string == "rdp" && rows[4].Tag as string == "eco", "Lower FPS modes selectable");
        Check(rows[1].SubItems[1].Text.EndsWith('↑') && rows[2].SubItems[1].Text.EndsWith('↑'), "Mark all FPS ties");
        Check(rows[0].SubItems[3].Text.EndsWith('↓') && rows[4].SubItems[3].Text.EndsWith('↓'), "Mark all latency ties");
    }

    private sealed class PreviewHost : Form
    {
        protected override bool ShowWithoutActivation => true;
        public PreviewHost()
        {
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-20000, -20000);
        }
    }
}
