using System.IO.Pipes;
using System.Text.Json;
using AlongDesk;
using static AlongDesk.ComputerProtocol;

internal static class FullAutomationSmoke
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    private static async Task Reject(Task task, string code)
    {
        try { await task; throw new Exception("Expected " + code); }
        catch (ApiException e) when (e.Code == code) { }
    }

    private sealed class Backend(string route) : ISessionBackend
    {
        public string Route => route;
        public SessionIdentity? Current { get; set; }
        public bool Connected => Current != null;
        public void Disconnect() => throw new Exception("Unexpected disconnect");
        public Task LogoffAsync(uint id) => throw new Exception("Unexpected logoff");
    }

    public static async Task RunAsync(string temporary)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var agent = McpTools.SelectToolset("agent");
        var all = McpTools.SelectToolset("all");
        Check(agent.Length == 10 && all.Length == 31, "MCP tool counts");
        foreach (var tool in new[] { agent.Single(t => t.Name == "computer_open"), all.Single(t => t.Name == "desktop_host_start") })
            Check(tool.InputSchema.GetProperty("properties").GetProperty("route").GetProperty("enum")
                .Deserialize<string[]>()!.SequenceEqual(SessionCoordinator.Routes), "MCP route schema");
        Check(Digest(Json(new { route = "rdp" })) != Digest(Json(new { route = "full" })), "route digest");
        try { ValidateOpen(Json(new { openRequestId = "x", route = "other" })); throw new Exception("bad route"); }
        catch (ArgumentException) { }
        Check(Protocol.Version == "0.9" && ComputerProtocol.Version == 1, "wire version");
        var old = Json(new { instanceId = "legacy", hostSessionId = 1, childSessionId = 2, state = "ready", ready = true });
        Check(old.Deserialize<SessionStatus>(Protocol.Json)?.SessionRoute == "rdp", "legacy SessionStatus");
        ValidateOpen(Json(new { openRequestId = "legacy", defaultTransport = "rdp" }));
        string worker = Path.Combine(temporary, "alongdesk-worker.exe");
        Check(!ChildSessionApplications.AllowedPath(worker), "Seat visible");
        var child = new Backend("rdp") { Current = new("rdp", 4321123, 99, Guid.NewGuid()) };
        var coordinator = new SessionCoordinator(child, new Backend("full"));
        var id = coordinator.Refresh()!;
        var target = coordinator.Target(id.SessionId);
        var application = new ChildApplication("Seat", worker, [new(0, 0)], []);
        try { ChildSessionApplications.Terminate(target, application); throw new Exception("Seat admitted"); }
        catch (ArgumentException) { }
        child.Current = id with { LogonTime = 100 };
        await Reject(Task.Run(() => ChildSessionApplications.List(target)), "session_changed");
        await Reject(Task.Run(() => ChildSessionApplications.Terminate(target, application)), "session_changed");
        Check(!ChildSessionApplications.AllowedPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "AlongDesk", "FullRuns", "Full-test", "helper.exe")), "FullRuns visible");
        foreach (string route in SessionCoordinator.Routes)
        {
            await RouteAsync(route, limit.Token);
            await LaunchAsync(route, temporary, limit.Token);
        }
        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int fallbackCount = 0;
        void Deliver() { fallbackCount++; delivered.SetResult(); }
        Task Failed() => Task.FromException(new UnauthorizedAccessException());
        await ChildSessionProcessLauncher.DeliverAsync(Failed, () => delivered.Task, Deliver, limit.Token);
        await ChildSessionProcessLauncher.DeliverAsync(() => Task.CompletedTask, () => Task.CompletedTask, Deliver, limit.Token);
        try
        {
            await ChildSessionProcessLauncher.DeliverAsync(Failed, () => Task.CompletedTask, null, limit.Token);
            throw new Exception("Elevated helper silently downgraded");
        }
        catch (UnauthorizedAccessException) { }
        Check(fallbackCount == 1, "scheduler delivery");
        Recovery();
        await SeatAsync(limit.Token);
    }

    private static async Task RouteAsync(string route, CancellationToken token)
    {
        var options = new InteractiveDesktopLauncher.OnDemandLaunchOptions(true, true, true, null, null, null, DateTimeOffset.UtcNow, route);
        Check(Json(options).Deserialize<InteractiveDesktopLauncher.OnDemandLaunchOptions>(Protocol.Json) == options, "on-demand route");
        using MockHost mock = new() { Ready = false };
        var sessions = new ComputerSessions(mock.HostId, mock.InstanceId, Environment.ProcessPath!,
            _ => Task.FromResult(true), currentLogin: () => mock.Login);
        mock.ComputerEndpoint = sessions.DispatchAsync;
        Task server = mock.RunAsync();
        try
        {
            await using var sdk = new AlongDeskClient(mock.HostId, Environment.ProcessPath!);
            var start = Json(await InteractiveDesktopLauncher.EnsureHostAsync(mock.HostId, Json(new
                { route, connect = true, waitReady = true, hostExecutable = Path.Combine(AppContext.BaseDirectory, "absent.exe") }), token));
            Check(start.Flag("alreadyRunning") && start.GetProperty("session").Text("sessionRoute") == route, "host.start route");
            Check((await sdk.ConnectAsync(null, token)).SessionRoute == route, "legacy connect lost selected route");
            string other = route == "full" ? "rdp" : "full";
            await Reject(sdk.ConnectAsync(other, token), "session_route_busy");
            var caps = await sdk.CallHostAsync("host.capabilities", cancellationToken: token);
            Check(caps.GetProperty("sessionRoutes").GetArrayLength() == 2 && caps.GetProperty("fullSession").Flag("automation"), "Full automation");
            var status = await ComputerGateway.CallAsync(mock.HostId, "computer.status", Json(new { }), null, token);
            Check(status.Text("sessionRoute") == route, "status route");
            await Reject(ComputerGateway.CallAsync(mock.HostId, "computer.open", Json(new { route = other, openRequestId = "conflict" }), null, token), "session_route_busy");
            await Reject(sdk.CallHostAsync("computer.open", new { route, openRequestId = "old",
                _generation = Guid.NewGuid(), _instance = mock.InstanceId, _child = mock.ChildId }, token), "session_changed");
            Check(mock.Launches == 0, "route conflict launched a Worker");
        }
        finally { mock.Dispose(); await server; }
    }

    private static async Task LaunchAsync(string route, string folder, CancellationToken token)
    {
        var rdp = new Backend("rdp");
        var full = new Backend("full");
        var sessions = new SessionCoordinator(rdp, full);
        sessions.Select(route, false);
        var backend = (Backend)sessions.Active;
        uint id = ProcessIdentity.Current().SessionId;
        var login = backend.Current = new(route, id, 100, Guid.NewGuid());
        sessions.Refresh();
        var target = sessions.Target(id, login.Generation);
        using ProcessLaunchService launches = new();
        string name = "AlongDesk-Launch-" + Guid.NewGuid().ToString("N");
        using var pipe = ProcessLaunchService.CreatePipe(name);
        var helper = LaunchHelper.RunAsync(name, id);
        await pipe.WaitForConnectionAsync(token);
        var request = new LaunchRequest(Environment.ProcessPath!, "--profile-fixture", folder, Json(new { }), id,
            "profile-" + route, folder, CaptureOutput: true, WaitSeconds: 5, RequireElevation: true);
        var result = Json((await launches.CompleteHandshakeAsync(request, pipe, token, token, target))!);
        Check(await helper == 0 && result.Text("profileName") == request.ProfileName && result.Text("stdout")?.Trim() == request.ProfileName,
            "profile or captured output lost");
        Check(Json((await launches.GetAsync(result, true, token))!).Text("state") == "exited", "wait");
        Check(Json((await launches.GetAsync(result, false, token))!).Text("state") == "exited", "get");
        foreach (var reused in new[] { login with { LogonTime = 101 }, login with { Generation = Guid.NewGuid() } })
        {
            backend.Current = reused;
            sessions.Refresh();
            await Reject(Task.Run(target.Require), "session_changed");
            await Reject(Task.Run(() => ChildSessionApplications.List(target)), "wrong_session");
            await Reject(launches.GetAsync(result, false, token), "session_changed");
        }
    }

    private static void Recovery()
    {
        Check(StartupSuppression.ReadyHold("rdp").TotalSeconds == 90 && StartupSuppression.ReadyHold("full").TotalSeconds == 45, "startup timing");
        Check(StartupSuppression.JournalPaths.SequenceEqual(new[] { @"SOFTWARE\AlongDesk\StartupRecovery",
            @"SOFTWARE\AlongDeskLab\HeadlessSession\StartupRecovery" }), "recovery keys");
        foreach (var path in StartupSuppression.JournalPaths)
        {
            byte[] disabled = [3,1,2], original = [2,0,0], external = [3,4,5];
            var record = JsonSerializer.Serialize(new { Disabled = disabled, Entries = new[]
            {
                new StartupSuppression.Entry(false, "Run", "saved", original),
                new StartupSuppression.Entry(true, "Run32", "edited", null)
            }});
            var values = new Dictionary<string, byte[]?> { ["saved"] = disabled, ["edited"] = external };
            bool clear = StartupSuppression.RestoreRecord(record, (entry, expected) =>
            {
                if (StartupSuppression.Owned(values[entry.Name], expected)) values[entry.Name] = entry.Original;
            });
            Check(clear && values["saved"]!.SequenceEqual(original) && values["edited"] == external, path);
        }
    }

    private static async Task SeatAsync(CancellationToken token)
    {
        List<SessionInput.Native> inputs = [];
        var owners = new SeatInputs(e => { if (e.type == 1 && e.scan == 99) return false; inputs.Add(e); return true; }, 800, 600);
        owners.Manual.Key(30, 0, 0);
        var partial = owners.Execute(1, [new(SeatCommand.Key, 31), new(SeatCommand.Key, 99), new(SeatCommand.Move, 1, 1)]);
        Check(partial is { Executed: 1, ErrorCode: "input_failed", InputReleased: false } && partial.HeldKeys.SequenceEqual([31]), "partial input");
        owners.Manual.Release();
        Check(inputs.Last().scan == 30 && owners.Execute(2, [new(SeatCommand.Wheel, 120)]).HeldKeys.SequenceEqual([31]), "focus released Worker");
        owners.Manual.Key(31, 0, 0);
        int held = inputs.Count;
        Check(owners.Execute(3, []).InputReleased && inputs.Count == held, "Worker released manual key");
        owners.Manual.Release();
        Check(inputs.Count == held + 1 && inputs.Last().scan == 31, "shared hold leaked");
        var login = new SessionIdentity("full", 44, 12, Guid.NewGuid());
        FullSessionBackend backend = null!;
        backend = new((_, _, _, ready, commands, ct) =>
        {
            ready.SetResult(new(login, new(800,600,144,0,0,0)));
            while (true)
            {
                var packet = commands.ReadAsync(ct).AsTask().GetAwaiter().GetResult();
                using var stream = new MemoryStream(packet);
                int[] h = FullTransport.ReadAsync(stream, 3, ct).GetAwaiter().GetResult();
                if (h[0] == (int)SeatCommand.Stop) return new(true,44,12,0,true,0);
                if (h[0] == (int)SeatCommand.Release) { owners.Manual.Release(); continue; }
                if (h[0] == (int)SeatCommand.Display)
                {
                    var request = FullTransport.BodyAsync<DisplayRequest>(stream, h[2], ct).GetAwaiter().GetResult();
                    Check(request == new DisplayRequest(1920,1080,333), "display request");
                    var mode = new FullDisplay(1920,1080,144,0,0,0);
                    owners.Resize(mode.Width, mode.Height);
                    using var ack = new MemoryStream(FullTransport.Frame(SeatCommand.DisplayResult, h[1], new DisplayReply(0, mode)));
                    try { backend.ReadSeatAsync(ack, null, ct).GetAwaiter().GetResult(); }
                    catch (EndOfStreamException) { }
                    continue;
                }
                if (h[0] != (int)SeatCommand.Batch) throw new Exception("unexpected Seat message");
                var items = FullTransport.BodyAsync<SeatEvent[]>(stream, h[2], ct).GetAwaiter().GetResult();
                var receipt = owners.Execute(h[1], items);
                if (items is [{ Kind: SeatCommand.Key, A: 41 }]) continue; // Lost reply after real fixture insertion.
                using var reply = new MemoryStream(FullTransport.Frame(SeatCommand.Receipt, h[1], receipt));
                try { backend.ReadSeatAsync(reply, null, ct).GetAwaiter().GetResult(); }
                catch (EndOfStreamException) { }
            }
        }, current => current == login);
        await backend.ConnectAsync("", new HostSettings(), "", token);
        var events = RdpInput.SeatBatch(Json(new { events = new object[] {
            new { kind = "key", scanCode = 40, extended = false, repeat = false, up = false },
            new { kind = "button", button = "left", x = 320, y = 100, up = false },
            new { kind = "move", x = 500, y = 120 }, new { kind = "wheel", delta = 120 } } }), false, 800, 600);
        var result = Json((await backend.ForwardAsync(events))!);
        Check(result.Text("transport") == "rdp" && result.Text("effectiveTransport") == "sendInput" &&
            result.Text("sessionRoute") == "full" && !result.Flag("inputReleased") && !backend.WorkerReleased &&
            result.GetProperty("receipt").Int("executed") == 4 && result.Int("heldButtons") == 1, "hidden Seat receipt");
        var mode = await backend.ResizeAsync(new(1920,1080,333));
        Check(mode.RefreshHz == 144 && backend.Display.Width == 1920 && backend.Current == login && !backend.WorkerReleased,
            "online readback must preserve the login and Worker holds");
        owners.Manual.Move(959, 539);
        Check(Math.Abs(inputs.Last().x - 32768) < 30, "updated input normalization");
        backend.ReleaseAll();
        Check(!backend.WorkerReleased && await backend.ReleaseWorkerAsync(), "release acknowledgement");
        await Reject(backend.SubmitAsync([new(SeatCommand.Key, 41)]), "input_release_unconfirmed");
        Check(!backend.WorkerReleased && await backend.ReleaseWorkerAsync(), "lost receipt was assumed released");
        await backend.LogoffAsync(login.SessionId);
        backend.Finish();
    }
}
