using System.ComponentModel;
using System.Runtime.InteropServices;

namespace AlongDesk;

internal static class ChildSessionNative
{
    private const uint NoChildSession = uint.MaxValue;
    private const int ErrorNotFound = 1168;

    // Prefix of WTSINFOEXW on Windows x64. The level-1 union starts on an 8-byte boundary.
    [StructLayout(LayoutKind.Explicit)]
    private struct SessionInfoHeader
    {
        [FieldOffset(0)] public uint Level;
        [FieldOffset(8)] public uint SessionId;
        [FieldOffset(12)] public int State;
        [FieldOffset(16)] public int Flags;
    }

    // WTSINFOEX_LEVEL1_W.LogonTime follows the three fixed-length WCHAR arrays.
    public static long LogonTime(uint session, bool requireActive = false)
    {
        if (!WTSQuerySessionInformationW(0, session, 25, out var data, out int size)) return 0;
        try
        {
            if (size < 176 || Marshal.ReadInt32(data) != 1 || Marshal.ReadInt32(data, 8) != session ||
                requireActive && Marshal.ReadInt32(data, 12) != 0) return 0;
            return Marshal.ReadInt64(data, 168);
        }
        finally { WTSFreeMemory(data); }
    }

    public static bool IsActiveAndUnlocked(uint session)
    {
        const int sessionInfoEx = 25, active = 0, unlocked = 1;
        if (!WTSQuerySessionInformationW(IntPtr.Zero, session, sessionInfoEx, out IntPtr data, out int size)) return false;
        try
        {
            if (size < Marshal.SizeOf<SessionInfoHeader>()) return false;
            var info = Marshal.PtrToStructure<SessionInfoHeader>(data);
            return info.Level == 1 && info.SessionId == session && info.State == active && info.Flags == unlocked;
        }
        finally { WTSFreeMemory(data); }
    }

    public static bool EnableIfNeeded()
    {
        if (IsEnabled()) return false;

        if (!WTSEnableChildSessions(true))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows 无法启用 Child Session。");
        }
        return true;
    }

    public static uint? GetCurrentChildSessionId()
    {
        if (!WTSGetChildSessionId(out uint sessionId))
        {
            int error = Marshal.GetLastWin32Error();
            // A fresh or closed child desktop can report ERROR_NOT_FOUND instead of success + ULONG_MAX.
            if (error == ErrorNotFound)
            {
                return null;
            }

            throw new Win32Exception(error, $"Windows 无法读取 Child Session ID（错误 {error}）。");
        }

        return sessionId == NoChildSession ? null : sessionId;
    }

    public static void EndConnection(uint expectedSessionId, bool closeSession)
    {
        // Run from the parent desktop. Never accept the caller's desktop or a stale ID.
        uint callerSession = (uint)System.Diagnostics.Process.GetCurrentProcess().SessionId;
        if (expectedSessionId == 0 || expectedSessionId == NoChildSession || expectedSessionId == callerSession ||
            GetCurrentChildSessionId() != expectedSessionId)
            throw new InvalidOperationException("后台会话已变化，操作已取消。请从主桌面面板重试。");

        bool succeeded = closeSession
            ? WTSLogoffSession(IntPtr.Zero, expectedSessionId, true)
            : WTSDisconnectSession(IntPtr.Zero, expectedSessionId, true);
        if (!succeeded)
            throw new Win32Exception(Marshal.GetLastWin32Error(), closeSession ? "Windows 无法结束子桌面。" : "Windows 无法断开子桌面。");
    }

    public static bool IsEnabled()
    {
        if (!WTSIsChildSessionsEnabled(out bool enabled))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows 无法读取 Child Session 状态。");
        }

        return enabled;
    }

    [DllImport("Wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSEnableChildSessions(
        [MarshalAs(UnmanagedType.Bool)] bool enable);

    [DllImport("Wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSIsChildSessionsEnabled(
        [MarshalAs(UnmanagedType.Bool)] out bool enabled);

    [DllImport("Wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSGetChildSessionId(out uint sessionId);

    [DllImport("Wtsapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQuerySessionInformationW(IntPtr server, uint session, int infoClass, out IntPtr data, out int size);

    [DllImport("Wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr data);

    [DllImport("Wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSDisconnectSession(IntPtr server, uint sessionId, [MarshalAs(UnmanagedType.Bool)] bool wait);

    [DllImport("Wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSLogoffSession(IntPtr server, uint sessionId, [MarshalAs(UnmanagedType.Bool)] bool wait);
}
