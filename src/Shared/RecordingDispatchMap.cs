using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace AlongDesk;

// The RDP sink has no dwExtraInfo parameter. Only the Host writes this short
// history of commands sent to the child. The recorder consumes matches once.
internal sealed class RecordingDispatchMap : IDisposable
{
    private const int Capacity = 1024, Header = 16;
    [StructLayout(LayoutKind.Sequential)]
    private struct Entry
    {
        internal long Stamp;
        internal SeatCommand Kind;
        internal int A, B, Manual;
    }

    private static readonly int Stride = Marshal.SizeOf<Entry>();
    internal static int Size => Header + Capacity * Stride;
    internal static string Name(Guid ticket) => $@"Global\AlongDesk-Dispatch-{ticket:N}";
    private readonly MemoryMappedViewAccessor view;
    private long sequence;

    internal RecordingDispatchMap(MemoryMappedViewAccessor accessor)
    {
        view = accessor;
        sequence = view.ReadInt64(0);
    }

    internal static RecordingDispatchMap Open(Guid ticket, bool writer = false)
    {
        using var file = MemoryMappedFile.OpenExisting(Name(ticket),
            writer ? MemoryMappedFileRights.ReadWrite : MemoryMappedFileRights.Read);
        return new(file.CreateViewAccessor(0, Size, writer ? MemoryMappedFileAccess.ReadWrite : MemoryMappedFileAccess.Read));
    }

    internal bool NativeViewer { get => view.ReadInt32(8) != 0; set => view.Write(8, value ? 1 : 0); }
    private static long Slot(long index) => Header + index % Capacity * Stride;

    internal void Publish(SeatEvent e, bool manual)
    {
        var entry = new Entry { Stamp = Stopwatch.GetTimestamp(), Kind = e.Kind, A = e.A, B = e.B, Manual = manual ? 1 : 0 };
        view.Write(Slot(sequence), ref entry);
        Thread.MemoryBarrier();
        view.Write(0, ++sequence);
    }

    internal string Match(SeatCommand kind, int a, int b)
    {
        long end = view.ReadInt64(0);
        Thread.MemoryBarrier();
        sequence = Math.Max(sequence, end - Capacity);
        long oldest = Stopwatch.GetTimestamp() - Stopwatch.Frequency;
        for (long i = sequence; i < end; i++)
        {
            view.Read(Slot(i), out Entry e);
            if (e.Stamp < oldest) { sequence = i + 1; continue; }
            if (e.Kind != kind || e.A != a || e.B != b) continue;
            // RDP may coalesce moves on the way to the child.
            sequence = i + 1;
            return e.Manual != 0 ? "manual" : "automation";
        }
        return NativeViewer ? "manual" : "session";
    }

    public void Dispose() => view.Dispose();
}
