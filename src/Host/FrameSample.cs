using System.Runtime.InteropServices;

namespace AlongDesk;

internal sealed record PreviewScore(string Mode, string? Error, double? VisibleFps = null, double? MedianMs = null,
    double? P95Ms = null, double? SourceFps = null, double? RdpInputFps = null, double? RdpOutputFps = null,
    double? ServerSkippedFps = null, double? CpuPercent = null, double? GpuPercent = null, int Missed = 0);

internal sealed record Comparison(int TargetFps, int ChildHz, int? IntervalMs, FrameBufferStatus FrameBuffer,
    int Width, int Height, int ViewerWidth, int ViewerHeight, PreviewScore[] Results)
{
    public double? HighestVisibleFps => Results.Where(s => s.Error == null).Max(s => s.VisibleFps);
    public double? LowestP95Ms => Results.Where(s => s.Error == null).Min(s => s.P95Ms);
    public string? Recommended => null; // Keep the existing nullable field for older clients.
}

internal sealed class FrameSample(string mode)
{
    private const int Seconds = 3;
    private delegate bool Stopped();
    private delegate void Report(double at, int id);
    [DllImport("AlongDesk.Preview.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    private static extern int ReadBenchmark(IntPtr window, int w, int h, int seconds, Stopped stop, Report report,
        [Out] int[] stats, [In, Out] double[] counters, int[] draw, bool full);

    private readonly List<(double Time, int Id)> _frames = [];
    private readonly int[] _stats = new int[6];
    private readonly double[] _perf = [-1, -1, -1, -1, -1, 0];
    public string? Error { get; set; }

    public void Read(IntPtr viewport, Size desktop, Rectangle draw, bool full, CancellationToken token)
    {
        int hr = ReadBenchmark(viewport, desktop.Width, desktop.Height, Seconds, () => token.IsCancellationRequested,
            (time, id) => _frames.Add((time, id)), _stats, _perf, [draw.X, draw.Y, draw.Width, draw.Height], full);
        token.ThrowIfCancellationRequested();
        if (hr < 0) Error = $"reader_0x{hr:X8}";
        else if (_stats[1] > 0) Error = "covered";
        else if (_stats[0] == 0) Error = "no_desktop_updates";
        else if (_stats[2] > _stats[0] / 20 || _stats[5] > _stats[0] / 20) Error = "bad_marker";
        else if (_stats[4] > _stats[0] / 10) Error = "reader_overloaded";
    }

    public PreviewScore Score(double[] source)
    {
        if (Error != null) return new(mode, Error);
        return ScoreFrames(_frames, source, _perf[5]);
    }

    internal PreviewScore ScoreFrames(List<(double Time, int Id)> frames, double[] source, double start)
    {
        double end = start + Seconds * 1000;
        HashSet<int> seen = [];
        List<double> times = [];
        double first = end, last = start;
        foreach (var (time, id) in frames)
        {
            if (time < start || time >= end || id <= 0 || id > source.Length || time < source[id-1] || !seen.Add(id)) continue;
            first = Math.Min(first, time);
            last = Math.Max(last, time);
            times.Add(time - source[id-1]);
        }
        if (times.Count < 2 || source.Length == 0 || source[^1] < end - 250) return new(mode, "no_frames");
        if (first > start + 500 || last < end - 500) return new(mode, "incomplete_sample");
        times.Sort();
        double Percentile(double fraction) => Math.Round(times[(int)Math.Ceiling(times.Count * fraction) - 1], 2);
        double? Counter(int index) => _perf[index] >= 0 ? Math.Round(_perf[index], 2) : null;
        return new(mode, null, Math.Round((double)times.Count / Seconds, 2), Percentile(.5), Percentile(.95),
            Math.Round((double)source.Count(t => t >= start && t < end) / Seconds, 2),
            Counter(0), Counter(1), Counter(2), Counter(3), Counter(4), _stats[4]);
    }
}
