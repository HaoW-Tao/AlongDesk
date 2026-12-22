using Microsoft.Win32;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text.Json;
using static AlongDesk.AudioEndpointEffects;

namespace AlongDesk;

internal sealed class WindowsAudioMachine : IAudioMachine
{
    private const string Router = @"Global\WindowsSessionAudio.Router";
    private const string SingleKey = "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},5";
    private const string ChainKey = "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},13";
    private const string DisabledKey = "{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},5";
    private const string Old = AudioEndpointEffects.Legacy;
    private static readonly string ProgramFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    private static readonly string Root = Path.Combine(ProgramFiles, "WindowsSessionAudio");
    private static readonly string Previous = Path.Combine(ProgramFiles, "AlongDeskAudio");
    private static readonly string State = Path.Combine(Root, "endpoint.json");
    private static readonly string Dll = Path.Combine(Root, "SessionEffect.dll");
    private static readonly string Page = Path.Combine(Root, "Control.bin");
    private static readonly string InstalledSetup = Path.Combine(Root, "SessionSetup.exe");
    private static string Com(string cls) => @"SOFTWARE\Classes\CLSID\" + cls;
    private static string Apo(string cls) => @"SOFTWARE\Classes\AudioEngine\AudioProcessingObjects\" + cls;
    private static string Fx(string id) => @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render\" +
        AudioInstallationState.GuidKey(id) + @"\FxProperties";

    private readonly string setup, effect;
    private readonly int capacity;
    private readonly Lazy<AudioTarget?> target;
    private readonly string? legacyState;
    public AudioInstallationState? Installed { get; }
    public AudioInstallationState? Legacy { get; }
    public AudioTarget? Target => target.Value;
    public bool Busy
    {
        get
        {
            if (!Mutex.TryOpenExisting(Router, out var mutex)) return false;
            mutex.Dispose();
            return true;
        }
    }

    private static void CheckPath(string path)
    {
        var info = new FileInfo(path);
        if (info.Attributes != (FileAttributes)(-1) && info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new ApiException("audio_conflict", "Unexpected audio installation link.");
    }
    private static string? Owner(string cls)
    {
        using var key = Registry.LocalMachine.OpenSubKey(Com(cls) + @"\InprocServer32");
        return key == null ? null : key.GetValue("") as string ?? "";
    }
    private static bool Registered(string cls)
    {
        using var key = Registry.LocalMachine.OpenSubKey(Apo(cls));
        return key != null;
    }

    public WindowsAudioMachine(string source, int capacity, bool optional)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        this.capacity = capacity;
        setup = Path.Combine(source, "SessionSetup.exe");
        effect = Path.Combine(source, "SessionEffect.dll");
        foreach (var path in new[] { Root, State, Dll, InstalledSetup, Page, Previous, setup, effect }) CheckPath(path);
        if (File.Exists(State)) Installed = AudioInstallationState.Parse(File.ReadAllText(State));
        var owner = Owner(Effect);
        if (owner != null && !string.Equals(owner, Dll, StringComparison.OrdinalIgnoreCase) ||
            Installed == null && (owner != null || Registered(Effect) || File.Exists(Dll) || File.Exists(Page) || File.Exists(InstalledSetup)))
            throw new ApiException("audio_conflict", "Conflicting audio installation.");
        if (Owner(Old) is string old)
        {
            if (!string.Equals(old, Path.Combine(Previous, "AlongDeskSfx.dll"), StringComparison.OrdinalIgnoreCase))
                throw new ApiException("audio_conflict", "Unexpected legacy registration.");
            legacyState = Directory.GetFiles(Previous, "*.json").Single();
            CheckPath(legacyState);
            using var json = JsonDocument.Parse(File.ReadAllText(legacyState));
            Legacy = new(AudioInstallationState.GuidKey(Path.GetFileNameWithoutExtension(legacyState)),
                json.RootElement.TryGetProperty("single", out var single) ? single.GetString() : null, true);
        }
        target = new(() =>
        {
            try { return GetTarget(); }
            catch (Exception e) when (optional && e is IOException or System.ComponentModel.Win32Exception or ApiException) { return null; }
        });
    }

    public IDisposable Reserve()
    {
        var mutex = new Mutex(false, Router, out bool created);
        if (created) return mutex;
        mutex.Dispose();
        throw new ApiException("busy", "Audio router active.");
    }
    public IReadOnlyList<IAudioService> Services() => AudioService.Open();

    private static string Run(string exe, string args)
    {
        using var p = Process.Start(new ProcessStartInfo(exe, args)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!
        }) ?? throw new IOException();
        var output = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(15000)) { p.Kill(); p.WaitForExit(); throw new TimeoutException(); }
        if (p.ExitCode != 0) throw new ApiException("audio_unavailable", "Audio endpoint or APO setup unavailable.");
        return output.GetAwaiter().GetResult().Trim();
    }
    private static string Hash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
    private (string Id, string Device) Endpoint()
    {
        using var json = JsonDocument.Parse(Run(setup, "endpoint-json"));
        string device = json.RootElement.GetProperty("device").GetString()!;
        if (string.IsNullOrWhiteSpace(device)) throw new InvalidDataException();
        return (AudioInstallationState.GuidKey(json.RootElement.GetProperty("id").GetString()!), device);
    }
    private AudioTarget GetTarget()
    {
        var (id, device) = Endpoint();
        if (!long.TryParse(Run(setup, $"size {capacity}"), out long bytes) || bytes <= 0) throw new InvalidDataException();
        return new(id, device, Hash(effect), Hash(setup), bytes);
    }
    public bool Matches(AudioTarget value) =>
        string.Equals(Owner(Effect), Dll, StringComparison.OrdinalIgnoreCase) && Registered(Effect) &&
        File.Exists(Dll) && File.Exists(InstalledSetup) && File.Exists(Page) && new FileInfo(Page).Length == value.ControlBytes &&
        Hash(Dll) == value.EffectHash && Hash(InstalledSetup) == value.SetupHash;

    public AudioEndpointEffects? Read(string id)
    {
        using var key = Registry.LocalMachine.OpenSubKey(Fx(id), RegistryKeyPermissionCheck.ReadSubTree, RegistryRights.QueryValues);
        if (key == null)
        {
            using var endpoint = Registry.LocalMachine.OpenSubKey(Path.GetDirectoryName(Fx(id))!);
            return endpoint == null ? null : new(null, null, MissingKey: true);
        }
        return new((string?)key.GetValue(SingleKey), (string[]?)key.GetValue(ChainKey), (int?)key.GetValue(DisabledKey));
    }
    public void Write(string id, AudioEndpointEffects fx)
    {
        string path = Fx(id);
        var existing = Registry.LocalMachine.OpenSubKey(path, RegistryKeyPermissionCheck.ReadWriteSubTree,
            RegistryRights.QueryValues | RegistryRights.SetValue);
        if (existing == null)
        {
            if (fx.MissingKey) return;
            if (!fx.Has(Effect)) return;
            // Only create the effects key under an existing render endpoint.
            using var endpoint = Registry.LocalMachine.OpenSubKey(Path.GetDirectoryName(path)!, true)
                ?? throw new IOException("Audio endpoint disappeared.");
            existing = endpoint.CreateSubKey("FxProperties");
        }
        using var key = existing;
        void Set(string name, object? value, RegistryValueKind kind)
        {
            if (value == null) key.DeleteValue(name, false);
            else key.SetValue(name, value, kind);
        }
        Set(ChainKey, fx.Chain, RegistryValueKind.MultiString);
        Set(SingleKey, fx.Single, RegistryValueKind.String);
        if (!Equals(key.GetValue(DisabledKey), fx.Disabled)) Set(DisabledKey, fx.Disabled, RegistryValueKind.DWord);
        if (fx.MissingKey && key.ValueCount == 0 && key.SubKeyCount == 0)
        {
            key.Close();
            Registry.LocalMachine.DeleteSubKey(path, false);
            return;
        }
        var after = Read(id);
        if (after == null || after.Disabled != fx.Disabled || after.Single != fx.Single || !(after.Chain ?? []).SequenceEqual(fx.Chain ?? []))
            throw new IOException("Effect verification failed.");
    }

    // Move each owned file aside on the same volume, retaining its contents and ACL until commit.
    private static void Replace(string path, AudioUndo undo, Action? create = null)
    {
        CheckPath(path);
        string backup = path + ".AlongDesk-" + Guid.NewGuid().ToString("N") + ".bak";
        bool existed = File.Exists(path);
        if (existed) File.Move(path, backup);
        undo.Add(() => { File.Delete(path); if (existed) File.Move(backup, path); }, () => File.Delete(backup));
        create?.Invoke();
    }

    private static void Snapshot(string path, AudioUndo undo)
    {
        using var key = Registry.LocalMachine.OpenSubKey(path);
        if (key == null)
        {
            undo.Add(() => Registry.LocalMachine.DeleteSubKeyTree(path, false));
            return;
        }
        var values = key.GetValueNames().Select(name => (name, kind: key.GetValueKind(name),
            value: key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)!)).ToArray();
        foreach (var name in key.GetSubKeyNames()) Snapshot(path + "\\" + name, undo);
        undo.Add(() =>
        {
            using var restored = Registry.LocalMachine.CreateSubKey(path);
            foreach (var name in restored.GetValueNames().Except(values.Select(v => v.name))) restored.DeleteValue(name);
            foreach (var item in values) restored.SetValue(item.name, item.value, item.kind);
        });
    }

    private void RemoveRegistration(string cls, AudioUndo undo)
    {
        Snapshot(Com(cls), undo);
        Snapshot(Apo(cls), undo);
        if (Registered(cls)) Run(setup, cls == Old ? "unregister-legacy" : "unregister");
        Registry.LocalMachine.DeleteSubKeyTree(Com(cls), false);
    }

    public void Components(AudioTarget? value, AudioUndo undo)
    {
        if (legacyState != null)
        {
            RemoveRegistration(Old, undo);
            foreach (string file in new[] { legacyState, Path.Combine(Previous, "Control.bin"), Path.Combine(Previous, "AlongDeskSfx.dll") })
                Replace(file, undo);
        }
        if (Installed != null) RemoveRegistration(Effect, undo);
        if (value == null && Installed == null) return;
        if (!Directory.Exists(Root))
        {
            Directory.CreateDirectory(Root);
            undo.Add(() => Directory.Delete(Root));
        }
        if (value == null)
        {
            foreach (string file in new[] { Dll, Page, InstalledSetup }) Replace(file, undo);
            return;
        }
        Replace(Dll, undo, () => File.Copy(effect, Dll));
        Replace(InstalledSetup, undo, () => File.Copy(setup, InstalledSetup));
        Replace(Page, undo, () =>
        {
            using var file = new FileStream(Page, FileMode.CreateNew, FileAccess.Write);
            file.SetLength(value.ControlBytes);
        });
        Snapshot(Com(Effect), undo);
        Snapshot(Apo(Effect), undo);
        using (var key = Registry.LocalMachine.CreateSubKey(Com(Effect) + @"\InprocServer32"))
        {
            key.SetValue("", Dll);
            key.SetValue("ThreadingModel", "Both");
        }
        Run(InstalledSetup, "register");
    }

    public void Verify(AudioTarget value)
    {
        for (int attempt = 0; ; attempt++)
        {
            Thread.Sleep(250);
            try
            {
                if (Endpoint() != (value.Id, value.Device)) throw new IOException("Default output changed during setup.");
                if (attempt >= 3) break;
            }
            catch (ApiException) when (attempt < 11) { }
        }
        if (Read(value.Id) is not { Disabled: not 1 } fx || !fx.Has(Effect) || !Matches(value))
            throw new ApiException("enhancements_disabled", "Windows did not enable the installed effect.");
    }
    public void Commit(AudioInstallationState? state, AudioUndo undo)
    {
        if (state == null) { if (Installed != null) Replace(State, undo); return; }
        var temp = Path.Combine(Root, Path.GetRandomFileName());
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(state, Protocol.Json));
            Replace(State, undo, () => File.Move(temp, State));
        }
        finally { File.Delete(temp); }
    }
}
