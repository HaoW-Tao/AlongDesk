using System.Globalization;
using System.Text.Json;

namespace AlongDesk;

internal static partial class RecordingArtifacts
{
    public static readonly string[] Names =
        ["video.mp4", "session.json", "frames.csv", "inputs.jsonl", "actions.jsonl", "recording.db",
         "transcript.md", "review.html", "review.js"];

    // First integer nanosecond belonging to this frame, complementary to floor(t * fps / 1e9).
    internal static long Pts(long frame, int fps) => (frame * 1_000_000_000 + fps - 1) / fps;

    public static void Build(string directory, int fps, long duration, long frameCount, long eventCount, string? note)
    {
        string FilePath(string name) => Path.Combine(directory, name);
        using var index = new Index(FilePath("recording.db"));
        index.Begin();
        using var frames = new Index.Statement(index, "INSERT INTO frames VALUES (?,?,?,?,?,?,?,?,?)");
        using var events = new Index.Statement(index, "INSERT INTO events VALUES (?,?,?,?,?,?,?,?,?,?,?,?,?,?)");
        using var actions = File.CreateText(FilePath("actions.jsonl"));
        using var review = File.CreateText(FilePath("review.js"));
        using var transcript = File.CreateText(FilePath("transcript.md"));
        using var raw = File.ReadLines(FilePath("inputs.jsonl")).Select(line => JsonSerializer.Deserialize<JsonElement>(line)).GetEnumerator();
        bool more = raw.MoveNext(), focused = false;
        long id = 0, frame = 0;
        SortedSet<string> keys = new(StringComparer.Ordinal), buttons = new(StringComparer.Ordinal);
        int[]? cursor = null;
        Timeline timeline = new(transcript);
        transcript.WriteLine($"# AlongDesk · {fps} FPS · {frameCount} frames\n\n{note}\n");
        review.WriteLine($"const fps = {fps}, reviewFrames = [");
        foreach (string row in File.ReadLines(FilePath("frames.csv")).Skip(1))
        {
            string[] columns = row.Split(',');
            long pts = long.Parse(columns[1], CultureInfo.InvariantCulture);
            long capture = long.Parse(columns[2], CultureInfo.InvariantCulture);
            bool repeat = columns[3] == "1";
            long end = Math.Min(duration, Pts(frame + 1, fps)), start = id;
            if (long.Parse(columns[0], CultureInfo.InvariantCulture) != frame || pts != Pts(frame, fps) ||
                capture > pts || pts >= end) throw new InvalidDataException($"Invalid recording frame {frame}.");
            var before = new { keys = keys.ToArray(), buttons = buttons.ToArray(), cursor, focused };
            long dx = 0, dy = 0;
            List<JsonElement> changes = [];
            HashSet<string> sources = [];
            while (more && raw.Current.GetProperty("frame_id").GetInt64() == frame)
            {
                var e = raw.Current;
                long time = e.GetProperty("t_ns").GetInt64();
                if (e.GetProperty("id").GetInt64() != id || time < pts || time >= end)
                    throw new InvalidDataException($"Recording event {id} outside its frame.");
                string? Text(string key) => e.TryGetProperty(key, out var property) ? property.GetString() : null;
                int? Number(string key) => e.TryGetProperty(key, out var property) ? property.GetInt32() : null;
                string kind = Text("action")!, source = Text("source")!;
                string? key = Text("key"), button = Text("button");
                int? x = Number("x"), y = Number("y"), delta = Number("delta"), mx = Number("dx"), my = Number("dy");
                bool? pressed = e.TryGetProperty("pressed", out var state) ? state.GetBoolean() : null;
                if (x.HasValue && y.HasValue) cursor = [x.Value, y.Value];
                if (kind == "blur")
                {
                    focused = false;
                    keys.Clear();
                    buttons.Clear();
                    cursor = null;
                }
                else if (kind == "focus") focused = true;
                else if (kind is "key" or "click")
                {
                    var held = kind == "key" ? keys : buttons;
                    if (pressed == true) held.Add((key ?? button)!);
                    else held.Remove((key ?? button)!);
                }
                if (kind is "move" or "absolute")
                {
                    dx += mx ?? 0;
                    dy += my ?? 0;
                    timeline.Move(time, frame, source, cursor, mx ?? 0, my ?? 0);
                }
                else
                {
                    changes.Add(e);
                    timeline.Action(time, frame, source, kind, key ?? button, pressed, cursor, delta, Text("axis"));
                }
                sources.Add(source);
                events.Insert(id, frame, time, source, kind, key, button, pressed, x, y, mx, my, delta, e.GetRawText());
                id++;
                more = raw.MoveNext();
            }
            var label = new
            {
                frame_id = frame, pts_ns = pts, capture_ns = capture, repeat, end_ns = end, before,
                event_start = start, event_end = id, dx, dy, cursor_end = cursor, actions = changes, sources
            };
            string json = JsonSerializer.Serialize(label);
            actions.WriteLine(json);
            frames.Insert(frame, pts, capture, repeat, start, id, dx, dy, json);
            review.WriteLine(json + ",");
            frame++;
        }
        if (more || id != eventCount || frame != frameCount)
            throw new InvalidDataException("Recording timeline count mismatch.");
        index.Commit(frameCount, eventCount);
        timeline.Flush();
        review.WriteLine("];");
        using var html = typeof(RecordingArtifacts).Assembly.GetManifestResourceStream("AlongDesk.review.html")!;
        using var destination = File.Create(FilePath("review.html"));
        html.CopyTo(destination);
    }

    private sealed class Timeline(TextWriter output)
    {
        private readonly Dictionary<string, long> _held = [];
        private string? _movementSource;
        private long _start, _end, _frame, _dx, _dy;
        private int[]? _from, _to;
        private static string Position(int[]? p) => p == null ? "" : $"({p[0]}, {p[1]})";
        private static string Time(long ns) => FormattableString.Invariant($"{ns / 1e9:0.000} s");

        public void Move(long time, long frame, string source, int[]? cursor, int dx, int dy)
        {
            if (_movementSource != source || time - _end > 120_000_000) Flush();
            if (_movementSource == null)
            {
                _movementSource = source;
                _start = time;
                _frame = frame;
                _from = cursor;
            }
            _end = time;
            _to = cursor;
            _dx += dx;
            _dy += dy;
        }

        public void Flush()
        {
            if (_movementSource == null) return;
            output.WriteLine($"- {Time(_start)}–{Time(_end)} · #{_frame} · {_movementSource} · move {Position(_from)} → {Position(_to)} · Δ ({_dx}, {_dy})");
            _movementSource = null;
            _dx = _dy = 0;
        }

        public void Action(long time, long frame, string source, string kind, string? name,
            bool? pressed, int[]? cursor, int? delta, string? axis)
        {
            Flush();
            string action = kind;
            if (kind == "blur") _held.Clear();
            if (kind == "scroll") action += $" {axis} {delta} {Position(cursor)}";
            if (pressed.HasValue)
            {
                string input = $"{kind} {name}";
                if (pressed.Value && !_held.TryAdd(input, time)) return;
                action = $"{input} {(pressed.Value ? "↓" : "↑")}";
                if (kind == "click") action += $" {Position(cursor)}";
                if (!pressed.Value && _held.Remove(input, out long start)) action += $" · {Time(time - start)}";
            }
            output.WriteLine($"- {Time(time)} · #{frame} · {source} · {action}");
        }
    }
}
