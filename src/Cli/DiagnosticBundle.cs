using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace AlongDesk;

internal static class DiagnosticBundle
{
    public static object Export(JsonElement parameters, CancellationToken cancellation, string? logDirectory = null)
    {
        foreach (JsonProperty property in parameters.EnumerateObject())
            if (property.Name != "outputPath") throw new ArgumentException("Only outputPath is supported.");
        if (!parameters.TryGetProperty("outputPath", out JsonElement output) || output.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(output.GetString())) throw new ArgumentException("outputPath is required.");
        string path = Path.GetFullPath(output.GetString()!);
        if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("outputPath must end in .zip.");
        string folder = logDirectory ?? DiagnosticLog.DefaultDirectory;
        int records = 0, skipped = 0;
        bool created = false;
        try
        {
            // Never overwrite an existing file, and never create a missing output parent directory.
            using FileStream destination = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            created = true;
            using ZipArchive archive = new(destination, ZipArchiveMode.Create);
            void Text(string name, string text)
            {
                using StreamWriter writer = new(archive.CreateEntry(name).Open(), new UTF8Encoding(false));
                writer.Write(text);
            }
            cancellation.ThrowIfCancellationRequested();
            JsonElement inspection = JsonSerializer.SerializeToElement(SystemInspection.Inspect(), Protocol.Json);
            Dictionary<string, bool?> checks = [];
            foreach (string name in new[] { "interactiveSession", "hostElevation", "rdpControlRegistered", "childSessionsEnabled" })
            {
                JsonElement value = inspection.GetProperty("checks").GetProperty(name).GetProperty("value");
                checks[name] = value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;
            }
            Text("environment.json", JsonSerializer.Serialize(new { schema = 1, product = "AlongDesk",
                version = Capabilities.AssemblyVersion, protocolVersion = Protocol.Version,
                windowsVersion = Environment.OSVersion.Version.ToString(), runtimeVersion = Environment.Version.ToString(),
                architecture = RuntimeInformation.OSArchitecture.ToString(), checks,
                diagnosticVersion = 1, diagnostics = ConnectionDiagnostics.Summary(cancellation) }, Protocol.Json));
            foreach (string component in DiagnosticLog.Components)
            {
                using StreamWriter writer = new(archive.CreateEntry("logs/" + component + ".jsonl").Open(), new UTF8Encoding(false));
                for (int index = DiagnosticLog.Archives; index >= 0; index--)
                {
                    cancellation.ThrowIfCancellationRequested();
                    string source = Path.Combine(folder, component + ".jsonl" + (index == 0 ? "" : "." + index));
                    if (!File.Exists(source)) continue;
                    try
                    {
                        using FileStream file = new(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        if (file.Length > DiagnosticLog.MaxBytes) { skipped++; continue; }
                        // Snapshot a bounded byte count even when a writer appends concurrently.
                        byte[] bytes = new byte[(int)file.Length];
                        file.ReadExactly(bytes);
                        using StringReader reader = new(Encoding.UTF8.GetString(bytes));
                        while (reader.ReadLine() is { } line)
                        {
                            cancellation.ThrowIfCancellationRequested();
                            if (line.Length > 4096) { skipped++; continue; }
                            try
                            {
                                DiagnosticRecord? record = JsonSerializer.Deserialize<DiagnosticRecord>(line, Protocol.Json);
                                if (record is null || record.Schema != 1 || record.Component != component) { skipped++; continue; }
                                // Rebuild only known fields; unknown properties and raw text are discarded.
                                writer.WriteLine(JsonSerializer.Serialize(DiagnosticLog.Sanitize(record), Protocol.Json));
                                records++;
                            }
                            catch (JsonException) { skipped++; }
                        }
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { skipped++; }
                }
            }
            Text("README.txt", "AlongDesk sanitized diagnostic bundle, schema 1.\n" +
                "Contains OS/runtime versions, boolean environment checks and allowlisted log metadata.\n" +
                "UTC times, command names, durations and random request IDs remain: review before sharing.\n" +
                "No request/response bodies, free-form errors, usernames, paths, settings, registry backups,\n" +
                "screenshots, clipboard or typed text are collected. Legacy host-events.log is excluded.\n" +
                "Missing/busy/malformed logs are skipped. Unknown fields are dropped, not copied.\n" +
                "This command does not connect, change the system, or upload anything.\n");
            Text("summary.json", JsonSerializer.Serialize(new { schema = 1, records, skipped,
                createdAt = DateTimeOffset.UtcNow, sanitized = true }, Protocol.Json));
        }
        catch
        {
            // Remove only the incomplete file created by this invocation, never a pre-existing file.
            if (created) { try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            throw;
        }
        return new { outputPath = path, records, skipped, sanitized = true, uploaded = false };
    }
}
