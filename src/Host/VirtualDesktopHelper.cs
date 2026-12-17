using System.Runtime.InteropServices;

namespace AlongDesk;

internal static class VirtualDesktopHelper
{
    [ComImport, Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A")]
    private class DesktopManager { }

    [ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr hwnd, out int current);
        [PreserveSig] int GetWindowDesktopId(IntPtr hwnd, out Guid id);
        [PreserveSig] int MoveWindowToDesktop(IntPtr hwnd, ref Guid id);
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern bool ShowWindow(IntPtr hwnd, int command);

    // MainForm calls these only on its STA.
    private static IVirtualDesktopManager? _manager;

    internal static bool TryGetStatus(IntPtr hwnd, out bool onCurrentDesktop, out Guid? desktopId)
    {
        onCurrentDesktop = false;
        desktopId = null;
        if (hwnd == IntPtr.Zero) return false;
        try
        {
            var manager = _manager ??= (IVirtualDesktopManager)new DesktopManager();
            if (manager.IsWindowOnCurrentVirtualDesktop(hwnd, out int current) < 0) return false;
            onCurrentDesktop = current != 0;
            if (manager.GetWindowDesktopId(hwnd, out var id) >= 0 && id != Guid.Empty) desktopId = id;
            return true;
        }
        catch (COMException) { return false; }
        catch (InvalidCastException) { return false; }
    }

    private static Guid? FindCurrentDesktopId(IntPtr excludeHwnd)
    {
        IntPtr fg = GetForegroundWindow();
        if (fg != IntPtr.Zero && fg != excludeHwnd && TryGetStatus(fg, out bool fgHere, out var fgId) && fgHere && fgId is Guid id)
            return id;
        Guid? found = null;
        EnumWindows((hwnd, _) =>
        {
            if (hwnd == excludeHwnd || !IsWindowVisible(hwnd)) return true;
            if (TryGetStatus(hwnd, out bool here, out var candidate) && here && candidate is Guid valid)
            {
                found = valid;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    internal static bool SummonToCurrentDesktop(Form form, bool noActivate = false)
    {
        if (!form.IsHandleCreated || !TryGetStatus(form.Handle, out bool here, out _)) return false;
        if (here) return true;
        if (FindCurrentDesktopId(form.Handle) is Guid id)
        {
            try { _manager!.MoveWindowToDesktop(form.Handle, ref id); }
            catch (COMException) { return false; }
            if (TryGetStatus(form.Handle, out here, out _) && here) return true;
        }
        // Fallback for an empty virtual desktop with no top-level window bearing a desktop GUID.
        form.Hide();
        if (noActivate && form.IsHandleCreated) ShowWindow(form.Handle, 8 /* SW_SHOWNA */);
        else form.Show();
        return TryGetStatus(form.Handle, out here, out _) && here;
    }
}
