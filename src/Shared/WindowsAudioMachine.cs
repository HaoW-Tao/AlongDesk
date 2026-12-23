using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Text.Json;
using static AlongDesk.AudioEndpointEffects;

namespace AlongDesk;

internal sealed class WindowsAudioMachine(string source) : IAudioMachine
{
    public string Source { get; } = Path.GetFullPath(source);

    public AudioSetupResult Setup(params string[] arguments)
    {
        var (code, json) = AudioSetup.RunAsync(Source, arguments).GetAwaiter().GetResult();
        return AudioSetupResult.Parse(code, json);
    }

    // Only the two pre-WinPcmFork installations are managed here.
    private const string Router = @"Global\WindowsSessionAudio.Router";
    private const string Render = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render";
    private const string SingleKey = "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},5";
    private const string ChainKey = "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},13";
    private static readonly string ProgramFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    private static readonly string[] Classes = [WindowsSessionAudio, AlongDeskAudio];
    private static string Root(string cls) => Path.Combine(ProgramFiles, cls == WindowsSessionAudio ? "WindowsSessionAudio" : "AlongDeskAudio");
    private static string Library(string cls) => Path.Combine(Root(cls), cls == WindowsSessionAudio ? "SessionEffect.dll" : "AlongDeskSfx.dll");
    private static string Com(string cls) => @"SOFTWARE\Classes\CLSID\" + cls;
    private static string Apo(string cls) => @"SOFTWARE\Classes\AudioEngine\AudioProcessingObjects\" + cls;

    private static bool Registered(string path)
    {
        using var key = Registry.LocalMachine.OpenSubKey(path);
        return key != null;
    }

    public bool LegacyInstalled => Classes.Any(cls => Registered(Com(cls)) || Registered(Apo(cls)) ||
        File.Exists(Library(cls))) || Endpoints().Any();

    public bool LegacyBusy
    {
        get
        {
            if (!Mutex.TryOpenExisting(Router, out var mutex)) return false;
            mutex.Dispose();
            return true;
        }
    }

    private static AudioEndpointEffects Read(RegistryKey key) =>
        new(key.GetValue(SingleKey) as string, key.GetValue(ChainKey) as string[]);

    // Scan render endpoints as well as registration. A previous uninstall may
    // have lost its endpoint record, or left the CLSID on a disconnected device.
    private static IEnumerable<(Guid Id, string Path)> Endpoints()
    {
        using var render = Registry.LocalMachine.OpenSubKey(Render);
        foreach (string name in render?.GetSubKeyNames() ?? [])
        {
            if (!Guid.TryParse(name, out var id)) continue;
            string path = $@"{Render}\{name}\FxProperties";
            using var fx = Registry.LocalMachine.OpenSubKey(path, RegistryKeyPermissionCheck.ReadSubTree, RegistryRights.QueryValues);
            if (fx != null && Read(fx).HasLegacy) yield return (id, path);
        }
    }

    private static void Detach(string path, string? original)
    {
        using var key = Registry.LocalMachine.OpenSubKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree,
            RegistryRights.QueryValues | RegistryRights.SetValue);
        if (key == null) return;
        var before = Read(key);
        var after = before.Detach(original);
        if (before == after) return;
        // Restore the single first, so an interrupted conversion retains the vendor effect.
        if (before.Single != after.Single)
        {
            if (after.Single == null) key.DeleteValue(SingleKey, false);
            else key.SetValue(SingleKey, after.Single, RegistryValueKind.String);
        }
        if (!(before.Chain ?? []).SequenceEqual(after.Chain ?? []))
        {
            if (after.Chain == null) key.DeleteValue(ChainKey, false);
            else key.SetValue(ChainKey, after.Chain, RegistryValueKind.MultiString);
        }
        if (Read(key).HasLegacy) throw new IOException("Legacy audio effect is still attached.");
    }

    internal static void CheckPath(string path)
    {
        var info = new FileInfo(path);
        if (info.Attributes != (FileAttributes)(-1) && info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new ApiException("audio_conflict", "Unexpected audio installation link.");
    }

    private static void Collect(string cls, List<string> files, Dictionary<Guid, string> originals)
    {
        string root = Root(cls);
        CheckPath(root);
        using var owner = Registry.LocalMachine.OpenSubKey(Com(cls) + @"\InprocServer32");
        if (owner != null && !string.Equals(owner.GetValue("") as string, Library(cls), StringComparison.OrdinalIgnoreCase))
            throw new ApiException("audio_conflict", "Unexpected legacy audio registration.");
        if (!Directory.Exists(root) || owner == null && !Registered(Apo(cls)) && !File.Exists(Library(cls))) return;

        files.Add(Library(cls));
        files.Add(Path.Combine(root, "Control.bin"));
        bool session = cls == WindowsSessionAudio;
        if (session) files.Add(Path.Combine(root, "SessionSetup.exe"));
        foreach (string file in Directory.EnumerateFiles(root, session ? "endpoint.json" : "*.json"))
        {
            Guid id = default;
            if (!session && !Guid.TryParse(Path.GetFileNameWithoutExtension(file), out id)) continue;
            CheckPath(file);
            var record = AudioEndpointEffects.ReadOriginal(File.ReadAllText(file), id);
            if (record.Single != null) originals[record.Id] = record.Single;
            files.Add(file);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool MoveFileExW(string path, string? destination, int flags);

    // A legacy-only uninstall may leave audiodg holding the old DLL. Never
    // schedule deletion of an installation path that a later install can reuse.
    internal static void FinishRemoval(string path, Func<string, bool> defer)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            var retired = path + ".AlongDesk-" + Guid.NewGuid().ToString("N") + ".bak";
            File.Move(path, retired);
            if (defer(retired)) return;
            File.Move(retired, path);
            throw;
        }
    }

    public void FinishRemoval(string path) =>
        FinishRemoval(path, retired => MoveFileExW(retired, null, 4 /* MOVEFILE_DELAY_UNTIL_REBOOT */));

    private delegate int UnregisterLegacyAudio(in Guid cls);

    public string[] RemoveLegacy()
    {
        using var oldRouter = new Mutex(false, Router, out bool idle);
        using var newRouter = new Mutex(false, @"Global\WinPcmFork.Router", out bool available);
        if (!idle || !available) throw new ApiException("busy", "Close the audio router first.");
        List<string> files = [];
        Dictionary<Guid, string> originals = [];
        foreach (string cls in Classes) Collect(cls, files, originals);
        foreach (string path in files) CheckPath(path);

        var host = NativeLibrary.Load(Path.GetFullPath(Path.Combine(DesktopAudioInstaller.BuildDirectory, "..", "FullHost.dll")));
        try
        {
            var unregister = Marshal.GetDelegateForFunctionPointer<UnregisterLegacyAudio>(
                NativeLibrary.GetExport(host, "UnregisterLegacyAudio"));
            foreach (var (id, path) in Endpoints()) Detach(path, originals.GetValueOrDefault(id));
            foreach (string cls in Classes)
            {
                if (Registered(Apo(cls))) Marshal.ThrowExceptionForHR(unregister(new Guid(cls)));
                if (Registered(Com(cls))) Registry.LocalMachine.DeleteSubKeyTree(Com(cls));
            }
        }
        finally { NativeLibrary.Free(host); }

        List<string> pending = [];
        foreach (string file in files)
        {
            try { File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { pending.Add(file); }
        }
        return pending.ToArray();
    }
}
