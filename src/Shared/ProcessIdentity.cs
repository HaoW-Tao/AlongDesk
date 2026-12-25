using System.ComponentModel;
using System.Diagnostics;

namespace AlongDesk;

internal sealed record ProcessIdentity(int ProcessId, long StartedAt, uint SessionId)
{
    public static ProcessIdentity Current()
    {
        using Process process = Process.GetCurrentProcess();
        return new(process.Id, process.StartTime.ToUniversalTime().Ticks, (uint)process.SessionId);
    }
    public bool IsAlive() => State() == "alive";
    public string State()
    {
        if (ProcessId <= 0 || StartedAt <= 0) return "unknown";
        try
        {
            using Process process = Process.GetProcessById(ProcessId);
            return !process.HasExited && process.StartTime.ToUniversalTime().Ticks == StartedAt && process.SessionId == SessionId
                ? "alive" : "exited";
        }
        catch (ArgumentException) { return "exited"; }
        catch (InvalidOperationException) { return "unknown"; }
        catch (Win32Exception) { return "unknown"; }
    }
}
