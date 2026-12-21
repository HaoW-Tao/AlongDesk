using System.Runtime.InteropServices;

namespace AlongDesk;

static class DesktopLink
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Adapter { public int Low, High; }
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate void EngineChanged(CaptureMode engine, int error);

    [DllImport("Desk2K.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    public static extern int StartLink(string log, string name, int session, string sid, ref Adapter adapter);
    [DllImport("Desk2K.dll")] public static extern int SetPreview(nint hwnd, uint sync);
    [DllImport("Desk2K.dll")] public static extern int ShowNext();
    [DllImport("Desk2K.dll")] public static extern int Capture(CaptureMode requested, EngineChanged changed);
    [DllImport("Desk2K.dll")] public static extern int StopCapture();
    [DllImport("Desk2K.dll")] public static extern int EndLink();
    public static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }
}

// Keep this process and the authenticated control pipe alive between viewers.
// Only the input thread invokes SendInput. The capture thread publishes status back to the viewer.
sealed class LocalSeat(Stream pipe, int session, InputPolicy policy)
{
    [DllImport("user32.dll", SetLastError=true)]
    static extern uint SendInput(uint count,ref SessionInput.Native data,int bytes);

    // Never inject in a test run, even if a future handler bypasses the packet filter.
    readonly SessionInput input = new(e => !policy.ViewOnly &&
        session!=Route.WTSGetActiveConsoleSessionId() && SendInput(1,ref e,40)==1);
    int generation;
    Task? capture;
    volatile bool active;
    volatile bool stopping;
    bool linkOpen;

    void Report(Reply kind, CaptureMode engine = CaptureMode.Auto, int error = 0, int attempts = 0)
    {
        try { Route.Write(pipe, (int)kind, generation, kind==Reply.Detached?session:(int)engine, error, attempts); }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { pipe.Dispose(); }
    }

    void Start(int next, CaptureMode requested, DesktopLink.Adapter adapter)
    {
        if (next <= generation || linkOpen || !Enum.IsDefined(requested)) throw new InvalidDataException();
        generation = next;
        stopping = false;
        try
        {
            int hr = DesktopLink.StartLink(Route.Log($"capture-{next}.log"), Route.Texture(next), 0, "", ref adapter);
            linkOpen = true;
            DesktopLink.Check(hr);
            capture = Task.Factory.StartNew(() =>
            {
                try
                {
                    DesktopLink.Check(DesktopLink.Capture(requested, (engine, error) =>
                    {
                        active = !stopping && engine != CaptureMode.Auto;
                        Report(Reply.Engine, engine, error);
                    }));
                    if (!stopping) throw new IOException("捕获意外停止。");
                }
                catch (Exception e) { Failed(e); }
                finally { active = false; }
            }, TaskCreationOptions.LongRunning);
        }
        catch (Exception e) { Failed(e); }
    }

    void Failed(Exception e)
    {
        active = false;
        Route.Note("seat.log", $"generation={generation} {e}");
        if (!stopping) Report(Reply.Failed, error:e.HResult);
    }

    void Detach()
    {
        stopping = true;
        active = false;
        input.Release();
        if (linkOpen)
        {
            DesktopLink.StopCapture();
            capture?.GetAwaiter().GetResult();
            DesktopLink.EndLink();
            capture = null;
            linkOpen = false;
        }
        Route.Note("seat.log", $"detached={generation} {input.Summary}");
    }

    public int Run()
    {
        Span<int> p = stackalloc int[5];
        try
        {
            for (;;)
            {
                pipe.ReadExactly(MemoryMarshal.AsBytes(p));
                var op=(Command)p[0];
                if(!policy.Allows(op))continue;
                switch (op)
                {
                    case Command.Start:
                        Start(p[1], (CaptureMode)p[2], new() { Low=p[3], High=p[4] });
                        break;
                    case Command.Detach:
                        Detach();
                        Report(Reply.Detached, attempts:input.Events + input.Failed);
                        break;
                    case Command.Stop: return 0;
                    case Command.Release: input.Release(); break;
                    case Command.SetViewOnly:
                        input.Release();
                        policy.SetViewOnly(p[1]!=0);
                        break;
                    case Command.Key when active: input.Key(p[1],p[2],p[3]); break;
                    case Command.Move when active: input.Move(p[1],p[2]); break;
                    case Command.Button when active: input.Button(p[1]); break;
                    case Command.Wheel when active: input.Wheel(p[1],p[2]!=0); break;
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            Route.Note("seat.log", "Host channel lost.");
            return 146;
        }
        finally { Detach(); }
    }
}
