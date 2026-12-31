using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace AlongDesk;

internal static class InputOrigin
{
    internal const uint Manual = 0x41444D31, Automation = 0x41444131;
    internal static nuint Mouse(uint origin, uint flags, int x, int y, bool seat = false) => flags == 1
        ? RecordingMotion.Publish(origin, seat, x, y) : origin;
}

// Only the low DWORD of dwExtraInfo reaches the child mouse hook. Use it as
// a ticket for the two original LONGs, before pointer acceleration or clipping.
// The recorder owns the session-local mapping. Each input path has one writer.
internal sealed class RecordingMotion : IDisposable
{
    private const string Name = @"Local\AlongDesk-RecordingMotion";
    private const int Slots = 256, Stride = 12, Bytes = 3 * Slots * Stride;
    private const uint Manual = 0x4148, Seat = 0x4149, Worker = 0x414A;
    private static int sequence;
    private readonly MemoryMappedFile file = MemoryMappedFile.CreateNew(Name, Bytes);
    private readonly MemoryMappedViewAccessor view;

    internal RecordingMotion() => view = file.CreateViewAccessor();
    internal static bool Tagged(uint ticket) => (ticket >> 16) is >= Manual and <= Worker;
    private static int Offset(uint ticket) => ((int)((ticket >> 16) - Manual) * Slots + (byte)ticket) * Stride;

    internal static uint Publish(uint origin, bool seat, int x, int y)
    {
        const uint Write = 2;
        using var handle = OpenFileMappingW(Write, false, Name);
        if (handle.IsInvalid) return origin;
        nint data = MapViewOfFile(handle, Write, 0, 0, Bytes);
        if (data == 0) return origin;
        try
        {
            uint path = origin == InputOrigin.Manual ? Manual : seat ? Seat : Worker;
            uint ticket = (path << 16) | (ushort)Interlocked.Increment(ref sequence);
            int offset = Offset(ticket);
            Marshal.WriteInt32(data, offset + 4, x);
            Marshal.WriteInt32(data, offset + 8, y);
            Thread.MemoryBarrier();
            Marshal.WriteInt32(data, offset, (int)ticket);
            return ticket;
        }
        finally { UnmapViewOfFile(data); }
    }

    internal (string Source, int X, int Y)? Take(uint ticket)
    {
        if (!Tagged(ticket)) return null;
        int offset = Offset(ticket);
        if (view.ReadUInt32(offset) != ticket) return null;
        Thread.MemoryBarrier();
        var delta = ((ticket >> 16) == Manual ? "manual" : "automation", view.ReadInt32(offset + 4), view.ReadInt32(offset + 8));
        view.Write(offset, 0);
        return delta;
    }

    public void Dispose() { view.Dispose(); file.Dispose(); }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle OpenFileMappingW(uint access, bool inherit, string name);
    [DllImport("kernel32.dll")]
    private static extern nint MapViewOfFile(SafeFileHandle mapping, uint access, uint high, uint low, nuint bytes);
    [DllImport("kernel32.dll")] private static extern bool UnmapViewOfFile(nint view);
}

sealed class SessionInput(Func<SessionInput.Native,bool> inject, int width, int height, uint origin = InputOrigin.Manual) {
    [StructLayout(LayoutKind.Explicit,Size=40)]
    internal struct Native {
        [FieldOffset(0)]public int type;
        [FieldOffset(8)]public int x;
        [FieldOffset(12)]public int y;
        [FieldOffset(16)]public int data;
        [FieldOffset(20)]public int flags;
        [FieldOffset(8)]public ushort vk;
        [FieldOffset(10)]public ushort scan;
        [FieldOffset(12)]public int keyFlags;
        [FieldOffset(24)]public nuint keyExtra;
        [FieldOffset(32)]public nuint mouseExtra;
    }
    readonly HashSet<(int scan,int ext,int vk)> down=new();
    readonly HashSet<int> buttons=new();
    internal SessionInput? Other { get; set; }
    internal int[] HeldKeys => down.Select(k => k.scan | (k.ext << 8)).ToArray();
    internal int[] HeldButtons => buttons.ToArray();
    public int Events,Failed;
    bool Input(Native e){
        if (e.type == 1) e.keyExtra = origin;
        else e.mouseExtra = InputOrigin.Mouse(origin, (uint)e.flags, e.x, e.y, seat: true);
        if(!inject(e)){Failed++;return false;}
        Events++;return true;
    }
    public void Key(int scan,int f,int vk){
        var token=(scan,f&1,scan==0?vk:0);
        if((f&2)!=0&&!down.Contains(token))return;
        if(((f&2)!=0 && Other?.down.Contains(token)==true) || Input(new Native{type=1,keyFlags=(scan==0?0:8)|(f&3),scan=(ushort)scan,vk=(ushort)(scan==0?vk:0)})){
            if((f&2)!=0)down.Remove(token);else down.Add(token);
        }
    }
    public void Button(int f){
        int code=f&65535,extra=(int)((uint)f>>16);
        if(code is not (2 or 4 or 8 or 16 or 32 or 64 or 128 or 256))return;
        bool up=code is 4 or 16 or 64 or 256;
        int pair=(up?code/2:code)|(extra<<16);
        if(up&&!buttons.Contains(pair))return;
        if((up && Other?.buttons.Contains(pair)==true) || Input(new Native{flags=code,data=extra})){if(up)buttons.Remove(pair);else buttons.Add(pair);}
    }
    public void Release(){
        foreach(var k in down.ToArray())Key(k.scan,k.ext|2,k.vk);
        foreach(var m in buttons.ToArray())Button((m&65535)*2|(m&~65535));
    }

    public void Resize(int w,int h) { width=w; height=h; }
    public void Relative(int dx,int dy) => Input(new Native {flags=1,x=dx,y=dy});
    public void Move(int x,int y) => Input(new Native {flags=0x8001,
        x=(int)((Math.Clamp(x,0,width-1)+.5)*65536/width),y=(int)((Math.Clamp(y,0,height-1)+.5)*65536/height)});
    public void Wheel(int delta,bool horizontal) => Input(new Native {flags=horizontal?4096:2048,data=delta});
    public string Summary => $"injected={Events} failed={Failed} heldKeys={down.Count} heldButtons={buttons.Count}";
}
