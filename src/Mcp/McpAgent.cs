using System.Text.Json;

namespace AlongDesk;

// One transport identity per stdio process, never an implicit "last used" task.
internal sealed class McpAgent(uint hostSessionId, string defaultTransport, string[] allowed,
    Func<uint, string, JsonElement, string?, CancellationToken, Task<JsonElement>>? gateway = null) : IAsyncDisposable
{
    private readonly Func<uint, string, JsonElement, string?, CancellationToken, Task<JsonElement>> _gateway =
        gateway ?? ComputerGateway.CallAsync;
    private readonly string _connectionId = Guid.NewGuid().ToString("N");
    private bool _openAttempted;

    private Task<JsonElement> CallAsync(string method, JsonElement parameters, CancellationToken cancellation) =>
        _gateway(hostSessionId, method, parameters, _connectionId, cancellation);

    public async Task<McpToolResponse> InvokeAsync(McpTool tool, JsonElement args, CancellationToken cancellation)
    {
        if (tool.Method.StartsWith("recording.", StringComparison.Ordinal))
            return new(await new PipeClient(hostSessionId).CallAsync(tool.Method, args, cancellation).ConfigureAwait(false));
        if (tool.Method == "computer.open")
        {
            args = OpenArguments(args);
            _openAttempted = true;
        }
        if (tool.Method == "computer.control" && args.GetProperty("action").ValueEquals("cancel") &&
            !args.TryGetProperty("operationId", out _))
            throw new ArgumentException("cancel requires operationId.");

        JsonElement result;
        try
        {
            result = await CallAsync(tool.Method, args, cancellation).ConfigureAwait(false);
        }
        catch (Exception) when (tool.Method == "computer.act" && cancellation.IsCancellationRequested)
        {
            // Closing a pipe does not undo an input. Cancel only the corresponding Host operation.
            using CancellationTokenSource limit = new(TimeSpan.FromSeconds(5));
            try
            {
                await CallAsync("computer.control", JsonSerializer.SerializeToElement(new
                {
                    computerId = args.GetProperty("computerId"), operationId = args.GetProperty("operationId"), action = "cancel"
                }), limit.Token).ConfigureAwait(false);
            }
            catch (Exception e) { Console.Error.WriteLine($"computer.control cancel unconfirmed ({Protocol.ErrorCode(e)}). Query the original operationId."); }
            throw;
        }
        return AttachImages(result, args.Text("computerId"), args.Text("probe") is "image" or "host_image");
    }

    private JsonElement OpenArguments(JsonElement args)
    {
        string[] requested = ComputerProtocol.ValidateOpen(args);
        Dictionary<string, JsonElement> fields = args.EnumerateObject().ToDictionary(x => x.Name, x => x.Value);
        fields.TryAdd("defaultTransport", JsonSerializer.SerializeToElement(defaultTransport));
        if (allowed.Length > 0 && requested.Except(allowed, StringComparer.OrdinalIgnoreCase).Any())
            throw new ApiException("app_not_allowed", "Requested applications exceed the --allow-exe scope.");
        if (allowed.Length > 0 || requested.Length > 0)
            fields["allowedExecutables"] = JsonSerializer.SerializeToElement(requested.Length > 0 ? requested : allowed);
        return JsonSerializer.SerializeToElement(fields);
    }

    internal static McpToolResponse AttachImages(JsonElement result, string? computerId, bool probe = false)
    {
        JsonElement observation = result.TryGetProperty("after", out var after) && after.ValueKind == JsonValueKind.Object
            ? after : result;
        if (!observation.TryGetProperty("image", out JsonElement image) || image.ValueKind != JsonValueKind.Object)
            return new(result);
        byte[]? primary = null;
        List<byte[]> references = [];
        byte[] Read(JsonElement metadata)
        {
            string? folder = Path.GetFileName(Path.GetDirectoryName(metadata.Text("path")));
            if (!probe && (computerId is null || !string.Equals(computerId, folder, StringComparison.OrdinalIgnoreCase)))
                throw new ApiException("invalid_capture", "Image is outside the requested computer context.");
            return ComputerFiles.ReadImage(metadata);
        }
        try
        {
            primary = Read(image);
            if (observation.TryGetProperty("annotatedImage", out var annotated) && annotated.ValueKind == JsonValueKind.Object)
                references.Add(Read(annotated));
            if (observation.TryGetProperty("keyframes", out var frames) && frames.ValueKind == JsonValueKind.Object &&
                frames.TryGetProperty("comparison", out var comparison) && comparison.ValueKind == JsonValueKind.Object)
                references.Add(Read(comparison));
            return new(result, primary, references);
        }
        catch (Exception error)
        {
            // Keep any action receipt and identify a delivery failure separately.
            Dictionary<string, JsonElement> receipt = result.Deserialize<Dictionary<string, JsonElement>>()!;
            receipt["attachmentError"] = JsonSerializer.SerializeToElement(new
            {
                code = Protocol.ErrorCode(error), primaryDelivered = primary is not null,
                next = "Observe again if the primary image is missing. Do not repeat an earlier action."
            });
            return new(receipt, primary, references);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_openAttempted) return;
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(10));
        try
        {
            // Only EOF cleanup may omit computerId. Host verifies both connection and process.
            JsonElement result = await CallAsync("computer.close", JsonSerializer.SerializeToElement(new { }), limit.Token).ConfigureAwait(false);
            if (result.TryGetProperty("inputReleased", out var released) && released.ValueKind == JsonValueKind.False)
                Console.Error.WriteLine("computer.close input release unconfirmed.");
        }
        catch (Exception error) { Console.Error.WriteLine($"computer.close unconfirmed ({Protocol.ErrorCode(error)})."); }
    }
}
