using AlongDesk;

internal static class LanguageSmoke
{
    // Only SettingsForm is constructed. No MainForm, RDP, host pipe or desktop input.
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
                    if (resolution.Items.Count != 6) throw new Exception("Missing resolution presets");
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
