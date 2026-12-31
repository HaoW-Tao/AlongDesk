using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using AlongDesk;
using static AlongDesk.NativeDesktop;

// Explicit --focus-live only. The regular Smoke run never changes foreground.
internal static class FocusSmoke
{
    private static void Check(bool value, string reason)
    {
        if (!value) throw new Exception(reason);
    }

    internal static async Task LiveAsync()
    {
        string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string fixture = Path.Combine(AppContext.BaseDirectory, "Smoke.exe");
        string pipeName = "AlongDesk-Focus-" + Guid.NewGuid().ToString("N");
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(60));
        CancellationToken ct = limit.Token;
        await using AlongDeskClient client = new((uint)Process.GetCurrentProcess().SessionId,
            SmokePaths.Built(root, "Worker", "alongdesk-worker"), fixture);
        WorkerBinding worker = await client.StartWorkerAsync(ct);
        using var server = ProcessLaunchService.CreatePipe(pipeName);
        await client.LaunchProcessAsync(new(fixture)
        {
            Arguments = $"--focus-fixture {worker.SessionId} {worker.WorkerProcessId} {pipeName}",
            AllowExistingInstance = true, Elevated = true
        }, ct);
        await server.WaitForConnectionAsync(ct);
        using StreamWriter writer = new(server, leaveOpen: true) { AutoFlush = true };
        using StreamReader reader = new(server, leaveOpen: true);
        async Task<JsonElement> State(string command)
        {
            await writer.WriteLineAsync(command);
            return JsonSerializer.Deserialize<JsonElement>(await Protocol.ReadLineAsync(reader, ct));
        }
        async Task<JsonElement> Call(string method, object? args = null) =>
            (await client.CallWorkerAsync(method, args, ct)).Result;

        JsonElement start = await State("state");
        string windowId = start.GetProperty("target").GetString()!;
        string rejected = start.GetProperty("rejected").GetString()!;
        Check(rejected != windowId && start.GetProperty("minimized").GetBoolean(), $"Invalid fixture: {start}");
        Console.WriteLine($"Initial windows {start}");
        await client.SelectWindowAsync(windowId, ct);
        var element = (await client.ListElementsAsync(cancellationToken: ct)).Elements.First(e => e.AutomationId == "Nested");
        try
        {
            // The second top-level window vetoes restore and activation on its own UI thread.
            var unexpected = await client.SelectWindowAsync(rejected, ct);
            throw new Exception($"A rejected window was committed: {unexpected}, {await State("state")}");
        }
        catch (ApiException ex) when (ex.Code == "focus_not_acquired")
        {
            JsonElement details = ex.Details!.Value;
            Check(details.GetProperty("target").GetProperty("hwnd").GetString() == rejected.Split(':')[0],
                "Missing attempted HWND.");
            Check(details.GetProperty("stage").GetString()!.StartsWith("anchor_", StringComparison.Ordinal)
                && details.GetProperty("anchorFocused").ValueKind is JsonValueKind.True or JsonValueKind.False,
                $"Missing activation diagnostics: {details}");
            foreach (string key in new[] { "target", "foreground" })
                foreach (string field in new[] { "hwnd", "pid", "className", "ownerHwnd", "enabled", "minimized" })
                    Check(details.GetProperty(key).TryGetProperty(field, out _), $"Missing {key}.{field}.");
            Console.WriteLine($"Rejected selection {details}");
        }
        Check((await State("state")).GetProperty("vetoes").GetInt32() > 0, "No restore or activation attempt reached the fixture.");
        Check((await Call("window.get")).GetProperty("windowId").GetString() == windowId, "Selection changed on failure.");
        Check((await client.GetElementAsync(element.ElementId!, ct)).AutomationId == "Nested", "Prior element was lost.");
        Console.WriteLine("PASS retained window and element after veto.");
        foreach (string method in new[] { "window.select", "window.capture" })
        {
            await client.SelectWindowAsync(windowId, ct);
            JsonElement empty = await State("clear");
            Check(empty.GetProperty("foreground").GetInt64() == 0, $"Expected an empty foreground: {empty}");
            Console.WriteLine($"{method} before activation {empty}");
            try
            {
                if (method == "window.select") await client.SelectWindowAsync(windowId, ct);
                else await Call(method, new { writeFile = false });
            }
            catch (ApiException error)
            {
                Console.WriteLine($"{method} failed: {error.Code} {error.Details} {await State("state")}");
                throw;
            }
            JsonElement after = await State("state");
            Check(after.GetProperty("foreground").GetInt64() == Convert.ToInt64(windowId.Split(':')[0], 16) &&
                after.GetProperty("anchors").GetInt32() > empty.GetProperty("anchors").GetInt32(),
                $"No verified anchor-to-target transition for {method}: {empty} -> {after}");
            Console.WriteLine($"{method} {empty} -> {after}");
        }
        Check(start.GetProperty("lastInput").GetUInt32() == (await State("state")).GetProperty("lastInput").GetUInt32(),
            "The session received input during selection or capture.");
        Console.WriteLine("PASS atomic selection, retained element, empty foreground recovery and unchanged last input.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { public uint Size, Tick; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput input);
    private delegate void WinEvent(nint hook, uint code, nint window, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint first, uint last, nint module,
        WinEvent callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
    private delegate nint CbtProc(int code, nint window, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SetWindowsHookEx(int type, CbtProc callback, nint module, uint thread);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint window, nint data);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);

    internal static int Fixture(uint session, uint worker, string pipeName)
    {
        using var self = Process.GetCurrentProcess();
        if (session == 0 || session == FullTransport.WTSGetActiveConsoleSessionId() || session != self.SessionId) return 2;
        Thread thread = new(() =>
        {
            using var form = new Form { Text = "AlongDesk focus probe" };
            using var nested = new Button { Name = "Nested", Text = "Nested" };
            form.Controls.Add(nested);
            using var refused = new Form { Text = "AlongDesk restore veto", WindowState = FormWindowState.Minimized };
            refused.Show();
            nint refusedWindow = refused.Handle;
            const int WH_CBT = 5, HCBT_MINMAX = 1, HCBT_ACTIVATE = 5;
            int vetoes = 0;
            CbtProc veto = (code, window, data) =>
            {
                if (window == refusedWindow && code is HCBT_MINMAX or HCBT_ACTIVATE)
                {
                    vetoes++;
                    return 1;
                }
                return CallNextHookEx(0, code, window, data);
            };
            nint localHook = SetWindowsHookEx(WH_CBT, veto, 0, GetCurrentThreadId());
            int anchors = 0;
            WinEvent changed = (_, _, _, _, _, _, _) => anchors++;
            const uint foregroundEvent = 3;
            nint hook = SetWinEventHook(foregroundEvent, foregroundEvent, 0, changed, worker, 0, 0);
            // A cross-queue foreground transfer and activation are separate operations.
            // Keep this fresh queue idle so it has no active HWND during the transfer.
            using ManualResetEventSlim finish = new();
            TaskCompletionSource<nint> idleWindow = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Thread idleThread = new(() =>
            {
                const uint WS_EX_TOOLWINDOW = 0x80, WS_POPUP = 0x80000000;
                const uint SWP_SHOWWINDOW = 0x40, SWP_NOACTIVATE = 0x10;
                nint handle = CreateWindowEx(WS_EX_TOOLWINDOW, "STATIC", "", WS_POPUP,
                    -32000, -32000, 1, 1, 0, 0, 0, 0);
                SetWindowPos(handle, 0, -32000, -32000, 1, 1, SWP_SHOWWINDOW | SWP_NOACTIVATE);
                idleWindow.SetResult(handle);
                finish.Wait(TimeSpan.FromSeconds(10));
                DestroyWindow(handle);
            });
            string Identity(Control control) => $"{control.Handle:X}:{self.Id}:{self.StartTime.ToUniversalTime().Ticks}";
            form.Shown += async (_, _) =>
            {
                using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                try
                {
                    await pipe.ConnectAsync(limit.Token);
                    using StreamReader reader = new(pipe, leaveOpen: true);
                    using StreamWriter writer = new(pipe, leaveOpen: true) { AutoFlush = true };
                    while (await reader.ReadLineAsync(limit.Token) is { } command)
                    {
                        if (command == "clear")
                        {
                            if (!idleWindow.Task.IsCompleted) idleThread.Start();
                            SetForegroundWindow(await idleWindow.Task);
                        }
                        LastInput info = new() { Size = (uint)Marshal.SizeOf<LastInput>() };
                        Check(hook != 0 && localHook != 0 && GetLastInputInfo(ref info), "Could not observe child-session foreground and input.");
                        await writer.WriteLineAsync(JsonSerializer.Serialize(new { target = Identity(form), rejected = Identity(refused),
                            minimized = IsIconic(refusedWindow), vetoes, foreground = GetForegroundWindow().ToInt64(), anchors, lastInput = info.Tick }));
                    }
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
                finally { form.Close(); }
            };
            Application.Run(form);
            finish.Set();
            if (idleThread.IsAlive) idleThread.Join();
            UnhookWindowsHookEx(localHook);
            UnhookWinEvent(hook);
            GC.KeepAlive(veto);
            GC.KeepAlive(changed);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return 0;
    }
}
