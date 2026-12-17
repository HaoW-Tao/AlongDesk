using System.Text.Json;

namespace AlongDesk;

internal static class WorkerBridge
{
    public static async Task<int> RunAsync(uint hostSessionId, string[] extraArgs)
    {
        if (hostSessionId == 0)
            throw new ArgumentException("worker.bridge 需要交互主会话编号 (--host-session)。");
        string workerExe = InteractiveDesktopLauncher.ResolveCompanionExecutable(
            "alongdesk-worker.exe", "Worker", "net10.0-windows10.0.19041.0");
        bool allowAny = false;
        string defaultTransport = "sendInput";
        string? inputMethod = null;
        bool lockInputMethod = true;
        bool flightRecorder = false;
        List<string> allowed = [];
        for (int i = 0; i < extraArgs.Length; i++)
        {
            string Next() => ++i < extraArgs.Length ? extraArgs[i] : throw new ArgumentException("参数缺少值。");
            switch (extraArgs[i])
            {
                case "--worker": workerExe = Path.GetFullPath(Next()); break;
                case "--allow-exe": allowed.Add(Path.GetFullPath(Next())); break;
                case "--allow-any-exe": allowAny = true; break;
                case "--default-transport": defaultTransport = Next(); break;
                case "--input-method": inputMethod = Next(); break;
                case "--no-lock-input-method": lockInputMethod = false; break;
                case "--flight-recorder": flightRecorder = true; break;
                default: throw new ArgumentException($"worker.bridge 未知参数：{extraArgs[i]}");
            }
        }
        if (allowed.Count == 0 && !allowAny) allowAny = true;
        WorkerStartOptions startOptions = new()
        {
            AllowAnyExecutable = allowAny,
            DefaultTransport = defaultTransport,
            InputMethod = inputMethod,
            LockInputMethod = lockInputMethod,
            EnableFlightRecorder = flightRecorder
        };
        await using AlongDeskClient client = new(hostSessionId, workerExe, startOptions, allowed.ToArray());
        PipeClient hostPipe = new(hostSessionId);
        string? line;
        while ((line = await Console.In.ReadLineAsync().ConfigureAwait(false)) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            string id = "";
            ApiResponse response;
            try
            {
                ApiRequest request = JsonSerializer.Deserialize<ApiRequest>(line, Protocol.Json)
                    ?? throw new ArgumentException("请求为空。");
                id = request.Id;
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(request.Method) ||
                    request.Params.ValueKind != JsonValueKind.Object)
                    throw new ArgumentException("请求需要 id、method 和对象类型的 params。");
                JsonElement p = request.Params;
                object? result = await DispatchAsync(hostSessionId, client, hostPipe, request.Method, p).ConfigureAwait(false);
                response = new ApiResponse(id, true, result, null);
            }
            catch (Exception error)
            {
                response = Protocol.Failure(id, error);
            }
            await Console.Out.WriteLineAsync(JsonSerializer.Serialize(response, Protocol.Json)).ConfigureAwait(false);
            await Console.Out.FlushAsync().ConfigureAwait(false);
        }
        return 0;
    }

    private static async Task<object?> DispatchAsync(uint hostSessionId, AlongDeskClient client, PipeClient hostPipe,
        string method, JsonElement p)
    {
        if (method == "host.start")
            return await InteractiveDesktopLauncher.EnsureHostAsync(hostSessionId, p, CancellationToken.None).ConfigureAwait(false);
        if (method == "session.wait")
            return await hostPipe.WaitReadyAsync(p, CancellationToken.None).ConfigureAwait(false);
        if (method == "worker.start")
            return await client.StartWorkerAsync().ConfigureAwait(false);
        if (method == "worker.stop")
        {
            await client.StopWorkerAsync().ConfigureAwait(false);
            return new { stopped = true, applicationsPreserved = true };
        }
        if (Capabilities.WorkerMethods.Contains(method))
        {
            WorkerResult res = await client.CallWorkerAsync(method, p).ConfigureAwait(false);
            if (res.Image is not null && p.TryGetProperty("returnImageBase64", out JsonElement b) && b.GetBoolean())
            {
                Dictionary<string, JsonElement> merged = res.Result.Deserialize<Dictionary<string, JsonElement>>(Protocol.Json)!;
                merged["imageBase64"] = JsonSerializer.SerializeToElement(Convert.ToBase64String(res.Image), Protocol.Json);
                return merged;
            }
            return res.Result;
        }
        return await client.CallHostAsync(method, p).ConfigureAwait(false);
    }
}
