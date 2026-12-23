using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace AlongDesk;

internal static class InteractiveDesktopLauncher
{
    internal static void RegisterInstallation()
    {
        string home = AppContext.BaseDirectory;
        string host = Path.Combine(home, "AlongDesk.exe"), cli = Path.Combine(home, "alongdeskctl.exe");
        if (!File.Exists(host) || !File.Exists(cli)) return;
        try
        {
            string directory = Path.GetDirectoryName(OnDemandOptionsPath)!;
            Directory.CreateDirectory(directory);
            ComputerFiles.ReplaceFile(Path.Combine(directory, "install.json"), JsonSerializer.SerializeToUtf8Bytes(new
            {
                home, cli, mcp = Path.Combine(home, "alongdesk-mcp.exe"), host,
                version = Capabilities.AssemblyVersion, updatedAt = DateTimeOffset.UtcNow
            }));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private const int TaskActionExecute = 0;
    private const int TaskCreate = 2;
    private const int TaskCreateOrUpdate = 6;
    private const int TaskLogonInteractiveToken = 3;
    private const int TaskRunLevelHighest = 1;
    private const int TaskRunUseSessionId = 4;
    private const int UoiName = 2;

    internal sealed record OnDemandLaunchOptions(bool Connect, bool Hidden, bool? ViewOnly, bool? SuppressStartup,
        int? Width, int? Height, DateTimeOffset CreatedAtUtc, string? Route = null);

    public static string OnDemandOptionsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AlongDesk", "on-demand-launch.json");

    public static string GetOnDemandTaskName()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return $"AlongDesk-OnDemand-{identity.User!.Value}";
    }

    public static string GetCurrentDesktopName()
    {
        IntPtr desktop = GetThreadDesktop(GetCurrentThreadId());
        if (desktop == IntPtr.Zero) return "unknown";
        StringBuilder name = new(256);
        return GetUserObjectInformationW(desktop, UoiName, name, name.Capacity * 2, out _) ? name.ToString() : "unknown";
    }

    public static bool IsInteractiveDefaultDesktop(out string desktopName)
    {
        desktopName = GetCurrentDesktopName();
        return string.Equals(desktopName, "Default", StringComparison.OrdinalIgnoreCase);
    }

    public static string ResolveCompanionExecutable(string fileName, string projectDirName, string tfm = "net10.0-windows")
    {
        string beside = Path.Combine(AppContext.BaseDirectory, fileName);
        if (File.Exists(beside)) return beside;
        string? dir = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            foreach (string config in new[] { "Release", "Debug" })
            {
                string candidate = Path.Combine(dir, "src", projectDirName, "bin", config, tfm, fileName);
                if (File.Exists(candidate)) return candidate;
            }
            dir = Directory.GetParent(dir)?.FullName;
        }
        return beside;
    }

    public static async Task<object> EnsureHostAsync(uint hostSessionId, JsonElement parameters, CancellationToken cancellation)
    {
        if (hostSessionId == 0)
            throw new ArgumentException("Interactive hostSessionId (> 0) is required.");
        string? route = Protocol.Route(parameters);
        bool connect = parameters.TryGetProperty("connect", out JsonElement c) && c.GetBoolean();
        bool hidden = parameters.TryGetProperty("hidden", out JsonElement h) && h.GetBoolean();
        bool allowIsolated = parameters.TryGetProperty("allowIsolatedDesktop", out JsonElement iso) && iso.GetBoolean();
        bool waitReady = parameters.TryGetProperty("waitReady", out JsonElement wr) && wr.GetBoolean();
        bool? viewOnly = parameters.TryGetProperty("viewOnly", out JsonElement vo) && vo.ValueKind is JsonValueKind.True or JsonValueKind.False ? vo.GetBoolean() : null;
        bool? suppress = parameters.TryGetProperty("suppressStartup", out JsonElement ss) && ss.ValueKind is JsonValueKind.True or JsonValueKind.False ? ss.GetBoolean() : null;
        int timeoutSeconds = parameters.TryGetProperty("timeoutSeconds", out JsonElement ts) ? ts.GetInt32() : 45;
        if (timeoutSeconds is < 5 or > 180) throw new ArgumentException("timeoutSeconds must be 5..180.");
        string hostExe = parameters.TryGetProperty("hostExecutable", out JsonElement he) && he.ValueKind == JsonValueKind.String
            ? Path.GetFullPath(he.GetString()!)
            : ResolveCompanionExecutable("AlongDesk.exe", "Host");

        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        PipeClient client = new(hostSessionId);
        JsonElement session;
        bool alreadyRunning = true;
        try
        {
            session = await client.CallAsync("session.status", new { }, limit.Token).ConfigureAwait(false);
        }
        catch (ApiException error) when (error.Code == "host_not_running")
        {
            alreadyRunning = false;
            if (!File.Exists(hostExe))
                throw new FileNotFoundException("AlongDesk.exe was not found beside caller or in build outputs.", hostExe);
            List<string> argList = [];
            if (route != null) argList.AddRange(["--route", route]);
            if (hidden) argList.Add("--hidden");
            if (connect) argList.Add("--connect");
            if (viewOnly.HasValue) argList.Add(viewOnly.Value ? "--view-only" : "--interactive");
            if (suppress.HasValue) argList.Add(suppress.Value ? "--suppress-startup" : "--normal-startup");
            if (allowIsolated) argList.Add("--allow-isolated-desktop");
            string arguments = string.Join(" ", argList);

            if (allowIsolated)
            {
                ProcessStartInfo psi = new(hostExe, arguments)
                { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(hostExe)! };
                Process.Start(psi)?.Dispose();
            }
            else
            {
                bool callerElevated;
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                    callerElevated = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);

                if (callerElevated)
                {
                    await Task.Run(() => LaunchInSession(hostSessionId, hostExe, arguments,
                        Path.GetDirectoryName(hostExe)!, elevated: true,
                        description: "Start AlongDesk Host in interactive Default desktop."), limit.Token).ConfigureAwait(false);
                }
                else
                {
                    int? reqWidth = parameters.TryGetProperty("width", out JsonElement wEl) && wEl.ValueKind == JsonValueKind.Number ? wEl.GetInt32() : null;
                    int? reqHeight = parameters.TryGetProperty("height", out JsonElement hEl) && hEl.ValueKind == JsonValueKind.Number ? hEl.GetInt32() : null;
                    bool launchedViaTask = await Task.Run(() => TryRunOnDemandTask(hostSessionId, hostExe,
                        new OnDemandLaunchOptions(connect, hidden, viewOnly, suppress, reqWidth, reqHeight, DateTimeOffset.UtcNow, route)), limit.Token).ConfigureAwait(false);

                    if (!launchedViaTask)
                    {
                        DeleteOnDemandOptionsFile();
                        ProcessStartInfo runAs = new(hostExe, arguments)
                        {
                            UseShellExecute = true,
                            Verb = "runas",
                            WorkingDirectory = Path.GetDirectoryName(hostExe)!
                        };
                        Process.Start(runAs)?.Dispose();
                    }
                }
            }

            while (true)
            {
                try
                {
                    session = await client.CallAsync("session.status", new { }, limit.Token).ConfigureAwait(false);
                    break;
                }
                catch (ApiException err) when (err.Code == "host_not_running")
                {
                    await Task.Delay(150, limit.Token).ConfigureAwait(false);
                }
            }
        }

        if (route != null && session.TryGetProperty("sessionRoute", out var selected) && selected.GetString() != route)
        {
            if (session.GetProperty("ready").GetBoolean() || session.GetProperty("state").GetString() is "connecting" or "initializing")
                Protocol.RequireRoute(route, selected.GetString());
            if (!connect)
                session = await client.CallAsync("viewer.show", new { route, selectOnly = true }, limit.Token).ConfigureAwait(false);
        }

        if (connect)
        {
            bool ready = session.GetProperty("ready").GetBoolean();
            string? state = session.GetProperty("state").GetString();
            if (!ready && state is not ("connecting" or "initializing"))
                session = await client.CallAsync("session.connect", route == null ? new { } : new { route }, limit.Token).ConfigureAwait(false);
            if (waitReady && !session.GetProperty("ready").GetBoolean())
                session = await client.WaitReadyAsync(JsonSerializer.SerializeToElement(new { }, Protocol.Json), limit.Token).ConfigureAwait(false);
        }

        Protocol.RequireRoute(route, session.TryGetProperty("sessionRoute", out var effective) ? effective.GetString() : null);
        string? hostDesktop = session.TryGetProperty("hostDesktop", out JsonElement hd) ? hd.GetString() : null;
        bool hostDesktopInteractive = !session.TryGetProperty("hostDesktopInteractive", out JsonElement hdi) || hdi.GetBoolean();
        return new { started = !alreadyRunning, alreadyRunning, hostDesktop, hostDesktopInteractive, session };
    }

    public static void LaunchInSession(uint sessionId, string executablePath, string arguments,
        string workingDirectory, bool elevated = true, string description = "Launch one target via AlongDesk.")
    {
        executablePath = Path.GetFullPath(Environment.ExpandEnvironmentVariables(executablePath));
        workingDirectory = Path.GetFullPath(Environment.ExpandEnvironmentVariables(workingDirectory));
        if (!File.Exists(executablePath))
            throw new FileNotFoundException("The launch target executable does not exist.", executablePath);
        if (!Directory.Exists(workingDirectory))
            throw new DirectoryNotFoundException("The launch target working directory does not exist.");

        Type schedulerType = Type.GetTypeFromProgID("Schedule.Service")
            ?? throw new InvalidOperationException("Windows Task Scheduler COM service is unavailable.");

        string taskName = $"AlongDesk-{Guid.NewGuid():N}";
        object? serviceObject = null;
        object? rootFolderObject = null;
        object? definitionObject = null;
        object? actionObject = null;
        object? registeredTaskObject = null;
        object? runningTaskObject = null;
        bool taskRegistered = false;
        Exception? launchFailure = null;

        try
        {
            serviceObject = Activator.CreateInstance(schedulerType)
                ?? throw new InvalidOperationException("Windows Task Scheduler could not be created.");
            dynamic service = serviceObject;
            service.Connect();

            rootFolderObject = service.GetFolder(@"\");
            dynamic rootFolder = rootFolderObject;
            definitionObject = service.NewTask(0);
            dynamic definition = definitionObject;

            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            string userId = identity.Name
                ?? throw new InvalidOperationException("The current Windows identity has no account name.");

            definition.RegistrationInfo.Author = userId;
            definition.RegistrationInfo.Description = description;
            definition.Settings.Enabled = true;
            definition.Settings.Hidden = true;
            definition.Settings.AllowDemandStart = true;
            definition.Settings.DisallowStartIfOnBatteries = false;
            definition.Settings.StopIfGoingOnBatteries = false;
            definition.Settings.ExecutionTimeLimit = "PT0S";
            definition.Principal.UserId = userId;
            definition.Principal.LogonType = TaskLogonInteractiveToken;
            definition.Principal.RunLevel = elevated ? TaskRunLevelHighest : 0;

            actionObject = definition.Actions.Create(TaskActionExecute);
            dynamic action = actionObject;
            action.Path = executablePath;
            action.Arguments = arguments;
            action.WorkingDirectory = workingDirectory;

            registeredTaskObject = rootFolder.RegisterTaskDefinition(
                taskName,
                definition,
                TaskCreate,
                null,
                null,
                TaskLogonInteractiveToken,
                null);
            taskRegistered = true;

            dynamic registeredTask = registeredTaskObject;
            runningTaskObject = registeredTask.RunEx(
                null,
                TaskRunUseSessionId,
                unchecked((int)sessionId),
                null);
        }
        catch (Exception exception)
        {
            launchFailure = exception;
            throw;
        }
        finally
        {
            if (taskRegistered && rootFolderObject is not null)
            {
                try
                {
                    dynamic rootFolder = rootFolderObject;
                    rootFolder.DeleteTask(taskName, 0);
                }
                catch when (launchFailure is not null)
                {
                    // Preserve the launch error. A later run uses a unique task name.
                }
            }

            ReleaseComObject(runningTaskObject);
            ReleaseComObject(registeredTaskObject);
            ReleaseComObject(actionObject);
            ReleaseComObject(definitionObject);
            ReleaseComObject(rootFolderObject);
            ReleaseComObject(serviceObject);
        }
    }

    public static void SyncOnDemandTask(bool enabled, string? hostExecutable = null)
    {
        Type? schedulerType = Type.GetTypeFromProgID("Schedule.Service");
        if (schedulerType is null) return;

        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return;
        string? userId = identity.Name;
        string? userSid = identity.User?.Value;
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(userSid)) return;

        string taskName = $"AlongDesk-OnDemand-{userSid}";
        object? serviceObject = null;
        object? rootFolderObject = null;
        object? definitionObject = null;
        object? actionObject = null;
        object? registeredTaskObject = null;
        try
        {
            serviceObject = Activator.CreateInstance(schedulerType);
            if (serviceObject is null) return;
            dynamic service = serviceObject;
            service.Connect();
            rootFolderObject = service.GetFolder(@"\");
            dynamic rootFolder = rootFolderObject;

            if (!enabled)
            {
                DeleteOnDemandOptionsFile();
                try { rootFolder.DeleteTask(taskName, 0); } catch { }
                return;
            }

            string exe = Path.GetFullPath(hostExecutable ?? Environment.ProcessPath ?? "");
            if (!File.Exists(exe)) return;
            string workDir = Path.GetDirectoryName(exe)!;

            definitionObject = service.NewTask(0);
            dynamic definition = definitionObject;
            definition.RegistrationInfo.Author = userId;
            definition.RegistrationInfo.Description = "Allow same-account tools to wake AlongDesk Host on demand without UAC prompts.";
            definition.Settings.Enabled = true;
            definition.Settings.Hidden = false;
            definition.Settings.AllowDemandStart = true;
            definition.Settings.DisallowStartIfOnBatteries = false;
            definition.Settings.StopIfGoingOnBatteries = false;
            definition.Settings.MultipleInstances = 2; // TASK_INSTANCES_IGNORE_NEW
            definition.Settings.ExecutionTimeLimit = "PT0S";
            definition.Principal.UserId = userId;
            definition.Principal.LogonType = TaskLogonInteractiveToken;
            definition.Principal.RunLevel = TaskRunLevelHighest;

            actionObject = definition.Actions.Create(TaskActionExecute);
            dynamic action = actionObject;
            action.Path = exe;
            action.Arguments = "--on-demand";
            action.WorkingDirectory = workDir;

            string sddl = $"D:(A;;FA;;;BA)(A;;FA;;;SY)(A;;GRGX;;;{userSid})";
            registeredTaskObject = rootFolder.RegisterTaskDefinition(
                taskName, definition, TaskCreateOrUpdate, null, null, TaskLogonInteractiveToken, sddl);
            try
            {
                dynamic registeredTask = registeredTaskObject;
                registeredTask.SetSecurityDescriptor(sddl, 0);
            }
            catch { /* SDDL already applied during RegisterTaskDefinition. */ }
        }
        catch
        {
            // Best effort: sandboxed environments or restricted policies may block Task Scheduler writes.
        }
        finally
        {
            ReleaseComObject(registeredTaskObject);
            ReleaseComObject(actionObject);
            ReleaseComObject(definitionObject);
            ReleaseComObject(rootFolderObject);
            ReleaseComObject(serviceObject);
        }
    }

    public static bool TryRunOnDemandTask(uint sessionId, string expectedHostExe, OnDemandLaunchOptions options)
    {
        Type? schedulerType = Type.GetTypeFromProgID("Schedule.Service");
        if (schedulerType is null) return false;

        string taskName = GetOnDemandTaskName();
        string fullExpected = Path.GetFullPath(expectedHostExe);
        object? serviceObject = null;
        object? rootFolderObject = null;
        object? registeredTaskObject = null;
        object? definitionObject = null;
        object? actionsObject = null;
        object? firstActionObject = null;
        object? runningTaskObject = null;
        try
        {
            serviceObject = Activator.CreateInstance(schedulerType);
            if (serviceObject is null) return false;
            dynamic service = serviceObject;
            service.Connect();
            rootFolderObject = service.GetFolder(@"\");
            dynamic rootFolder = rootFolderObject;
            registeredTaskObject = rootFolder.GetTask(taskName);
            dynamic registeredTask = registeredTaskObject;

            // Ensure the pre-registered task points to the exact AlongDesk.exe requested by the caller.
            definitionObject = registeredTask.Definition;
            dynamic definition = definitionObject;
            actionsObject = definition.Actions;
            dynamic actions = actionsObject;
            if ((int)actions.Count < 1) return false;
            firstActionObject = actions[1];
            dynamic firstAction = firstActionObject;
            string taskExe = Path.GetFullPath(Environment.ExpandEnvironmentVariables((string)firstAction.Path));
            if (!string.Equals(taskExe, fullExpected, StringComparison.OrdinalIgnoreCase))
                return false;

            WriteOnDemandOptionsFile(options);
            runningTaskObject = registeredTask.RunEx(null, TaskRunUseSessionId, unchecked((int)sessionId), null);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            ReleaseComObject(runningTaskObject);
            ReleaseComObject(firstActionObject);
            ReleaseComObject(actionsObject);
            ReleaseComObject(definitionObject);
            ReleaseComObject(registeredTaskObject);
            ReleaseComObject(rootFolderObject);
            ReleaseComObject(serviceObject);
        }
    }

    internal static OnDemandLaunchOptions? ConsumeOnDemandOptions()
    {
        string path = OnDemandOptionsPath;
        if (!File.Exists(path)) return null;
        try
        {
            string raw = File.ReadAllText(path);
            File.Delete(path);
            OnDemandLaunchOptions? parsed = JsonSerializer.Deserialize<OnDemandLaunchOptions>(raw, Protocol.Json);
            if (parsed is null) return null;
            if (Math.Abs((DateTimeOffset.UtcNow - parsed.CreatedAtUtc).TotalSeconds) > 30) return null;
            if ((parsed.Width.HasValue && parsed.Width.Value is < 640 or > 8192) ||
                (parsed.Height.HasValue && parsed.Height.Value is < 480 or > 8192))
                return null;
            return parsed;
        }
        catch
        {
            DeleteOnDemandOptionsFile();
            return null;
        }
    }

    private static void WriteOnDemandOptionsFile(OnDemandLaunchOptions options)
    {
        string path = OnDemandOptionsPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(options, Protocol.Json));
        File.Move(temp, path, overwrite: true);
    }

    private static void DeleteOnDemandOptionsFile()
    {
        try { if (File.Exists(OnDemandOptionsPath)) File.Delete(OnDemandOptionsPath); } catch { }
    }

    private static void ReleaseComObject(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
            Marshal.FinalReleaseComObject(value);
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern IntPtr GetThreadDesktop(uint threadId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserObjectInformationW(IntPtr handle, int index,
        StringBuilder value, int length, out int lengthNeeded);
}
