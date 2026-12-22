using System.Security.Principal;
using System.Text.Json;
using static AlongDesk.AudioEndpointEffects;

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
        if (method == "audioPlugin.status") return Status(new WindowsAudioMachine(BuildDirectory, 1024, true));
        if (!p.TryGetProperty("confirm", out var confirm) || confirm.ValueKind != JsonValueKind.True)
            throw new ApiException("confirmation_required", "Explicit confirmation required.");
        if (method is not ("audioPlugin.reset" or "audioPlugin.uninstall"))
            throw new ApiException("invalid_request", "Unknown audio plugin operation.");
        bool uninstall = method == "audioPlugin.uninstall";
        string source = p.TryGetProperty("buildDirectory", out var directory) ? Path.GetFullPath(directory.GetString()!) : BuildDirectory;
        int capacity = p.TryGetProperty("capacity", out var slots) ? slots.GetInt32() : 1024;
        bool ensure = p.TryGetProperty("ifNeeded", out var needed) && needed.GetBoolean();
        Run(source, capacity, uninstall, reset: !uninstall && !ensure);
        return new { installed = !uninstall };
    }

    public static string? Run(string source, int capacity = 1024, bool uninstall = false, bool reset = false)
    {
        using var user = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
            throw new ApiException("access_denied", "Administrator required.");
        using var gate = new Mutex(false, @"Global\WindowsSessionAudio.Installer", out bool created);
        if (!created) throw new ApiException("busy", "Audio installation in progress.");
        var machine = new WindowsAudioMachine(source, capacity, uninstall);
        Apply(machine, uninstall, reset);
        return uninstall ? null : machine.Target!.Device;
    }

    internal static AudioPluginStatus Status(IAudioMachine machine)
    {
        var current = machine.Installed;
        var target = machine.Target;
        var effects = target == null ? null : machine.Read(target.Id);
        bool? same = current == null || target == null ? null : current.Id == target.Id;
        bool ready = same == true && effects is { Disabled: not 1 } && effects.Has(Effect) &&
            machine.Legacy == null && machine.Matches(target!);
        return new(current != null, ready, machine.Busy, same, effects == null ? null : effects.Disabled != 1,
            current?.Version, machine.Legacy != null);
    }

    internal static void Apply(IAudioMachine machine, bool uninstall, bool reset)
    {
        if (machine.Busy) throw new ApiException("busy", "Close the Full audio router first.");
        var current = machine.Installed;
        var legacy = machine.Legacy;
        if (uninstall && current == null && legacy == null) return;
        AudioTarget? target = null;
        if (!uninstall)
        {
            target = machine.Target ?? throw new ApiException("audio_unavailable", "No default output.");
            if (!reset && Status(machine).Ready) return;
        }

        using var reservation = machine.Reserve();
        var original = new Dictionary<string, AudioEndpointEffects>();
        var updated = new Dictionary<string, AudioEndpointEffects>();
        foreach (var id in new[] { current?.Id, legacy?.Id, target?.Id }.OfType<string>().Distinct())
        {
            if (machine.Read(id) is not { } fx) continue; // Windows may have removed a disconnected endpoint.
            original[id] = fx;
            if (id == current?.Id) fx = fx.Detach(Effect, current.Single);
            if (id == legacy?.Id) fx = fx.Detach(AudioEndpointEffects.Legacy, legacy.Single);
            updated[id] = fx;
        }
        AudioInstallationState? record = null;
        if (target != null)
        {
            if (!updated.TryGetValue(target.Id, out var fx)) throw new ApiException("audio_unavailable", "Missing endpoint effects.");
            if (fx.Has(AudioEndpointEffects.Legacy) || fx.Has(Effect)) throw new ApiException("audio_conflict", "Unowned effect.");
            updated[target.Id] = fx.Attach();
            record = new(target.Id, fx.Single, true, 2, target.Device, target.EffectHash, target.SetupHash, target.ControlBytes);
        }

        var undo = new AudioUndo();
        var services = machine.Services();
        var stopped = new Stack<IAudioService>();
        void Stop()
        {
            foreach (var service in services)
            {
                service.Stop();
                stopped.Push(service);
                service.AwaitStop();
            }
        }
        void Restore()
        {
            List<Exception> failures = [];
            while (stopped.TryPop(out var service))
            {
                try { service.Restore(); }
                catch (Exception e) { failures.Add(e); }
            }
            if (failures.Count > 0) throw new AggregateException(failures);
        }
        bool changed = false;
        try
        {
            Stop();
            changed = true;
            foreach (var (id, next) in updated)
            {
                if (ReferenceEquals(next, original[id])) continue;
                undo.Add(() => machine.Write(id, original[id]));
                machine.Write(id, next);
            }
            machine.Components(target, undo);
            Restore();
            if (target != null) machine.Verify(target);
            machine.Commit(record, undo);
            undo.Complete();
        }
        catch (Exception error)
        {
            // A rejection detected only after Windows reloads the APO requires a second stop for rollback.
            List<Exception> failures = [];
            if (changed && stopped.Count == 0)
                try { Stop(); } catch (Exception e) { failures.Add(e); }
            try { undo.Rollback(); } catch (Exception e) { failures.Add(e); }
            foreach (var service in services.Reverse())
                try { service.Restore(); } catch (Exception e) { failures.Add(e); }
            if (failures.Count != 0) throw new AggregateException([error, .. failures]);
            throw;
        }
        finally { foreach (var service in services) service.Dispose(); }
    }
}
