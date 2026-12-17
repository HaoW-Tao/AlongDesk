using System.Runtime.InteropServices;

namespace AlongDesk;

// Microsoft IMsRdpInputSink. Method signatures are documented on Microsoft Learn;
// IUnknown slot order was checked against Microsoft's mstscax public symbols on the test machine.
[ComImport, Guid("4606850E-76A7-4E28-A47E-C7174F619351"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IRdpInputSink
{
    void SendMouseButtonEvent(int buttonType, [MarshalAs(UnmanagedType.VariantBool)] bool down, uint x, uint y);
    void SendMouseMoveEvent(uint x, uint y);
    void SendMouseWheelEvent(ushort rotation);
    void SendKeyboardEvent(int codeType, ushort keyCode, [MarshalAs(UnmanagedType.VariantBool)] bool up,
        [MarshalAs(UnmanagedType.VariantBool)] bool repeat, [MarshalAs(UnmanagedType.VariantBool)] bool extended);
}
