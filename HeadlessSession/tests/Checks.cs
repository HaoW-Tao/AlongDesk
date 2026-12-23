using System.Security.Cryptography;
using AlongDesk;

// Use only synthetic credentials under the test output. No host, WTS, registry, capture or input calls.
static class Checks
{
    static int checks;
    static async Task SpeakerChecks()
    {
        string key=Guid.NewGuid().ToString("N");
        var dir=Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,"speaker-"+key));
        var file=Path.Combine(dir.FullName,"desktop-audio");
        try
        {
            Expect(await DesktopSpeaker.StartAsync(dir.FullName,_=>{})==null,"native audio opt-out");
            File.WriteAllText(file,"1");
            bool blocked=false;
            try { await DesktopSpeaker.StartAsync(dir.FullName,_=>{}); }
            catch(InvalidOperationException){blocked=true;}
            Expect(blocked,"missing staged installer fails before login");
            foreach(float level in new[]{0f,0.5f,1f})
                Expect(DesktopSpeaker.ValidVolume(level,0) && DesktopSpeaker.ValidVolume(level,1),"mixer gain and mute");
            foreach(float level in new[]{-1f,1.1f,float.NaN,float.PositiveInfinity})
                Expect(!DesktopSpeaker.ValidVolume(level,0),"invalid mixer gain");
            Expect(!DesktopSpeaker.ValidVolume(0.5f,2),"invalid mute");
        }
        finally {File.Delete(file);dir.Delete();}
    }
    static void Expect(bool condition, string description)
    {
        if(!condition)throw new InvalidOperationException(description);
        ++checks;
    }

    static void CredentialCases()
    {
        string folder=Path.Combine(AppContext.BaseDirectory,"fixture-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var store=new FullCredentials(folder,"fixture-A");
        var other=new FullCredentials(folder,"fixture-B");
        string first="测试 "+Guid.NewGuid().ToString("N");
        string second=Guid.NewGuid().ToString("N")+" !";
        try
        {
            Expect(!store.Exists && !store.Available,"first connection");
            store.Commit(store.Stage(first,false));
            Expect(!store.Exists,"opt-out");
            var pending=store.Stage(first,true);
            Expect(pending!=null && !store.Available,"no file before handshake");
            store.Commit(pending);
            Expect(store.Available && store.Load()==first,"remember after handshake");
            Expect(!other.Available,"profile separation");
            var reopened=new FullCredentials(folder,"fixture-A");
            Expect(reopened.Load()==first,"later launch");
            _=store.Stage(second,true);
            Expect(store.Load()==first,"failed replacement not committed");
            store.Commit(store.Stage(second,false));
            Expect(store.Load()==first,"one-time override");
            store.RejectIfNeeded(false,32,"1326");
            store.RejectIfNeeded(true,32,"5");
            store.RejectIfNeeded(true,131,"1326");
            Expect(store.Available,"unrelated failure keeps stored login");
            store.RejectIfNeeded(true,32,"1326");
            Expect(store.Exists && store.Rejected && !store.Available,"rejected login disables reuse");
            store.Commit(store.Stage(second,true));
            Expect(store.Available && store.Load()==second,"explicit replacement");
            File.WriteAllBytes(Path.Combine(folder,"fixture-A.dat"),[0,1,2,3]);
            bool failed=false;
            try { _=store.Load(); } catch(CryptographicException) { failed=true; }
            Expect(failed,"damaged data cannot become a login");
            store.Clear();
            Expect(!store.Exists && !store.Rejected && !store.Available,"clear");
            Expect(!Directory.EnumerateFiles(folder).Any(),"no temp artifacts");
        }
        finally
        {
            store.Clear();
            other.Clear();
            Directory.Delete(folder);
        }
    }

    static void OptionsAndInput()
    {
        foreach(string mode in new[]{"Auto","DXGI","WGC"})
        foreach(int hz in new[]{120,144,240,333})
        {
            var job=LaunchOptions.Parse(["--connect",mode,hz.ToString(),"--test-mode","--auto-connect"]);
            Expect(job!=null && job.Capture.ToString()==mode && job.Hz==hz && job.AutoConnect &&
                job.ViewOnly && job.ReadOnly(false) && job.SuppressStartup(false),"test locks "+mode+hz);
        }
        Expect(LaunchOptions.Parse(["--connect","0","144"])==null,"unknown capture");
        Expect(LaunchOptions.Parse(["--connect","DXGI","60"])==null,"unknown rate");
        Expect(LaunchOptions.Parse(["--connect","WGC","144","--password"])==null,"no password flags");
        var gate=new InputPolicy(true,false);
        foreach(bool enable in new[]{true,false,true,false})
        {
            gate.SetViewOnly(enable);
            foreach(var op in new[]{Command.Move,Command.Button,Command.Key,Command.Wheel})
                Expect(!gate.Allows(op),"no test input "+op);
            foreach(var op in new[]{Command.Start,Command.Release,Command.Detach,Command.Stop})
                Expect(gate.Allows(op),"management allowed "+op);
        }
        var regular=new InputPolicy(false,true);
        Expect(!regular.Allows(Command.Key),"view only");
        regular.SetViewOnly(false);
        Expect(regular.Allows(Command.Key),"normal manual control");
        regular.SetViewOnly(true);
        Expect(!regular.Allows(Command.Button) && regular.Allows(Command.Release),"release on view only");
    }

    static bool CheckPreview(bool rate=true,int session=42,int id=2,int presents=1,int? attempts=0,
                             CaptureMode forced=CaptureMode.DXGI,string error="")
    {
        var probe=new PreviewCheck(42,rate);
        probe.Begin(1);
        probe.Record(42,1,CaptureMode.WGC,1,0,""); // Auto may fall back.
        probe.Begin(2);
        probe.Record(session,id,forced,presents,attempts,error);
        probe.Begin(3);
        probe.Record(42,3,CaptureMode.WGC,1,0,"");
        return probe.Passed;
    }
    static void InputState()
    {
        // A list is the only sink. The native injector is not part of this project.
        List<SessionInput.Native> events=[];
        var input=new SessionInput(e=>{ events.Add(e);return true; },2560,1440);
        input.Key(42,0,0);
        input.Key(42,0,0);
        input.Key(29,1,0);
        input.Button(2);
        input.Button(128|(2<<16));
        input.Release();
        Expect(events.Count==9,"autorepeat releases once");
        Expect(events.Count(e=>e.type==1 && e.scan==42 && e.keyFlags==10)==1,"Shift up");
        Expect(events.Any(e=>e.type==1 && e.scan==29 && e.keyFlags==11),"extended key up");
        Expect(events.Any(e=>e.type==0 && e.flags==4),"left up");
        Expect(events.Any(e=>e.type==0 && e.flags==256 && e.data==2),"side button up");
        input.Release();
        input.Key(42,2,0);
        input.Button(4);
        Expect(events.Count==9,"repeat release is harmless");
        input.Move(-3,1700);
        Expect(events[^1].x==12 && events[^1].y==65513 && events[^1].flags==0x8001,"absolute clamp");
        input.Wheel(-120,true);
        Expect(events[^1].data==-120 && events[^1].flags==4096,"horizontal wheel");
        input.Wheel(120,false);
        Expect(events[^1].data==120 && events[^1].flags==2048,"vertical wheel");
        int calls=0;
        var retry=new SessionInput(e=>++calls!=2,2560,1440);
        retry.Button(2);
        retry.Release();
        retry.Release();
        Expect(calls==3 && retry.Failed==1,"failed release remains tracked");
    }

    static void StartupCases()
    {
        byte[] enabled=new byte[12];
        enabled[0]=2;
        byte[] disabled=new byte[12];
        disabled[0]=3;
        Expect(StartupApproval.Enabled(null) && StartupApproval.Enabled(enabled),"startup candidates");
        Expect(!StartupApproval.Enabled(disabled) && !StartupApproval.Enabled("unknown") &&
               !StartupApproval.Enabled(new byte[4]),"preserve unsupported and disabled entries");
        Expect(StartupApproval.Matches(null,null) && !StartupApproval.Matches(enabled,null),"missing value");
        Expect(StartupApproval.Matches(disabled,disabled.ToArray()),"restore only own write");
        var changed=disabled.ToArray();
        changed[9]=1;
        Expect(!StartupApproval.Matches(changed,disabled),"external change preserved");
    }

    public static void Run()
    {
        Expect(LaunchOptions.Parse(["--connect","Auto","144"])!.CheckAudio,"audio check default");
        Expect(!LaunchOptions.Parse(["--connect","Auto","144","--skip-audio-check"])!.CheckAudio,"audio opt out");
        var audio=AudioReport.Parse("""{"status":"silent","appPeak":0.00128,"outputPeak":0,"volume":0.39,"endpoint":"speaker","restarted":false,"approvalRequired":false,"dependents":["LightingService"]}""");
        Expect(audio.CanRepair && audio.Dependents.SequenceEqual(["LightingService"]),"show affected service");
        Expect(!(audio with {ApprovalRequired=true}).CanRepair,"dependent approval required");
        Expect(!(audio with {Error="restore failed"}).CanRepair,"no retry after a failed service restoration");
        Expect(!AudioReport.Parse("""{"status":"error","error":"unavailable"}""").CanRepair,"sparse setup error");
        foreach(string status in new[]{"muted","unknown","output","approvalRequired","error","deferred"}) {
            Expect(!(audio with {Status=status}).CanRepair,"never restart on "+status);
        }
        Expect(!(audio with {Restarted=true}).CanRepair,"no restart loop");
        Expect(!AudioReport.Parse("""{"status":"silent","endpoint":"speaker","dependents":[]}""").CanRepair,"incomplete measurement");
        OptionsAndInput();
        StartupCases();
        SpeakerChecks().GetAwaiter().GetResult();
        InputState();
        CredentialCases();
        Expect(CheckPreview(),"three attachments");
        Expect(!CheckPreview(rate:false),"display readback mismatch");
        Expect(!CheckPreview(session:43),"wrong session");
        Expect(!CheckPreview(id:1),"stale generation");
        Expect(!CheckPreview(presents:0),"missing frame");
        Expect(!CheckPreview(attempts:null),"no detach ack");
        Expect(!CheckPreview(attempts:1),"unexpected input");
        Expect(!CheckPreview(forced:CaptureMode.WGC),"explicit DXGI cannot switch");
        Expect(!CheckPreview(error:"capture failed"),"capture failure");
        Console.WriteLine($"{checks} checks passed");
    }
}
