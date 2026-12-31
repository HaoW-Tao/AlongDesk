using System.Text.Json;
using AlongDesk;

internal static class RecordingArtifactsSmoke
{
    public static Task RunAsync(string temporary)
    {
        static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
        }

        static RecordingOptions Options(string json) => RecordingOptions.Parse(JsonSerializer.Deserialize<JsonElement>(json));
        Check(Options("{}") is { Target: "desktop", Fps: 60, MaxHeight: 0, CaptureCursor: true }, "Recording defaults");
        Check(Options("""{"target":"1:2:3","fps":37,"maxHeight":720,"captureCursor":false}""") is
            { Target: "1:2:3", Fps: 37, MaxHeight: 720, CaptureCursor: false }, "Recording custom options");
        foreach (int rate in new[] { 1, 15, 24, 30, 60, 120, 240 })
            Check(Options($$"""{"fps":{{rate}}}""").Fps == rate, "Valid frame rate");
        foreach (string json in new[] { """{"fps":0}""", """{"fps":241}""", """{"maxHeight":-2}""", """{"maxHeight":719}""" })
        {
            try { Options(json); throw new Exception("Invalid recording options accepted"); }
            catch (ArgumentException) { }
        }

        string FilePath(string name) => Path.Combine(temporary, name);
        File.WriteAllText(FilePath("frames.csv"), """
            frame_id,pts_ns,capture_ns,repeat
            0,0,0,0
            1,27027028,0,1
            2,54054055,54000000,0
            """);
        File.WriteAllText(FilePath("inputs.jsonl"), """
            {"id":0,"frame_id":0,"t_ns":0,"source":"session","action":"focus","x":2,"y":3}
            {"id":1,"frame_id":0,"t_ns":27027027,"source":"automation","action":"key","key":"A","pressed":true}
            {"id":2,"frame_id":1,"t_ns":27027028,"source":"manual","action":"click","button":"left","pressed":true,"x":4,"y":5}
            {"id":3,"frame_id":1,"t_ns":40000000,"source":"manual","action":"move","dx":-3,"dy":5,"x":1,"y":10}
            {"id":4,"frame_id":1,"t_ns":54054054,"source":"session","action":"blur"}
            {"id":5,"frame_id":2,"t_ns":54054055,"source":"session","action":"focus","x":1,"y":10}
            """);
        RecordingArtifacts.Build(temporary, 37, 70_000_000, 3, 6, "Test");
        var rows = File.ReadLines(FilePath("actions.jsonl")).Select(s => JsonSerializer.Deserialize<JsonElement>(s)).ToArray();
        Check(rows.Length == 3 && rows[0].GetProperty("end_ns").GetInt64() == 27_027_028, "Half-open intervals");
        var frame = rows[1];
        Check(frame.GetProperty("repeat").GetBoolean() && frame.GetProperty("before").GetProperty("keys")[0].GetString() == "A" &&
            frame.GetProperty("actions")[0].GetProperty("source").GetString() == "manual" &&
            frame.GetProperty("dx").GetInt32() == -3 && frame.GetProperty("dy").GetInt32() == 5, "Held key, click and raw deltas");
        var cleared = rows[2].GetProperty("before");
        Check(!cleared.GetProperty("focused").GetBoolean() && cleared.GetProperty("buttons").GetArrayLength() == 0 &&
            cleared.GetProperty("keys").GetArrayLength() == 0 && rows[2].GetProperty("end_ns").GetInt64() == 70_000_000,
            "Blur clears held keys and buttons before refocus");
        Check(File.ReadAllText(FilePath("review.js")).Contains("automation") &&
            File.ReadAllText(FilePath("review.html")).Contains("review.js") &&
            File.ReadAllText(FilePath("transcript.md")).Contains("manual") &&
            new FileInfo(FilePath("recording.db")).Length > 0, "Review, transcript and SQLite index");
        return Task.CompletedTask;
    }
}
