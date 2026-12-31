using System.Diagnostics;
using System.Text.Json;

namespace AlongDesk;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args is ["--check-full-support"]) return FullNative.Probe();
            if (args is ["--recording", var login, var recordingTicket, var recordingOwner])
            {
                Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                return RecordingProcess.RunAsync(int.Parse(login), Guid.ParseExact(recordingTicket, "N"),
                    int.Parse(recordingOwner)).GetAwaiter().GetResult();
            }
            if (args is ["--pointer-seat", var pointerSession, var pointerTicket, var pointerOwner])
                return FullSeat.PointerAsync(int.Parse(pointerSession), Guid.ParseExact(pointerTicket, "N"), int.Parse(pointerOwner)).GetAwaiter().GetResult();
            if (args is ["--full-seat", var target, var root])
                return FullSeat.RunAsync(int.Parse(target), root).GetAwaiter().GetResult();
            if (args is ["--rdp-preview", var parent, var child, var ticket, var owner])
                return PreviewCapture.Run(uint.Parse(parent), uint.Parse(child), ticket, uint.Parse(owner));
            if (args is ["--rdp-preview", var host, var session, var channel])
                return PreviewCapture.Run(uint.Parse(host), uint.Parse(session), channel);
            if (args.Length == 3 && args[0] == "--launch-helper")
                return LaunchHelper.RunAsync(args[1], uint.Parse(args[2])).GetAwaiter().GetResult();
            WorkerOptions options = WorkerOptions.Parse(args);
            if ((uint)Process.GetCurrentProcess().SessionId != options.SessionId ||
                options.SessionId == options.HostSessionId || options.SessionId == 0)
                throw new ApiException("wrong_session", "执行器只能在指定子会话内运行，拒绝操作主桌面。");
            using Mutex instance = new(false, "Local\\AlongDesk.Worker", out bool created);
            if (!created) throw new ApiException("busy", "此子会话已有执行器，请先停止原执行器。");
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            new WorkerLoop(options).RunAsync().GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception error)
        {
            DiagnosticLog.Worker.Write("startup", errorCode: Protocol.ErrorCode(error));
            Console.Error.WriteLine(JsonSerializer.Serialize(Protocol.Failure("", error), Protocol.Json));
            return 1;
        }
    }
}

internal sealed record WorkerOptions(uint HostSessionId, uint SessionId, string InstanceId, string Channel,
    string[] AllowedExecutables, ProcessIdentity Owner, bool AllowAnyExecutable = false,
    string DefaultTransport = "sendInput", bool FlightRecorderEnabled = false, int FlightRecorderCapacity = 32,
    bool ManagedComputer = false)
{
    public string OutputDirectory => Path.Combine(Protocol.LocalData,
        "AlongDesk", "captures", Channel);

    public static WorkerOptions Parse(string[] args)
    {
        uint host = 0, child = 0;
        int ownerId = 0;
        long ownerStarted = 0;
        string? instance = null, channel = null;
        bool allowAny = false, flightRecorder = false, managedComputer = false;
        string defaultTransport = "sendInput";
        int recorderCapacity = 32;
        List<string> allowed = [];
        for (int i = 0; i < args.Length; i++)
        {
            string Next() => ++i < args.Length ? args[i] : throw new ArgumentException("参数缺少值。");
            switch (args[i])
            {
                case "--host-session": host = uint.Parse(Next()); break;
                case "--session": child = uint.Parse(Next()); break;
                case "--instance": instance = Next(); break;
                case "--channel": channel = Next(); break;
                case "--allow-exe": allowed.Add(Path.GetFullPath(Next())); break;
                case "--allow-any-exe": allowAny = true; break;
                case "--default-transport": defaultTransport = Next(); break;
                case "--flight-recorder": flightRecorder = true; break;
                case "--managed-computer": managedComputer = true; break;
                case "--flight-recorder-capacity": recorderCapacity = int.Parse(Next()); break;
                case "--owner-process": ownerId = int.Parse(Next()); break;
                case "--owner-started": ownerStarted = long.Parse(Next()); break;
                default: throw new ArgumentException($"未知参数：{args[i]}");
            }
        }
        if (defaultTransport is not ("sendInput" or "rdp"))
            throw new ArgumentException("--default-transport 必须是 sendInput 或 rdp。");
        if (recorderCapacity is < 8 or > 128)
            throw new ArgumentException("--flight-recorder-capacity 范围为 8～128。");
        if (host == 0 || child == 0 || ownerId <= 0 || ownerStarted <= 0 || !Guid.TryParseExact(instance, "N", out _) || channel is null ||
            !channel.StartsWith(Protocol.WorkerChannelPrefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(channel[Protocol.WorkerChannelPrefix.Length..], "N", out _) ||
            (allowed.Count == 0 && !allowAny))
            throw new ArgumentException("需要主子会话、宿主实例、AlongDesk 通道以及 --allow-exe 或 --allow-any-exe。");
        return new(host, child, instance!, channel, allowed.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            new(ownerId, ownerStarted, host), allowAny, defaultTransport, flightRecorder, recorderCapacity, managedComputer);
    }
}
