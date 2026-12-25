using System.Text.Json;
using static AlongDesk.ComputerProtocol;

namespace AlongDesk;

internal static class ComputerGateway
{
    public static async Task<JsonElement> CallAsync(uint hostSessionId, string method, JsonElement parameters,
        string? connectionId, CancellationToken cancellation)
    {
        if (parameters.ValueKind != JsonValueKind.Object) throw new ArgumentException("Expected object parameters.");
        Digest(parameters);
        var args = parameters.EnumerateObject().ToDictionary(x => x.Name, x => x.Value);
        string? exportPath = null;
        if (connectionId == null && args.Remove("exportPath", out var destination))
        {
            exportPath = destination.GetString();
            if (string.IsNullOrWhiteSpace(exportPath) || !exportPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                !(method == "computer.observe" || (method is "computer.status" or "computer.describe" && args.ContainsKey("probe"))))
                throw new ArgumentException("Use exportPath with an image observation or probe.");
            exportPath = Path.GetFullPath(exportPath);
        }
        var p = Json(args);
        if (method is "computer.describe" or "computer.status" && p.Text("probe") == "image")
            return Export(ComputerProbe.Run(p), exportPath);
        if (method == "computer.describe")
        {
            p.Only("method");
            string? filter = p.Text("method");
            var tools = ComputerTools.Catalog.Where(t => filter == null || t.Method == filter).ToArray();
            if (tools.Length == 0) throw new ArgumentException("Unknown computer method.");
            return Json(new
            {
                version = Capabilities.AssemblyVersion, computerFeatures = ComputerProtocol.AllFeatures, protocolVersion = Protocol.Version, computerProtocol = ComputerProtocol.Version, hostSessionId,
                diagnostics = new { version = 1, check = "diagnostic.check", repair = "diagnostic.repair", restore = "diagnostic.restore",
                    audioReset = "audioPlugin.reset", audioUninstall = "audioPlugin.uninstall", audioVerify = true,
                    localOnly = true, confirmationRequired = true, includeRuntime = true,
                    routes = new[] { "rdp", "full" }, languages = new[] { "zh-CN", "en" },
                    repairActions = new[] { "TermService", "SessionEnv", "UmRdpService", "serviceDll", "enableChild",
                        "activeX", "hosts", "classic", "startupRestore", "passwordless", "retryNative", "retryRdp" },
                    restoreSignIn = new { action = "passwordless", confirm = false }, errorFields = new[] { "diagnosticCode", "diagnosticStage" } },
                cli = Environment.ProcessPath, host = InteractiveDesktopLauncher.ResolveCompanionExecutable("AlongDesk.exe", "Host"),
                mcp = new { name = "alongdesk", transport = "stdio",
                    command = InteractiveDesktopLauncher.ResolveCompanionExecutable("alongdesk-mcp.exe", "Mcp"),
                    args = new[] { "--toolset", "agent" }, protocols = ComputerTools.ProtocolVersions },
                requirements = new[] { "same Windows account and main session", "CLI with JSON stdin", "image viewer for visual input only" },
                methods = tools, examples = new { open = new { openRequestId = "<unique-id>" },
                    windows = new { computerId = "<computerId>", scope = "windows" }, probe = new { probe = "image" } },
                recovery = new { busy = "Do not stop another owner.", timeout = "Look up openRequestId or operationId with computer.status.",
                    stale_observation = "Observe again, then use a fresh operationId.", version_mismatch = "Use a matching bundle." }
            });
        }
        var schema = ComputerTools.Catalog.FirstOrDefault(t => t.Method == method) ?? throw new ArgumentException("Unknown computer method.");
        p.Only(schema.InputSchema.GetProperty("properties").EnumerateObject().Select(x => x.Name).ToArray());
        PipeClient pipe = new(hostSessionId);
        if (method == "computer.open" || method == "computer.status" && args.Count == 0)
        {
            bool opening = method == "computer.open";
            if (opening) ValidateOpen(p);
            bool unrestricted = opening && p.Field("allowedExecutables") == null;
            JsonElement? state = null;
            try { state = await InspectAsync(pipe, unrestricted, cancellation); }
            catch (ApiException e) when (e.Code == "host_not_running")
            {
                if (!opening) return Json(new { state = "host_not_running", ready = false, computerProtocol = ComputerProtocol.Version });
            }
            if (opening)
            {
                string? route = Protocol.Route(p);
                if (state is { } prior)
                {
                    RequireDesktop(prior);
                    if (prior.Flag("ready")) Protocol.RequireRoute(route, prior.Text("sessionRoute"));
                    if (!prior.Flag("ready") && prior.Field("worker")?.Field("worker") != null)
                        throw new ApiException("busy", "A worker is already registered. No reconnect attempted.");
                }
                if (state is not { } active || !active.Flag("ready"))
                {
                    if (hostSessionId != ProcessIdentity.Current().SessionId)
                        throw new ApiException("access_denied", "Connect from the main Windows session.");
                    using var setup = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                    setup.CancelAfter(TimeSpan.FromSeconds(p.Field("timeoutSeconds")?.GetInt32() ?? 60));
                    // Check the running Host's capabilities before asking it to connect.
                    if (state == null)
                    {
                        await InteractiveDesktopLauncher.EnsureHostAsync(hostSessionId, Json(new
                        {
                            route, viewOnly = true, timeoutSeconds = p.Field("timeoutSeconds")?.GetInt32() ?? 60
                        }), setup.Token);
                        var started = await InspectAsync(pipe, unrestricted, setup.Token);
                        RequireDesktop(started);
                        if (!started.Flag("ready") && started.Field("worker")?.Field("worker") != null)
                            throw new ApiException("busy", "A worker is already registered.");
                    }
                    await InteractiveDesktopLauncher.EnsureHostAsync(hostSessionId, Json(new
                    {
                        route, connect = true, waitReady = true, timeoutSeconds = p.Field("timeoutSeconds")?.GetInt32() ?? 60
                    }), setup.Token);
                    state = await InspectAsync(pipe, unrestricted, setup.Token);
                }
                var session = state.Value;
                RequireDesktop(session);
                Protocol.RequireRoute(route, session.Text("sessionRoute"));
                if (session.Field("sessionGeneration") is { } generation) args["_generation"] = generation;
                if (!session.Flag("connected") || !session.Flag("ready") || session.Field("childSessionId") == null)
                    throw new ApiException("not_ready", "Check AlongDesk connection and sign-in on the main desktop.");
                args["_instance"] = Json(session.Id("instanceId"));
                args["_child"] = session.GetProperty("childSessionId");
            }
        }
        if (connectionId != null) args["_connection"] = Json(connectionId);
        return Export(await pipe.CallAsync(method, args, cancellation), exportPath, method == "computer.observe");
    }

    private static async Task<JsonElement> InspectAsync(PipeClient pipe, bool unrestricted, CancellationToken cancellation)
    {
        JsonElement capabilities = await pipe.CallAsync("host.capabilities", new { }, cancellation);
        if (capabilities.Field("computerProtocol")?.GetInt32() != ComputerProtocol.Version)
            throw new ApiException("version_mismatch", "Host lacks this computer protocol. Existing clients are unaffected. Update after they finish.");
        if (unrestricted && capabilities.Field("allowUnrestrictedWorker")?.ValueKind == JsonValueKind.False)
            throw new ApiException("app_not_allowed", "Provide allowedExecutables with the target EXE paths. Host policy requires a scoped Worker.");
        return capabilities.GetProperty("session");
    }

    private static void RequireDesktop(JsonElement status)
    {
        if (!status.Flag("hostDesktopInteractive") || !string.Equals(status.Text("hostDesktop"), "Default", StringComparison.OrdinalIgnoreCase))
            throw new ApiException("not_ready", $"Host is on {status.Text("hostDesktop")}. Start AlongDesk on the interactive Default desktop after current work finishes.");
    }

    internal static JsonElement Export(JsonElement result, string? destination, bool observation = false)
    {
        if (destination == null) return result;
        var fields = result.EnumerateObject().ToDictionary(x => x.Name, x => x.Value);
        try
        {
            if (result.Field("image") is not { } image) throw new ApiException("invalid_capture", "Request mode=image or both for exportPath.");
            ComputerFiles.ReplaceFile(destination, ComputerFiles.ReadImage(image));
            fields["exportPath"] = Json(destination);
        }
        catch (Exception ex) when (observation && ex is (ApiException or IOException or UnauthorizedAccessException))
        {
            fields["exportPath"] = JsonSerializer.SerializeToElement<object?>(null);
            fields["exportError"] = Json(new { code = Protocol.ErrorCode(ex), message = ex.Message });
        }
        return Json(fields);
    }
}
