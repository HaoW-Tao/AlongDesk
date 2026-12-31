using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AlongDesk;

internal static class McpAgentSmoke
{
    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, Protocol.Json);
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static JsonElement Payload(JsonElement result) =>
        JsonSerializer.Deserialize<JsonElement>(result.GetProperty("content")[0].GetProperty("text").GetString()!);

    public static async Task RunAsync(string root)
    {
        foreach (string mode in new[] { "all", "computer", "semantic", "agent" })
            await StdioAsync(SmokePaths.Built(root, "Mcp", "alongdesk-mcp"), mode);
        await LegacyWorkerAsync();
        await ReceiptsAsync();
        await BindingAsync();
    }

    private static async Task LegacyWorkerAsync()
    {
        using MockHost host = new() { BreakCapturePath = true };
        Task fixture = host.RunAsync();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
        var client = new AlongDeskClient(host.HostId, Environment.ProcessPath!, Environment.ProcessPath!);
        var runtime = new McpRuntime(host.HostId, client, "sendInput");
        Task<McpToolResponse> Invoke(string name, object args) =>
            runtime.InvokeAsync(McpTools.SelectToolset("all").Single(t => t.Name == name), Json(args), timeout.Token);
        try
        {
            await using var agent = new McpAgent(host.HostId, "sendInput", []);
            var status = McpTools.SelectToolset("agent").Single(t => t.Method == "computer.status");
            var remote = await agent.InvokeAsync(status, Json(new { probe = "host_image" }), timeout.Token);
            var image = Json(remote.Result).GetProperty("image");
            Check(host.HostProbes == 1 && remote.Image != null && remote.Image.SequenceEqual(ComputerFiles.ReadImage(image)),
                "Missing host probe image");
            await runtime.StartWorkerAsync(timeout.Token);
            int inputs = 0;
            host.WorkerHandler = (method, p) =>
            {
                if (method == "input.mouseUp")
                {
                    Check(!p.TryGetProperty("captureId", out _), "Release depended on a capture.");
                    return new { released = true };
                }
                if (method == "input.press") { inputs++; return new { inserted = true }; }
                throw new Exception("Unexpected method " + method);
            };
            Check(Json((await Invoke("computer", new { action = "left_mouse_up" })).Result).Flag("released"), "No-frame release");
            var key = await Invoke("computer", new { action = "key", key = "ENTER", observeAfterMs = 0 });
            var receipt = Json(key.Result);
            Check(inputs == 1 && receipt.GetProperty("actionResult").Flag("inserted") &&
                receipt.GetProperty("after").GetProperty("error").Text("code") == "invalid_capture", "Capture failure hid the press.");

            host.WorkerHandler = null;
            Task<McpToolResponse> waiting = Invoke("desktop_wait_window", new { titleContains = "test" });
            while (Volatile.Read(ref host.Waits) == 0) await Task.Delay(10, timeout.Token);
            await Invoke("desktop_pause", new { }).WaitAsync(timeout.Token);
            try { await waiting; throw new Exception("Wait survived pause."); }
            catch (ApiException e) when (e.Code == "operation_cancelled") { }
            Check(runtime.LastCapture is null && runtime.SelectedWindow is null, "Pause retained target state.");
        }
        finally
        {
            await runtime.DisposeAsync();
            host.Dispose();
            await fixture;
        }
    }

    private static async Task StdioAsync(string exe, string mode)
    {
        using Process server = Process.Start(new ProcessStartInfo(exe, "--toolset " + mode)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false)
        })!;
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(20));
        Task<string> stderr = server.StandardError.ReadToEndAsync();
        int sequence = 0;
        Task Send(object message) => server.StandardInput.WriteLineAsync(JsonSerializer.Serialize(message, Protocol.Json));
        async Task<JsonElement> Request(string method, object parameters)
        {
            await Send(new { jsonrpc = "2.0", id = ++sequence, method, @params = parameters });
            string line = await server.StandardOutput.ReadLineAsync(deadline.Token) ?? throw new IOException("Unexpected MCP EOF.");
            JsonElement response = JsonSerializer.Deserialize<JsonElement>(line);
            Check(response.GetProperty("id").GetInt32() == sequence, "MCP response id mismatch or late cancelled reply.");
            return response;
        }
        async Task<JsonElement> Call(string name, object arguments) =>
            (await Request("tools/call", new { name, arguments })).GetProperty("result");
        static object Meta(string version = "2026-07-28") => new Dictionary<string, object>
        {
            ["io.modelcontextprotocol/protocolVersion"] = version,
            ["io.modelcontextprotocol/clientCapabilities"] = new { }
        };
        try
        {
            if (mode == "agent")
            {
                var unsupported = (await Request("server/discover", new { _meta = Meta("2099-01-01") })).GetProperty("error");
                Check(unsupported.GetProperty("code").GetInt32() == -32022 &&
                    unsupported.GetProperty("data").GetProperty("supported").GetArrayLength() == 2, "Version error");
                var modern = new { _meta = Meta() }; // clientInfo is optional.
                var listing = (await Request("tools/list", modern)).GetProperty("result");
                Check(listing.Text("resultType") == "complete" && listing.Text("cacheScope") == "private" &&
                    listing.TryGetProperty("ttlMs", out _), "Direct modern list must work without discovery.");
                var discover = (await Request("server/discover", modern)).GetProperty("result");
                Check(discover.GetProperty("_meta").GetProperty("io.modelcontextprotocol/serverInfo").Text("name") == "alongdesk"
                    && discover.GetProperty("supportedVersions").GetArrayLength() == 2, "Discovery metadata");
                Check((await Request("tools/list", new { })).GetProperty("error").GetProperty("code").GetInt32() == -32602,
                    "Modern requests cannot inherit protocol metadata.");
                var malformed = new { _meta = new Dictionary<string, string> { ["io.modelcontextprotocol/protocolVersion"] = "2026-07-28" } };
                Check((await Request("tools/list", malformed)).GetProperty("error").GetProperty("code").GetInt32() == -32602,
                    "Missing capabilities must be rejected.");
                Check((await Request("ping", modern)).GetProperty("result").Text("resultType") == "complete", "Modern ping");
                var probe = (await Request("tools/call", new { _meta = Meta(), name = "computer_status", arguments = new { probe = "image" } })).GetProperty("result");
                Check(!probe.Flag("isError") && probe.Text("resultType") == "complete" && !probe.TryGetProperty("structuredContent", out _), "Probe call");
                var content = probe.GetProperty("content");
                Check(content[0].Text("type") == "text" && content[1].Text("type") == "image" && content[1].Text("mimeType") == "image/png", "Text before image");
                var payload = Payload(probe);
                var image = payload.GetProperty("image");
                byte[] png = Convert.FromBase64String(content[1].Text("data")!);
                Check(png.SequenceEqual(ComputerFiles.ReadImage(image)) && Convert.ToHexString(SHA256.HashData(png)) == image.Text("sha256"),
                    "File and MCP image differ.");
                Check(!payload.TryGetProperty("observationId", out _) && !payload.TryGetProperty("computerId", out _), "Probe assigned a task.");
                string folder = Path.GetFileName(Path.GetDirectoryName(image.Text("path")))!;
                var receipt = Json(new { dispatch = "dispatched", after = new { image } });
                Check(McpAgent.AttachImages(receipt, folder).Image!.SequenceEqual(png), "Missing valid after.image.");
                var foreign = McpAgent.AttachImages(receipt, Guid.NewGuid().ToString("N"));
                Check(foreign.Image is null && Json(foreign.Result).Text("dispatch") == "dispatched" &&
                    Json(foreign.Result).GetProperty("attachmentError").Text("code") == "invalid_capture", "Cross-context image not rejected.");
                var answer = (await Request("tools/call", new { _meta = Meta(), name = "computer_status", arguments = new
                {
                    probe = "image", probeId = payload.Text("probeId"), answer = new { code = "wrong", x = 0.2, y = 0.4 }
                } })).GetProperty("result");
                Check(!answer.Flag("isError") && !Payload(answer).Flag("passed"), "Probe answer");

            }

            var init = (await Request("initialize", new { protocolVersion = "2025-11-25", clientInfo = new { name = "offline", version = "1" }, capabilities = new { } })).GetProperty("result");
            Check(init.Text("protocolVersion") == "2025-11-25" && !init.TryGetProperty("resultType", out _), "Legacy initialize");
            await Send(new { jsonrpc = "2.0", method = "notifications/initialized" });
            var list = (await Request("tools/list", new { })).GetProperty("result").GetProperty("tools");
            string[] names = list.EnumerateArray().Select(x => x.Text("name")!).ToArray();
            Check(names.Length == (mode switch { "all" => 31, "semantic" => 30, "computer" => 14, _ => 10 }), "Wrong tool count.");
            Check(names.TakeLast(4).SequenceEqual(["recording_sources", "recording_start", "recording_status", "recording_stop"]), "Recording tools");
            Check(init.Text("instructions")!.Contains("desktop_elements") == names.Contains("desktop_elements"), "Instructions advertise unavailable UIA tools.");
            if (mode == "agent")
            {
                Check(names.Take(6).SequenceEqual(new[] { "computer_open", "computer_status", "computer_observe", "computer_act", "computer_control", "computer_close" }), "Agent tools");
                Check((await Call("computer_close", new { })).Flag("isError"), "An ordinary close must require a handle.");
                Check((await Call("computer_control", new { computerId = "test", action = "cancel" })).Flag("isError"), "Unscoped cancellation");
                Check((await Request("tools/list", new { _meta = Meta("changed") })).GetProperty("error").GetProperty("code").GetInt32() == -32022, "Ignored version after legacy initialize.");
            }
            if (mode == "all")
            {
                foreach (var (action, maxDepth, maxNodes, valid) in new[]
                {
                    ("list", 0, 64, true), ("list", 12, 65, false), ("find", 12, 256, true),
                    ("find", 13, 256, false), ("wait", 12, 257, false)
                })
                {
                    var output = await Call("desktop_elements", new { action, maxDepth, maxNodes, selector = new { name = "test" } });
                    Check(Payload(output).Text("code") == (valid ? "worker_stopped" : "invalid_request"), "Wrong UIA bounds.");
                }
                var release = await Call("computer", new { action = "left_mouse_up" });
                Check(Payload(release).Text("code") == "worker_stopped", "Release tried to capture first.");
                await Send(new { jsonrpc = "2.0", id = "slow", method = "tools/call", @params = new
                    { _meta = Meta(), name = "computer", arguments = new { action = "wait", durationMs = 5000 } } });
                Check(Payload(await Call("computer", new { action = "wait", durationMs = 1 })).Text("code") == "busy", "Legacy actions interleaved.");
                await Send(new { jsonrpc = "2.0", method = "notifications/cancelled", @params = new { requestId = "slow" } });
                await Request("ping", new { _meta = Meta() });
            }
            server.StandardInput.Close();
            string tail = await server.StandardOutput.ReadToEndAsync(deadline.Token);
            await server.WaitForExitAsync(deadline.Token);
            Check(server.ExitCode == 0 && tail.Length == 0 && string.IsNullOrEmpty(await stderr), "EOF, cancellation or unexpected diagnostic output.");
        }
        finally
        {
            if (!server.HasExited) server.Kill();
        }
    }

    private static async Task ReceiptsAsync()
    {
        var sent = new { inserted = true };
        var ok = await ComputerUseTool.ObserveAfterAsync(sent, 0,
            () => Task.FromResult(new McpToolResponse(new { captureId = "c" }, MockHost.Png)), default);
        Check(ok.Image == MockHost.Png && Json(ok.Result).GetProperty("capture").Text("captureId") == "c", "Legacy success shape");
        var failed = await ComputerUseTool.ObserveAfterAsync(sent, 0, () => throw new ApiException("focus_changed", "Modal opened"), default);
        var receipt = Json(failed.Result);
        Check(receipt.GetProperty("actionResult").Flag("inserted") && receipt.Text("dispatch") == "dispatched" &&
            receipt.GetProperty("after").Text("status") == "error" && receipt.Text("verification") == "unknown", "Lost successful input");
    }

    private static async Task BindingAsync()
    {
        List<(string Method, JsonElement Args, string? Connection)> calls = [];
        async Task<JsonElement> Gateway(uint host, string method, JsonElement args, string? connection, CancellationToken token)
        {
            calls.Add((method, args, connection));
            if (method == "computer.act") await Task.Delay(Timeout.Infinite, token);
            return Json(new { });
        }
        McpTool Tool(string name) => McpTools.SelectToolset("agent").Single(x => x.Method == name);
        string exe = Environment.ProcessPath!;
        await using (var agent = new McpAgent(1, "rdp", [exe], Gateway))
        {
            await agent.InvokeAsync(Tool("computer.open"), Json(new { openRequestId = "open" }), default);
            Check(calls[0].Args.GetProperty("allowedExecutables")[0].GetString() == exe &&
                calls[0].Args.Text("defaultTransport") == "rdp", "Lost startup options");
            try
            {
                await agent.InvokeAsync(Tool("computer.open"), Json(new { openRequestId = "other", allowedExecutables = new[] { exe + ".exe" } }), default);
                throw new Exception("Allowed an override of the application scope.");
            }
            catch (ApiException error) when (error.Code == "app_not_allowed") { }
            using CancellationTokenSource cancel = new();
            var task = agent.InvokeAsync(Tool("computer.act"), Json(new { computerId = "c", operationId = "op" }), cancel.Token);
            cancel.Cancel();
            try { await task; throw new Exception("Expected cancellation."); }
            catch (OperationCanceledException) { }
            await using var probe = new McpAgent(1, "sendInput", [], Gateway);
            await probe.InvokeAsync(Tool("computer.status"), Json(new { }), default);
        }
        Check(calls.Select(c => c.Method).SequenceEqual(new[] { "computer.open", "computer.act", "computer.control", "computer.status", "computer.close" }),
            "Unexpected gateway calls at EOF.");
        Check(calls[2].Args.Text("computerId") == "c" && calls[2].Args.Text("operationId") == "op" && calls[2].Args.Text("action") == "cancel",
            "Cancellation not tied to original operation.");
        Check(Guid.TryParseExact(calls[0].Connection, "N", out _) && calls[0].Connection != calls[3].Connection &&
            calls[0].Connection == calls[4].Connection && calls[0].Connection == calls[2].Connection, "Connection identities crossed.");
    }
}
