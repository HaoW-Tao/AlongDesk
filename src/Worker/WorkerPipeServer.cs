using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace AlongDesk;

internal sealed class WorkerPipeServer(string pipeName, uint hostSessionId,
    Func<JsonElement, Func<ApiResponse, Task>, CancellationToken, Task> handleCommand,
    Action<string, Exception> onError) : IDisposable
{
    private readonly CancellationTokenSource _stop = new();

    public string PipeName => pipeName;

    public async Task RunAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                using WindowsIdentity owner = WindowsIdentity.GetCurrent();
                PipeSecurity security = new();
                security.SetAccessRuleProtection(true, false);
                security.AddAccessRule(new PipeAccessRule(owner.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
                pipe = NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.InOut, 4,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 16384, 65536, security);
                await pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                NamedPipeServerStream connected = pipe;
                pipe = null;
                _ = Task.Run(() => ServeClientAsync(connected));
            }
            catch (OperationCanceledException) { break; }
            catch (Exception error)
            {
                onError("accept", error);
                try { await Task.Delay(200, _stop.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
            finally { pipe?.Dispose(); }
        }
    }

    private async Task ServeClientAsync(NamedPipeServerStream pipe)
    {
        using (pipe)
        {
            if (!GetNamedPipeClientSessionId(pipe.SafePipeHandle, out uint clientSession) || clientSession != hostSessionId)
                return;
            SemaphoreSlim writeGate = new(1);
            using StreamReader reader = new(pipe, new UTF8Encoding(false), false, 8192, leaveOpen: true);
            using StreamWriter writer = new(pipe, new UTF8Encoding(false), 16384, leaveOpen: true) { AutoFlush = true };

            async Task SendReplyAsync(ApiResponse response)
            {
                string payload = JsonSerializer.Serialize(response, Protocol.Json);
                await writeGate.WaitAsync(_stop.Token).ConfigureAwait(false);
                try { await writer.WriteLineAsync(payload.AsMemory(), _stop.Token).ConfigureAwait(false); }
                finally { writeGate.Release(); }
            }

            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    string line;
                    try { line = await Protocol.ReadLineAsync(reader, _stop.Token, Protocol.MaxDirectPipeCharacters).ConfigureAwait(false); }
                    catch (EndOfStreamException) { break; }
                    JsonElement command = JsonSerializer.Deserialize<JsonElement>(line);
                    await handleCommand(command, SendReplyAsync, _stop.Token).ConfigureAwait(false);
                }
            }
            catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException or JsonException) { }
        }
    }

    public void Dispose() => _stop.Cancel();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out uint clientSessionId);
}
