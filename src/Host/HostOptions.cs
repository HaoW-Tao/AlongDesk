using System.Drawing;

namespace AlongDesk;

internal sealed record HostOptions(bool Connect, bool Hidden, bool? SuppressStartup, int? Width, int? Height,
    bool? ViewOnly, int? ConnectTimeoutSeconds, string? Language = null, bool? RedirectAudio = null,
    bool AllowIsolatedDesktop = false, bool RelaunchGuard = false, bool PreviewTest = false,
    string? Route = null, int? FullHz = null, string? Capture = null, bool KeepAudio = false,
    bool NativeAudio = false, bool SkipRecovery = false)
{
    public static HostOptions Parse(string[] arguments)
    {
        bool connect = false, hidden = false, allowIsolated = false, relaunchGuard = false, onDemand = false, previewTest = false;
        bool? suppress = null, viewOnly = null, redirectAudio = null;
        int? connectTimeout = null;
        string? language = null, route = null, capture = null;
        int? hz = null;
        bool keep = false, native = false, skip = false;
        int? width = null, height = null;
        for (int i = 0; i < arguments.Length; i++)
        {
            string Next() => ++i < arguments.Length ? arguments[i] : throw new ArgumentException(UiText.Choose("参数缺少值。", "Missing argument value."));
            switch (arguments[i])
            {
                case "--full": route = "full"; break;
                case "--route": route = Next(); break;
                case "--full-hz": hz = int.Parse(Next()); break;
                case "--full-capture": capture = Next(); break;
                case "--keep-full-audio": keep = true; break;
                case "--native-main-audio": native = true; break;
                case "--skip-audio-check": skip = true; break;
                case "--connect": connect = true; break;
                case "--portable": break;
                case "--preview-test": previewTest = true; break;
                case "--hidden": hidden = true; break;
                case "--suppress-startup": suppress = true; break;
                case "--normal-startup": suppress = false; break;
                case "--view-only": viewOnly = true; break;
                case "--interactive": viewOnly = false; break;
                case "--audio": redirectAudio = true; break;
                case "--no-audio": redirectAudio = false; break;
                case "--allow-isolated-desktop": allowIsolated = true; break;
                case "--relaunch-guard": relaunchGuard = true; break;
                case "--on-demand": onDemand = true; break;
                case "--connect-timeout": connectTimeout = int.Parse(Next()); break;
                case "--width": width = int.Parse(Next()); break;
                case "--height": height = int.Parse(Next()); break;
                case "--language": language = Next(); UiText.ValidateLanguage(language); break;
                case "--help": break;
                default: throw new ArgumentException(UiText.Choose($"未知参数：{arguments[i]}", $"Unknown argument: {arguments[i]}"));
            }
        }
        if (onDemand && InteractiveDesktopLauncher.ConsumeOnDemandOptions() is { } demand)
        {
            route ??= demand.Route;
            connect = connect || demand.Connect;
            hidden = hidden || demand.Hidden;
            viewOnly ??= demand.ViewOnly;
            suppress ??= demand.SuppressStartup;
            width ??= demand.Width;
            height ??= demand.Height;
        }
        if (route is not (null or "rdp" or "full") || hz.HasValue && !HostSettings.FullRates.Contains(hz.Value) ||
            capture != null && !HostSettings.FullModes.Contains(capture)) throw new ArgumentException("Invalid route or Full settings.");
        ValidateSize(width ?? 1920, height ?? 1080);
        if (connectTimeout is < 5 or > 300) throw new ArgumentException(UiText.Choose("连接等待时间范围为 5～300 秒。", "The connection reminder must be between 5 and 300 seconds."));
        if (previewTest) { hidden = true; suppress = true; viewOnly = true; redirectAudio = false; }
        return new(connect, hidden, suppress, width, height, viewOnly, connectTimeout, language, redirectAudio, allowIsolated, relaunchGuard, previewTest, route, hz, capture, keep, native, skip);
    }

    public static void ValidateSize(int width, int height)
    {
        if (width is < 640 or > 8192 || height is < 480 or > 8192)
            throw new ArgumentException(UiText.Choose("会话尺寸范围为 640～8192 × 480～8192。", "Session dimensions must be 640–8192 × 480–8192."));
    }

    public static Size FitViewportSize(int desktopWidth, int desktopHeight, int maxViewportWidth, int maxViewportHeight)
    {
        int clampedMaxWidth = Math.Max(200, maxViewportWidth);
        int clampedMaxHeight = Math.Max(120, maxViewportHeight);
        if (desktopWidth <= clampedMaxWidth && desktopHeight <= clampedMaxHeight)
            return new Size(Math.Max(200, desktopWidth), Math.Max(120, desktopHeight));
        double scale = Math.Min((double)clampedMaxWidth / desktopWidth, (double)clampedMaxHeight / desktopHeight);
        return new Size(
            Math.Max(200, (int)Math.Round(desktopWidth * scale)),
            Math.Max(120, (int)Math.Round(desktopHeight * scale)));
    }
}
