using System.Runtime.InteropServices;

// Test-only TSF observation. Activation explicitly selects fixture-process or child-desktop scope.
internal static class TextServicesProbe
{
    static readonly Guid ManagerId = new("71c6e74c-0f28-11d8-a82a-00065b84435c");
    static readonly Guid ProfilesClass = new("33c53a50-f456-4884-b049-85fd643ecfed");
    static readonly Guid KeyboardCategory = new("34745c63-b2f0-4784-8b67-5e12c8701a31");
    static readonly Guid PinyinClass = new("81d4e9c9-1d3b-41bc-9e6c-4b40bf79e35e");
    static readonly Guid PinyinProfile = new("fa550b04-5ad7-411f-a5ac-ca038ec515d7");
    [StructLayout(LayoutKind.Sequential)] struct Profile
    {
        public uint Type; public ushort Language; public Guid Clsid, Id, Category;
        public IntPtr Substitute; public uint Caps; public IntPtr Layout; public uint Flags;
    }
    [DllImport("ole32.dll")] static extern int CoCreateInstance(in Guid clsid, IntPtr outer, uint context, in Guid iid, out IntPtr value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetActive(IntPtr self, in Guid category, out Profile profile);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Activate(IntPtr self, uint type, ushort language, in Guid clsid, in Guid profile, IntPtr layout, uint flags);
    // Vtable positions follow ITfInputProcessorProfileMgr in the Windows SDK msctf.h.
    static T Method<T>(IntPtr value, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(value), slot * IntPtr.Size));
    public static int UseMicrosoftPinyin(bool session = false)
    {
        int hr = CoCreateInstance(ProfilesClass, IntPtr.Zero, 1, ManagerId, out IntPtr manager);
        if (hr < 0) return hr;
        try { return Method<Activate>(manager, 3)(manager, 1, 0x804, PinyinClass, PinyinProfile, IntPtr.Zero, session ? 0x20000000u : 0x10000000u); }
        finally { Marshal.Release(manager); }
    }
    public static object Snapshot()
    {
        int hr = CoCreateInstance(ProfilesClass, IntPtr.Zero, 1, ManagerId, out IntPtr manager);
        if (hr < 0) return new { hresult = $"0x{hr:X8}" };
        try
        {
            hr = Method<GetActive>(manager, 10)(manager, KeyboardCategory, out Profile p);
            return new { hresult = $"0x{hr:X8}", type = p.Type, language = p.Language, clsid = p.Clsid, profile = p.Id,
                microsoftPinyin = hr == 0 && p.Clsid == PinyinClass && p.Id == PinyinProfile };
        }
        finally { Marshal.Release(manager); }
    }
}
