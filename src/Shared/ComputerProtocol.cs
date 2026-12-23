using System.Security.Cryptography;
using System.Text.Json;

namespace AlongDesk;

internal static class ComputerProtocol
{
    internal const int Version = 1;
    internal static readonly string[] HostOnlyFeatures =
        ["operationReceipts", "pngAttachments", "uiaDiff", "pixelDiff", "keyframes", "autoGuardrails",
         "stepProgress", "verificationEvidence", "inputMethodGuardStatus", "hostImageProbe", "virtualDesktopSummon"];
    internal static readonly string[] SharedFeatures = Capabilities.ComputerWorkerFeatures;
    internal static readonly string[] AllFeatures = [.. HostOnlyFeatures, .. SharedFeatures];
    internal static string[] EffectiveFeatures(IEnumerable<string>? workerFeatures)
    {
        if (workerFeatures is null) return [.. HostOnlyFeatures, "managedWorker", "holdMs", "desktopScope", "actionSteps", "processOutput"];
        HashSet<string> supported = new(workerFeatures, StringComparer.Ordinal);
        return AllFeatures.Where(f => HostOnlyFeatures.Contains(f) || supported.Contains(f)).ToArray();
    }
    internal static JsonElement Json(object o) => JsonSerializer.SerializeToElement(o, Protocol.Json);
    internal static JsonElement? Field(this JsonElement p, string key) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty(key, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;
    internal static JsonElement RequireObject(this JsonElement p, string key) =>
        p.Field(key) is { ValueKind: JsonValueKind.Object } v ? v : throw new ArgumentException($"{key} must be an object.");
    internal static string? Text(this JsonElement p, string key) =>
        p.Field(key) is not { } v ? null : v.ValueKind == JsonValueKind.String ? v.GetString() : throw new ArgumentException($"{key} must be a string.");
    internal static int? Int(this JsonElement p, string key) =>
        p.Field(key) is not { } v ? null : v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : throw new ArgumentException($"{key} must be an integer.");
    internal static bool? Bool(this JsonElement p, string key) =>
        p.Field(key) is not { } v ? null : v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : throw new ArgumentException($"{key} must be a boolean.");
    internal static bool Flag(this JsonElement p, string key) => p.Field(key)?.ValueKind == JsonValueKind.True;
    internal static string Id(this JsonElement p, string key)
    {
        string? s = p.Text(key);
        return string.IsNullOrWhiteSpace(s) || s.Length > 128 ? throw new ArgumentException($"{key} must be a non-empty ID (up to 128 characters).") : s;
    }
    internal static void Only(this JsonElement p, params string[] names)
    {
        if (p.ValueKind != JsonValueKind.Object) throw new ArgumentException("Expected an object.");
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (var field in p.EnumerateObject())
            if (!seen.Add(field.Name) || !names.Contains(field.Name) || field.Value.ValueKind == JsonValueKind.Null)
                throw new ArgumentException($"Invalid or duplicate field: {field.Name}");
    }

    internal static string Digest(JsonElement p, params string[] skip)
    {
        using MemoryStream buffer = new();
        using Utf8JsonWriter writer = new(buffer);
        void Write(JsonElement node, int depth)
        {
            if (node.ValueKind == JsonValueKind.Object)
            {
                writer.WriteStartObject();
                string? previous = null;
                foreach (var prop in node.EnumerateObject().OrderBy(x => x.Name, StringComparer.Ordinal))
                {
                    if (prop.Name == previous) throw new ArgumentException("Duplicate property.");
                    previous = prop.Name;
                    if (depth == 0 && skip.Contains(prop.Name)) continue;
                    writer.WritePropertyName(prop.Name);
                    Write(prop.Value, depth + 1);
                }
                writer.WriteEndObject();
            }
            else if (node.ValueKind == JsonValueKind.Array)
            {
                writer.WriteStartArray();
                foreach (var item in node.EnumerateArray()) Write(item, depth + 1);
                writer.WriteEndArray();
            }
            else node.WriteTo(writer);
        }
        Write(p, 0);
        writer.Flush();
        return Convert.ToHexString(SHA256.HashData(buffer.ToArray()));
    }

    internal static string[] ValidateOpen(JsonElement p)
    {
        p.Id("openRequestId");
        Protocol.Route(p);
        string? ime = p.Text("inputMethod");
        if ((p.Int("idleSeconds") ?? 900) is < 30 or > 86400 ||
            (p.Int("timeoutSeconds") ?? 60) is < 5 or > 180 ||
            p.Text("defaultTransport") is not (null or "rdp" or "sendInput") ||
            (ime != null && string.IsNullOrWhiteSpace(ime)))
            throw new ArgumentException("Invalid idleSeconds, timeoutSeconds, defaultTransport or inputMethod.");
        if (!p.TryGetProperty("allowedExecutables", out var list)) return [];
        if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
            throw new ArgumentException("Provide a non-empty array of full EXE paths, or omit allowedExecutables.");
        return list.EnumerateArray().Select(x => Executable(x.GetString())).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
    internal static string Executable(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !Path.IsPathFullyQualified(value) || !value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("A full executable path is required.");
        return Path.GetFullPath(value);
    }
}
