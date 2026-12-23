using System.Text.Json;

namespace AlongDesk;

internal sealed record HostSettings(string StartupPolicy = "normal", bool ViewOnly = false,
    int ConnectTimeoutSeconds = 60, bool RedirectClipboard = false, string Language = "zh-CN",
    bool RedirectAudio = false, int DesktopWidth = 1920, int DesktopHeight = 1080, bool SmartSizing = true,
    string InputMethodPolicy = "preserve", string DefaultViewerMode = "normal", int GhostOpacityPercent = 78,
    bool EnableTakeoverHotkey = false, string TakeoverHotkey = "Ctrl+Shift+Space",
    bool AllowUnrestrictedWorker = true, bool EnableFrameStream = true, bool AllowProfileIsolation = true,
    bool EnableFlightRecorder = false, int FlightRecorderCapacity = 32, bool EnableAudioTap = false,
    bool EnableOnDemandLaunch = true, bool? EnableFrameBufferRedirection = null,
    bool GpuPreview = false, int RdpFrameIntervalMs = 0, string GpuPreviewMode = "wgc",
    string SessionRoute = "rdp", int FullRefreshHz = 144, string FullCaptureMode = "auto",
    string FullAudioMode = "relay", bool FullKeepAudio = false, bool FullRecoverAudioOnExit = true)
{
    public static readonly int[] FullRates = [60, 120, 144, 240, 333];
    public static readonly string[] FullModes = ["auto", "dxgi", "dxgiSync", "wgc"];
    public static readonly string[] PreviewModes = ["wgc", "dxgi", "dxgiSync", "eco"];
    public static readonly int[] Intervals = [0, 15, 8, 4, 3];
    public static bool Portable => Environment.GetCommandLineArgs().Any(arg => arg is "--portable" or "--preview-test");
    public bool? FrameBufferPreference(JsonElement patch)
    {
        if (!patch.TryGetProperty("enableFrameBufferRedirection", out JsonElement value))
            return EnableFrameBufferRedirection;
        return value.ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.True or JsonValueKind.False => value.GetBoolean(),
            _ => throw new ArgumentException("enableFrameBufferRedirection must be true, false or null.")
        };
    }

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AlongDesk", Portable ? "rdp-lab.json" : "settings.json");

    public void Validate()
    {
        UiText.ValidateLanguage(Language);
        if (SessionRoute is not ("rdp" or "full") || !FullRates.Contains(FullRefreshHz) ||
            !FullModes.Contains(FullCaptureMode) || FullAudioMode is not ("relay" or "native"))
            throw new ArgumentException(UiText.Choose("会话路线或 Full 参数无效。", "Invalid route or Full settings."));
        if (!PreviewModes.Contains(GpuPreviewMode))
            throw new ArgumentException("gpuPreviewMode must be wgc, dxgi, dxgiSync or eco.");
        if (!Intervals.Contains(RdpFrameIntervalMs))
            throw new ArgumentException("rdpFrameIntervalMs must be 0, 15, 8, 4 or 3.");
        HostOptions.ValidateSize(DesktopWidth, DesktopHeight);
        if (StartupPolicy is not ("normal" or "suppress"))
            throw new ArgumentException(UiText.Choose("startupPolicy 只能是 normal 或 suppress。", "startupPolicy must be normal or suppress."));
        if (ConnectTimeoutSeconds is < 5 or > 300)
            throw new ArgumentException(UiText.Choose("连接等待时间范围为 5～300 秒。", "The connection reminder must be between 5 and 300 seconds."));
        if (string.IsNullOrWhiteSpace(InputMethodPolicy) || InputMethodPolicy.Length > 128)
            throw new ArgumentException("inputMethodPolicy must be preserve, plainLayout, or a valid input method ID.");
        if (DefaultViewerMode is not ("normal" or "pip" or "ghost"))
            throw new ArgumentException("defaultViewerMode must be normal, pip, or ghost.");
        if (GhostOpacityPercent is < 20 or > 100)
            throw new ArgumentException("ghostOpacityPercent must be between 20 and 100.");
        if (TakeoverHotkey is not ("Ctrl+Shift+Space" or "Ctrl+Alt+Space" or "Ctrl+Shift+F12"))
            throw new ArgumentException("takeoverHotkey must be Ctrl+Shift+Space, Ctrl+Alt+Space, or Ctrl+Shift+F12.");
        if (FlightRecorderCapacity is < 8 or > 128)
            throw new ArgumentException("flightRecorderCapacity must be between 8 and 128.");
    }

    public static HostSettings Load(string path)
    {
        if (!File.Exists(path)) return new();
        HostSettings settings = JsonSerializer.Deserialize<HostSettings>(File.ReadAllText(path), Protocol.Json)
            ?? throw new ArgumentException(UiText.Choose("设置文件为空。", "The settings file contains no settings."));
        settings.Validate();
        return settings;
    }

    public void Save(string path)
    {
        Validate();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, Protocol.Json));
        File.Move(temporary, path, overwrite: true);
    }
}
