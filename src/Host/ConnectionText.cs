namespace AlongDesk;

internal static class ConnectionText
{
    internal static string FailureText(string stage, int reason) => (stage switch
    {
        "connect" => UiText.Choose("创建远程桌面连接失败", "RDP connection setup failed"),
        "fatal" => UiText.Choose("远程桌面控件错误", "RDP control error"),
        "disconnected" => UiText.Choose("远程桌面连接断开", "RDP disconnected"),
        "initialize" => UiText.Choose("子桌面初始化失败", "Desktop initialization failed"),
        _ => UiText.Choose("运行期错误", "Runtime error")
    }) + $" · {reason} (0x{reason:X})";

    internal static string CheckName(string id) => id switch
    {
        "serviceDll" => UiText.Choose("恢复系统远程桌面服务 DLL", "Restore system RDP service DLL"),
        "activeX" => UiText.Choose("注册远程桌面控件", "Register the RDP control"),
        "hosts" => UiText.Choose("移除 hosts 中错误的 localhost 映射", "Remove incorrect localhost aliases from hosts"),
        "loopback" => UiText.Choose("本机回环解析", "Local loopback resolution"),
        "childPolicy" => UiText.Choose("子会话策略允许连接", "Child sessions permitted by policy"),
        "childConfiguration" => UiText.Choose("系统允许子会话", "System permits child sessions"),
        "childEnabled" or "enableChild" => UiText.Choose("启用子会话", "Enable child sessions"),
        "forceGuest" => UiText.Choose("本地账户未强制映射为来宾", "Local accounts are not forced to Guest"),
        "classic" => UiText.Choose("切换经典身份验证并复测一次", "Switch to Classic authentication and retest once"),
        "restore" => UiText.Choose("还原登录策略备份", "Restore saved logon policies"),
        "TermService" => UiText.Choose("恢复并启动 TermService", "Enable and start TermService"),
        _ => id + UiText.Choose("（禁用时改为手动）", " (set to manual if disabled)")
    };

    internal static string Sharing(SharingImpact impact)
    {
        static string Value(object? value) => value?.ToString() ?? "?";
        return UiText.Choose($"内置来宾启用 {Value(impact.GuestEnabled)}　文件共享 {Value(impact.FileShares)}　共享打印机 {Value(impact.SharedPrinters)}　SMB 入站 / 出站 ",
            $"Guest enabled {Value(impact.GuestEnabled)}   File shares {Value(impact.FileShares)}   Shared printers {Value(impact.SharedPrinters)}   SMB in / out ") +
            $"{Value(impact.InboundSessions)} / {Value(impact.OutboundConnections)}";
    }
}
