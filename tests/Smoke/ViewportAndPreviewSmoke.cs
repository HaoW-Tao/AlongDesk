using System.Text.Json;
using AlongDesk;
using Input = AlongDesk.NativeDesktop.Input;
using MouseInput = AlongDesk.NativeDesktop.MouseInput;

internal static class ViewportAndPreviewSmoke
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    public static async Task RunAsync()
    {
        CheckPacing();
        foreach (Size desktop in new Size[] { new(1280,720), new(1920,1080), new(2560,1440), new(3840,2160),
                     new(3440,1440), new(1371,769), new(8192,480), new(640,8192) })
        foreach (int dpi in new[] { 96,120,144,192 })
        foreach (Rectangle? crop in new Rectangle?[] { null, new(63,95,405,271) })
        foreach (bool smart in new[] { true, false })
        {
            Size client = new(703*dpi/96, 509*dpi/96);
            var map = ViewportTransform.Create(desktop, client, crop, smart);
            var s = map.Source;
            var d = map.Draw;
            Check(s == (crop ?? new Rectangle(Point.Empty, desktop)), "source rectangle");
            Check(!smart ? d.Size == s.Size : Math.Abs((long)d.Width*s.Height - (long)d.Height*s.Width) <= Math.Max(s.Width,s.Height)/2 &&
                Math.Abs(client.Width-d.Right-d.Left) <= 1 && Math.Abs(client.Height-d.Bottom-d.Top) <= 1, "letterbox");
            Point edge = new(s.Right-1, s.Bottom-1);
            Check(map.DesktopPoint(d.Location, false) == s.Location && map.ClientPoint(edge) == new Point(d.Right-1,d.Bottom-1), "corners");
            Check(map.DesktopPoint(new(d.X-1,d.Y),false) == null && map.DesktopPoint(new(d.Right,d.Bottom),false) == null, "bar press");
            Check(map.DesktopPoint(new(-999,-999),true) == s.Location && map.DesktopPoint(new(20000,20000),true) == edge, "drag and outside up");
            var offset = new Size(-3840,-1024);
            var screen = new Point(d.X+d.Width/3,d.Y+d.Height/2) + offset;
            Point clientPixel = screen - offset;
            var source = map.DesktopPoint(clientPixel,false)!.Value;
            var back = map.ClientPoint(source);
            Check(Math.Abs(clientPixel.X-back.X) <= Math.Ceiling(.5*d.Width/s.Width) &&
                Math.Abs(clientPixel.Y-back.Y) <= Math.Ceiling(.5*d.Height/s.Height), "DPI round trip");
        }

        PreviewOffer offer = new(1920,1080,333,0,7,[3,7]);
        PreviewPath[] Paths(PreviewOffer child, long[] host, bool full = true, string mode = "auto") =>
            PreviewNegotiation.Paths(child,host,mode,full).ToArray();
        var paths = Paths(offer,[7,3]);
        Check(paths[0] == new PreviewPath("dxgi",7,7) && paths[1] == new PreviewPath("wgc",7,7) &&
            paths[2] == new PreviewPath("wgc",3,3) && paths[3].Cpu, "preferred output, common cards, CPU last");
        Check(Paths(offer with { Output = null }, [7,3])[0].Mode == "wgc" &&
            Paths(offer with { Orientation = 1 }, [7])[0].Mode == "wgc" &&
            Paths(offer with { Output = null }, [7], true, "dxgi").Length == 0, "unsupported output");
        Check(Paths(offer,[3])[0] == new PreviewPath("wgc",3,3) && Paths(offer,[8])[0].Cpu &&
            Paths(offer,[8],false).Length == 0, "cross adapter fallbacks");
        Check(!PreviewNegotiation.Reprobe(PreviewNegotiation.Unsupported) && PreviewNegotiation.Reprobe(PreviewNegotiation.AccessLost) &&
            PreviewNegotiation.Reprobe(unchecked((int)0x887A0005)), "adapter loss");
        Check(PreviewNegotiation.Modes(true).SequenceEqual(["wgc","dxgi","dxgiSync"]) &&
            PreviewNegotiation.Modes(false).Length == 5 && PreviewNegotiation.Rates.Contains(333), "route benchmark");
        var score = new FrameSample("wgc").ScoreFrames([(1,1),(2901,2)],[0,2900],0);
        Check(score.Error == null && score.RdpInputFps == null && score.RdpOutputFps == null && score.ServerSkippedFps == null, "missing RemoteFX");
        using var pipe = new MemoryStream();
        await PreviewNegotiation.WriteAsync(pipe,new PreviewRequest("benchmark",333),default);
        await PreviewNegotiation.WriteAsync(pipe,offer,default);
        pipe.Position = 0;
        Check(await PreviewNegotiation.ReadAsync<PreviewRequest>(pipe,default) == new PreviewRequest("benchmark",333) &&
            (await PreviewNegotiation.ReadAsync<PreviewOffer>(pipe,default)).Output == 7, "distinct FPS and LUID");
        pipe.GetBuffer()[4]++;
        pipe.Position = 0;
        try { await PreviewNegotiation.ReadAsync<PreviewRequest>(pipe,default); throw new Exception("version accepted"); }
        catch (IOException) { }

        var first = new PreviewLifetime();
        var next = new PreviewLifetime();
        var start = next.StartAsync(first.StopAsync());
        Check(!first.Current && !start.IsCompleted, "late first frame or concurrent chain");
        first.Closed();
        await start;
        Check(next.Current && first.StopAsync().IsCompleted, "restart fence");
        next.Closed();

        List<MouseInput> trace = [];
        Task SendFake(Input[] events,string transport,bool repeat,CancellationToken token)
        {
            trace.AddRange(events.Select(e=>e.Data.Mouse));
            return Task.CompletedTask;
        }
        string[] names = ["left","right","middle","x1","x2"];
        var session = new InputSession(SendFake,SendFake);
        foreach (string name in names)
        {
            await session.MouseDownAsync(name,"rdp",default,10000);
            session.Renew("mouse:"+name,20000);
        }
        Check(session.OwnsVirtualKey(5) && session.OwnsVirtualKey(6) && await session.ReleaseAllAsync(), "leases");
        Check(trace.Count == 10 && trace[3].Flags == 128 && trace[3].Data == 1 && trace[4].Data == 2 &&
            trace.Any(m=>m.Flags == 256 && m.Data == 2) && trace.Any(m=>m.Flags == 256 && m.Data == 1), "XBUTTON data");
        List<SessionInput.Native> wire = [];
        var seat = new SeatInputs(e => { wire.Add(e); return true; },800,600);
        var batch = RdpInput.SeatBatch(JsonSerializer.SerializeToElement(new { events = new object[] {
            new { kind="button",button="x1",x=1,y=10 }, new { kind="button",button="x2",x=2,y=20 },
            new { kind="wheel",horizontal=true,delta=-120 }, new { kind="relative",dx=9,dy=-4 },
            new { kind="wheel",horizontal=true,delta=120 } } }),false,800,600);
        var receipt = seat.Execute(1,batch);
        Check(receipt.Executed == 5 && receipt.HeldButtons.Length == 2 && wire[^3].flags == 4096 && wire[^3].data == -120 &&
            wire[^2].flags == 1 && wire[^2].y == -4 && wire[^1].data == 120, "seat order");
        seat.Manual.Button(FullTransport.Button(3,false));
        seat.Manual.Release();
        Check(wire[^1].flags == 128 && seat.Execute(2,[]).InputReleased && wire[^1].flags == 256, "shared ownership");
        foreach (string tool in new[] { "desktop_click", "desktop_drag" })
            Check(McpTools.SelectToolset("all").Single(t=>t.Name==tool).InputSchema.GetProperty("properties")
                .GetProperty("button").GetProperty("enum").Deserialize<string[]>()!.SequenceEqual(names), "button schema");
        Relative();
    }

    private static void CheckPacing()
    {
        var wgc = new PreviewPath("wgc", 3, 3);
        Check(PreviewPacing.Applies(wgc, false, false) &&
            !PreviewPacing.Applies(wgc, true, false) && !PreviewPacing.Applies(wgc, false, true) &&
            !PreviewPacing.Applies(wgc with { Cpu = true }, false, false), "pacing scope");
        foreach (var mode in new[] { "dxgi", "dxgiSync", "eco" })
            Check(!PreviewPacing.Applies(wgc with { Mode = mode }, false, false), "explicit " + mode);

        const long frequency = 10_000_000;
        foreach (int hz in new[] { 24, 50, 59, 60, 75, 90, 120, 144, 165, 180, 240, 333, 360, 500 })
        {
            var equal = new PreviewPacing(hz, frequency);
            equal.SetMonitor(hz, 0);
            Check(equal.Synchronized, $"matched {hz} Hz");
            for (int i = 1; i <= hz; i++)
            {
                long t = i * frequency / hz;
                equal.Observe(t, t - frequency / hz);
            }
            Check(equal.Synchronized && equal.Status.MonitorHz == hz &&
                Math.Abs(equal.Status.SubmittedFps!.Value - hz) < .1, "one refresh of normal vsync");
        }

        var policy = new PreviewPacing(144, frequency);
        long now = 0;
        void Sample(int frames, int stalls = 0)
        {
            long start = now;
            long stall = frequency / 125; // 8 ms, nearly two refreshes at 240 Hz
            long rest = frequency / 2 - stalls * stall;
            for (int i = 1; i <= frames; i++)
            {
                now = i <= stalls ? now + stall :
                    start + stalls * stall + (i - stalls) * rest / (frames - stalls);
                policy.Observe(now, now - (i <= stalls ? stall : frequency / 1000));
            }
        }
        policy.SetMonitor(60, now);
        Check(policy.Synchronized, "fast producer");
        policy.SetMonitor(240, now);
        Check(!policy.Synchronized && policy.Status.SubmittedFps == null, "move to faster monitor");
        Sample(72);
        Check(!policy.Synchronized && policy.Status.SubmittedFps == 144, "slow producer");
        Sample(120);
        Check(policy.Synchronized, "observed rate overrides negotiated rate");
        Sample(110, 1);
        Check(policy.Synchronized, "ignore small rate changes and isolated stalls");
        Sample(80);
        Sample(110);
        Check(!policy.Synchronized, "do not oscillate near threshold");
        Sample(120);
        Check(policy.Synchronized, "resume synchronized");
        Sample(110, 25);
        Sample(120);
        Check(!policy.Synchronized, "sustained stalls back off");
        Sample(120); Sample(120); Sample(120);
        Check(policy.Synchronized, "recover after steady delivery");
        policy.Observe(now += frequency, null);
        Check(!policy.Synchronized && policy.Status.SubmittedFps == 0, "idle timeout is not a submission");
        policy.SetMonitor(144, now);
        policy.SetMonitor(1, now);
        Sample(72);
        Check(!policy.Synchronized && policy.Status.MonitorHz == null, "unknown output");
        var unknown = new PreviewPacing(0, frequency);
        unknown.SetMonitor(60, 0);
        for (int i = 1; i <= 30; i++) unknown.Observe(i * frequency / 60, i * frequency / 60);
        Check(unknown.Synchronized, "unknown child rate learns from submissions");
    }

    private sealed class Lease : IDisposable
    {
        public int Releases;
        public void Dispose() => Releases++;
    }

    private static void Relative()
    {
        int releases = 0;
        var capture = new RelativeMouseCapture(() => releases++);
        for (int bits = 0; bits < 64; bits++)
        {
            bool Flag(int index) => (bits & (1 << index)) != 0;
            bool allowed = RelativeMouseCapture.Allowed(Flag(0), Flag(1), Flag(2), Flag(3), Flag(4), Flag(5));
            Check(allowed == (bits == 7), "manual gate");
            if (!allowed)
            {
                var held = new Lease();
                capture.Enter(true, () => held);
                capture.ExitIfBlocked(allowed);
                Check(!capture.Active && held.Releases == 1, "manual state transition");
                try { capture.Enter(false, () => throw new Exception("acquired")); throw new Exception("unsafe capture"); }
                catch (ApiException e) when (e.Code=="viewer_required") { }
            }
        }
        foreach (var (message, parameter) in new (int,int)[] { (0x100,27), (0x104,27), (6,0), (5,1), (24,0), (2,0), (31,0), (0x2B1,7) })
        {
            var simulated = new Lease();
            capture.Enter(true, () => simulated);
            if (RelativeMouseCapture.ReleaseMessage(message,parameter)) capture.Exit();
            Check(!capture.Active && simulated.Releases == 1, $"message {message} failed to unlock");
        }
        Check(!RelativeMouseCapture.ReleaseMessage(6,1) && !RelativeMouseCapture.ReleaseMessage(0x100,65), "unexpected unlock");
        releases = 0;
        var lease = new Lease();
        capture.Enter(true, () => lease);
        Check(!capture.ExitIfBlocked(true) && capture.Active, "continued capture");
        List<(int,int)> trace = [];
        void Send(int x,int y) => trace.Add((x,y));
        for (int i=0; i<1000; i++)
        {
            capture.Delta(1, 100, 100, Send);
            capture.Delta(0, i+1, -1, Send);
        }
        capture.Exit();
        capture.Exit();
        capture.Delta(0,99,99,Send);
        Check(releases == 1 && lease.Releases == 1 && !capture.Active && trace.Count == 1000 && trace.Sum(p=>p.Item1) == 500500 &&
            trace.SequenceEqual(Enumerable.Range(1,1000).Select(i=>(i,-1))), "raw order, absolute filtering, unlock");
    }
}
