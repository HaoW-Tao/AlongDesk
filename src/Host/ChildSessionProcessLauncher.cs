namespace AlongDesk;

internal static class ChildSessionProcessLauncher
{
    public static void Launch(
        uint childSessionId,
        string executablePath,
        string arguments,
        string workingDirectory,
        bool elevated = false)
    {
        uint? currentChildSessionId = ChildSessionNative.GetCurrentChildSessionId();
        if (currentChildSessionId != childSessionId)
        {
            throw new InvalidOperationException(
                $"Child Session changed before target launch: expected {childSessionId}, actual {currentChildSessionId?.ToString() ?? "none"}.");
        }

        InteractiveDesktopLauncher.LaunchInSession(childSessionId, executablePath, arguments, workingDirectory, elevated,
            "Launch one target in a Windows Child Session.");
    }
}
