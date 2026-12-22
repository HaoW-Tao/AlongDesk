using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace AlongDesk;

record struct Notice(Reply Kind, int Generation, int Value, int Error, int InputAttempts)
{
    public CaptureMode Engine => Kind==Reply.Engine ? (CaptureMode)Value : CaptureMode.Auto;
    public int Session => Kind==Reply.Detached ? Value : 0;
}

// All commands and replies are five 32-bit words. Serialize capture and mixer replies.
// The child writes its session and display rate before the first command.
static class Route
{
    public static readonly string Root = AppContext.BaseDirectory;
    public static readonly string Logs = Path.Combine(Root, "logs");
    public static readonly string Run = new DirectoryInfo(Root).Name;
    public static string PipeName => "AlongDesk-" + Run;
    public static string Texture(int generation) => $@"Global\AlongDesk-{Run}-{generation}";
    public static string Log(string name) => Path.Combine(
        name=="seat.log" || name.StartsWith("capture-") ? Logs : Root, name);
    public static void Note(string name, string message)
    {
        try { File.AppendAllText(Log(name), $"{DateTime.Now:HH:mm:ss.fff} {message}\n"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    [DllImport("kernel32.dll")] internal static extern int WTSGetActiveConsoleSessionId();
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeClientProcessId(nint pipe, out int pid);
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerProcessId(nint pipe, out int pid);
    [DllImport("FullHost.dll")] internal static extern int WaitForDisplay(int session, out int hz);
    [DllImport("FullHost.dll")] static extern nint StartFullMute(int session);
    [DllImport("FullHost.dll")] static extern uint StopFullMute(nint monitor);

    public static NamedPipeServerStream Listen()
    {
        using var user = WindowsIdentity.GetCurrent();
        var acl = new PipeSecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new PipeAccessRule(user.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        File.WriteAllText(Path.Combine(Root, "host.id"), Environment.ProcessId.ToString());
        return NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 4096, 65536, acl);
    }

    public static async Task<(int Session, int Hz)> Accept(NamedPipeServerStream pipe, CancellationToken token)
    {
        await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
        byte[] hello = new byte[8];
        await pipe.ReadExactlyAsync(hello, token).ConfigureAwait(false);
        int session = BitConverter.ToInt32(hello, 0);
        if (session <= 0 || session == WTSGetActiveConsoleSessionId() ||
            !GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out int pid) ||
            File.ReadAllText(Path.Combine(Root, "seat.id")) != $"{session} {pid}")
            throw new IOException("会话进程身份不符。");
        using var peer = System.Diagnostics.Process.GetProcessById(pid);
        if (peer.SessionId != session) throw new IOException("会话编号不符。");
        return (session, BitConverter.ToInt32(hello, 4));
    }

    public static int Seat(int session)
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        if (session <= 0 || self.SessionId != session || session == WTSGetActiveConsoleSessionId()) return 142;
        nint audio = 0;
        try
        {
            string device=Path.Combine(Root,"desktop-audio");
            bool routed=File.Exists(device);
            bool muted=!File.Exists(Path.Combine(Root,"keep-full-audio"));
            if (!routed && muted) {
                audio = StartFullMute(session);
                Note("seat.log", audio == 0 ? "Full app mute unavailable" : "Full app mute enabled");
            }
            var policy=File.ReadAllText(Path.Combine(Root,"input.mode")) switch
            {
                "test" => new InputPolicy(true,true),
                "view" => new InputPolicy(false,true),
                "interactive" => new InputPolicy(false,false),
                _ => throw new InvalidDataException("未知输入模式。")
            };
            int rc = WaitForDisplay(session, out int hz);
            if (rc != 0) return rc;
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            pipe.Connect(8000);
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out int pid) ||
                File.ReadAllText(Path.Combine(Root, "host.id")) != pid.ToString()) return 142;
            using (var hello = new BinaryWriter(pipe, System.Text.Encoding.UTF8, true))
            {
                hello.Write(session);
                hello.Write(hz);
            }
            Note("seat.log", $"session={session} display=2560x1440 hz={hz}");
            using var mixer=routed ? new DesktopMixer(File.ReadAllText(device),"AlongDesk · Full",muted,
                (gain,mute)=>Write(pipe,(int)Reply.Volume,BitConverter.SingleToInt32Bits(gain),mute),
                message=>Note("seat.log",message)) : null;
            try { Timing.WriteInfo(Logs, "seat"); }
            catch (Exception e) { Note("seat.log", e.Message); }
            return new LocalSeat(pipe, session, policy).Run();
        }
        catch (Exception e) { Note("seat.log", e.ToString()); return 145; }
        finally {
            if (audio != 0) Note("seat.log", $"Full app mutes applied={StopFullMute(audio)}");
        }
    }

    public static void Write(Stream pipe, int op, int a=0, int b=0, int c=0, int d=0)
    {
        Span<int> packet = stackalloc int[] { op, a, b, c, d };
        lock(pipe)pipe.Write(MemoryMarshal.AsBytes(packet));
    }
}

sealed class Sender
{
    readonly Stream pipe;
    public readonly ConcurrentQueue<Notice> Notices = new();
    public readonly Task Reader;
    public bool Broken { get; private set; }

    readonly InputPolicy policy;
    public Sender(Stream pipe, InputPolicy policy, DesktopSpeaker? speaker)
    {
        this.policy=policy;
        this.pipe = pipe;
        Reader = Task.Factory.StartNew(()=>Read(speaker), TaskCreationOptions.LongRunning);
    }

    void Read(DesktopSpeaker? speaker)
    {
        Span<int> p = stackalloc int[5];
        try
        {
            while (true)
            {
                pipe.ReadExactly(MemoryMarshal.AsBytes(p));
                // This authenticated peer can only adjust its own desktop.
                if ((Reply)p[0]==Reply.Volume) {
                    speaker?.FullVolume(BitConverter.Int32BitsToSingle(p[1]),p[2]);
                    continue;
                }
                Notices.Enqueue(new((Reply)p[0], p[1], p[2], p[3], p[4]));
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
    }

    public void Send(Command op, int a=0, int b=0, int c=0, int d=0)
    {
        if (Broken || !policy.Allows(op)) return;
        if (op == Command.SetViewOnly)
        {
            policy.SetViewOnly(a!=0);
            a=policy.ViewOnly?1:0;
        }
        try { Route.Write(pipe, (int)op, a, b, c, d); }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { Broken = true; }
    }
    public void Key(int scan, bool up=false, bool extended=false, int vk=0) =>
        Send(Command.Key, scan, (up ? 2 : 0) | (extended ? 1 : 0), vk);
}
