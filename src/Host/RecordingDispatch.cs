using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace AlongDesk;

internal sealed class RecordingDispatch : IDisposable
{
    private readonly RecordingDispatchMap map;
    private readonly SafeFileHandle mapping;
    private readonly RdpInput automation, viewer;

    internal RecordingDispatch(Guid ticket, RdpInput automation, RdpInput viewer, Func<bool> nativeViewer)
    {
        this.automation = automation;
        this.viewer = viewer;
        using var identity = WindowsIdentity.GetCurrent();
        // Host and recorder share this mapping across two logon sessions of the same account.
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW($"D:(A;;GA;;;{identity.User!.Value})", 1, out var sd, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var attributes = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Descriptor = sd };
            mapping = CreateFileMappingW(-1, ref attributes, 4, 0, RecordingDispatchMap.Size, RecordingDispatchMap.Name(ticket));
            if (mapping.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            try { map = RecordingDispatchMap.Open(ticket, writer: true); }
            catch { mapping.Dispose(); throw; }
        }
        finally { LocalFree(sd); }
        automation.Dispatch = e => map.Publish(e, false);
        viewer.Dispatch = e => map.Publish(e, true);
        viewer.GateChanged = () => map.NativeViewer = nativeViewer();
        viewer.GateChanged();
    }

    public void Dispose()
    {
        automation.Dispatch = viewer.Dispatch = null;
        viewer.GateChanged = null;
        map.Dispose();
        mapping.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes { public int Length; public nint Descriptor; public int Inherit; }
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string text, uint revision, out nint sd, out uint bytes);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint pointer);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileMappingW(nint file, ref SecurityAttributes attributes, uint protect,
        uint high, int low, string name);
}
