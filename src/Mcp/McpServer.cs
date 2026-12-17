using System.Collections.Concurrent;
using System.Text.Json;

namespace AlongDesk;

internal sealed class McpServer(McpTool[] tools, Func<McpTool, JsonElement, CancellationToken, Task<McpToolResponse>> invoke)
{
    private const string Version = "io.modelcontextprotocol/protocolVersion";
    private const string CapabilitiesKey = "io.modelcontextprotocol/clientCapabilities";
    private const string ClientInfo = "io.modelcontextprotocol/clientInfo";
    private static readonly JsonElement Empty = JsonSerializer.SerializeToElement(new { });
    private static readonly object ServerInfo = new { name = "alongdesk", version = Capabilities.AssemblyVersion };
    private static readonly object ServerCapabilities = new { tools = new { listChanged = false } };
    private static readonly object Meta = new Dictionary<string, object> { ["io.modelcontextprotocol/serverInfo"] = ServerInfo };
    private readonly SemaphoreSlim _output = new(1);
    private readonly ConcurrentDictionary<string, Pending> _requests = new();
    private readonly string _instructions = McpTools.Instructions(tools);
    private bool _initialized, _initializing;

    private sealed class Pending : IDisposable
    {
        private readonly CancellationTokenSource _limit = new(TimeSpan.FromSeconds(185));
        public CancellationToken Token => _limit.Token;
        public volatile bool SuppressReply;

        public void Cancel(bool suppressReply)
        {
            if (suppressReply) SuppressReply = true;
            try { _limit.Cancel(); }
            catch (ObjectDisposedException) { } // Response already completed.
        }

        public void Dispose() => _limit.Dispose();
    }

    private static string? RequestKey(JsonElement id) => id.ValueKind switch
    {
        JsonValueKind.String => "s:" + id.GetString(),
        JsonValueKind.Number when id.TryGetInt64(out long n) => "i:" + n,
        _ => null
    };

    public async Task RunAsync()
    {
        List<Task> pending = [];
        try
        {
            while (await Console.In.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                JsonElement message;
                try
                {
                    if (line.Length > Protocol.MaxLineCharacters) throw new JsonException("Request exceeds the message limit.");
                    message = JsonSerializer.Deserialize<JsonElement>(line);
                }
                catch (JsonException error) { await ErrorAsync(null, -32700, error.Message).ConfigureAwait(false); continue; }
                if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("jsonrpc", out var version) ||
                    version.ValueKind != JsonValueKind.String || !version.ValueEquals("2.0") ||
                    !message.TryGetProperty("method", out var methodValue) || methodValue.ValueKind != JsonValueKind.String)
                { await ErrorAsync(null, -32600, "Expected a JSON-RPC 2.0 request.").ConfigureAwait(false); continue; }

                string method = methodValue.GetString()!;
                JsonElement parameters = message.TryGetProperty("params", out var p) ? p : Empty;
                if (!message.TryGetProperty("id", out JsonElement id))
                {
                    if (method == "notifications/initialized" && _initializing) _initialized = true;
                    if (method == "notifications/cancelled" && parameters.ValueKind == JsonValueKind.Object &&
                        parameters.TryGetProperty("requestId", out var cancel) && RequestKey(cancel) is { } cancelKey &&
                        _requests.TryGetValue(cancelKey, out var request))
                        request.Cancel(suppressReply: true);
                    continue;
                }
                if (RequestKey(id) is not { } key)
                { await ErrorAsync(null, -32600, "Expected an integer or string request id.").ConfigureAwait(false); continue; }
                if (_requests.ContainsKey(key))
                { await ErrorAsync(id, -32600, "Request id in use.").ConfigureAwait(false); continue; }
                if (parameters.ValueKind != JsonValueKind.Object)
                { await ErrorAsync(id, -32602, "Expected an object for params.").ConfigureAwait(false); continue; }

                // A modern request is self-contained, including when a legacy client also initialized.
                JsonElement meta = parameters.TryGetProperty("_meta", out var m) ? m : Empty;
                if (meta.ValueKind != JsonValueKind.Object)
                { await ErrorAsync(id, -32602, "Expected an object for _meta.").ConfigureAwait(false); continue; }
                bool modern = meta.TryGetProperty(Version, out var requested) || meta.TryGetProperty(CapabilitiesKey, out _) ||
                    meta.TryGetProperty(ClientInfo, out _) || method == "server/discover";
                if (modern)
                {
                    if (requested.ValueKind != JsonValueKind.String || !meta.TryGetProperty(CapabilitiesKey, out var capabilities) ||
                        capabilities.ValueKind != JsonValueKind.Object ||
                        meta.TryGetProperty(ClientInfo, out var info) && (info.ValueKind != JsonValueKind.Object ||
                            !info.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String ||
                            !info.TryGetProperty("version", out var clientVersion) || clientVersion.ValueKind != JsonValueKind.String))
                    { await ErrorAsync(id, -32602, $"Required metadata: {Version} and {CapabilitiesKey}. Optional clientInfo requires name and version.").ConfigureAwait(false); continue; }
                    if (!requested.ValueEquals(ComputerTools.ModernProtocol))
                    {
                        await WriteAsync(new { jsonrpc = "2.0", id, error = new
                        {
                            code = -32022, message = "Unsupported protocol version",
                            data = new { supported = ComputerTools.ProtocolVersions, requested }
                        }}).ConfigureAwait(false);
                        continue;
                    }
                }
                else if (method == "initialize")
                {
                    if (_initializing || !parameters.TryGetProperty("protocolVersion", out var protocolVersion) ||
                        protocolVersion.ValueKind != JsonValueKind.String)
                    { await ErrorAsync(id, -32602, "Missing protocolVersion or duplicate initialize.").ConfigureAwait(false); continue; }
                    _initializing = true;
                    await ResultAsync(id, new
                    {
                        protocolVersion = ComputerTools.LegacyProtocol, capabilities = ServerCapabilities,
                        serverInfo = ServerInfo, instructions = _instructions
                    }).ConfigureAwait(false);
                    continue;
                }
                else if (!_initialized && method != "ping")
                {
                    await ErrorAsync(id, _initializing ? -32600 : -32602,
                        "Use per-request protocol metadata or complete initialize and notifications/initialized.").ConfigureAwait(false);
                    continue;
                }

                if (method == "server/discover")
                {
                    await ResultAsync(id, new
                    {
                        resultType = "complete", _meta = Meta, supportedVersions = ComputerTools.ProtocolVersions,
                        capabilities = ServerCapabilities, instructions = _instructions, ttlMs = 0, cacheScope = "private"
                    }).ConfigureAwait(false);
                    continue;
                }
                if (method == "ping")
                {
                    await ResultAsync(id, modern ? new { resultType = "complete", _meta = Meta } : new { }).ConfigureAwait(false);
                    continue;
                }
                if (method == "tools/list")
                {
                    var catalog = tools.Select(t => new { name = t.Name, description = t.Description, inputSchema = t.InputSchema, annotations = t.Annotations });
                    await ResultAsync(id, modern
                        ? new { resultType = "complete", _meta = Meta, tools = catalog, ttlMs = 0, cacheScope = "private" }
                        : new { tools = catalog }).ConfigureAwait(false);
                    continue;
                }
                if (method != "tools/call")
                { await ErrorAsync(id, -32601, $"Unknown method: {method}").ConfigureAwait(false); continue; }
                if (!parameters.TryGetProperty("name", out var nameProp) || nameProp.ValueKind != JsonValueKind.String ||
                    tools.FirstOrDefault(t => nameProp.ValueEquals(t.Name)) is not { } tool)
                { await ErrorAsync(id, -32602, "Missing or unknown tool name.").ConfigureAwait(false); continue; }
                JsonElement arguments = parameters.TryGetProperty("arguments", out var a) ? a : Empty;
                if (arguments.ValueKind != JsonValueKind.Object)
                { await ErrorAsync(id, -32602, "Expected an object for arguments.").ConfigureAwait(false); continue; }

                Pending operation = new();
                _requests[key] = operation; // Only this reader inserts entries.
                pending.RemoveAll(task => task.IsCompletedSuccessfully);
                pending.Add(RespondAsync(key, id, modern, tool, arguments, operation));
            }
        }
        finally
        {
            foreach (Pending request in _requests.Values) request.Cancel(suppressReply: false);
            await Task.WhenAll(pending).ConfigureAwait(false);
        }
    }

    private async Task RespondAsync(string key, JsonElement id, bool modern, McpTool tool, JsonElement arguments, Pending operation)
    {
        try
        {
            List<object> content = [];
            bool isError = false;
            void Text(object value) => content.Add(new { type = "text", text = JsonSerializer.Serialize(value, Protocol.Json) });
            void Png(byte[] image) => content.Add(new { type = "image", mimeType = "image/png", data = Convert.ToBase64String(image) });
            try
            {
                tool.Validate(arguments);
                McpToolResponse res = await invoke(tool, arguments, operation.Token).ConfigureAwait(false);
                Text(res.Result);
                if (res.Image is not null) Png(res.Image);
                if (res.ReferenceImages is not null) foreach (var reference in res.ReferenceImages) Png(reference);
            }
            catch (Exception error)
            {
                isError = true;
                Text(Protocol.Failure("", error).Error!);
            }
            object result = modern ? new { resultType = "complete", _meta = Meta, content, isError } : new { content, isError };
            await WriteAsync(new { jsonrpc = "2.0", id, result }, operation).ConfigureAwait(false);
        }
        finally
        {
            _requests.TryRemove(key, out _);
            operation.Dispose();
        }
    }

    private Task ResultAsync(object id, object result) => WriteAsync(new { jsonrpc = "2.0", id, result });
    private Task ErrorAsync(object? id, int code, string message) => WriteAsync(new { jsonrpc = "2.0", id, error = new { code, message } });

    private async Task WriteAsync(object message, Pending? operation = null)
    {
        await _output.WaitAsync().ConfigureAwait(false);
        try
        {
            if (operation?.SuppressReply == true) return;
            await Console.Out.WriteLineAsync(JsonSerializer.Serialize(message, Protocol.Json)).ConfigureAwait(false);
            await Console.Out.FlushAsync().ConfigureAwait(false);
        }
        finally { _output.Release(); }
    }
}
