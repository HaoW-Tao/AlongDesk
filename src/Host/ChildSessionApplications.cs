using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace AlongDesk;

internal sealed record ApplicationProcess(int ProcessId, long ProcessStartedAt);
internal sealed record ChildApplication(string Name, string Executable, ApplicationProcess[] Processes, int[] OtherSessions, Guid? SessionGeneration = null);
internal sealed record ApplicationTerminationResult(int[] TerminatedProcessIds, int[] SkippedProcessIds, int[] FailedProcessIds);

internal static class ChildSessionApplications
{
    private sealed record Entry(string Executable, int SessionId, ApplicationProcess Process);

    public static ChildApplication[] List(SessionTarget target)
    {
        uint sessionId = target.Id;
        RequireChild(sessionId);
        target.Require();
        Entry[] entries = Enumerate();
        target.Require();
        return entries.Where(entry => entry.SessionId == sessionId)
            .GroupBy(entry => entry.Executable, StringComparer.OrdinalIgnoreCase)
            .Select(group => new ChildApplication(Path.GetFileNameWithoutExtension(group.Key), group.Key,
                group.Select(entry => entry.Process).ToArray(),
                entries.Where(entry => entry.SessionId != sessionId && string.Equals(entry.Executable, group.Key,
                    StringComparison.OrdinalIgnoreCase)).Select(entry => entry.SessionId).Distinct().ToArray(), target.Identity.Generation))
            .OrderBy(app => app.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static int[] OtherSessions(string executable, uint targetSessionId)
    {
        string path = Path.GetFullPath(Environment.ExpandEnvironmentVariables(executable));
        // Paths excluded from application enumeration can never have a matching entry.
        if (!AllowedPath(path)) return [];
        return Enumerate(path).Where(entry => entry.SessionId != targetSessionId)
            .Select(entry => entry.SessionId).Distinct().ToArray();
    }

    public static ApplicationTerminationResult Terminate(SessionTarget target, ChildApplication application, CancellationToken cancellation = default)
    {
        uint sessionId = target.Id;
        RequireChild(sessionId);
        target.Require();
        if (application.SessionGeneration.HasValue && application.SessionGeneration != target.Identity.Generation)
            throw SessionCoordinator.Changed();
        if (string.IsNullOrWhiteSpace(application.Executable) || !AllowedPath(application.Executable) ||
            application.Processes is not { Length: > 0 })
            throw new ArgumentException("Choose a listed child-session application.");
        string executable = Path.GetFullPath(application.Executable);
        List<int> terminated = [], skipped = [], failed = [];
        using WindowsIdentity owner = WindowsIdentity.GetCurrent();
        foreach (ApplicationProcess expected in application.Processes.Distinct())
        {
            cancellation.ThrowIfCancellationRequested();
            target.Require();
            try
            {
                using Process process = Process.GetProcessById(expected.ProcessId);
                if (process.SessionId != sessionId || process.StartTime.ToUniversalTime().Ticks != expected.ProcessStartedAt ||
                    !string.Equals(process.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase) ||
                    !OwnedBy(process, owner.User!))
                { skipped.Add(expected.ProcessId); continue; }
                // Never kill a tree: descendants can belong to another session or application.
                process.Kill(entireProcessTree: false);
                if (process.WaitForExit(1000)) terminated.Add(expected.ProcessId);
                else failed.Add(expected.ProcessId);
            }
            catch (ArgumentException) { skipped.Add(expected.ProcessId); }
            catch (InvalidOperationException) { skipped.Add(expected.ProcessId); }
            catch (Win32Exception) { failed.Add(expected.ProcessId); }
        }
        return new(terminated.ToArray(), skipped.ToArray(), failed.ToArray());
    }

    internal static void RequireChild(uint sessionId)
    {
        if (sessionId == 0 || sessionId == Process.GetCurrentProcess().SessionId)
            throw new ApiException("wrong_session", "Application management can only target the child desktop.");
    }

    internal static bool AllowedPath(string path)
    {
        string full = Path.GetFullPath(path);
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";
        string runs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "AlongDesk", "FullRuns") + "\\";
        return !full.StartsWith(runs, StringComparison.OrdinalIgnoreCase) &&
            !full.StartsWith(windows, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(full, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(Path.GetFileName(full), "alongdesk-worker.exe", StringComparison.OrdinalIgnoreCase);
    }

    private static Entry[] Enumerate(string? executable = null)
    {
        List<Entry> entries = [];
        using WindowsIdentity owner = WindowsIdentity.GetCurrent();
        foreach (Process process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    int sessionId = process.SessionId;
                    if (sessionId == 0) continue;
                    string? path = process.MainModule?.FileName;
                    if (path is null || !AllowedPath(path) ||
                        (executable is not null && !string.Equals(path, executable, StringComparison.OrdinalIgnoreCase)) ||
                        !OwnedBy(process, owner.User!)) continue;
                    entries.Add(new(path, sessionId, new(process.Id, process.StartTime.ToUniversalTime().Ticks)));
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException or NotSupportedException) { }
            }
        }
        return entries.ToArray();
    }

    private static bool OwnedBy(Process process, SecurityIdentifier owner)
    {
        if (!OpenProcessToken(process.Handle, 8, out SafeAccessTokenHandle token)) return false;
        using (token)
        using (WindowsIdentity identity = new(token.DangerousGetHandle())) return identity.User == owner;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out SafeAccessTokenHandle token);
}
