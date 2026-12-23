using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AlongDesk;
using static AlongDesk.ComputerProtocol;

internal static class ComputerCliSmoke
{
    private static void Require(bool value, string context)
    {
        if (!value) throw new Exception(context);
    }

    public static async Task RunAsync(string root, string temporary)
    {
        string exe = SmokePaths.Built(root, "Cli", "alongdeskctl");
        using MockHost mock = new();
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(60));
        ComputerSessions sessions = new(mock.HostId, mock.InstanceId, Environment.ProcessPath!, _ => Task.FromResult(true), currentLogin: () => mock.Login);
        mock.ComputerEndpoint = sessions.DispatchAsync;
        int clicks = 0, toggles = 0;
        var bounds = new { x = 0, y = 0, width = 1, height = 1 };
        const string windowId = "window-of-fixture";
        var window = new { windowId, title = "中文窗口", bounds, clientBounds = bounds, processId = 15, dpi = 120, foreground = true, minimized = false };
        mock.WorkerHandler = (method, p) =>
        {
            switch (method)
            {
                case "window.get": return window;
                case "window.select": mock.SelectedWindowId = p.Id("windowId"); return window;
                case "window.list": return new { windows = new[] { window }, truncated = false };
                case "element.check": return new ElementCheckResult(toggles % 2 == 1, true, 1, "ok");
                case "element.find": return new ElementInfo
                {
                    ElementId = "toggle", AutomationId = "preview", ControlType = 50002, Enabled = true, WindowId = windowId,
                    SupportedPatterns = ["Toggle"], ToggleState = toggles % 2 == 1 ? "on" : "off", Bounds = new(0, 0, 1, 1)
                };
                case "element.toggle":
                    toggles++;
                    return new { performed = true };
                case "input.click":
                    Require(p.Text("captureId") == "test-capture" && p.GetProperty("x").GetInt32() == 0, "Invalid private coordinates.");
                    clicks++;
                    return new { inserted = true };
                default: throw new ApiException("unknown_method", method);
            }
        };
        Task server = mock.RunAsync();
        async Task<JsonElement> Cli(string method, object p, bool ok = true)
        {
            ProcessStartInfo info = new(exe)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false), RedirectStandardInput = true, StandardOutputEncoding = Encoding.UTF8,
                WorkingDirectory = temporary, ArgumentList = { "--host-session", mock.HostId.ToString(), "computer." + method, "--stdin" }
            };
            using Process child = Process.Start(info)!;
            await child.StandardInput.WriteAsync(Json(p).GetRawText());
            child.StandardInput.Close();
            string line = await child.StandardOutput.ReadToEndAsync(limit.Token);
            await child.WaitForExitAsync(limit.Token);
            Require(child.ExitCode == (ok ? 0 : 1), $"{method} {line} {await child.StandardError.ReadToEndAsync()}");
            return JsonSerializer.Deserialize<JsonElement>(line).GetProperty(ok ? "result" : "error").Clone();
        }

        try
        {
            var description = await Cli("describe", new { });
            Require(description.GetProperty("computerFeatures").Deserialize<string[]>()!.SequenceEqual(AllFeatures), "CLI capabilities");
            Require(description.GetProperty("methods").GetArrayLength() == 6 && description.GetProperty("computerProtocol").GetInt32() == 1,
                "CLI discovery is incomplete.");
            Require(File.Exists(description.GetProperty("mcp").Text("command")), "Incorrect MCP launch descriptor.");
            string exportPath = Path.Combine(temporary, "图形.png");
            var probe = await Cli("describe", new { probe = "image", exportPath });
            Require(File.ReadAllBytes(exportPath).SequenceEqual(ComputerFiles.ReadImage(probe.GetProperty("image"))), "Export mismatch.");
            File.WriteAllBytes(exportPath, [0]);
            var again = await Cli("describe", new { probe = "image", exportPath });
            Require(File.ReadAllBytes(exportPath).SequenceEqual(ComputerFiles.ReadImage(again.GetProperty("image"))), "Replacement mismatch.");
            string directory = Directory.CreateDirectory(Path.Combine(temporary, "directory.png")).FullName;
            await Cli("describe", new { probe = "image", exportPath = directory }, false);
            var hostProbe = await Cli("status", new { probe = "host_image", exportPath });
            var metadata = hostProbe.GetProperty("image");
            var exported = File.ReadAllBytes(exportPath);
            Require(mock.HostProbes == 1 && exported.SequenceEqual(ComputerFiles.ReadImage(metadata)) &&
                metadata.Text("mimeType") == "image/png" && metadata.Int("bytes") == exported.Length, "Host probe delivery");
            var (code, x, y) = ComputerObservationSmoke.DecodeProbe(metadata);
            var answered = await Cli("status", new { probe = "host_image", probeId = hostProbe.Id("probeId"),
                answer = new { code, x = x / 480.0, y = y / 240.0 } });
            Require(answered.Flag("passed") && mock.HostProbes == 2 && mock.Launches == 0, "Host probe verification");
            var lost = ComputerGateway.Export(Json(new { observationId = "kept", image = metadata }), exportPath, observation: true);
            Require(lost.Id("observationId") == "kept" && lost.GetProperty("exportPath").ValueKind == JsonValueKind.Null &&
                lost.GetProperty("exportError").Text("code") == "attachment_expired", "Lost observation on failed read");
            await Cli("open", new { openRequestId = "bad", allowedExecutables = Array.Empty<string>() }, false);
            var declined = new { openRequestId = "no-mutation" };
            mock.ComputerVersion = 0;
            Require((await Cli("open", declined, false)).Text("code") == "version_mismatch", "Incompatible Host accepted.");
            mock.ComputerVersion = ComputerProtocol.Version;
            mock.IsolatedDesktop = true;
            Require((await Cli("open", declined, false)).Text("code") == "not_ready", "Wrong desktop accepted.");
            mock.IsolatedDesktop = false;
            mock.RequireAllowList = true;
            Require((await Cli("open", declined, false)).Text("code") == "app_not_allowed", "Unscoped Worker accepted.");
            mock.RequireAllowList = false;
            Require(!(await Cli("status", new { })).Flag("occupied") && mock.Launches == 0, "Discovery allocated a Worker.");
            mock.Route = "full";
            Require((await Cli("open", new { openRequestId = "different", route = "rdp" }, false)).Text("code") == "session_route_busy" &&
                mock.Launches == 0, "Gateway ignored the requested route.");
            var started = await Cli("open", new { openRequestId = "cli-test", route = "full" });
            Require(started.Text("sessionRoute") == "full", "CLI lost the route.");
            Require(started.Text("state") == "ready", started.ToString());
            string computerId = started.Id("computerId");
            Require((await Cli("status", new { openRequestId = "cli-test" })).Id("computerId") == computerId, "Wrong open receipt.");
            var list = await Cli("observe", new { computerId, scope = "windows", titleContains = "中文" });
            Require(list.GetProperty("windows")[0].Text("title") == window.title, "UTF-8 selection");
            var selector = new { automationId = "preview" };
            var select = await Cli("act", new { computerId, operationId = "select", method = "window.select", @params = new { windowId },
                after = new { mode = "tree", selector } });
            var tree = select.GetProperty("after");
            var action = new { computerId, operationId = "toggle", method = "element.toggle", @params = new { elementId = "toggle" },
                observationId = tree.Id("observationId"), expect = new { toggleState = "off" },
                after = new { mode = "tree", selector, check = new { toggleState = "on" }, requireChange = true } };
            var toggle = await Cli("act", action);
            Require(toggle.Text("verification") == "matched" && toggles == 1, toggle.ToString());
            Require(JsonElement.DeepEquals(toggle, await Cli("act", action)) && toggles == 1, "Duplicate action executed twice.");
            var image = await Cli("observe", new { computerId, mode = "image", exportPath = directory });
            Require(image.GetProperty("exportPath").ValueKind == JsonValueKind.Null && image.Field("exportError") != null, "Lost observation on failed write");
            Require(ComputerFiles.ReadImage(image.GetProperty("image")).SequenceEqual(MockHost.Png), "Image delivery failed.");
            var click = new { computerId, operationId = "visual", method = "input.click", observationId = image.Id("observationId"), @params = new { x = 0, y = 0 } };
            Require((await Cli("act", click)).Text("dispatch") == "dispatched" && clicks == 1, "Missing visual click.");
            Require((await Cli("status", new { computerId, operationId = "visual" })).GetProperty("receipt").Text("dispatch") == "dispatched",
                "Receipt was not retained.");
            var done = await Cli("close", new { computerId });
            Require(done.Flag("stopped") && done.Flag("inputReleased") && mock.Launches == 1 && mock.Stops == 1, done.ToString());
            Require(!File.Exists(image.GetProperty("image").Text("path")), "Task attachment was not cleaned.");

            // A persistent downstream Bridge must continue serving after a competing short-lifetime open.
            using var bridge = Process.Start(new ProcessStartInfo(exe)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardInput = true,
                StandardInputEncoding = new UTF8Encoding(false), WorkingDirectory = temporary,
                ArgumentList = { "worker.bridge", "--host-session", mock.HostId.ToString(), "--allow-any-exe" }
            })!;
            async Task<JsonElement> Bridge(string method)
            {
                string id = Guid.NewGuid().ToString("N");
                await bridge.StandardInput.WriteLineAsync(Json(new { id, method, @params = new { } }).GetRawText());
                var response = JsonSerializer.Deserialize<JsonElement>((await bridge.StandardOutput.ReadLineAsync(limit.Token))!);
                Require(response.Flag("ok") && response.Id("id") == id, response.ToString());
                return response.GetProperty("result");
            }
            try
            {
                await Bridge("worker.start");
                Require(!mock.LastLaunchManaged, "The existing Bridge was switched to managed input.");
                var conflict = await Cli("open", new { openRequestId = "respect-other-project" });
                Require(conflict.Field("error")?.Text("code") == "busy" && mock.Stops == 1 && mock.Launches == 2, conflict.ToString());
                var stillOpen = await Bridge("window.list");
                Require(stillOpen.GetProperty("windows")[0].Text("windowId") == windowId, "Bridge ownership lost.");
                Require((await Bridge("worker.stop")).Flag("stopped"), "Bridge shutdown failed.");
            }
            finally { bridge.StandardInput.Close(); await bridge.WaitForExitAsync(limit.Token); }
            Require(bridge.ExitCode == 0 && mock.Stops == 2, "Unexpected Bridge lifecycle.");
        }
        finally
        {
            if (sessions.CloseCurrent() is { } close) await close;
            mock.Dispose();
            await server;
        }
    }
}
