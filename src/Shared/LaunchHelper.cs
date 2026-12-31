using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Text;
using System.Text.Json;

namespace AlongDesk;

internal sealed record LaunchRequest(string Executable, string Arguments, string WorkingDirectory,
    JsonElement Parameters, uint SessionId, string? ProfileName = null, string? ProfileRoot = null,
    bool ProfileRedirectTemp = true, bool RedirectUserProfile = false,
    bool CaptureOutput = false, int WaitSeconds = 15, bool RequireElevation = false);
internal sealed record LaunchedProcess(int ProcessId, long StartedAt);

// The helper is always elevated. The request selects only the target's privileges.
// It retains the initial process until Host takes ownership of tracking, including immediate exits.
internal static class LaunchHelper
{
    private const int MaxCapturedBytes = 65536;

    public static async Task<int> RunAsync(string pipeName, uint expectedSession)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        if (!pipeName.StartsWith("AlongDesk-Launch-", StringComparison.Ordinal) ||
            (uint)Process.GetCurrentProcess().SessionId != expectedSession)
            throw new ApiException("wrong_session", "Launch helper is not in the requested session.");
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(Protocol.LaunchTimeoutSeconds + 50));
        using NamedPipeClientStream pipe = new(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(limit.Token);
        using StreamReader reader = new(pipe, new UTF8Encoding(false), false, 4096, true);
        StreamWriter writer = new(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
        try
        {
            LaunchRequest request = JsonSerializer.Deserialize<LaunchRequest>(await Protocol.ReadLineAsync(reader, limit.Token), Protocol.Json)!;
            if (request.SessionId != expectedSession) throw new ApiException("wrong_session", "Launch request session changed.");
            ProcessStartInfo info = new(request.Executable, request.Arguments)
            { UseShellExecute = false, WorkingDirectory = request.WorkingDirectory };
            if (request.CaptureOutput)
            {
                info.RedirectStandardOutput = true;
                info.RedirectStandardError = true;
                info.CreateNoWindow = true;
            }
            if (!string.IsNullOrWhiteSpace(request.ProfileRoot))
            {
                string profileRoot = request.ProfileRoot;
                info.Environment["APPDATA"] = Path.Combine(profileRoot, "AppData", "Roaming");
                info.Environment["LOCALAPPDATA"] = Path.Combine(profileRoot, "AppData", "Local");
                if (request.ProfileRedirectTemp)
                {
                    string temp = Path.Combine(profileRoot, "Temp");
                    info.Environment["TEMP"] = temp;
                    info.Environment["TMP"] = temp;
                }
                if (request.RedirectUserProfile)
                    info.Environment["USERPROFILE"] = Path.Combine(profileRoot, "UserProfile");
                if (!string.IsNullOrWhiteSpace(request.ProfileName))
                    info.Environment["ALONGDESK_PROFILE"] = request.ProfileName;
            }
            ProcessTracker.ApplyEnvironment(info, request.Parameters);
            await writer.WriteLineAsync(JsonSerializer.Serialize(new ApiResponse("launch", true, new { prepared = true }, null), Protocol.Json).AsMemory(), limit.Token);
            if (await Protocol.ReadLineAsync(reader, limit.Token) != "start")
                throw new ApiException("operation_cancelled", "Launch was not committed.");
            bool pipes = !request.RequireElevation && request.CaptureOutput;
            using var output = pipes ? new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable) : null;
            using var errorOutput = pipes ? new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable) : null;
            using Process process = request.RequireElevation
                ? Process.Start(info) ?? throw new IOException("No process was created.")
                : StartStandard(info, output, errorOutput);
            _ = process.Handle;
            BufferCapture? outCapture = request.CaptureOutput ? new(output ?? process.StandardOutput.BaseStream) : null;
            BufferCapture? errCapture = request.CaptureOutput ? new(errorOutput ?? process.StandardError.BaseStream) : null;
            await writer.WriteLineAsync(JsonSerializer.Serialize(new ApiResponse("launch", true,
                new LaunchedProcess(process.Id, process.StartTime.ToUniversalTime().Ticks), null), Protocol.Json).AsMemory(), limit.Token);
            string reply = await Protocol.ReadLineAsync(reader, limit.Token);
            if (reply == "exit")
            {
                await process.WaitForExitAsync(limit.Token);
                await writer.WriteLineAsync(JsonSerializer.Serialize(new { exitCode = process.ExitCode }, Protocol.Json).AsMemory(), limit.Token);
            }
            else if (reply != "tracked") throw new IOException("Invalid launch acknowledgement.");
            if (request.CaptureOutput)
            {
                if (await Protocol.ReadLineAsync(reader, limit.Token) != "capture")
                    throw new IOException("Expected capture request.");
                bool timedOut = false;
                try { await process.WaitForExitAsync(limit.Token).WaitAsync(TimeSpan.FromSeconds(Math.Clamp(request.WaitSeconds, 1, 45)), limit.Token); }
                catch (TimeoutException) { timedOut = true; }
                if (!timedOut) await Task.WhenAny(Task.WhenAll(outCapture!.Done, errCapture!.Done), Task.Delay(500, limit.Token));
                bool streamsComplete = outCapture!.Done.IsCompleted && errCapture!.Done.IsCompleted;
                var (stdout, outTrunc) = outCapture.Snapshot();
                var (stderr, errTrunc) = errCapture!.Snapshot();
                bool exited = process.HasExited;
                await writer.WriteLineAsync(JsonSerializer.Serialize(new
                {
                    exited, exitCode = exited ? process.ExitCode : (int?)null, timedOut = timedOut && !exited,
                    stdout, stderr, outputTruncated = outTrunc || errTrunc, streamsComplete
                }, Protocol.Json).AsMemory(), limit.Token);
            }
            return 0;
        }
        catch (Exception error)
        {
            try { await writer.WriteLineAsync(JsonSerializer.Serialize(Protocol.Failure("launch", error), Protocol.Json).AsMemory(), limit.Token); }
            catch (Exception sendError) when (sendError is IOException or OperationCanceledException) { }
            return 1;
        }
        finally
        {
            // A cancelled request can close the pipe before the final error reply/flush.
            try { writer.Dispose(); }
            catch (IOException) { }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process, Thread;
        public int Id, ThreadId;
    }

    [DllImport("AlongDesk.Preview.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    private static extern int StartStandardApplication(string executable, StringBuilder command, string directory,
        string environment, nint output, nint errorOutput, out ProcessInformation started);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint ResumeThread(nint thread);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll")] private static extern bool TerminateProcess(nint process, uint exitCode);

    private static Process StartStandard(ProcessStartInfo info, AnonymousPipeServerStream? output, AnonymousPipeServerStream? error)
    {
        var command = new StringBuilder($"\"{info.FileName}\" {info.Arguments}");
        string environment = string.Join('\0', info.Environment.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
            .Select(x => $"{x.Key}={x.Value}")) + "\0\0";
        int code = StartStandardApplication(info.FileName, command, info.WorkingDirectory, environment,
            output?.ClientSafePipeHandle.DangerousGetHandle() ?? 0, error?.ClientSafePipeHandle.DangerousGetHandle() ?? 0, out var started);
        if (code != 0) throw new Win32Exception(code);
        Process? process = null;
        try
        {
            output?.DisposeLocalCopyOfClientHandle();
            error?.DisposeLocalCopyOfClientHandle();
            // Hold a managed handle before allowing even an immediate exit.
            process = Process.GetProcessById(started.Id);
            _ = process.Handle;
            if (ResumeThread(started.Thread) == uint.MaxValue) throw new Win32Exception(Marshal.GetLastWin32Error());
            return process;
        }
        catch
        {
            TerminateProcess(started.Process, 1);
            process?.Dispose();
            throw;
        }
        finally { CloseHandle(started.Thread); CloseHandle(started.Process); }
    }

    private sealed class BufferCapture
    {
        private readonly object _lock = new();
        private readonly MemoryStream _buffer = new();
        private bool _truncated;
        public Task Done { get; }

        public BufferCapture(Stream stream) => Done = Task.Run(async () =>
        {
            byte[] chunk = new byte[4096];
            try
            {
                while (true)
                {
                    int read = await stream.ReadAsync(chunk);
                    if (read <= 0) break;
                    lock (_lock)
                    {
                        int room = MaxCapturedBytes - (int)_buffer.Length;
                        if (room > 0) _buffer.Write(chunk, 0, Math.Min(read, room));
                        if (read > room) _truncated = true;
                    }
                }
            }
            catch { }
        });

        public (string Text, bool Truncated) Snapshot()
        {
            byte[] bytes;
            bool truncated;
            lock (_lock) { bytes = _buffer.ToArray(); truncated = _truncated; }
            return (DecodeBytes(bytes), truncated);
        }
    }

    private static string DecodeBytes(byte[] bytes)
    {
        if (bytes.Length == 0) return "";
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, (bytes.Length - 2) & ~1);
        int zeroOdd = 0, oddCount = bytes.Length / 2;
        for (int i = 1; i < bytes.Length; i += 2) if (bytes[i] == 0) zeroOdd++;
        if (oddCount >= 2 && zeroOdd * 10 >= oddCount * 6)
            return Encoding.Unicode.GetString(bytes, 0, bytes.Length & ~1);
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes); }
        catch (DecoderFallbackException) { return Encoding.GetEncoding(0).GetString(bytes); }
    }
}
