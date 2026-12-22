using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;

namespace AlongDesk;

// Keep the experimental manager independent. The launcher lives until its staged files can be released.
internal static class FullSessionLauncher
{
    private static readonly string Root = Path.Combine(AppContext.BaseDirectory, "HeadlessSession");
    private static readonly string Output = Path.Combine(Root, "out");
    public static bool Installed => File.Exists(Path.Combine(Output, "HeadlessSession.exe"));

    public static void Open()
    {
        using var launcher = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--full")
            { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory }) ?? throw new IOException();
    }

    public static int Run()
    {
        if (!Installed) throw new FileNotFoundException(UiText.Choose("缺少 Full 组件，请完整解压发行包。",
            "Full components are missing. Extract the entire release archive."));
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) throw new UnauthorizedAccessException();
        void Create(string path, string? rights)
        {
            var acl = new DirectorySecurity();
            acl.SetSecurityDescriptorSddlForm("O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)" +
                (rights == null ? "" : $"(A;OICI;{rights};;;{identity.User!.Value})"));
            var dir = new DirectoryInfo(path);
            dir.Create(acl);
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Unexpected Full directory link.");
        }

        Create(Path.Combine(Root, "Private"), null);
        string parent = Path.Combine(Root, "Runs");
        Create(parent, "0x1200a9");
        string work = Path.Combine(parent, "Full-" + Guid.NewGuid().ToString("N"));
        Create(work, "0x1200a9");
        Create(Path.Combine(work, "logs"), "0x1301bf");
        var staged = new List<string>();
        try
        {
            foreach (string item in new[] { "HeadlessSession.exe", "HeadlessSession.dll", "HeadlessSession.deps.json",
                "HeadlessSession.runtimeconfig.json", "FullBroker.exe", "FullHost.dll", "Desk2K.dll", "ConsoleAudio.exe",
                @"Audio\SessionAudio.dll", @"Audio\SessionEffect.dll", @"Audio\SessionSetup.exe" })
            {
                var data = File.ReadAllBytes(Path.Combine(Output, item));
                string path = Path.Combine(work, Path.GetFileName(item));
                staged.Add(path);
                File.WriteAllBytes(path, data);
                using var stream = File.OpenRead(path);
                if (!SHA256.HashData(stream).SequenceEqual(SHA256.HashData(data))) throw new IOException("Full staging failed.");
            }
            File.WriteAllText(Path.Combine(work, "desktop-audio"), "1");
            using var manager = Process.Start(new ProcessStartInfo(staged[0], "--connect Auto 144")
                { UseShellExecute = false, WorkingDirectory = work }) ?? throw new IOException();
            manager.WaitForExit();
            if (manager.ExitCode != 0 && !File.Exists(Path.Combine(work, "reported")))
                throw new IOException(UiText.Choose("Full 启动异常", "Full startup failed") + $" ({manager.ExitCode})");
            return manager.ExitCode;
        }
        finally
        {
            foreach (string file in staged)
                for (int i = 0; i < 20; ++i)
                    try { File.Delete(file); break; }
                    catch (IOException) { Thread.Sleep(150); }
        }
    }
}
