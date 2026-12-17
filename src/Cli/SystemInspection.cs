using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;

namespace AlongDesk;

internal static class SystemInspection
{
    private sealed record Check(object? Value, string? Reason = null);
    private static Check Read(Func<object?> read)
    {
        try { object? value = read(); return new(value, value is null ? "not_present" : null); }
        catch (Exception error) { return new(null, error.GetBaseException().Message); }
    }

    public static object Inspect()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        using Process process = Process.GetCurrentProcess();
        bool elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        bool interactiveDefaultDesktop = InteractiveDesktopLauncher.IsInteractiveDefaultDesktop(out string desktopName);
        return new { cliVersion = typeof(SystemInspection).Assembly.GetName().Version?.ToString(3),
            protocolVersion = Protocol.Version, scope = "local_process_and_machine", readOnly = true,
            os = RuntimeInformation.OSDescription, architecture = RuntimeInformation.OSArchitecture.ToString(),
            edition = Read(() => Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "EditionID", null)),
            sessionId = process.SessionId, threadDesktop = desktopName, interactiveDefaultDesktop, elevated,
            checks = new {
                interactiveSession = new Check(process.SessionId != 0),
                hostElevation = new Check(elevated, elevated ? null : "Host requires administrator privileges."),
                rdpControlRegistered = Read(() => { using RegistryKey? key = Registry.ClassesRoot.OpenSubKey(
                    @"CLSID\{A0C63C30-F08D-4AB4-907C-34905D770C7D}\InprocServer32"); return key is not null; }),
                childSessionsEnabled = Read(() => { if (!WTSIsChildSessionsEnabled(out bool enabled))
                    throw new Win32Exception(Marshal.GetLastWin32Error()); return enabled; }),
                childSessionId = Read(() => { if (!WTSGetChildSessionId(out uint child)) {
                    int error = Marshal.GetLastWin32Error(); if (error == 1168) return null;
                    throw new Win32Exception(error); } return child == uint.MaxValue ? null : child; }),
                rdpControlCreation = new Check(null, "not_tested_read_only_inspection"),
                connection = new Check(null, "not_tested_no_connection_or_system_changes"),
                windowCapture = new Check(null, "query_worker_status_in_target_session_then_capture") } };
    }
    [DllImport("wtsapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSIsChildSessionsEnabled([MarshalAs(UnmanagedType.Bool)] out bool enabled);
    [DllImport("wtsapi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSGetChildSessionId(out uint session);
}
