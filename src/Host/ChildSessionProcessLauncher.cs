using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace AlongDesk;

internal static class ChildSessionProcessLauncher
{
    public static void Launch(SessionTarget target, string executablePath, string arguments,
        string workingDirectory, bool elevated = false)
    {
        target.Require();
        InteractiveDesktopLauncher.LaunchInSession(target.Id, executablePath, arguments, workingDirectory, elevated,
            "Launch one target on the managed Windows desktop.");
    }

    // A scheduler success can mean queued, not delivered. Both helpers compete for the same
    // single-instance pipe. Only the authenticated winner can receive the request and commit.
    internal static async Task ConnectAsync(SessionTarget target, string executable, string arguments, string directory,
        bool elevated, NamedPipeServerStream pipe, SeatCommand kind, Guid ticket, CancellationToken token)
    {
        var seat = elevated ? null : target.Full;
        await DeliverAsync(() => Task.Run(() => Launch(target, executable, arguments, directory, elevated), token),
            () => pipe.WaitForConnectionAsync(token), seat == null ? null : () =>
            {
                target.Require();
                seat.LaunchHelper(target.Identity, kind, ticket);
            }, token);
        target.Require();
    }

    internal static async Task DeliverAsync(Func<Task> schedule, Func<Task> wait, Action? fallback, CancellationToken token)
    {
        bool failed = false;
        try { await schedule(); }
        catch (Exception e) when (fallback != null && e is COMException or UnauthorizedAccessException or InvalidOperationException)
        { failed = true; }
        Task connected = wait();
        if (fallback != null && !connected.IsCompleted && (failed || await Task.WhenAny(connected, Task.Delay(2000, token)) != connected))
        {
            token.ThrowIfCancellationRequested();
            if (!connected.IsCompleted) fallback();
        }
        await connected;
    }
}
