using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AlongDesk;

// One local Windows mixer entry per desktop. Only volume changes cross the seat pipe.
sealed class DesktopMixer : IDisposable
{
    const string Dll = "SessionAudio.dll";
    [DllImport(Dll, CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern int SA_StartMixer(string device, string name, bool mute, out nint mixer);
    [DllImport(Dll)] static extern int SA_ReadMixer(nint mixer, out float gain, out int mute);
    [DllImport(Dll)] static extern void SA_StopMixer(nint mixer);

    readonly ManualResetEventSlim stop = new();
    readonly Task worker;

    public DesktopMixer(string device, string label, bool muted, Action<float,int> change, Action<string> log)
    {
        worker=Task.Factory.StartNew(() => {
            nint mixer=0;
            try {
                Marshal.ThrowExceptionForHR(SA_StartMixer(device,label,muted,out mixer));
                (float,int) last=(-1,0);
                do {
                    Marshal.ThrowExceptionForHR(SA_ReadMixer(mixer,out float gain,out int mute));
                    if (last==(gain,mute)) continue;
                    change(gain,mute);
                    last=(gain,mute);
                } while (!stop.Wait(30));
            }
            catch(Exception e) { log($"mixer={label} error={e.Message}"); }
            finally { if(mixer!=0)SA_StopMixer(mixer); }
        },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
    }

    public void Dispose()
    {
        stop.Set();
        worker.GetAwaiter().GetResult();
        stop.Dispose();
    }
}

sealed class DesktopSpeaker : IAsyncDisposable
{
    const string Dll = "SessionAudio.dll";
    [DllImport(Dll, CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern int SA_StartRouter(string device, out nint router);
    [DllImport(Dll)] static extern void SA_StopRouter(nint router);
    [DllImport(Dll)] static extern int SA_Attach(nint router, int session);
    [DllImport(Dll)] static extern int SA_Detach(nint router, int session);
    [DllImport(Dll)] static extern int SA_SetVolume(nint router, int session, float gain, int mute);
    [DllImport(Dll)] static extern int SA_GetStatus(nint router, out Status value);
    [StructLayout(LayoutKind.Sequential)]
    struct Status { public uint Capacity, Primary, Secondary, Pending, Overflow, Lost, Ready; }

    readonly object gate=new();
    readonly Action<string> log;
    readonly bool keep;
    readonly DesktopMixer primary;
    readonly CancellationTokenSource stop=new();
    readonly Task early;
    nint router;
    int full;

    DesktopSpeaker(string root, Action<string> log)
    {
        this.log=log;
        keep=File.Exists(Path.Combine(root,"keep-full-audio"));
        string device=File.ReadAllText(Path.Combine(root,"desktop-audio"));
        using var self=Process.GetCurrentProcess();
        int console=self.SessionId;
        Marshal.ThrowExceptionForHR(SA_StartRouter(device,out router));
        try {
            primary=new(device,"AlongDesk · 主桌面",false,(gain,mute)=>Set(console,gain,mute),log);
            early=WatchLogin(Path.Combine(root,"full.id"));
            log("desktopAudio=router-ready");
        }
        catch { SA_StopRouter(router); throw; }
    }

    // The broker writes this protected ID before display setup. The validated seat
    // handshake also calls Attach, so a late or missing file never blocks login.
    async Task WatchLogin(string file)
    {
        try {
            while(Volatile.Read(ref full)==0) {
                if(File.Exists(file)) {
                    try {
                        if(int.TryParse(File.ReadAllText(file),out int id) && id>0) { Attach(id); return; }
                    } catch(IOException) { }
                }
                await Task.Delay(20,stop.Token).ConfigureAwait(false);
            }
        } catch(OperationCanceledException) { }
        catch(Exception e) { log($"earlyAudio={e.Message}"); }
    }

    public void Attach(int session)
    {
        lock(gate) {
            if(full==session)return;
            if(full!=0)throw new InvalidDataException("Full 音频会话与登录不符。");
            Marshal.ThrowExceptionForHR(SA_Attach(router,session));
            full=session;
            if(keep)Set(full,1,0);
            log($"audioAttached={session} muted={!keep}");
        }
    }

    void Set(int session,float gain,int mute)
    {
        Marshal.ThrowExceptionForHR(SA_SetVolume(router,session,gain,mute));
        if(SA_GetStatus(router,out var s)>=0)
            log($"audio={session} gain={gain} mute={mute} primary={s.Primary} full={s.Secondary} pending={s.Pending} overflow={s.Overflow} lost={s.Lost} ready={s.Ready}");
    }

    internal static bool ValidVolume(float gain,int mute) => gain is >=0 and <=1 && mute is 0 or 1;

    public void FullVolume(float gain,int mute)
    {
        lock(gate) {
            if(router!=0 && full!=0 && ValidVolume(gain,mute))Set(full,gain,mute);
        }
    }

    public static async Task<DesktopSpeaker?> StartAsync(string root, Action<string> log)
    {
        if(!File.Exists(Path.Combine(root,"desktop-audio")))return null;
        var installer=Path.Combine(root,"InstallDesktopAudio.ps1");
        if(!File.Exists(installer))throw new InvalidOperationException("缺少主桌面音频安装脚本。");
        var setup=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe")) {
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardError=true, WorkingDirectory=root,
            ArgumentList={"-NoProfile","-NonInteractive","-File",installer,"-BuildDirectory",root.TrimEnd('\\'),"-StageDevice"}
        };
        using var process=Process.Start(setup)!;
        string error=await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if(process.ExitCode!=0) {
            log($"desktopAudio=setup-failed {error}");
            throw new InvalidOperationException("无法启用主桌面音频插件。请检查 host.log，或使用 -NativeMainAudio。");
        }
        return await Task.Run(()=>new DesktopSpeaker(root,log));
    }

    public async ValueTask DisposeAsync()
    {
        if(router==0)return;
        stop.Cancel();
        await early;
        await Task.Run(()=>{
            primary.Dispose();
            lock(gate) {
                if(full!=0)SA_Detach(router,full);
                SA_StopRouter(router);
                router=0;
            }
            stop.Dispose();
        });
    }
}
