using System.Security.Principal;
using System.Text.Json;

namespace AlongDesk;

internal static class DesktopAudioInstaller
{
    public static string BuildDirectory
    {
        get
        {
            string path = Path.Combine(AppContext.BaseDirectory, "HeadlessSession", "out", "Audio");
            if (Directory.Exists(path)) return path;
            var project = new DirectoryInfo(AppContext.BaseDirectory).Parent?.Parent?.Parent;
            return project?.Parent?.Name == "src"
                ? Path.Combine(project.Parent.Parent!.FullName, "HeadlessSession", "out", "Audio") : path;
        }
    }

    public static object Command(string method, JsonElement p)
    {
        if (method == "audioPlugin.status") return Status(new WindowsAudioMachine(BuildDirectory));
        if (!p.TryGetProperty("confirm", out var confirm) || confirm.ValueKind != JsonValueKind.True)
            throw new ApiException("confirmation_required", "Explicit confirmation required.");
        if (method is not ("audioPlugin.reset" or "audioPlugin.uninstall"))
            throw new ApiException("invalid_request", "Unknown audio plugin operation.");
        bool uninstall = method == "audioPlugin.uninstall";
        string source = p.TryGetProperty("buildDirectory", out var directory) ? Path.GetFullPath(directory.GetString()!) : BuildDirectory;
        int capacity = p.TryGetProperty("capacity", out var slots) ? slots.GetInt32() : 1024;
        if (p.TryGetProperty("ifNeeded", out var needed)) _ = needed.GetBoolean();
        Run(source, capacity, uninstall);
        return new { installed = !uninstall };
    }

    public static string? Run(string source, int capacity = 1024, bool uninstall = false)
    {
        using var user = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
            throw new ApiException("access_denied", "Administrator required.");
        // Older clients pass capacity. WinPcmFork owns its fixed-size routing table.
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        WindowsAudioMachine.CheckPath(source);
        foreach (var name in uninstall ? new[] { AudioSetup.FileName } : [AudioSetup.FileName, "WinPcmForkEffect.dll"])
        {
            var file = Path.Combine(source, name);
            WindowsAudioMachine.CheckPath(file);
            if (!File.Exists(file) || new FileInfo(file).Length == 0)
                throw new ApiException("audio_unavailable", "Incomplete WinPcmFork setup payload.");
        }
        using var gate = new Mutex(false, @"Global\WindowsSessionAudio.Installer", out bool created);
        if (!created) throw new ApiException("busy", "Audio installation in progress.");
        return Apply(new WindowsAudioMachine(source), uninstall);
    }

    internal static AudioPluginStatus Status(IAudioMachine machine)
    {
        var current = machine.Setup("status");
        bool legacy = machine.LegacyInstalled;
        // The pinned upstream state.json schema is v1. Status can fail to resolve
        // the default output, but legacy detection must still work in that case.
        return new(current.Installed, current.Status == "ready" && current.Ready && !legacy,
            current.Busy || machine.LegacyBusy, current.Installed ? current.SameEndpoint : null,
            current.EnhancementsEnabled, current.Installed ? 1 : null, legacy);
    }

    internal static string? Apply(IAudioMachine machine, bool uninstall)
    {
        if (machine.LegacyBusy) throw new ApiException("busy", "Close the legacy audio router first.");
        string[] pending = [];
        if (machine.LegacyInstalled)
        {
            // Uninstall works without a default device. Installation must have a
            // usable target and complete payload before retiring the old plugin.
            if (!uninstall)
            {
                var target = machine.Setup("status");
                target.RequireSuccess();
                if (string.IsNullOrWhiteSpace(target.Device))
                    throw new ApiException("audio_unavailable", "No default output.");
                if (target.EnhancementsEnabled == false)
                    throw new ApiException("enhancements_disabled", "Enable audio enhancements on the default output.");
            }
            pending = machine.RemoveLegacy();
        }

        // install also migrates endpoints and checks source hashes before choosing
        // "unchanged". A ready status alone cannot detect a newer bundled build.
        AudioSetupResult result;
        try
        {
            result = uninstall ? machine.Setup("uninstall") : machine.Setup("install", "--source", machine.Source);
            result.RequireSuccess();
        }
        finally
        {
            foreach (string file in pending) machine.FinishRemoval(file);
        }
        if (uninstall) return null;
        return !string.IsNullOrWhiteSpace(result.Device) ? result.Device :
            throw new ApiException("audio_unavailable", "Missing WinPcmFork device ID.");
    }
}

internal interface IAudioMachine
{
    string Source { get; }
    bool LegacyInstalled { get; }
    bool LegacyBusy { get; }
    string[] RemoveLegacy();
    void FinishRemoval(string path);
    AudioSetupResult Setup(params string[] arguments);
}
