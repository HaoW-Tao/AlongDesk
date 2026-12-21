using System.Diagnostics;

namespace AlongDesk;

// The Full manager owns its own login, service and session lifetime. Never send
// RDP credentials, command line arguments or Worker requests to it.
internal static class FullSessionLauncher
{
    private static readonly string Root = Path.Combine(AppContext.BaseDirectory, "HeadlessSession");
    private static readonly string Script = Path.Combine(Root, "Open.ps1");
    public static bool Installed => File.Exists(Script) && File.Exists(Path.Combine(Root, "out", "HeadlessSession.exe"));

    public static void Open()
    {
        if (!Installed)
            throw new FileNotFoundException(UiText.Choose("缺少 Full 组件，请完整解压发行包。",
                "Full components are missing. Extract the entire release archive."));
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            WorkingDirectory = Root, UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { "-NoProfile", "-NonInteractive", "-File", Script }
        };
        using var launcher = Process.Start(start) ?? throw new IOException(UiText.Choose("无法打开 Full 连接页。", "Could not launch the Full connection dialog."));
    }
}
