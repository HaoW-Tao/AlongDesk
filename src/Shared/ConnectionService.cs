using Microsoft.Win32;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AlongDesk;

// Query SCM directly. WMI access may be restricted even when service queries are allowed.
internal static class ConnectionService
{
    private const uint QueryStatus = 4, ChangeConfig = 2, Start = 16;
    private const uint Stopped = 1, Running = 4;
    private const int Manual = 3, Disabled = 4;

    public static ConnectionFinding Inspect(string name, bool systemDll)
    {
        try
        {
            return WithService(name, QueryStatus, handle =>
            {
                uint state = State(handle);
                int mode = StartMode(name);
                bool pass = mode != Disabled && (name != "TermService" || state == Running);
                bool repair = mode == Disabled || state == Stopped;
                return new ConnectionFinding(name, pass, !pass && repair && (name != "TermService" || systemDll) ? name : null);
            });
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1060) { return new(name, false); }
        catch { return new(name, null); }
    }

    public static void Repair(string name)
    {
        bool enable = StartMode(name) == Disabled;
        uint access = QueryStatus | (enable ? ChangeConfig : 0) | (name == "TermService" ? Start : 0);
        WithService(name, access, handle =>
        {
            if (enable && !ChangeServiceConfigW(handle, -1, Manual, -1, 0, 0, 0, 0, 0, 0, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (name == "TermService" && State(handle) == Stopped)
            {
                if (!StartServiceW(handle, 0, 0) && Marshal.GetLastWin32Error() != 1056)
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                var timer = Stopwatch.StartNew();
                while (State(handle) != Running)
                {
                    if (timer.Elapsed.TotalSeconds > 20) throw new TimeoutException();
                    Thread.Sleep(250);
                }
            }
            return true;
        });
    }

    private static int StartMode(string name) =>
        Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\" + name, "Start", null) is int value
            ? value : throw new IOException();

    private static T WithService<T>(string name, uint access, Func<nint, T> use)
    {
        nint manager = OpenSCManagerW(0, 0, 1);
        if (manager == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            nint handle = OpenServiceW(manager, name, access);
            if (handle == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            try { return use(handle); }
            finally { CloseServiceHandle(handle); }
        }
        finally { CloseServiceHandle(manager); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint Type, CurrentState, Controls, ExitCode, SpecificExitCode, Checkpoint, WaitHint;
    }

    private static uint State(nint service) => QueryServiceStatus(service, out var status)
        ? status.CurrentState : throw new Win32Exception(Marshal.GetLastWin32Error());

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern nint OpenSCManagerW(nint machine, nint database, uint access);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint OpenServiceW(nint manager, string name, uint access);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatus(nint service, out ServiceStatus status);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool StartServiceW(nint service, uint count, nint arguments);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ChangeServiceConfigW(nint service, int type, int start, int errorControl, nint binary,
        nint group, nint tag, nint dependencies, nint account, nint password, nint displayName);
    [DllImport("advapi32.dll")]
    private static extern bool CloseServiceHandle(nint handle);
}
