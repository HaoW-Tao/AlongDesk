using AlongDesk;
using System.Runtime.InteropServices;
using System.Text.Json;
using static AlongDesk.AudioEndpointEffects;

internal static class AudioInstallerSmoke
{
    private static void Check(bool pass, string reason)
    {
        if (!pass) throw new Exception(reason);
    }

    private static void Reject(Action action, string code)
    {
        try { action(); throw new Exception($"Expected {code}"); }
        catch (ApiException e) when (e.Code == code) { }
    }

    private sealed class Machine : IAudioMachine
    {
        public string Source => @"C:\trusted audio\设备";
        public bool LegacyBusy { get; set; }
        public bool LegacyInstalled { get; set; }
        public AudioSetupResult Current = AudioSetupResult.Parse(0,
            """{"status":"ready","device":"speaker","installed":true,"ready":true,"busy":false,"sameEndpoint":true,"enhancementsEnabled":true}""");
        public readonly List<string> Calls = [];
        public AudioSetupResult Setup(params string[] arguments)
        {
            Calls.Add(arguments[0]);
            if (arguments is ["status"]) return Current;
            Check(!LegacyInstalled, "legacy cleanup must precede setup");
            if (arguments is ["uninstall"]) return new("notInstalled");
            Check(arguments.SequenceEqual(["install", "--source", Source]), "setup source argument");
            return new(Current.SameEndpoint == true ? "unchanged" : "migrated", "headset");
        }
        public void FinishRemoval(string path) => Calls.Add("retry");
        public string[] RemoveLegacy()
        {
            Calls.Add("cleanup");
            LegacyInstalled = false;
            return ["locked"];
        }
    }

    public static async Task RunAsync()
    {
        Check(Marshal.SizeOf<DesktopSpeaker.Status>() == 52 &&
            Marshal.OffsetOf<DesktopSpeaker.Status>("TappedStreams") == 16 &&
            Marshal.OffsetOf<DesktopSpeaker.Status>("ReceiverReady") == 40 &&
            Marshal.OffsetOf<DesktopSpeaker.Status>("RebindRequired") == 48, "WPF_Status layout");
        Check(FullRunDirectory.Files.SequenceEqual(["FullBroker.exe", "FullHost.dll", @"Audio\WinPcmFork.dll",
            @"Audio\WinPcmForkSetup.exe", @"Audio\WinPcmForkEffect.dll"]), "Full staged payload");

        var wire = JsonSerializer.Deserialize<SessionStatus>(
            """{"sessionRoute":"full","fullAudioRebindRequired":true,"fullAudioStatus":"output"}""", Protocol.Json);
        Check(wire is { FullAudioRebindRequired:true, FullAudioStatus:"output" }, "typed audio status");
        const string vendorId = "{C9453E73-8C5C-4463-9984-AF8BAB2F5447}";
        Guid endpoint = Guid.NewGuid();
        foreach (int version in new[] { 1, 2 })
        {
            var json = JsonSerializer.Serialize(new { id=endpoint, alongDesk=true, single=vendorId, version });
            var saved = ReadOriginal(json, Guid.Empty);
            var chain = new AudioEndpointEffects(null, [WindowsSessionAudio, vendorId]);
            Check(saved.Id == endpoint && chain.Detach(saved.Single) is { Single:vendorId, Chain:null },
                "restore recorded vendor effect from endpoint.json");
        }
        Check(ReadOriginal("""{"single":"vendor"}""", endpoint) == (endpoint, "vendor"), "GUID named record");
        Reject(() => ReadOriginal("""{"alongDesk":false}""", Guid.Empty), "audio_conflict");

        var machine = new Machine();
        Check(DesktopAudioInstaller.Status(machine) is { Installed:true, Ready:true, Busy:false,
            DefaultMatches:true, EnhancementsEnabled:true, Version:1, Legacy:false, LegacyInstalled:false }, "ready status");
        machine.Current = new("notInstalled", SameEndpoint:false);
        Check(DesktopAudioInstaller.Status(machine) is { Installed:false, DefaultMatches:null, Version:null }, "absent status");
        machine.Current = new("installed", Installed:true, SameEndpoint:false);
        Check(DesktopAudioInstaller.Status(machine) is { DefaultMatches:false, Ready:false }, "changed default");
        Check(DesktopAudioInstaller.Apply(machine, false) == "headset", "use migrated device");

        foreach (string cls in new[] { WindowsSessionAudio.ToLowerInvariant(), AlongDeskAudio.ToLowerInvariant() })
        {
            var legacy = new AudioEndpointEffects(null, [cls, "vendor"]);
            Check(legacy.HasLegacy && legacy.Detach("vendor") is { Single:"vendor", Chain:null }, "restore single");
            Check(new AudioEndpointEffects("equalizer", ["a", cls, "b", cls]).Detach("a") is
                { Single:"equalizer", Chain:["a", "b"] }, "preserve third-party order and edits");
            Check(new AudioEndpointEffects(cls, ["a", "b"]).Detach(null) is { Single:null, Chain:["a", "b"] },
                "detach single without saved metadata");
            var old = new Machine { LegacyInstalled = legacy.HasLegacy };
            var status = JsonSerializer.SerializeToElement(DesktopAudioInstaller.Status(old), Protocol.Json);
            Check(status.GetProperty("legacyInstalled").GetBoolean() && status.GetProperty("legacy").GetBoolean() &&
                !status.GetProperty("ready").GetBoolean() && old.Calls.SequenceEqual(["status"]), "legacy blocks ready");
            old.Calls.Clear();
            Check(DesktopAudioInstaller.Apply(old, false) == "headset" && old.Calls.SequenceEqual(["status","cleanup","install","retry"]),
                "cleanup before install even if ready");
            old.Calls.Clear();
            DesktopAudioInstaller.Apply(old, false);
            Check(old.Calls.SequenceEqual(["install"]), "one time only, native hash comparison");
        }
        Check(new AudioEndpointEffects(null, [AlongDeskAudio]).Detach("vendor").Single == "vendor", "pre-release replacement");
        Check(new AudioEndpointEffects(null, [AlongDeskAudio,"spatial",WindowsSessionAudio]).Detach(null).Chain
            is ["spatial"], "both retired effects");
        var vendor = new AudioEndpointEffects("vendor", ["spatial", "eq"]);
        Check(!vendor.HasLegacy && ReferenceEquals(vendor, vendor.Detach(null)), "unrelated endpoint unchanged");
        var offline = new Machine { LegacyInstalled = true, Current = AudioSetupResult.Parse(5, """{"status":"error","error":"no default"}""") };
        Check(DesktopAudioInstaller.Status(offline) is { LegacyInstalled:true, Ready:false }, "legacy without default output");
        Reject(() => DesktopAudioInstaller.Apply(offline, false), "audio_unavailable");
        offline.Calls.Clear();
        Check(DesktopAudioInstaller.Apply(offline, true) == null && offline.Calls.SequenceEqual(["cleanup", "uninstall", "retry"]),
            "uninstall without default output");
        var blocked = new Machine { LegacyInstalled = true, Current = new("ready", Busy:true) };
        Reject(() => DesktopAudioInstaller.Apply(blocked, false), "busy");
        blocked.Current = new("notInstalled", "speaker", EnhancementsEnabled:false);
        Reject(() => DesktopAudioInstaller.Apply(blocked, false), "enhancements_disabled");
        Check(blocked.LegacyInstalled, "preflight failure leaves legacy intact");
        Reject(() => AudioSetupResult.Parse(5, """{"status":"error","error":"busy: router"}""").RequireSuccess(), "busy");
        Reject(() => new AudioSetupResult("conflict").RequireSuccess(), "audio_conflict");
        Reject(() => new AudioSetupResult("error", Error:"enhancements_disabled").RequireSuccess(), "enhancements_disabled");
        foreach (bool uninstall in new[] { true, false })
        {
            var busy = new Machine { LegacyBusy = true };
            Reject(() => DesktopAudioInstaller.Apply(busy, uninstall), "busy");
            Check(busy.Calls.Count == 0, "legacy router lock");
            Reject(() => DesktopAudioInstaller.Command(uninstall ? "audioPlugin.uninstall" : "audioPlugin.reset",
                JsonSerializer.SerializeToElement(new { })), "confirmation_required");
        }

        var signedOut = new BrokerResult(true, 7, 123, 0, true, 0);
        var silent = AudioReport.Parse("""{"status":"silent","endpoint":"speaker","restarted":false,"approvalRequired":false,"dependents":["A","B"]}""");
        int attempts = 0;
        Task<AudioReport> Measure(string[]? approved)
        {
            if (approved == null) return Task.FromResult(silent);
            attempts++;
            Check(approved.SequenceEqual(["A","B"]), "only measured dependents");
            return Task.FromResult(silent with { Status="approvalRequired", ApprovalRequired=true });
        }
        Check(await ConsoleAudio.AfterExit(signedOut, true, Measure, _ => false) == "deferred", "another Full active");
        Check(await ConsoleAudio.AfterExit(signedOut with { SignedOut=false }, true, Measure, _ => true) == "silent",
            "unconfirmed sign-out");
        Check(await ConsoleAudio.AfterExit(signedOut, false, Measure, _ => true) == "silent" && attempts == 0, "probe only");
        Check(await ConsoleAudio.AfterExit(signedOut, true, Measure, id => id == 7) == "approvalRequired" &&
            attempts == 1, "single guarded recovery");
    }
}
