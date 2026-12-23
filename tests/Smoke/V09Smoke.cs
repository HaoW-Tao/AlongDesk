using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AlongDesk;

internal static class V09Smoke
{
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, Protocol.Json);

    public static async Task RunAsync(string root, string temporary)
    {
        foreach (var route in SessionCoordinator.Routes) await VerifyDirectWorkerPipeAsync(root, route);
        VerifyProfilesAndSettings();
        VerifySessionAuth(temporary);
        VerifyFlightRecorder(temporary);
        await VerifyMcpStdioAsync(root);
        VerifyDiagnosticAllowlistCoverage(root);
        Console.WriteLine("PASS 0.9 features: direct worker pipe, profile sandbox, session auth DPAPI, v0.9 settings, flight recorder ZIP, MCP stdio, and diagnostic allowlist");
    }

    private static async Task VerifyDirectWorkerPipeAsync(string root, string route)
    {
        using MockHost mock = new() { Route = route };
        Task server = mock.RunAsync();
        string workerId = Guid.NewGuid().ToString("N");
        string pipeName = Protocol.WorkerPipeName(workerId);
        int directCalls = 0;
        TaskCompletionSource? waitingGate = null;

        using WorkerPipeServer directServer = new(pipeName, (uint)Process.GetCurrentProcess().SessionId, async (cmd, reply, ct) =>
        {
            directCalls++;
            string id = cmd.GetProperty("id").GetString()!;
            string method = cmd.GetProperty("method").GetString()!;
            if (method == "window.list")
            {
                await reply(new ApiResponse(id, true, new { windows = Array.Empty<object>(), truncated = false }, null));
            }
            else if (method == "window.capture")
            {
                string b64 = Convert.ToBase64String(MockHost.Png);
                await reply(new ApiResponse(id, true, new { captureId = "direct-cap", width = 1, height = 1, imageBase64 = b64 }, null));
            }
            else if (method == "window.wait")
            {
                waitingGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _ = Task.Run(async () =>
                {
                    await waitingGate.Task;
                    await reply(Protocol.Failure(id, new ApiException("operation_cancelled", "Cancelled via ControlPipe")));
                });
            }
            else if (method == "worker.cancel")
            {
                waitingGate?.TrySetResult();
                await reply(new ApiResponse(id, true, new { cancelled = true, paused = false, inputReleased = true }, null));
            }
            else if (method == "worker.stop")
            {
                waitingGate?.TrySetResult();
                await reply(new ApiResponse(id, true, new { stopped = true, inputReleased = true }, null));
                mock.SimulateWorkerExit();
            }
        }, (_, _) => { });
        Task directTask = directServer.RunAsync();
        mock.DirectPipe = pipeName;

        try
        {
            string allowedExe = SmokePaths.Built(root, "Cli", "alongdeskctl");
            WorkerClient client = new(mock.HostId, Environment.ProcessPath!, [allowedExe]);
            using CancellationTokenSource limit = new(TimeSpan.FromSeconds(15));
            JsonElement started = Json(await client.StartAsync(Json(new { instanceId = mock.InstanceId, sessionId = mock.ChildId }), limit.Token));
            string desktopId = started.GetProperty("desktopId").GetString()!;
            Check(started.GetProperty("directPipe").GetString() == pipeName, "directPipe missing in binding");

            WorkerResult listRes = await client.CallAsync("window.list", Json(new { desktopId }), limit.Token);
            Check(!listRes.Result.GetProperty("truncated").GetBoolean(), "direct window.list failed");

            WorkerResult capRes = await client.CallAsync("window.capture", Json(new { desktopId }), limit.Token);
            Check(capRes.Image is not null && capRes.Image.SequenceEqual(MockHost.Png), "direct window.capture did not return PNG bytes");
            Check(!capRes.Result.TryGetProperty("imageBase64", out _), "imageBase64 should be stripped from metadata result");

            using CancellationTokenSource cancelWait = new();
            Task<WorkerResult> waitTask = client.CallAsync("window.wait", Json(new { desktopId, titleContains = "x", timeoutSeconds = 30 }), cancelWait.Token);
            while (waitingGate is null) await Task.Delay(15, limit.Token);
            cancelWait.Cancel();
            try { await waitTask; throw new Exception("wait succeeded despite cancel"); }
            catch (OperationCanceledException) { }
            Check(directCalls >= 4 && mock.Cancels == 0, "cancellation should traverse direct ControlPipe rather than relay");

            await client.StopAsync(Json(new { desktopId }));
        }
        finally
        {
            directServer.Dispose();
            try { await directTask; } catch { }
            mock.Dispose();
            await server;
        }
    }

    private static void VerifyProfilesAndSettings()
    {
        HostSettings defaults = new();
        Check(defaults.InputMethodPolicy == "preserve", "IME policy should default to preserve");
        Check(defaults.DefaultViewerMode == "normal", "viewer mode should default to normal");
        Check(defaults.AllowUnrestrictedWorker && defaults.EnableFrameStream && defaults.AllowProfileIsolation, "optional toggles default check");
        Check(!defaults.EnableFlightRecorder && !defaults.EnableAudioTap && !defaults.EnableTakeoverHotkey, "intrusive toggles default off");

        string profName = "smoke-" + Guid.NewGuid().ToString("N")[..8];
        string profPath = ProfileSandbox.Prepare(profName);
        try
        {
            Check(Directory.Exists(Path.Combine(profPath, "AppData", "Local")), "profile AppData/Local missing");
            Check(Directory.Exists(Path.Combine(profPath, "Temp")), "profile Temp missing");
            string listedJson = JsonSerializer.Serialize(ProfileSandbox.List(), Protocol.Json);
            Check(listedJson.Contains(profName), "profile missing from list");
            try { ProfileSandbox.Prepare("../escape"); throw new Exception("path traversal accepted"); }
            catch (ArgumentException) { }
        }
        finally
        {
            JsonElement del = Json(ProfileSandbox.Delete(profName));
            Check(del.GetProperty("deleted").GetBoolean(), "profile delete failed");
        }
    }

    private static void VerifySessionAuth(string temporary)
    {
        AccountSnapshot snapshot = SessionAuth.InspectCurrentAccount(Path.Combine(temporary, "nonexistent-cred.dat"));
        Check(!string.IsNullOrWhiteSpace(snapshot.WindowsUserName) && !string.IsNullOrWhiteSpace(snapshot.UserSid), "account snapshot missing identity");
        JsonElement publicAuth = Json(snapshot.ToPublicStatus());
        Check(publicAuth.TryGetProperty("accountKind", out _) && publicAuth.TryGetProperty("blankPassword", out _) &&
            publicAuth.TryGetProperty("savedCredential", out _) && !publicAuth.TryGetProperty("password", out _), "public auth status schema mismatch");

        string credFile = Path.Combine(temporary, "dpapi-cred.dat");
        SessionAuth.SavePassword(snapshot.UserSid, snapshot.WindowsUserName, "SmokeSecret#2026!", credFile);
        Check(File.Exists(credFile), "DPAPI credential file not written");
        byte[] rawBytes = File.ReadAllBytes(credFile);
        Check(!Encoding.UTF8.GetString(rawBytes).Contains("SmokeSecret"), "DPAPI credential file leaked plaintext");

        // Verify wrong SID fails cleanly and deletes mismatched file
        AccountSnapshot mismatchedSid = snapshot with { UserSid = snapshot.UserSid + "-999", IsInternetIdentity = true };
        Check(!SessionAuth.TryLoadPassword(mismatchedSid, out _, credFile), "mismatched SID should reject decryption");
        Check(!File.Exists(credFile), "mismatched credential file should be cleaned up");

        // Verify matching SID round-trip (skip OS password check against synthetic test password)
        AccountSnapshot fakeMsa = snapshot with { IsInternetIdentity = true };
        SessionAuth.SavePassword(fakeMsa.UserSid, fakeMsa.WindowsUserName, "MsaRoundTrip#2026!", credFile);
        Check(SessionAuth.TryLoadPassword(fakeMsa, out string loaded, credFile, verifyAgainstOs: false) && loaded == "MsaRoundTrip#2026!", "DPAPI round-trip failed");
        Check(SessionAuth.ClearSavedPassword(credFile) && !File.Exists(credFile), "ClearSavedPassword failed");
    }

    private static void VerifyFlightRecorder(string temporary)
    {
        FlightRecorder recorder = new(enabled: true, capacity: 8);
        for (int i = 0; i < 10; i++)
        {
            recorder.Record("clipboard.set", Json(new { text = "SECRET_TEXT_" + i, x = 10 + i, y = 20 }), 1.5, true, null, "w1",
                Json(new { ok = true }), MockHost.Png);
        }
        JsonElement st = Json(recorder.Status());
        Check(st.GetProperty("count").GetInt32() == 8 && st.GetProperty("latestSequence").GetInt64() == 10, "recorder ring capacity failed");
        string zipPath = Path.Combine(temporary, "flight-test.zip");
        JsonElement exported = Json(recorder.Export(zipPath));
        Check(exported.GetProperty("steps").GetInt32() == 8 && exported.GetProperty("frames").GetInt32() == 8, "recorder export count mismatch");
        using ZipArchive zip = ZipFile.OpenRead(zipPath);
        Check(zip.GetEntry("viewer.html") is not null && zip.GetEntry("manifest.json") is not null, "recorder ZIP entries missing");
        using StreamReader mr = new(zip.GetEntry("manifest.json")!.Open());
        string manifest = mr.ReadToEnd();
        Check(!manifest.Contains("SECRET_TEXT_"), "clipboard.set text was not redacted in recorder");
    }

    private static async Task VerifyMcpStdioAsync(string root)
    {
        string mcpExe = SmokePaths.Built(root, "Mcp", "alongdesk-mcp");
        Check(File.Exists(mcpExe), "alongdesk-mcp.exe not built at " + mcpExe);
        ProcessStartInfo psi = new(mcpExe, "--toolset all")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.StandardInputEncoding = new UTF8Encoding(false);
        psi.StandardOutputEncoding = new UTF8Encoding(false);
        using Process mcp = Process.Start(psi)!;
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(15));

        await mcp.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"smoke","version":"1.0"}}}""");
        string initLine = (await mcp.StandardOutput.ReadLineAsync().WaitAsync(limit.Token))!;
        JsonElement initResp = JsonSerializer.Deserialize<JsonElement>(initLine);
        Check(initResp.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString() == "alongdesk", "MCP serverInfo mismatch");

        await mcp.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        await mcp.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}""");
        string listLine = (await mcp.StandardOutput.ReadLineAsync().WaitAsync(limit.Token))!;
        JsonElement tools = JsonSerializer.Deserialize<JsonElement>(listLine).GetProperty("result").GetProperty("tools");
        string[] names = tools.EnumerateArray().Select(t => t.GetProperty("name").GetString()!).ToArray();
        foreach (string required in new[] { "computer", "desktop_host_start", "desktop_viewer", "desktop_input_method", "desktop_recorder", "desktop_audio" })
            Check(names.Contains(required), $"MCP missing tool: {required}");

        mcp.StandardInput.Close();
        await mcp.WaitForExitAsync(limit.Token);
        Check(mcp.ExitCode == 0, $"alongdesk-mcp exited with {mcp.ExitCode}");
    }

    private static void VerifyDiagnosticAllowlistCoverage(string root)
    {
        string diagText = File.ReadAllText(Path.Combine(root, "src", "Shared", "DiagnosticLog.cs"));
        string errBlock = Regex.Match(diagText, @"Errors = new[^\{]*\{([^\}]*)\}", RegexOptions.Singleline).Groups[1].Value;
        HashSet<string> allowedErrors = Regex.Matches(errBlock, @"""([a-z0-9_]+)""").Select(m => m.Groups[1].Value).ToHashSet();
        string evtBlock = Regex.Match(diagText, @"Events = new[^\{]*\{([^\}]*)\}", RegexOptions.Singleline).Groups[1].Value;
        HashSet<string> allowedEvents = Regex.Matches(evtBlock, @"""([a-z0-9._]+)""").Select(m => m.Groups[1].Value).ToHashSet();

        foreach (string file in Directory.GetFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            string code = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(code, @"new ApiException\(""([a-z0-9_]+)"""))
                Check(allowedErrors.Contains(m.Groups[1].Value), $"Error code {m.Groups[1].Value} in {Path.GetFileName(file)} missing from DiagnosticLog.Errors");
            foreach (Match m in Regex.Matches(code, @"AddEvent\(""([a-z0-9._]+)"""))
                Check(allowedEvents.Contains(m.Groups[1].Value), $"Event {m.Groups[1].Value} in {Path.GetFileName(file)} missing from DiagnosticLog.Events");
        }
    }
}
