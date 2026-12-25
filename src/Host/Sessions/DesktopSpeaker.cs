using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AlongDesk;

sealed class DesktopSpeaker : IAsyncDisposable
{
    const string Dll = "WinPcmFork.dll";
    [DllImport(Dll, CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern int WPF_StartRouter(string device, out nint router);
    [DllImport(Dll)] static extern void WPF_StopRouter(nint router);
    [DllImport(Dll)] static extern int WPF_Attach(nint router, int session);
    [DllImport(Dll)] static extern int WPF_Detach(nint router, int session);
    [DllImport(Dll)] static extern int WPF_SetVolume(nint router, int session, float gain, int mute);
    [DllImport(Dll)] static extern int WPF_GetStatus(nint router, out Status value);
    [StructLayout(LayoutKind.Sequential)]
    internal struct Status
    {
        public uint Capacity, ConsoleStreams, SecondaryStreams, PendingStreams, TappedStreams;
        public uint Overflows, LostEvents, RelayOverruns, RelayUnderruns, RelayStaleDrops;
        public int ReceiverReady, ApoConnected, RebindRequired;
    }

    readonly object gate=new();
    readonly Action<string> log;
    readonly bool keep;
    readonly DesktopMixer primary;
    readonly CancellationTokenSource stop=new();
    readonly Task monitor;
    private volatile AudioRouterStatus state = new(null, null, null, null);
    public AudioRouterStatus Snapshot => state;
    public bool? RebindRequired => state.RebindRequired;
    nint router;
    int full;

    DesktopSpeaker(string root, Action<string> log)
    {
        this.log=log;
        keep=File.Exists(Path.Combine(root,"keep-full-audio"));
        string device=File.ReadAllText(Path.Combine(root,"desktop-audio"));
        using var self=Process.GetCurrentProcess();
        int console=self.SessionId;
        Marshal.ThrowExceptionForHR(WPF_StartRouter(device,out router));
        try {
            primary=new(device,"AlongDesk · 主桌面",false,(gain,mute)=>Set(console,gain,mute),log);
            monitor=MonitorAsync(Path.Combine(root,"full.id"));
            log("desktopAudio=router-ready");
        }
        catch { WPF_StopRouter(router); throw; }
    }

    // The broker writes this protected ID before display setup. The validated seat
    // handshake also calls Attach, so a late or missing file never blocks login.
    async Task MonitorAsync(string file)
    {
        try {
            while(Volatile.Read(ref full)==0) {
                if(File.Exists(file)) {
                    try {
                        if(int.TryParse(File.ReadAllText(file),out int id) && id>0) { Attach(id); break; }
                    } catch(IOException) { }
                }
                await Task.Delay(20,stop.Token).ConfigureAwait(false);
            }
            // Default-device changes need not cause a mixer level change.
            while (!stop.IsCancellationRequested)
            {
                if (WPF_GetStatus(router, out var status) >= 0)
                {
                    if (status.RebindRequired != 0 && RebindRequired != true) log("full.audio_rebind_required");
                    lock (gate) state = new(status.ReceiverReady != 0, status.ApoConnected != 0, status.RebindRequired != 0, state.Muted);
                }
                else lock (gate) state = new(null, null, null, state.Muted);
                await Task.Delay(1000, stop.Token).ConfigureAwait(false);
            }
        } catch(OperationCanceledException) { }
        catch(Exception e) { log($"audioMonitor={e.Message}"); }
    }

    public void Attach(int session)
    {
        lock(gate) {
            if(full==session)return;
            if(full!=0)throw new InvalidDataException("Full 音频会话与登录不符。");
            Marshal.ThrowExceptionForHR(WPF_Attach(router,session));
            full=session;
            state = state with { Muted = !keep };
            if(keep)Set(full,1,0);
            log($"audioAttached={session} muted={!keep}");
        }
    }

    void Set(int session,float gain,int mute)
    {
        Marshal.ThrowExceptionForHR(WPF_SetVolume(router,session,gain,mute));
        log($"audio={session} gain={gain} mute={mute}");
    }

    internal static bool ValidVolume(float gain,int mute) => gain is >=0 and <=1 && mute is 0 or 1;

    public void FullVolume(float gain,int mute)
    {
        lock(gate) {
            if(router!=0 && full!=0 && ValidVolume(gain,mute))
            {
                Set(full,gain,mute);
                state = state with { Muted = mute != 0 };
            }
        }
    }

    public static async Task<DesktopSpeaker?> StartAsync(string root, Action<string> log)
    {
        if(!File.Exists(Path.Combine(root,"desktop-audio")))return null;
        if(!File.Exists(Path.Combine(root,AudioSetup.FileName)) || !File.Exists(Path.Combine(root,"WinPcmForkEffect.dll")))
            throw new InvalidOperationException("缺少主桌面音频安装组件。");
        return await Task.Run(() => {
            string device=DesktopAudioInstaller.Run(root)!;
            File.WriteAllText(Path.Combine(root,"desktop-audio"),device);
            log("audioRouter");
            return new DesktopSpeaker(root,log);
        });
    }

    public async ValueTask DisposeAsync()
    {
        if(router==0)return;
        stop.Cancel();
        await monitor;
        await Task.Run(()=>{
            primary.Dispose();
            lock(gate) {
                if(full!=0)WPF_Detach(router,full);
                WPF_StopRouter(router);
                router=0;
            }
            stop.Dispose();
        });
    }
}
