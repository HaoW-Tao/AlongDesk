using AlongDesk;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

internal static class FullSessionSmoke
{
    private static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
    }

    private static void Reject(Action action, string code)
    {
        try { action(); throw new Exception("accepted " + code); }
        catch (ApiException ex) when (ex.Code == code) { }
    }

    private sealed class Idle : ISessionBackend
    {
        public string Route => "rdp";
        public bool Connected => false;
        public SessionIdentity? Current => null;
        public void Disconnect() => throw new Exception("RDP used");
        public Task LogoffAsync(uint id) => throw new Exception("RDP used");
    }

    public static async Task RunAsync(string root, string temporary)
    {
        Checks.Run();
        var old = JsonSerializer.Deserialize<HostSettings>("""{"language":"en"}""", Protocol.Json)!;
        Check(old is { SessionRoute: "rdp", FullCaptureMode: "auto", FullRefreshHz: 144, FullAudioMode: "relay",
            FullKeepAudio: false, FullRecoverAudioOnExit: true }, "old settings");
        Check(HostOptions.Parse(["--full"]) is { Route: "full", Connect: false } &&
            HostOptions.Parse(["--route","rdp"]).Route == "rdp" &&
            HostOptions.Parse(["--route","full","--connect"]).Connect, "route aliases");
        foreach (var hz in new[] { 30,60,120,144,165,173,240,333,360,480 })
        foreach (var mode in HostSettings.FullModes)
            (old with { SessionRoute = "full", FullRefreshHz = hz, FullCaptureMode = mode }).Validate();
        Check(HostOptions.Parse(["--full-hz","173"]).FullHz == 173, "custom Full rate");
        foreach (var args in new[] { new[]{"--route","test"}, new[]{"--full-hz","0"}, new[]{"--full-capture","eco"} })
        {
            try { HostOptions.Parse(args); throw new Exception("invalid options"); } catch (ArgumentException) { }
        }
        var record = new BrokerResult(true, 7, 123, 0, false, -1);
        int[] hello = [7,1920,1080,60,-10,0,0];
        var seat = FullSessionBackend.VerifyDisplay(record, 7, 123, hello);
        var id = seat.Identity;
        foreach (var stale in new[] { record with { SessionId = 8 }, record with { LogonTime = 124 }, record with { SignedOut = true } })
        {
            try { FullSessionBackend.VerifyDisplay(stale, 7, 123, hello); throw new Exception("stale Seat"); }
            catch (IOException) { }
        }
        int starts = 0;
        var full = new FullSessionBackend((worker, settings, password, ready, commands, token) =>
        {
            starts++;
            ready.SetResult(seat);
            while (BitConverter.ToInt32(commands.ReadAsync(token).AsTask().GetAwaiter().GetResult()) != (int)SeatCommand.Stop) { }
            return new(true,7,123,0,true,0);
        }, current => current == id);
        var coordinator = new SessionCoordinator(new Idle(),full);
        coordinator.Select("full",false);
        Check(coordinator.IsFull && !full.Active, "no ActiveX or login on selection");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await full.ConnectAsync("", old, "fixture", limit.Token);
        Check(full.Connected && full.Current == id && full.Display.Width == 1920, "seat handshake");
        full.Key(30,false,false,false);
        full.ReleaseAll();
        Check(full.Active && full.Connected, "hide preserves Seat");
        full.Disconnect();
        Reject(() => SessionCoordinator.RequireQuit(full.Active), "full_session_active");
        Reject(() => coordinator.Select("rdp",false), "session_route_busy");
        full.Reconnect();
        Check(starts == 1 && full.Current == id && !full.Matches(id with { Generation = Guid.NewGuid() }), "reuse login");
        await full.LogoffAsync(7);
        full.Finish();
        coordinator.Select("rdp",false);
        Check(!full.Active && !coordinator.IsFull, "signout");
        var result = new BrokerResult(true,7,123,0,true,0);
        Check(JsonSerializer.SerializeToElement(result, Protocol.Json).GetProperty("confirmed").GetBoolean() &&
            !JsonSerializer.SerializeToElement(result with { ExitCode = 33 }, Protocol.Json).GetProperty("confirmed").GetBoolean(),
            "Full exit confirmation on the wire");
        var actualDisplay = new FullDisplay(1920, 1080, 144, 0, 0, 0);
        Check(actualDisplay.Matches(1920, 1080, 144) && !actualDisplay.Matches(1920, 1080, 120) && !actualDisplay.Matches(2560, 1440, 144),
            "actual display mode vs requested size and refresh");
        Check(result.AllowRecovery(true) && !result.AllowRecovery(false), "confirmed only");
        foreach (int code in new[]{33,34,35,36})
            Check(!(result with { ExitCode=code }).AllowRecovery(true), "uncertain logoff");
        Check((result with { ExitCode=32, Win32Error=1326 }).CredentialRejected &&
            !(result with { ExitCode=131, Win32Error=1326 }).CredentialRejected, "reject saved credential only on login error");

        string folder = Directory.CreateDirectory(Path.Combine(temporary, "Full-" + Guid.NewGuid().ToString("N"))).FullName;
        Directory.CreateDirectory(Path.Combine(folder,"logs"));
        File.WriteAllText(Path.Combine(folder, "logs", "seat.log"), "fixture");
        const string sid = "S-1-5-21-111-222-333-1001";
        foreach (bool logs in new[] { false, true })
        {
            var acl = FullRunDirectory.Permissions(sid, logs);
            var user = acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                .Single(rule => rule.IdentityReference.Value == sid);
            Check(acl.AreAccessRulesProtected && user.FileSystemRights.HasFlag(FileSystemRights.ReadAndExecute)
                && user.FileSystemRights.HasFlag(FileSystemRights.WriteData) == logs, "staging ACL");
        }
        string target = Path.Combine(folder,"credential.dat");
        var account = new AccountSnapshot("user","","user","fixture",false,null,null,false,null,1,false);
        Reject(() => FullSessionBackend.ValidateAccount(account with { IsBlankPassword=true }), "full_password_required");
        var legacy = new FullCredentials(folder, account.UserSid);
        legacy.Commit(legacy.Stage("fixture-密码",true));
        Check(SessionAuth.ImportLegacy(account,folder,target) && !legacy.Exists &&
            !SessionAuth.ImportLegacy(account,folder,target) && SessionAuth.TryLoadPassword(account,out string secret,target,false) &&
            secret == "fixture-密码", "legacy DPAPI import");
        string copy = Path.Combine(folder, "FullBroker.exe");
        FullRunDirectory.CopyVerified(target,copy);
        Check(File.ReadAllBytes(copy).SequenceEqual(File.ReadAllBytes(target)), "verified copy");
        try { FullRunDirectory.RejectLink(FileAttributes.Directory | FileAttributes.ReparsePoint); throw new Exception("junction"); }
        catch (IOException) { }
        FullRunDirectory.Clean(folder);
        Check(!Directory.Exists(folder), "clean staging");
        var values = new Dictionary<string,int?> { ["width"]=1920,["height"]=1200,["hz"]=144 };
        void Recover() => DisplayDefaults.Restore([new("width",1280,1920),new("height",720,1080),new("hz",null,144)],
            key => values[key],(key,value) => values[key]=value);
        Recover(); Recover();
        Check(values["width"]==1280 && values["height"]==1200 && values["hz"]==null, "external change and repeat recovery");
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root,"src","Host"),"*.cs",SearchOption.AllDirectories))
        {
            var source = File.ReadAllText(file);
            Check(!source.Contains("powershell.exe",StringComparison.OrdinalIgnoreCase) &&
                !source.Contains("pwsh.exe",StringComparison.OrdinalIgnoreCase), "no shell launch");
        }
    }
}
