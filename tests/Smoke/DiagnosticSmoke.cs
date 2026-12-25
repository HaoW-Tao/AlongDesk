using AlongDesk;
using System.Diagnostics;
using System.IO.Compression;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

internal static class DiagnosticSmoke
{
    private static void Check(bool value, string reason) { if (!value) throw new Exception(reason); }
    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, Protocol.Json);
    public static async Task RunAsync(string root, string temporary)
    {
        string folder = Path.Combine(temporary, "logs"), id = Guid.NewGuid().ToString("N");
        const string secret = "PRIVATE_SENTINEL_username_password_path_clipboard";
        DiagnosticLog log = new("host", folder, 1024);
        Parallel.For(0, 120, i => log.Write("dispatch", id, "process.launch", i, "timeout"));
        string[] files = Directory.GetFiles(folder);
        Check(files.Length == 4 && files.All(f => new FileInfo(f).Length <= 1024), "log rotation/size bound");
        Check(files.SelectMany(File.ReadAllLines).All(line => JsonSerializer.Deserialize<DiagnosticRecord>(line, Protocol.Json) is not null), "concurrent JSON corruption");
        log.Write(secret, secret, secret, double.NaN, secret, secret);
        Check(!File.ReadAllText(Path.Combine(folder, "host.jsonl")).Contains(secret), "untrusted metadata leak");
        DiagnosticRecord sanitized = DiagnosticLog.Sanitize(new(1, DateTimeOffset.UtcNow, "host", id, "inputMethod.set",
            "input-method-helper", 1, "host_not_running", "inputMethod.changed"));
        Check(sanitized.Stage == "input-method-helper" && sanitized.ErrorCode == "host_not_running" &&
            sanitized.EventName == "inputMethod.changed" &&
            DiagnosticLog.Sanitize(sanitized with { ErrorCode = "rdp_input_failed" }).ErrorCode == "rdp_input_failed",
            "0.8 diagnostic metadata allowlist missing entries");
        using (FileStream locked = new(Path.Combine(folder, "worker.jsonl"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            new DiagnosticLog("worker", folder).Write("execute", id, "window.capture");
        string notFolder = Path.Combine(temporary, "not-folder");
        File.WriteAllText(notFolder, "keep");
        new DiagnosticLog("host", notFolder).Write("event");
        Check(File.ReadAllText(notFolder) == "keep", "logging failure mutated existing file");
        Console.WriteLine("PASS bounded rotating logs, concurrent writers, metadata allowlist and fail-open logging");

        string pipeName = "AlongDesk-smoke-" + Guid.NewGuid().ToString("N");
        using PipeApiServer api = new(pipeName, async (request, _, _) =>
        {
            await Task.Delay(35);
            if (request.Method == "process.launch") throw new ApiException("app_not_allowed", secret);
            return new { text = secret };
        }, new DiagnosticLog("host", folder));
        Task server = api.RunAsync();
        async Task<JsonElement> Call(string request)
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
            using NamedPipeClientStream pipe = new(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(timeout.Token);
            using StreamWriter writer = new(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            using StreamReader reader = new(pipe, Encoding.UTF8, leaveOpen: true);
            await writer.WriteLineAsync(request);
            return JsonSerializer.Deserialize<JsonElement>(await reader.ReadLineAsync(timeout.Token) ?? "{}");
        }
        JsonElement failed = await Call(JsonSerializer.Serialize(new { id, method = "process.launch", @params = new { secret } }));
        Check(!failed.GetProperty("ok").GetBoolean(), "test dispatch did not fail");
        await Call("{");
        await Call(JsonSerializer.Serialize(new { id = secret, method = secret, @params = new { } }));
        api.Dispose();
        await server;
        string text = string.Join("\n", Directory.GetFiles(folder).SelectMany(File.ReadAllLines));
        Check(!text.Contains(secret) && text.Contains(id) && text.Contains("app_not_allowed") && text.Contains("invalid_request"), "request/error correlation or redaction");
        Check(File.ReadLines(Path.Combine(folder, "host.jsonl")).Select(x => JsonSerializer.Deserialize<DiagnosticRecord>(x, Protocol.Json)!)
            .Any(r => r.RequestId == id && r.ElapsedMs >= 10), "duration missing");
        Console.WriteLine("PASS real pipe diagnostics: request ID, stage, duration, stable errors, no payload/exception text");

        // Deliberately inject unknown fields and arbitrary strings into a current-format record.
        var injected = new { schema = 1, timestamp = DateTimeOffset.UtcNow, component = "host", requestId = secret,
            method = secret, stage = secret, elapsedMs = 1, errorCode = secret, eventName = secret, payload = secret };
        File.AppendAllText(Path.Combine(folder, "host.jsonl"), JsonSerializer.Serialize(injected) + "\n{partial\n");
        File.WriteAllText(Path.Combine(folder, "host-events.log"), secret);
        File.WriteAllText(Path.Combine(folder, "settings.json"), secret);
        string zipPath = Path.Combine(temporary, "diagnostic.zip");
        JsonElement exported = Json(DiagnosticBundle.Export(Json(new { outputPath = zipPath }), default, folder));
        Check(exported.GetProperty("skipped").GetInt32() > 0, "malformed line not reported");
        using (ZipArchive zip = ZipFile.OpenRead(zipPath))
        {
            Check(zip.Entries.Count == 6 && zip.GetEntry("environment.json") != null, "unexpected bundle files");
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                using StreamReader reader = new(entry.Open());
                string content = reader.ReadToEnd();
                Check(!content.Contains(secret) && !content.Contains(temporary), "bundle disclosure");
                if (entry.FullName == "environment.json")
                {
                    var env = JsonSerializer.Deserialize<JsonElement>(content);
                    var summary = env.GetProperty("diagnostics");
                    Check(env.GetProperty("diagnosticVersion").GetInt32() == 1 &&
                        summary.GetProperty("issueCodes").EnumerateArray().All(c => ConnectionDiagnosis.Codes.Contains(c.GetString())) &&
                        summary.EnumerateObject().All(p => p.Name is "full" or "audio" or "startup" or "issueCodes"), "offline diagnostic summary");
                }
            }
        }
        long originalLength = new FileInfo(zipPath).Length;
        try { DiagnosticBundle.Export(Json(new { outputPath = zipPath }), default, folder); throw new Exception("overwrite accepted"); }
        catch (IOException) { }
        Check(new FileInfo(zipPath).Length == originalLength, "existing diagnostic overwritten");
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();
        string cancelledPath = Path.Combine(temporary, "cancelled.zip");
        try { DiagnosticBundle.Export(Json(new { outputPath = cancelledPath }), cancelled.Token, folder); throw new Exception("cancel ignored"); }
        catch (OperationCanceledException) { }
        Check(!File.Exists(cancelledPath), "partial bundle remained");
        Console.WriteLine("PASS sanitized ZIP schema, legacy exclusion, hostile fields, malformed records, no overwrite and cancellation cleanup");

        string cli = SmokePaths.Built(root, "Cli", "alongdeskctl");
        async Task<JsonElement> Cli(params string[] args)
        {
            ProcessStartInfo info = new(cli) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            foreach (string arg in args) info.ArgumentList.Add(arg);
            using Process process = Process.Start(info)!;
            string output = await process.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(15));
            await process.WaitForExitAsync();
            return JsonSerializer.Deserialize<JsonElement>(output);
        }
        var description = (await Cli("computer.describe")).GetProperty("result");
        var diagnostic = description.GetProperty("diagnostics");
        Check(description.Text("protocolVersion") == "0.9" && description.Int("computerProtocol") == 1 &&
            diagnostic.Flag("localOnly") && diagnostic.Flag("includeRuntime") && diagnostic.Flag("confirmationRequired") &&
            diagnostic.Flag("audioVerify") && diagnostic.Text("check") == "diagnostic.check" &&
            diagnostic.GetProperty("repairActions").EnumerateArray().Any(a => a.GetString() == "retryNative"), "diagnostic discovery");
        JsonElement response = await Cli("diagnostic.export", "--params", JsonSerializer.Serialize(new { outputPath = Path.Combine(temporary, "cli.zip") }));
        Check(response.GetProperty("ok").GetBoolean() && !response.GetProperty("result").GetProperty("uploaded").GetBoolean(), "offline CLI export");
        foreach (string[] args in new[] { new[] { "diagnostic.export" }, new[] { "diagnostic.export", "--host-session", "1" },
            new[] { "diagnostic.export", "--params", "{\"includeSecrets\":true}" } })
            Check(!(await Cli(args)).GetProperty("ok").GetBoolean(), "invalid diagnostic CLI accepted");
        Console.WriteLine("PASS standalone diagnostic.export and invalid/missing/local-only parameter handling");
    }
}
