using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AlongDesk;

// One local Windows mixer entry per desktop. Only volume changes cross the seat pipe.
sealed class DesktopMixer : IDisposable
{
    const string Dll = "WinPcmFork.dll";
    [DllImport(Dll, CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern int WPF_StartMixer(string device, string name, bool mute, out nint mixer);
    [DllImport(Dll)] static extern int WPF_ReadMixer(nint mixer, out float gain, out int mute);
    [DllImport(Dll)] static extern void WPF_StopMixer(nint mixer);

    readonly ManualResetEventSlim stop = new();
    readonly Task worker;

    public DesktopMixer(string device, string label, bool muted, Action<float,int> change, Action<string> log)
    {
        worker=Task.Factory.StartNew(() => {
            nint mixer=0;
            try {
                Marshal.ThrowExceptionForHR(WPF_StartMixer(device,label,muted,out mixer));
                (float,int) last=(-1,0);
                do {
                    Marshal.ThrowExceptionForHR(WPF_ReadMixer(mixer,out float gain,out int mute));
                    if (last==(gain,mute)) continue;
                    change(gain,mute);
                    last=(gain,mute);
                } while (!stop.Wait(30));
            }
            catch(Exception e) { log($"mixer={label} error={e.Message}"); }
            finally { if(mixer!=0)WPF_StopMixer(mixer); }
        },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
    }

    public void Dispose()
    {
        stop.Set();
        worker.GetAwaiter().GetResult();
        stop.Dispose();
    }
}
