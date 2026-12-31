using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AlongDesk;

internal sealed record ApiRequest(string Id, string Method, JsonElement Params)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public int PeerProcessId { get; init; }
}
internal sealed record ApiError(string Code, string Message)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DiagnosticCode { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DiagnosticStage { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Dispatch { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Details { get; init; }
}
internal sealed record ApiResponse(string Id, bool Ok, object? Result, ApiError? Error);
public sealed class ApiException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
    internal string? Dispatch { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Details { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DiagnosticCode { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DiagnosticStage { get; init; }
    internal static ApiException Read(JsonElement error)
    {
        var value = error.Deserialize<ApiError>(Protocol.Json) ?? throw new InvalidDataException();
        return new(value.Code, value.Message) { Dispatch = value.Dispatch, Details = value.Details,
            DiagnosticCode = value.DiagnosticCode, DiagnosticStage = value.DiagnosticStage };
    }
}

internal static class Protocol
{
    // Isolate mock image and profile files when testing with a read-only user profile.
    internal static string LocalData =>
#if ALONGDESK_SMOKE
        Environment.GetEnvironmentVariable("ALONGDESK_SMOKE_DIRECTORY") ?? throw new InvalidOperationException("Missing fixture directory.");
#else
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
#endif

    // A cold Windows Task Scheduler launch can take most of the former 25-second window.
    public const int LaunchTimeoutSeconds = 55;
    public const int LaunchRpcTimeoutSeconds = 60;
    internal static string? Route(JsonElement p)
    {
        if (!p.TryGetProperty("route", out var field) || field.ValueKind == JsonValueKind.Null) return null;
        if (field.ValueKind != JsonValueKind.String || field.GetString() is not ("rdp" or "full"))
            throw new ArgumentException("route must be rdp or full.");
        return field.GetString();
    }

    internal static void RequireRoute(string? route, string? actual)
    {
        if (route != null && route != (actual ?? "rdp"))
            throw new ApiException("session_route_busy", "End the current desktop before switching routes.");
    }

    public const string Version = "0.9";
    public const string WorkerChannelPrefix = "alongdesk-";
    public const int MaxLineCharacters = 262144;
    public const int MaxDirectPipeCharacters = 36 * 1024 * 1024;
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string PipeName(uint hostSessionId)
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return $"AlongDesk-{identity.User!.Value}-{hostSessionId}";
    }

    public static string WorkerPipeName(string workerId)
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return $"AlongDesk-Worker-{identity.User!.Value}-{workerId}";
    }

    public static async Task<string> ReadLineAsync(StreamReader reader, CancellationToken cancellation,
        int maxCharacters = MaxLineCharacters)
    {
        string? line = await reader.ReadLineAsync(cancellation).ConfigureAwait(false)
            ?? throw new EndOfStreamException("连接在完整 JSON 行到达前关闭。");
        if (line.Length > maxCharacters)
            throw new ApiException("message_too_large", $"单次请求或响应超过 {maxCharacters} 个字符。");
        return line;
    }

    public static string ErrorCode(Exception error) => error is ApiException api ? api.Code : error switch
        {
            JsonException or ArgumentException => "invalid_request",
            OperationCanceledException or TimeoutException => "timeout",
            UnauthorizedAccessException => "access_denied",
            _ => "operation_failed"
        };

    public static ApiResponse Failure(string id, Exception error) => new(id, false, null,
        new ApiError(ErrorCode(error), error.GetBaseException().Message)
        {
            Dispatch = (error as ApiException)?.Dispatch,
            Details = (error as ApiException)?.Details,
            DiagnosticCode = (error as ApiException)?.DiagnosticCode,
            DiagnosticStage = (error as ApiException)?.DiagnosticStage
        });
}
