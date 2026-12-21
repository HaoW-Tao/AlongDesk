namespace AlongDesk;

// The host has exactly two UI languages. Protocol identifiers are never translated.
internal static class UiText
{
    public static string Language { get; set; } = "zh-CN";
    public static string Choose(string zhCN, string en) => Language == "en" ? en : zhCN;
    public static string AppName => Choose("伴随桌面", "AlongDesk");
    public static string Tagline => Choose("共享环境，独立操控。", "Shared environment. Independent control.");

    public static string WorkerStatus(bool paused, bool inputReleased, bool viewOnly) => !paused
        ? Choose("自动化运行中", "Automation running")
        : !inputReleased ? Choose("自动化已暂停，输入释放尚未确认", "Automation paused; input release not confirmed")
        : viewOnly ? Choose("自动化已暂停，仍为仅查看；点击“允许人工操作”接管", "Automation paused; still view-only. Click Allow manual control to take over")
        : Choose("自动化已暂停，可人工操作", "Automation paused; manual control available");

    public static string ViewOnlyButton(bool offerTakeover) => offerTakeover
        ? Choose("允许人工操作", "Allow manual control") : Choose("仅查看", "View only");

    public static string FrameBufferStatusText(FrameBufferStatus status)
    {
        string value = status.State switch
        {
            "pending" => Choose(" · 帧缓冲待确认", " · FBR pending"),
            "unavailable" => Choose(" · 帧缓冲选项不可用，使用默认值", " · FBR unavailable, using default"),
            "fallback" => Choose(" · 帧缓冲设置失败，已回退到默认值", " · FBR rejected, using default"),
            "unknown" => Choose(" · 帧缓冲状态未知", " · FBR readback unavailable"),
            "verified" or "mismatch" => status.Applied == true
                ? Choose(" · 帧缓冲读回为开", " · FBR reads on")
                : Choose(" · 帧缓冲读回为关", " · FBR reads off"),
            _ => ""
        };
        if (status.State == "mismatch") value += Choose("（与请求不符）", " (request mismatch)");
        if (status.ReconnectRequired) value += Choose(" · 帧缓冲设置待重连", " · Reconnect to apply FBR");
        return value;
    }

    public static void ValidateLanguage(string language)
    {
        if (language is not ("zh-CN" or "en"))
            throw new ArgumentException("language must be zh-CN or en / 界面语言仅支持 zh-CN 或 en。");
    }
}
