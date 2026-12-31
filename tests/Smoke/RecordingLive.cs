using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using AlongDesk;

internal static class RecordingLive
{
    // Six physical keys and four left clicks, each sent as a separate down/up pair.
    private static readonly string[] RdpPairs = ["left", "left", "B", "left", "D", "E", "F", "G", "H", "left"];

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
        var box = new TextBox { Dock = DockStyle.Fill, Multiline = true, Text = "Recording fixture" };
        form.Controls.Add(box);
        // Check the receiving control independently of the Worker and the recorder.
        List<(string Input, bool Down)> received = [];
        box.KeyDown += (_, e) => { if (RdpPairs.Contains(e.KeyCode.ToString())) received.Add((e.KeyCode.ToString(), true)); };
        box.KeyUp += (_, e) => { if (RdpPairs.Contains(e.KeyCode.ToString())) received.Add((e.KeyCode.ToString(), false)); };
        box.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) received.Add(("left", true)); };
        box.MouseUp += (_, e) => { if (e.Button == MouseButtons.Left) received.Add(("left", false)); };
        // Exercise the manual input path inside the child. Never activate the console viewer.
        form.Shown += async (_, _) =>
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(Protocol.LaunchTimeoutSeconds * 1000);
                using var reader = new StreamReader(pipe, leaveOpen: true);
                using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
                using var identity = WindowsIdentity.GetCurrent();
                bool elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
                await writer.WriteLineAsync(elevated ? "elevated" : "not-elevated");
                if (!elevated) return;
                var manual = new SessionInput(e => SendInput(1, ref e, Marshal.SizeOf<SessionInput.Native>()) == 1, 1, 1);
                while (await reader.ReadLineAsync() == "wheel")
                {
                    manual.Wheel(120, horizontal: true);
                    manual.Wheel(120, horizontal: false);
                    bool delivered = received.SequenceEqual(RdpPairs.SelectMany(input => new[] { (input, true), (input, false) }));
                    await writer.WriteLineAsync(!delivered ? $"received {received.Count} transitions in unexpected sequence"
                        : manual.Failed == 0 ? "ok" : "wheel failed");
                    received.Clear();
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

    private static async Task ExerciseRdpAsync(AlongDeskClient client, bool full)
    {
        void CheckTransport(WorkerResult response)
        {
            var result = response.Result;
            Check(result.GetProperty("transport").ValueEquals("rdp") &&
                result.GetProperty("effectiveTransport").ValueEquals(full ? "sendInput" : "rdp"),
                "Unexpected input transport.");
        }

        int click = 0;
        foreach (string input in RdpPairs)
        {
            WorkerResult down, up;
            if (input == "left")
            {
                var capture = await client.CallWorkerAsync("window.capture", new { writeFile = false });
                string id = capture.Result.GetProperty("captureId").GetString()!;
                down = await client.MouseDownAsync(id, 120 + 80 * click++, 140, transport: "rdp");
                await Task.Delay(70);
                up = await client.MouseUpAsync();
            }
            else
            {
                var key = new KeyInput { Key = input, Transport = "rdp" };
                down = await client.KeyDownAsync(key);
                await Task.Delay(70);
                up = await client.KeyUpAsync(key);
            }
            CheckTransport(down);
            CheckTransport(up);
        }
    }

    private static void CheckPairs(JsonElement[] events)
    {
        string[] expected = ["A", "U+4E2D", .. RdpPairs];
        var changes = events.Where(e => e.GetProperty("action").GetString() is "key" or "click").ToArray();
        Check(changes.Length == expected.Length * 2,
            $"Expected {expected.Length * 2} key/button transitions, recorded {changes.Length}.");
        for (int i = 0; i < changes.Length; i++)
        {
            string input = expected[i / 2];
            bool mouse = input == "left";
            var change = changes[i];
            Check(change.GetProperty("action").ValueEquals(mouse ? "click" : "key") &&
                change.GetProperty(mouse ? "button" : "key").ValueEquals(input) &&
                change.GetProperty("pressed").GetBoolean() == (i % 2 == 0) &&
                change.GetProperty("source").ValueEquals("automation"),
                $"Incorrect key/button order or source at transition {i}.");
        }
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
        bool full = session.GetProperty("sessionRoute").ValueEquals("full");
        string pipeName = "AlongDesk-RecordingFixture-" + Guid.NewGuid().ToString("N");
        using var pipe = ProcessLaunchService.CreatePipe(pipeName);
        var launch = await Host("process.launch", new { sessionId = id, executable = fixture,
            arguments = $"--recording-fixture {id} {pipeName}", allowExistingInstance = true, elevated = true });
        int app = launch.GetProperty("processId").GetInt32();
        await pipe.WaitForConnectionAsync().WaitAsync(TimeSpan.FromSeconds(Protocol.LaunchTimeoutSeconds));
        using var reader = new StreamReader(pipe, leaveOpen: true);
        using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
        Check(await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8)) == "elevated",
            "The child recording fixture must be running as administrator.");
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
                await client.TypeAsync("中");
                await ExerciseRdpAsync(client, full);
                var capture = await client.CallWorkerAsync("window.capture", new { writeFile = false });
                string captureId = capture.Result.GetProperty("captureId").GetString()!;
                await client.CallWorkerAsync("input.hover", new { captureId, x = 180, y = 160, durationMs = 0, keepCapture = true });
                await client.MoveRelativeAsync(captureId, 4, 3);
                var next = await client.CallWorkerAsync("window.capture", new { writeFile = false });
                await client.MoveRelativeAsync(next.Result.GetProperty("captureId").GetString()!, -7, 5, "rdp");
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
                    string? reply = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8));
                    Check(reply == "ok", $"Child input verification failed: {reply}");
                    Console.WriteLine("Child control received all 20 forwarded transitions in order.");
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
            Check(events.Length == last.GetProperty("events").GetInt64(), "Mismatched input event count.");
            CheckPairs(events);
            var wheels = events.Where(e => e.GetProperty("action").ValueEquals("scroll")).ToArray();
            Check(wheels.Length == 2 && wheels[0].GetProperty("axis").ValueEquals("horizontal") &&
                wheels[1].GetProperty("axis").ValueEquals("vertical") &&
                wheels.All(e => e.GetProperty("source").ValueEquals("manual") && e.GetProperty("delta").GetInt32() == 120),
                "Missing, duplicated or misattributed manual wheel input.");
            var moves = events.Where(e => e.GetProperty("action").ValueEquals("move")).Select(e =>
                (e.GetProperty("dx").GetInt32(), e.GetProperty("dy").GetInt32(), e.GetProperty("source").GetString()));
            Check(moves.SequenceEqual([(4, 3, "automation"), (-7, 5, "automation")]),
                "Lost, duplicated or misattributed raw movement");
            if (window)
            {
                // CheckPairs also rejects either transition of the key sent to the unrelated window.
                int blur = Array.FindIndex(events, e => e.GetProperty("action").ValueEquals("blur") && e.GetProperty("source").ValueEquals("session"));
                Check(blur >= 0 && events.Take(blur).Any(e => e.GetProperty("action").ValueEquals("focus")) &&
                    events.Skip(blur + 1).Any(e => e.GetProperty("action").ValueEquals("focus")),
                    "Window filtering, blur or refocus failed");
                await client.StopWorkerAsync();
            }
        }
        Console.WriteLine("PASS elevated desktop and window fixtures, six RDP key pairs and four click pairs per take, Worker pause/resume, child manual wheels, files and sources");
    }
}
