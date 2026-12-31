using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using AlongDesk;

internal static class RecordingLive
{
    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, ref SessionInput.Native input, int size);

    internal static int Fixture(int session, string pipeName)
    {
        using var self = Process.GetCurrentProcess();
        if (session == 0 || session == FullTransport.WTSGetActiveConsoleSessionId() || session != self.SessionId) return 2;
        using var form = new Form { Text = "Recording fixture", ClientSize = new Size(800, 480),
            StartPosition = FormStartPosition.CenterScreen };
        using var other = new Form { Text = "Independent window", ClientSize = new Size(250, 200) };
        other.Show();
        form.Controls.Add(new TextBox { Dock = DockStyle.Fill, Multiline = true, Text = "Recording fixture" });
        // Exercise the manual input path inside the child. Never activate the console viewer.
        form.Shown += async (_, _) =>
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(Protocol.LaunchTimeoutSeconds * 1000);
                using var reader = new StreamReader(pipe, leaveOpen: true);
                using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
                var manual = new SessionInput(e => SendInput(1, ref e, Marshal.SizeOf<SessionInput.Native>()) == 1, 1, 1);
                while (await reader.ReadLineAsync() == "wheel")
                {
                    manual.Wheel(120, horizontal: true);
                    manual.Wheel(120, horizontal: false);
                    await writer.WriteLineAsync(manual.Failed == 0 ? "ok" : "failed");
                }
            }
            catch (Exception e) when (e is IOException or TimeoutException) { }
            finally { form.Close(); }
        };
        Application.Run(form);
        return 0;
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    internal static async Task RunAsync(string output)
    {
        string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string fixture = Path.Combine(AppContext.BaseDirectory, "Smoke.exe");
        await using AlongDeskClient client = new((uint)Process.GetCurrentProcess().SessionId,
            SmokePaths.Built(root, "Worker", "alongdesk-worker"), fixture);
        Task<JsonElement> Host(string method, object? p = null) => client.CallHostAsync(method, p);
        var session = await Host("session.status");
        int id = session.GetProperty("childSessionId").GetInt32();
        string pipeName = "AlongDesk-RecordingFixture-" + Guid.NewGuid().ToString("N");
        using var pipe = ProcessLaunchService.CreatePipe(pipeName);
        var launch = await Host("process.launch", new { sessionId = id, executable = fixture,
            arguments = $"--recording-fixture {id} {pipeName}", allowExistingInstance = true });
        int app = launch.GetProperty("processId").GetInt32();
        await pipe.WaitForConnectionAsync().WaitAsync(TimeSpan.FromSeconds(Protocol.LaunchTimeoutSeconds));
        using var reader = new StreamReader(pipe, leaveOpen: true);
        using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
        var sources = await client.GetRecordingSourcesAsync();
        string target = sources.GetProperty("windows").EnumerateArray().First(w => w.GetProperty("processId").GetInt32() == app &&
            w.GetProperty("title").ValueEquals("Recording fixture")).GetProperty("windowId").GetString()!;
        string other = sources.GetProperty("windows").EnumerateArray().First(w => w.GetProperty("processId").GetInt32() == app &&
            w.GetProperty("title").ValueEquals("Independent window")).GetProperty("windowId").GetString()!;
        Console.WriteLine($"Recording sources: desktop and {target}");
        foreach (bool window in new[] { false, true })
        {
            if (window) await client.StartWorkerAsync();
            var started = window ? await client.StartRecordingAsync(target, 37, 360, false, output, "Window test")
                : await Host("recording.start", new { outputDirectory = output });
            Console.WriteLine($"Started {started}");
            try
            {
                if (!window) await client.StartWorkerAsync();
                await client.SelectWindowAsync(target);
                await client.PressAsync(new KeyInput { Key = "A" });
                await client.PressAsync(new KeyInput { Key = "B", Transport = "rdp" });
                await client.TypeAsync("中");
                var capture = await client.CallWorkerAsync("window.capture", new { writeFile = false });
                string captureId = capture.Result.GetProperty("captureId").GetString()!;
                await client.CallWorkerAsync("input.hover", new { captureId, x = 180, y = 160, durationMs = 0, keepCapture = true });
                await client.MoveRelativeAsync(captureId, 4, 3);
                if (window)
                {
                    await client.SelectWindowAsync(other);
                    await client.PressAsync(new KeyInput { Key = "C" });
                    await client.SelectWindowAsync(target);
                }
                var paused = (await client.PauseWorkerAsync()).Result;
                try
                {
                    Check(paused.GetProperty("paused").GetBoolean() && paused.GetProperty("inputReleased").GetBoolean(),
                        "Worker did not release input before the manual wheel test.");
                    await writer.WriteLineAsync("wheel");
                    Check(await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8)) == "ok",
                        "Child fixture could not send both wheel events.");
                }
                finally { await client.ResumeWorkerAsync(); }
                var status = await client.GetRecordingStatusAsync();
                Check(status.GetProperty("active").GetBoolean() && status.GetProperty("current").GetProperty("frames").GetInt64() > 0,
                    "No live recording counters");
                if (!window) await client.StopWorkerAsync();
            }
            finally
            {
                var summary = await client.StopRecordingAsync();
                Console.WriteLine($"Stopped {summary}");
            }
            var last = (await client.GetRecordingStatusAsync()).GetProperty("last");
            Check(last.GetProperty("status").ValueEquals("completed") && last.GetProperty("fps").GetInt32() == (window ? 37 : 60),
                "Recording did not finish with the requested rate");
            var files = last.GetProperty("files");
            foreach (string name in RecordingArtifacts.Names) Check(File.Exists(files.GetProperty(name).GetString()), name);
            var events = File.ReadLines(files.GetProperty("inputs.jsonl").GetString()!).Select(x => JsonSerializer.Deserialize<JsonElement>(x)).ToArray();
            Check(events.Where(e => e.GetProperty("action").ValueEquals("key")).All(e =>
                e.GetProperty("source").ValueEquals("automation") && e.GetProperty("key").GetString() is "A" or "B" or "U+4E2D"),
                "Unexpected keyboard input in recording.");
            bool Has(string action, string source, string? key = null) => events.Any(e => e.GetProperty("action").ValueEquals(action) &&
                e.GetProperty("source").ValueEquals(source) && (key == null || e.GetProperty("key").ValueEquals(key)));
            Check(Has("key", "automation", "A") && Has("key", "automation", "B") && Has("key", "automation", "U+4E2D") &&
                Has("move", "automation"), "Missing SendInput, RDP, Unicode or movement input");
            foreach (string axis in new[] { "horizontal", "vertical" })
                Check(events.Any(e => e.GetProperty("action").ValueEquals("scroll") && e.GetProperty("source").ValueEquals("manual")
                    && e.GetProperty("axis").ValueEquals(axis) && e.GetProperty("delta").GetInt32() == 120),
                    $"Missing {axis} manual wheel input");
            var moves = events.Where(e => e.GetProperty("action").ValueEquals("move") && e.GetProperty("dx").GetInt32() == 4 &&
                e.GetProperty("dy").GetInt32() == 3).ToArray();
            Check(moves.Length == 1 && moves[0].GetProperty("source").ValueEquals("automation"),
                "Lost, duplicated or misattributed raw movement");
            if (window)
            {
                Check(Has("blur", "session") && events.Count(e => e.GetProperty("action").ValueEquals("focus")) >= 2 &&
                    !Has("key", "automation", "C"), "Window filtering, blur or refocus failed");
                await client.StopWorkerAsync();
            }
        }
        Console.WriteLine("PASS desktop and window recordings, Worker pause/resume, child manual wheels, files and sources");
    }
}
