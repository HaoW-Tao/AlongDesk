using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AlongDesk;

internal interface IAudioService : IDisposable
{
    void Stop();
    void AwaitStop();
    void Restore();
}

// Same SCM ordering as ConsoleAudio. Pre-open every active dependent before the first stop.
internal sealed class AudioService : IAudioService
{
    private readonly nint handle;
    private AudioService(nint manager, string name)
    {
        handle = OpenServiceW(manager, name, 4 | 16 | 32);
        if (handle == 0) throw Error();
        try
        {
            var current = Status();
            if (current.State != 4 || (current.Accepted & 1) == 0 ||
                Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\" + name, "Start", null) is 4)
                throw new ApiException("busy", "A required audio service is not restartable.");
        }
        catch { Dispose(); throw; }
    }
    public void Dispose() => CloseServiceHandle(handle);
    private static Win32Exception Error() => new(Marshal.GetLastWin32Error());

    public static IReadOnlyList<IAudioService> Open()
    {
        var services = new List<IAudioService>();
        var manager = OpenSCManagerW(0, 0, 1);
        if (manager == 0) throw Error();
        try
        {
            var audio = OpenServiceW(manager, "Audiosrv", 8);
            if (audio == 0) throw Error();
            try
            {
                if (!EnumDependentServicesW(audio, 1, 0, 0, out int bytes, out _))
                {
                    if (Marshal.GetLastWin32Error() != 234) throw Error();
                    var buffer = Marshal.AllocHGlobal(bytes);
                    try
                    {
                        if (!EnumDependentServicesW(audio, 1, buffer, bytes, out _, out int count)) throw Error();
                        for (int i = 0; i < count; ++i)
                        {
                            var item = Marshal.PtrToStructure<Entry>(buffer + i * Marshal.SizeOf<Entry>());
                            services.Add(new AudioService(manager, Marshal.PtrToStringUni(item.Name)!));
                        }
                    }
                    finally { Marshal.FreeHGlobal(buffer); }
                }
                services.Add(new AudioService(manager, "Audiosrv"));
                return services;
            }
            finally { CloseServiceHandle(audio); }
        }
        catch { foreach (var service in services) service.Dispose(); throw; }
        finally { CloseServiceHandle(manager); }
    }

    private ServiceStatus Status() => QueryServiceStatus(handle, out var s) ? s : throw Error();
    private void Wait(int desired, int pending)
    {
        var timer = Stopwatch.StartNew();
        while (true)
        {
            int state = Status().State;
            if (state == desired) return;
            if (state != pending || timer.Elapsed.TotalSeconds >= 30) throw new IOException("Audio service transition failed.");
            Thread.Sleep(120);
        }
    }
    public void Stop()
    {
        // During rollback a dependent may still be stopped after a failed restart.
        if (Status().State is 1 or 3) return;
        if (!ControlService(handle, 1, out _) && Marshal.GetLastWin32Error() != 1062) throw Error();
    }
    public void AwaitStop() => Wait(1, 3);
    public void Restore()
    {
        if (Status().State == 3) AwaitStop();
        if (Status().State == 1 && !StartServiceW(handle, 0, 0) && Marshal.GetLastWin32Error() != 1056) throw Error();
        Wait(4, 2);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus { public int Type, State, Accepted, Exit, Specific, Checkpoint, Hint; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Entry { public nint Name, Display; public ServiceStatus Status; }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern nint OpenSCManagerW(nint machine, nint database, int access);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint OpenServiceW(nint manager, string name, int access);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool EnumDependentServicesW(nint service, int state, nint buffer, int size, out int bytes, out int count);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatus(nint service, out ServiceStatus status);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ControlService(nint service, int code, out ServiceStatus status);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool StartServiceW(nint service, int count, nint args);
    [DllImport("advapi32.dll")]
    private static extern bool CloseServiceHandle(nint handle);
}
