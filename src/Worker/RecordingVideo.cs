using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace AlongDesk;

internal sealed class RecordingVideo(RecordingOptions options, nint hwnd)
{
    private const string Library = "AlongDesk.Preview.dll";
    private const DllImportSearchPath Search = DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32;
    [DllImport(Library), DefaultDllImportSearchPaths(Search)]
    private static extern int OpenRecording(nint target, int maxHeight, int fps, bool cursor,
        out nint capture, out Size source, out Size output);
    [DllImport(Library), DefaultDllImportSearchPaths(Search)]
    private static extern int StartRecording(nint capture);
    [DllImport(Library), DefaultDllImportSearchPaths(Search)]
    private static extern int ReadRecording(nint capture, [Out] byte[] bytes, out long qpcNs);
    [DllImport(Library), DefaultDllImportSearchPaths(Search)]
    private static extern int CloseRecording(nint capture);

    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentQueue<(long Time, Dictionary<string, object> Data)> _inputs = new();
    private readonly string _directory = Path.Combine(options.OutputDirectory,
        DateTime.Now.ToString("yyyyMMdd-HHmmss-fffffff", CultureInfo.InvariantCulture));
    private Size _source, _video;
    private string? _encoder, _reason, _error;
    private long _first, _stop, _frames, _repeats, _events;
    private volatile string _status = "starting";
    public Task Ready => _ready.Task;

    private const long Second = 1_000_000_000;
    private static long Now() => (long)((Int128)Stopwatch.GetTimestamp() * Second / Stopwatch.Frequency);
    private void Stop() => Interlocked.CompareExchange(ref _stop, Now(), 0);
    private string FilePath(string name) => Path.Combine(_directory, name);

    public object Status()
    {
        string status = _status;
        long stop = Volatile.Read(ref _stop), first = Volatile.Read(ref _first);
        return new
        {
            schema = 1, options.Note, mode = hwnd == 0 ? "desktop" : "window", options.Target, options.Fps,
            options.CaptureCursor, options.MaxHeight, sourceSize = new { _source.Width, _source.Height },
            videoSize = new { _video.Width, _video.Height }, encoder = _encoder, firstFrameQpcNs = first,
            stopQpcNs = stop, frames = _frames, repeats = _repeats, events = _events, status,
            reason = _reason, error = _error, directory = _directory,
            durationSeconds = first == 0 ? 0 : Math.Max(0, (stop == 0 ? Now() : stop) - first) / (double)Second,
            files = status == "completed" ? RecordingArtifacts.Names.ToDictionary(name => name, FilePath) : null
        };
    }

    private void SaveStatus() => File.WriteAllText(FilePath("session.json"), JsonSerializer.Serialize(Status(), Protocol.Json));

    public async Task RunAsync(CancellationToken stop)
    {
        Directory.CreateDirectory(_directory);
        try
        {
            using (stop.Register(Stop))
            {
                // Keep all capture calls on this MTA thread, including RoUninitialize.
                Marshal.ThrowExceptionForHR(OpenRecording(hwnd, options.MaxHeight, options.Fps, options.CaptureCursor,
                    out nint capture, out _source, out _video));
                try { Record(capture); }
                finally { CloseRecording(capture); }
            }
            _status = "finalizing";
            SaveStatus();
            RecordingArtifacts.Build(_directory, options.Fps, _stop - _first, _frames, _events, options.Note);
            await VerifyVideoAsync();
            _status = "completed";
            SaveStatus();
        }
        catch (Exception ex)
        {
            Stop();
            _status = "failed";
            _error = ex.Message;
            SaveStatus();
            throw;
        }
    }

    private Process StartTool(string name, string arguments, bool pipe = false)
    {
        return Process.Start(new ProcessStartInfo(name, arguments)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = _directory,
            RedirectStandardInput = pipe, RedirectStandardError = true, RedirectStandardOutput = !pipe
        })!;
    }

    private string Codec(bool hardware) =>
        (hardware ? "-c:v h264_nvenc -preset p4 -rc vbr -cq 18 -b:v 0"
                  : "-c:v libx264 -preset veryfast -crf 18 -pix_fmt yuv420p") +
        $" -g {options.Fps} -bf 0 -colorspace bt709 -color_primaries bt709 -color_trc bt709";

    private void Record(nint capture)
    {
        const string prefix = "-hide_banner -loglevel error -nostdin";
        string input = $"-f rawvideo -pix_fmt nv12 -video_size {_video.Width}x{_video.Height} -framerate {options.Fps} -i pipe:0";
        // A listed encoder can still be unavailable on this GPU, driver or frame size.
        using (var test = StartTool("ffmpeg.exe", $"{prefix} -f lavfi -i color=s={_video.Width}x{_video.Height}:r={options.Fps},format=nv12 -frames:v 1 {Codec(true)} -f null -"))
        {
            test.StandardError.ReadToEnd();
            test.WaitForExit();
            _encoder = test.ExitCode == 0 ? "h264_nvenc" : "libx264";
        }
        string output = $"{Codec(_encoder == "h264_nvenc")} -fps_mode passthrough -video_track_timescale {options.Fps} video.mp4";
        using var encoder = StartTool("ffmpeg.exe", $"{prefix} {input} {output}", true);
        Task<string> errors = encoder.StandardError.ReadToEndAsync();
        try
        {
            using var csv = File.CreateText(FilePath("frames.csv"));
            using var events = File.CreateText(FilePath("inputs.jsonl"));
            csv.WriteLine("frame_id,pts_ns,capture_ns,repeat");
            using (var inputPump = new RecordingInput(hwnd, _source.Width, _source.Height, _video.Width, _video.Height,
                (ns, data) => _inputs.Enqueue((ns, data))))
            {
                Marshal.ThrowExceptionForHR(StartRecording(capture));
                Capture(capture, encoder.StandardInput.BaseStream, csv, events);
            }
            DrainInputs(events);
        }
        finally
        {
            encoder.StandardInput.BaseStream.Close();
            encoder.WaitForExit();
            if (encoder.ExitCode != 0) throw new InvalidDataException("ffmpeg: " + errors.GetAwaiter().GetResult());
        }
    }

    private void Capture(nint capture, Stream pipe, StreamWriter csv, StreamWriter events)
    {
        int bytes = checked(_video.Width * _video.Height * 3 / 2);
        byte[] current = new byte[bytes], next = new byte[bytes];
        long source = 0, previous = -1, start = Now();
        // At each CFR tick use only a frame whose compositor timestamp has already passed.
        // On a static desktop allow a little time for in-flight frames before repeating.
        void WriteUntil(long limit)
        {
            while (true)
            {
                long pts = RecordingArtifacts.Pts(_frames, options.Fps);
                long cut = Volatile.Read(ref _stop);
                if (_first + pts >= limit || cut != 0 && _first + pts >= cut) return;
                pipe.Write(current);
                int repeat = source == previous ? 1 : 0;
                csv.WriteLine(FormattableString.Invariant($"{_frames},{pts},{source - _first},{repeat}"));
                _frames++;
                _repeats += repeat;
                previous = source;
            }
        }

        while (Volatile.Read(ref _stop) == 0)
        {
            int hr = ReadRecording(capture, next, out long stamp);
            Marshal.ThrowExceptionForHR(hr);
            if (hr is 2 or 3)
            {
                _reason = hr == 2 ? "source_closed" : "source_resized";
                Stop();
                break;
            }
            if (hr == 0 && stamp > source)
            {
                while (stamp > Now() && Volatile.Read(ref _stop) == 0) Thread.Sleep(1);
                if (Volatile.Read(ref _stop) != 0 && stamp >= _stop) break;
                if (_first == 0)
                {
                    _first = stamp;
                    _status = "recording";
                    SaveStatus();
                }
                else WriteUntil(stamp);
                (current, next) = (next, current);
                source = stamp;
                if (_frames == 0)
                {
                    WriteUntil(stamp + 1);
                    _ready.TrySetResult();
                }
            }
            else
            {
                if (_first != 0) WriteUntil(Now() - 50_000_000);
                else if (Now() - start > 8 * Second) throw new TimeoutException("No first WGC frame received.");
                Thread.Sleep(1);
            }
            if (_first != 0) DrainInputs(events);
        }
        if (_first == 0 || _stop <= _first) throw new InvalidOperationException("Recording stopped before the first frame.");
        WriteUntil(_stop);
    }

    private void DrainInputs(StreamWriter writer)
    {
        Dictionary<string, object>? initialFocus = null;
        while (_inputs.TryDequeue(out var sample))
        {
            var data = sample.Data;
            if (sample.Time < _first)
            {
                // Retain only the initial focus state at the time of frame zero.
                if ((string)data["action"] is "focus" or "blur") initialFocus = data;
                continue;
            }
            if (initialFocus != null)
            {
                WriteInput(writer, 0, initialFocus);
                initialFocus = null;
            }
            if (Volatile.Read(ref _stop) == 0 || sample.Time < _stop)
                WriteInput(writer, sample.Time - _first, data);
        }
        if (initialFocus != null) WriteInput(writer, 0, initialFocus);
    }

    private void WriteInput(StreamWriter writer, long time, Dictionary<string, object> data)
    {
        data["id"] = _events;
        data["t_ns"] = time;
        data["frame_id"] = (long)((Int128)time * options.Fps / Second);
        writer.WriteLine(JsonSerializer.Serialize(data, Protocol.Json));
        _events++;
    }

    private async Task VerifyVideoAsync()
    {
        // The track timescale is exactly fps. PTS values must therefore be 0, 1, ... without rounding.
        using var probe = StartTool("ffprobe.exe", "-v error -select_streams v:0 -show_entries packet=pts:stream=time_base,nb_frames -of default=nw=1 video.mp4");
        Task<string> errors = probe.StandardError.ReadToEndAsync();
        long packets = 0;
        bool valid = true, timeBase = false, frameCount = false;
        while (await probe.StandardOutput.ReadLineAsync() is { } line)
        {
            if (line.StartsWith("pts=", StringComparison.Ordinal))
                valid &= line.AsSpan(4).SequenceEqual((packets++).ToString(CultureInfo.InvariantCulture));
            else if (line == $"time_base=1/{options.Fps}") timeBase = true;
            else if (line == $"nb_frames={_frames}") frameCount = true;
        }
        await probe.WaitForExitAsync();
        if (probe.ExitCode != 0 || !valid || !timeBase || !frameCount || packets != _frames)
            throw new InvalidDataException($"ffprobe: invalid time base, frame count or PTS ({packets}/{_frames}). " + await errors);
    }
}
