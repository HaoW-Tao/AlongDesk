# C# Client and Complete Example

**English** · [简体中文](client-quickstart.zh-CN.md) · [README](../README.md) · [Worker Interface](executor-interface.md) · [Input & IME](input.md) · [Agent Runbook](../SKILL.md)

`AlongDesk.Client` is a standalone .NET 10 Windows class library under the `AlongDesk` namespace. You can reference the source project or the packaged `sdk/AlongDesk.Client.dll` directly without copying Host, Worker, or named-pipe code. (Not published to NuGet.org.)

In .NET use `await client.StartHostAsync(route: "full", connect: true, waitReady: true)` or `await client.ConnectAsync(route: "full")` on a running Host. Read `SessionStatus.SessionRoute` and `SessionGeneration`. On Full, `FullAudioRebindRequired` flags a changed default output and `FullAudioStatus` reports the last exit check. Both can be null. The Python wrapper provides `start_host(route="full", connect=True, waitReady=True)`, `connect(route="full")` and `open_computer("job-1", route="full")`.

Omit `route` to keep the current selection. Use capture pixels for `left/right/middle/x1/x2` and horizontal scrolling. Viewer black bars are outside the image. For `transport:"rdp"` on Full, read `effectiveTransport:"sendInput"` and the Seat receipt. Manual `viewer.set` with `relativeMouse:true` matches Ctrl+Alt+M on a focused preview. Esc exits.

The .NET pointer helpers accept `button: "x1"` or `"x2"`. `ScrollAsync` takes `horizontal: true`. `MoveRelativeAsync` accepts an explicit transport. Python bridge helpers `click` and `scroll` accept the same button names and axis. Invoke `SetRelativeMouseAsync` or Python `set_relative_mouse` only for requested human control.

`session.status.sessionRoute` reports the selected `rdp` (default) or `full` route. `host.start`, `session.connect` and `computer.open` accept an optional `route`. Omit it to keep the current route. `host.capabilities.fullSession` reports `installed`, `supported` (console and Windows exports) and `automation:true`. Check the route before launching automation. [Session routes](session-routes.md)

## Record a child session

Use these Host methods on a ready session with or without a Worker. Replace `desktop` with a `windowId` from the source list for one window. See [options and files](interfaces.md).

```csharp
var sources = await client.GetRecordingSourcesAsync();
await client.StartRecordingAsync(target: "desktop", fps: 37, maxHeight: 720);
try
{
    await Task.Delay(2000);
    Console.WriteLine(await client.GetRecordingStatusAsync());
}
finally { Console.WriteLine(await client.StopRecordingAsync()); }
```

Both clients in the existing Python example expose the same calls.

```python
import time
sources = client.recording_sources()
client.recording_start(target="desktop", fps=37, max_height=720, capture_cursor=False)
try:
    time.sleep(2)
    print(client.recording_status())
finally:
    print(client.recording_stop()["files"])
```

## 1. Run the Bundled QuickStart

1. Extract `AlongDesk-1.0.1-win-x64.zip`, start `AlongDesk.exe` as administrator, click **Connect desktop**, and wait until the status is **Ready**.
2. Open PowerShell under the same Windows account in the extracted directory and run:

```powershell
.\examples\QuickStart\AlongDesk.QuickStart.exe .\alongdesk-worker.exe .\examples\DemoApp\AlongDesk.DemoApp.exe
```

QuickStart launches a Worker restricted to the bundled `DemoApp`, opens the form, fills `Hello AlongDesk`, toggles the checkbox, selects `Two`, invokes **Submit**, and waits for `Submitted: Hello AlongDesk / Two`—entirely through UI Automation without screenshot coordinates. When finished (or cancelled via `Ctrl+C`), it stops its Worker while leaving `DemoApp` open for inspection.

To build and run from source:

```powershell
dotnet build .\AlongDesk.sln -c Release
dotnet run --project .\examples\QuickStart -c Release -- .\src\Worker\bin\Release\net10.0-windows10.0.19041.0\alongdesk-worker.exe .\examples\DemoApp\bin\Release\net10.0-windows\AlongDesk.DemoApp.exe
```

Source files: `examples/QuickStart/Program.cs` and `examples/DemoApp/DemoForm.cs`.

## 2. Custom-Painted Launcher and Second-Process Example

With a ready **1.0.1 Host** child desktop and no other active Worker, run QuickStart in visual/RDP mode:

```powershell
.\examples\QuickStart\AlongDesk.QuickStart.exe --visual .\alongdesk-worker.exe .\examples\DemoApp\AlongDesk.DemoApp.exe
```

1. QuickStart launches `DemoApp` in custom-painted launcher mode (no UIA nodes for the painted button) and prints the path to the captured Worker PNG.
2. Enter the pixel `x y` coordinates of the blue button (or type `center`). Clicking the launcher spawns a separate second `DemoApp` process with a distinct PID, which QuickStart locates and selects.
3. QuickStart captures the new window, sends key `A` over `transport: "rdp"` (verifying `keyboard.verification: "foreground_layout"`), clicks the painted button on the second window, and saves the final verification PNG.
4. Type `pause` at the coordinate prompt to test manual takeover (`worker.pause`), interact in the viewer window, and type `resume` to re-acquire the window and capture.

## 3. Integrate into Your .NET 10 Project

Use `ConnectFullAsync("native")` or `ConnectFullAsync("relay")` to override audio for a single Full login. Check `SessionStatus.AppliedFullAudioMode`, `FullAudioRouter`, `Display` and `ConnectionFailure`. `ApiException.DiagnosticCode` and `DiagnosticStage` can be null. Use the [local CLI](diagnostics.md) for confirmed repairs.

Target `net10.0-windows` (`x64`) and add either a project reference or DLL reference:

```xml
<!-- Source reference -->
<ProjectReference Include="path\to\src\Client\AlongDesk.Client.csproj" />
<!-- Or packaged DLL -->
<Reference Include="AlongDesk.Client">
  <HintPath>path\to\sdk\AlongDesk.Client.dll</HintPath>
</Reference>
```

Minimal UIA example:

```csharp
using AlongDesk;
using System.Diagnostics;

uint hostSession = (uint)Process.GetCurrentProcess().SessionId;
await using var client = new AlongDeskClient(hostSession, workerPath, allowedExe);
await client.StartWorkerAsync(cancellationToken);

var process = await client.LaunchProcessAsync(new(allowedExe), cancellationToken);
var windows = await client.WaitForWindowAsync(process.ProcessId!.Value, cancellationToken: cancellationToken);
if (windows.Truncated || windows.Windows.Length != 1)
    throw new InvalidOperationException("Filter further by title or window identity.");

await client.SelectWindowAsync(windows.Windows[0].WindowId, cancellationToken);
var input = await client.WaitForElementAsync(new() { AutomationId = "InputText" }, cancellationToken: cancellationToken);
await client.SetElementValueAsync(input.ElementId, "Hello", cancellationToken);
```

Configuring unrestricted mode, default `rdp` scan-code transport, Worker-scoped `plainLayout` keyboard locking, flight recording, and 60 FPS shared-memory frame streaming via `WorkerStartOptions`:

```csharp
var startOptions = new WorkerStartOptions
{
    AllowAnyExecutable = true,
    DefaultTransport = "rdp",
    InputMethod = "plainLayout",
    LockInputMethod = true,
    EnableFlightRecorder = true
};
await using var gameClient = new AlongDeskClient(hostSession, workerPath, startOptions);
await gameClient.StartWorkerAsync(cancellationToken);
await gameClient.StartFrameStreamAsync(source: "client", maxFps: 60, cancellationToken: cancellationToken);
```

- Captures transfer directly in memory over the 1-hop Worker pipe (`WorkerResult.Result` metadata + `WorkerResult.Image` PNG bytes).
- Protocol errors surface as `ApiException` (`ApiException.Code`), and caller cancellation throws `OperationCanceledException`.
- `DisposeAsync` / `StopWorkerAsync` cleanly drains any in-flight startup or action, releases held inputs, stops the Worker, and leaves child applications running.
- For Python integration, see `AlongDeskWorkerBridge` and `AlongDeskFrameReader` in `examples/alongdesk_client.py`; for MCP integration, see [MCP & Computer Use](mcp-computer-use.md).

## 4. UIA Selectors and Actions

`ElementSelector` supports `AutomationId`, `Name`, numeric `ControlType` (e.g., Button `50000`, CheckBox `50002`, ComboBox `50003`, Edit `50004`, ListItem `50007`), `ClassName`, recursive `Ancestor`, and zero-based `Index`. String comparisons are exact and case-sensitive.

```csharp
var button = await client.FindElementAsync(new()
{
    Name = "Submit",
    ControlType = 50000,
    Ancestor = new() { AutomationId = "SettingsPanel" }
});
await client.InvokeElementAsync(button.ElementId);
```

- `FindElementAsync` throws `element_not_found` on zero matches, `ambiguous_element` on multiple matches without `Index`, and `element_search_incomplete` if scan limits are hit.
- `WaitForElementAsync` retries `element_not_found` for `1..90` seconds (default `15`) while failing fast on ambiguity.
- Supported pattern actions cover `Invoke`, `Value` (`SetValue`, including option matching on `ComboBox`), `Toggle`, `SelectionItem` (`Select`), and `ExpandCollapse` (`element.expand` / `element.collapse` via `CallWorkerAsync`), without silent coordinate fallbacks.
- Password controls mask `Name` and `Value` and reject pattern mutations (`password_element`). The `elementId` and capture handles reset after UIA mutations, window switches, or pause/resume—re-query before the next step.
