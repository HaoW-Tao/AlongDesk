extern alias sdk;
using System.Text.Json;
using SDK = sdk::AlongDesk;
using AlongDesk;

internal static class ClientSmoke
{
    public static async Task RunAsync()
    {
        static void Check(bool value, string message) { if (!value) throw new Exception(message); }
        Check(typeof(SDK.AlongDeskClient).Assembly.GetName().Name == "AlongDesk.Client", "Test must use the actual public DLL");
        using MockHost host = new();
        JsonElement lastParameters = default;
        host.WorkerHandler = (method, p) =>
        {
            lastParameters = p.Clone();
            Check(p.GetProperty("desktopId").GetString()!.StartsWith("alongdesk-"), "SDK omitted binding");
            return method switch
            {
                "process.launch" => new { processToken = "process", processId = 42, processStartedAt = 123L, state = "running", exitCode = (int?)null },
                "process.wait" => new { processToken = "process", processId = 42, processStartedAt = 123L, state = "running", timedOut = true },
                "window.wait" or "window.list" => new { windows = new[] { new { windowId = "window", processId = 42, title = "demo", className = "Window", state = "normal",
                    bounds = new { x = 0, y = 0, width = 816, height = 639 }, clientBounds = new { x = 8, y = 31, width = 800, height = 600 } } }, truncated = false },
                "window.select" => new { windowId = "window", processId = 42, title = "demo", className = "Window", state = "normal",
                    bounds = new { x = 0, y = 0, width = 816, height = 639 }, clientBounds = new { x = 8, y = 31, width = 800, height = 600 } },
                "element.find" when p.GetProperty("selector").TryGetProperty("name", out JsonElement name) && name.GetString() == "duplicate" => throw new ApiException("ambiguous_element", "Two controls"),
                "element.find" or "element.wait" or "element.get" => new { elementId = "element", windowId = "window", automationId = "InputText", name = "Input", enabled = true,
                    supportedPatterns = new[] { "Value" }, bounds = new { x = 1, y = 2, width = 100, height = 20 } },
                "element.invoke" or "element.setValue" or "element.toggle" or "element.select" => new { elementId = "element", method, performed = true, applicationResult = "observe_again" },
                _ when method.StartsWith("input.", StringComparison.Ordinal) => new { inserted = true },
                _ => throw new ApiException("unknown_method", method)
            };
        };
        Task server = host.RunAsync();
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(25));
        await using SDK.AlongDeskClient client = new(host.HostId, Environment.ProcessPath!, Environment.ProcessPath!);
        try
        {
            Check((await client.GetSessionAsync(limit.Token)).Ready, "typed session");
            Check((await client.GetRecordingSourcesAsync(limit.Token)).GetProperty("method").ValueEquals("recording.sources"), "Recording sources without a Worker");
            var recording = await client.StartRecordingAsync(cancellationToken: limit.Token);
            var defaults = RecordingOptions.Parse(recording.GetProperty("options"));
            Check(recording.GetProperty("method").ValueEquals("recording.start") &&
                defaults == new RecordingOptions("desktop", 60, 0, true, RecordingOptions.DefaultDirectory, null) &&
                defaults == RecordingOptions.Parse(JsonSerializer.SerializeToElement(new { })), "SDK and Host recording defaults");
            SDK.WorkerBinding worker = await client.StartWorkerAsync(limit.Token);
            Check((await client.GetRecordingStatusAsync(limit.Token)).GetProperty("method").ValueEquals("recording.status") &&
                (await client.StopRecordingAsync(limit.Token)).GetProperty("method").ValueEquals("recording.stop"), "Host recording with active Worker");
            Check(worker.SessionId == host.ChildId && client.Worker == worker, "typed binding");
            SDK.ProcessInfo process = await client.LaunchProcessAsync(new(Environment.ProcessPath!)
                { Environment = new() { ["REMOVE"] = null, ["TEXT"] = "中文" } }, limit.Token);
            Check(process.ProcessId == 42 && process.ProcessStartedAt == 123L, "typed launch");
            Check(!lastParameters.TryGetProperty("workingDirectory", out _) && lastParameters.GetProperty("environment").GetProperty("REMOVE").ValueKind == JsonValueKind.Null,
                "optional fields or null environment deletion changed");
            Check((await client.WaitForProcessAsync(process.ProcessToken, cancellationToken: limit.Token)).TimedOut, "SDK lost wait timeout");
            SDK.WindowList windows = await client.WaitForWindowAsync(42, cancellationToken: limit.Token);
            SDK.WindowInfo selectedWindow = await client.SelectWindowAsync(windows.Windows.Single().WindowId, limit.Token);
            Check(selectedWindow.ClassName == "Window" && selectedWindow.ClientBounds?.Width == 800, "typed windows and clientBounds");
            SDK.WindowList byTitle = await client.WaitForWindowAsync("demo", cancellationToken: limit.Token);
            Check(byTitle.Windows.Single().ProcessId == 42 && lastParameters.GetProperty("titleContains").GetString() == "demo" &&
                !lastParameters.TryGetProperty("processId", out _), "title wait works independently of the launcher PID");
            SDK.ElementInfo element = await client.WaitForElementAsync(new() { AutomationId = "InputText" }, 90, cancellationToken: limit.Token);
            Check(host.LastCommand.GetProperty("deadline").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddSeconds(95), "element.wait retained the old 30-second deadline");
            Check(element.Bounds.Width == 100 && element.SupportedPatterns.Contains("Value"), "typed UIA");
            Check((await client.SetElementValueAsync(element.ElementId, "hello", limit.Token)).Performed && lastParameters.GetProperty("value").GetString() == "hello", "typed setValue");
            await client.InvokeElementAsync(element.ElementId, limit.Token);
            await client.ToggleElementAsync(element.ElementId, limit.Token);
            await client.SelectElementAsync(element.ElementId, limit.Token);
            SDK.KeyInput shift = new() { Key = "SHIFT_L", Transport = "rdp" };
            await client.KeyDownAsync("frame", shift, cancellationToken: limit.Token);
            Check(lastParameters.GetProperty("key").GetString() == "SHIFT_L" && lastParameters.GetProperty("transport").GetString() == "rdp" &&
                !lastParameters.TryGetProperty("scanCode", out _), "SDK flattened key params and omitted optional scanCode");
            await client.PressAsync("frame", new() { ScanCode = 30 }, repeatCount: 3, cancellationToken: limit.Token);
            Check(lastParameters.GetProperty("scanCode").GetInt32() == 30 && lastParameters.GetProperty("repeatCount").GetInt32() == 3 && !lastParameters.TryGetProperty("key", out _), "SDK raw scan/repeat request");
            await client.KeyUpAsync(shift, limit.Token);
            Check(!lastParameters.TryGetProperty("captureId", out _), "SDK release does not require a capture");
            await client.PressAsync(new() { Key = "ESCAPE", Transport = "rdp" }, cancellationToken: limit.Token);
            Check(!lastParameters.TryGetProperty("captureId", out _) && lastParameters.GetProperty("key").GetString() == "ESCAPE", "SDK capture-optional press");
            await client.TypeAsync("hello", cancellationToken: limit.Token);
            Check(!lastParameters.TryGetProperty("captureId", out _) && lastParameters.GetProperty("text").GetString() == "hello", "SDK capture-optional type");
            await client.MouseDownAsync("frame", 10, 20, transport: "rdp", cancellationToken: limit.Token);
            await client.MoveAsync("frame", [new(20, 30), new(40, 50)], 200, "rdp", limit.Token);
            Check(lastParameters.GetProperty("path")[1].GetProperty("x").GetInt32() == 40, "SDK motion path");
            await client.MouseUpAsync(cancellationToken: limit.Token);
            await client.MoveRelativeAsync("frame", -5, 3, cancellationToken: limit.Token);
            Check(lastParameters.GetProperty("mode").GetString() == "relative", "SDK relative motion");
            await client.ScrollAsync("frame", 10, 20, -120, horizontal: true, count: 3, cancellationToken: limit.Token);
            Check(lastParameters.GetProperty("horizontal").GetBoolean() && lastParameters.GetProperty("count").GetInt32() == 3, "SDK wheel pacing");
            try { await client.FindElementAsync(new() { Name = "duplicate" }, cancellationToken: limit.Token); throw new Exception("SDK swallowed error"); }
            catch (SDK.ApiException error) { Check(error.Code == "ambiguous_element", "public error code"); }
            SDK.WorkerResult frame = await client.CallWorkerAsync("window.capture", cancellationToken: limit.Token);
            Check(frame.Image!.SequenceEqual(MockHost.Png), "raw escape hatch lost PNG");
            await client.PauseWorkerAsync(limit.Token);
            await client.ResumeWorkerAsync(limit.Token);
            await client.DisposeAsync();
            Check(host.Stops == 1 && client.Worker is null, "DisposeAsync did not stop owned Worker");
            try { await client.GetSessionAsync(limit.Token); throw new Exception("Disposed client accepted RPC"); }
            catch (ObjectDisposedException) { }
        }
        finally { await client.StopWorkerAsync(); host.Dispose(); await server; }
        Console.WriteLine("PASS public DLL client: typed lifecycle/process/window/UIA, optional fields, error codes, long wait, PNG and disposal");
    }

    public static async Task LifecycleAsync()
    {
        foreach (string stage in new[] { "session.status", "process.launch" })
        {
            using MockHost host = new();
            TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            host.BeforeDispatchAsync = request =>
            {
                if (request.Method != stage || !entered.TrySetResult()) return Task.CompletedTask;
                return release.Task;
            };
            Task server = host.RunAsync();
            await using SDK.AlongDeskClient client = new(host.HostId, Environment.ProcessPath!, Environment.ProcessPath!);
            using CancellationTokenSource limit = new(TimeSpan.FromSeconds(15));
            try
            {
                Task<SDK.WorkerBinding> starting = client.StartWorkerAsync(limit.Token);
                await entered.Task.WaitAsync(limit.Token);
                Task closing = client.DisposeAsync().AsTask();
                if (closing.IsCompleted) throw new Exception("Dispose completed while startup was still pending");
                release.SetResult();
                try { await starting; throw new Exception("Disposed client returned a newly running worker"); }
                catch (ObjectDisposedException) { }
                await closing.WaitAsync(limit.Token);
                if (client.Worker is not null || host.Launches != (stage == "session.status" ? 0 : 1) || host.Stops != host.Launches)
                    throw new Exception("Startup/disposal race leaked a worker at " + stage);
                await client.DisposeAsync();
            }
            finally { release.TrySetResult(); host.Dispose(); await server; }
        }
        Console.WriteLine("PASS SDK dispose during status/launch, single cleanup and no post-disposal worker");
    }
}
