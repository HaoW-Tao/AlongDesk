using AlongDesk;
using System.Text.Json;
using static AlongDesk.AudioEndpointEffects;

internal static class AudioInstallerSmoke
{
    private const string Speaker = "{10000000-0000-0000-0000-000000000001}";
    private const string Headset = "{20000000-0000-0000-0000-000000000002}";
    private static void Check(bool pass, string reason)
    {
        if (!pass) throw new Exception(reason);
    }
    private sealed class Service(Machine owner, string name) : IAudioService
    {
        private bool running = true;
        public void Stop()
        {
            if (!running) return;
            owner.Log.Add("-" + name);
            running = false;
        }
        public void AwaitStop() { if (owner.Fail == name) throw new IOException(); }
        public void Restore()
        {
            if (owner.Fail == "restart-" + name)
            {
                owner.Fail = null;
                throw new IOException();
            }
            if (!running) owner.Log.Add("+" + name);
            running = true;
        }
        public void Dispose() => Check(running, "service left stopped");
    }

    private sealed class Machine : IAudioMachine
    {
        public AudioInstallationState? Installed { get; set; } = new(Speaker, "vendor", true);
        public AudioInstallationState? Legacy { get; set; }
        public bool Busy { get; set; }
        public AudioTarget? Target { get; set; } = new(Headset, "headset", "hash", "setup", 800);
        public readonly Dictionary<string, AudioEndpointEffects> Fx = new()
        {
            [Speaker] = new(null, [Effect.ToLowerInvariant(), "vendor"]),
            [Headset] = new(null, ["spatial", "eq"])
        };
        public readonly List<string> Log = [];
        public string? Fail;
        public string? Files = "installed";
        public bool Matches(AudioTarget value) => Files == "installed" && value is { EffectHash: "hash", SetupHash: "setup", ControlBytes: 800 };
        public IDisposable Reserve() => new MemoryStream();
        public IReadOnlyList<IAudioService> Services() => [new Service(this,"child"),new Service(this,"parent"),new Service(this,"audio")];
        public AudioEndpointEffects? Read(string id) => Fx.GetValueOrDefault(id);
        public void Write(string id, AudioEndpointEffects fx) => Fx[id] = fx;
        public void Components(AudioTarget? target, AudioUndo undo)
        {
            string? original = Files;
            var legacy = Legacy;
            undo.Add(() => { Files = original; Legacy = legacy; });
            Files = target == null ? null : "updated";
            Legacy = null;
            if (Fail == "copy") throw new IOException();
        }
        public void Verify(AudioTarget target)
        {
            Check(Log.Last() == "+child", "verify only after recovery");
            if (Fail == "verify") throw new IOException();
        }
        public void Commit(AudioInstallationState? state, AudioUndo undo)
        {
            var before = Installed;
            undo.Add(() => Installed = before);
            Installed = state;
            if (Fail == "commit") throw new IOException();
        }
        public void Run(bool remove = false, bool reset = false) => DesktopAudioInstaller.Apply(this, remove, reset);
    }

    public static Task RunAsync()
    {
        const string once = "-child,-parent,-audio,+audio,+parent,+child";
        var same = new Machine();
        same.Installed = AudioInstallationState.Parse(JsonSerializer.Serialize(new { id = Speaker, single = "vendor", alongDesk = true }));
        same.Target = same.Target! with { Id = Speaker };
        same.Run();
        Check(same.Log.Count == 0 && same.Installed.Version == 1, "v1 no-op");
        same.Target = same.Target with { ControlBytes = 900 };
        same.Run();
        Check(string.Join(",", same.Log) == once && same.Installed?.ControlBytes == 900, "capacity change");
        foreach (bool missing in new[] { false, true })
        {
            var move = new Machine();
            if (missing) move.Fx.Remove(Speaker);
            move.Run();
            Check(string.Join(",", move.Log) == once && move.Installed is { Version: 2, Id: Headset }, "single restart migration");
            Check(missing ? !move.Fx.ContainsKey(Speaker) : move.Fx[Speaker] is { Single: "vendor", Chain: null }, "original single restored");
            Check(move.Fx[Headset].Chain!.SequenceEqual([Effect,"spatial","eq"]), "keep vendor APO order");
            move.Target = null;
            move.Run(remove:true);
            Check(move.Installed == null && move.Files == null && move.Fx[Headset].Chain!.SequenceEqual(["spatial","eq"]), "offline uninstall");
        }
        var fresh = new Machine { Installed = null, Files = null };
        fresh.Fx[Headset] = new(null, null, MissingKey: true);
        fresh.Run();
        Check(fresh.Fx[Headset] is { MissingKey: false, Chain: [Effect] }, "create missing effect key");
        var partial = new Machine { Fail = "copy" };
        partial.Fx[Headset] = new(null, null, MissingKey: true);
        try { partial.Run(); throw new Exception("expected failure"); } catch (IOException) { }
        Check(partial.Fx[Headset].MissingKey, "remove newly created key on rollback");
        var edited = new Machine();
        edited.Fx[Speaker] = new(null, ["new", Effect, "vendor"]);
        edited.Run();
        Check(edited.Fx[Speaker].Chain!.SequenceEqual(["new","vendor"]), "third-party edits");
        var old = new Machine { Installed = null, Legacy = new(Speaker, "vendor", true) };
        old.Fx[Speaker] = new(null,[Legacy,"vendor"]);
        old.Run();
        Check(old.Legacy == null && old.Fx[Speaker].Single == "vendor" && old.Installed?.Id == Headset, "AlongDeskSfx.dll migration");
        var disabled = new Machine();
        disabled.Fx[Headset] = new(null,null,1);
        try { disabled.Run(); throw new Exception("disabled accepted"); }
        catch (ApiException e) when (e.Code == "enhancements_disabled") { }
        Check(disabled.Log.Count == 0, "disabled interrupted audio");
        foreach (string fault in new[] { "parent", "copy", "verify", "commit" })
        {
            var broken = new Machine { Fail = fault };
            var original = broken.Fx.ToArray();
            try { broken.Run(); throw new Exception("injection missed"); }
            catch (IOException) { }
            Check(original.SequenceEqual(broken.Fx) && broken.Installed?.Id == Speaker && broken.Files == "installed", "rollback " + fault);
            Check(string.Join(",", broken.Log) == (fault == "parent" ? "-child,-parent,+parent,+child" :
                fault == "copy" ? once : once + "," + once), "service order " + fault);
        }
        var restart = new Machine { Fail = "restart-child" };
        var beforeRestart = restart.Fx.ToArray();
        try { restart.Run(); throw new Exception("restart failure missed"); }
        catch (AggregateException error) when (error.InnerException is IOException) { }
        Check(beforeRestart.SequenceEqual(restart.Fx) && restart.Files == "installed" &&
            string.Join(",", restart.Log) == "-child,-parent,-audio,+audio,+parent,-parent,-audio,+audio,+parent,+child",
            "recover failed dependent after rollback");
        foreach (bool uninstall in new[] { true, false })
        {
            var busy = new Machine { Busy = true };
            try { busy.Run(uninstall, !uninstall); throw new Exception("router lock ignored"); }
            catch (ApiException e) when (e.Code == "busy") { }
            Check(busy.Log.Count == 0 && busy.Files == "installed", "active page");
            try
            {
                DesktopAudioInstaller.Command(uninstall ? "audioPlugin.uninstall" : "audioPlugin.reset", JsonSerializer.SerializeToElement(new { }));
                throw new Exception("missing confirmation");
            }
            catch (ApiException e) when (e.Code == "confirmation_required") { }
        }
        return Task.CompletedTask;
    }
}
