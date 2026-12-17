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
    public bool IsAlive()
    {
        try
        {
            using Process process = Process.GetProcessById(ProcessId);
            return !process.HasExited && process.StartTime.ToUniversalTime().Ticks == StartedAt && process.SessionId == SessionId;
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (Win32Exception) { return false; }
    }
}
