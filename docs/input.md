# Keyboard, Mouse and IME on Both Routes

**English** · [简体中文](input.zh-CN.md) · [README](../README.md) · [Worker Interface](executor-interface.md) · [Managed Agent Protocol](computer-agent.md)

Choose `route` in `host.start`, `session.connect` or `computer.open`. The GPU viewer centers a scaled desktop or crop. Bars ignore new presses. A drag clamps at the image edge and an outside release still ends it. For manual `viewer.set {"relativeMouse":true}` or Ctrl+Alt+M, focus the first interactive frame. Esc, losing focus and resuming automation release the cursor. Horizontal `input.scroll` uses `horizontal:true` and a signed delta.

`button` supports `left/right/middle/x1/x2` for click, drag, down and up. With `transport:"rdp"`, side buttons, horizontal wheel and relative movement use the local Worker on RDP or the authenticated Seat on Full. The result exposes `effectiveTransport:"sendInput"`. Keep the same requested transport through a gesture. Manual relative capture is a separate [viewer setting](usage.md).

Applies to AlongDesk 1.0.1 (protocol `0.9`). Ensure the child desktop is `ready` (with the Host running on the interactive `WinSta0\Default` desktop) before starting a Worker and selecting a target window. Pointer coordinates use pixels from the latest `window.capture` PNG.

On Full, the compatibility transport `rdp` forwards scan codes, absolute moves, buttons and vertical wheel events to Seat. `input.forward` reports `transport`, `effectiveTransport`, `sessionRoute` and `inputReleased`. Each `receipt` contains `sequence`, `executed`, `heldKeys`, `heldButtons`, `errorCode` and `inputReleased`. A partial or missing receipt requires checking the current state before retrying. Losing viewer focus releases only manual holds. Pausing or stopping the Worker releases only its holds. Windows input integrity restrictions still apply.

## 1. Two Input Transports

Each `input.*` call uses `transport` (defaulting to the Worker's `--default-transport`, which is `"sendInput"` unless configured otherwise). Failures never silently switch transports or replay events. If the Host is isolated off `WinSta0\Default`, `"rdp"` fails explicitly with `host_desktop_isolated`.

| Capability | `sendInput` | `rdp` |
| --- | --- | --- |
| Key names, chords, raw scan codes, hold/release, repeats | Yes | Yes (delivers scan codes over the child-session RDP sink) |
| Clicks, mouse hold/release, absolute paths, drag-and-drop | Yes | Yes (works while the viewer window is hidden) |
| Vertical wheel scrolling | Yes | Yes |
| Deterministic Unicode typing (`input.type`) | Yes (batched chunks when `intervalMs == 0`) | Not supported (`input_transport_unsupported`) |
| Side buttons, relative motion and horizontal wheel | Yes | Child-side `SendInput` |

For ordinary keys, left/right/middle buttons, absolute motion and vertical wheel, the `rdp` route delivers events through the Host connection's `IMsRdpInputSink` without moving the main-desktop cursor, activating the Host window, or installing kernel drivers. The Worker still verifies focus and geometry first, then forwards batches through internal `input.forward`.

## 2. Methods and Parameters

Pointer methods require `captureId`; keyboard methods (`input.keyDown`, `input.press`, `input.type`) can omit `captureId` when a window is already selected. By default, an input call consumes the current `captureId`; pass `keepCapture: true` to reuse it while window geometry and focus remain unchanged.

| Method | Parameters | Behavior |
| --- | --- | --- |
| `input.keyDown` | `key` (or `scanCode`/`extended`), optional `captureId`, `keepCapture`, `mode`, `transport`, `repeat`, `holdMs` | Holds a physical key across calls (`repeat: true` repeats an already held key) |
| `input.keyUp` | `key` or `scanCode`/`extended`, optional `keepCapture` | Releases a key held by this Worker on its original transport without needing a capture |
| `input.press` | `key` (1–4 key chord like `CTRL+S`) or `scanCode`/`extended`, optional `durationMs`, `repeatCount`, `intervalMs` | Presses, holds for `durationMs` (`0..5000`), and releases |
| `input.mouseDown` | `captureId`, `x`, `y`, `button` (`left/right/middle/x1/x2`), `transport`, optional `holdMs` | Moves to `(x,y)` and holds the mouse button |
| `input.mouseUp` | `button` (default `left`) | Releases the held mouse button without moving the cursor or requiring a capture |
| `input.move` | `captureId`, `x,y` or `path:[{x,y},...]`, `durationMs`, `transport` (or `mode:"relative",dx,dy`) | Moves along 1–128 points while preserving held modifiers/buttons |
| `input.click` | `captureId`, `x`, `y`, `button`, `count` (`1..12`), `durationMs`, `transport` | Single, double, or multi-click |
| `input.drag` | `captureId`, `x,y` start + `endX,endY` or `path`, `durationMs` (`0..5000`), `button`, `transport` | Presses button at start, follows path, and releases |
| `input.hover` | `captureId`, `x`, `y`, `durationMs` (default `600`), `transport` | Moves to `(x,y)` and waits without clicking |
| `input.scroll` | `captureId`, `x`, `y`, `delta` (`-1200..1200`, `+120` = one notch up/right), `horizontal`, `count`, `intervalMs`, `transport` | Scrolls vertical or horizontal wheel |
| `input.type` | `text` (up to 4000 chars), optional `intervalMs`, `captureId`, `keepCapture` | Inserts Unicode text directly without overwriting clipboard or triggering IME composition |

- Named keys default to `mode: "virtualKey"` (`mode: "scanCode"` maps via the target thread's keyboard layout; C# `KeyInput` defaults to `scanCode`). Raw `scanCode` accepts decimal Set-1 make codes `1..127` with optional `extended: true`.
- In window captures (`source: "screen"` or `"window"`), pointer coordinates are checked against the target window and its same-thread popups via live `WindowFromPoint` hit-testing. In full-desktop captures (`source: "desktop"`), cross-window clicking and dragging are supported across allowed executables.
- For managed `computer.act` receiver tracking and modal handoff behavior, see [UI Changes During Input](computer-agent.md#ui-changes-during-input).

## 3. Held Inputs and Automatic Lease Cleanup

- In managed `computer.act`, `input.keyDown` and `input.mouseDown` carry a bounded lease `holdMs` (`1..120000`, default `10000` ms); pass `renew: true` on the same key/button and transport to extend an active lease without sending a duplicate press.
- `input.press` inherits modifiers already held on the same transport without releasing them afterward.
- `keyUp` and `mouseUp` release only keys/buttons owned by the current Worker, using the exact scan code and transport recorded at press time.
- Worker pause, stop, cancellation and client exit automatically release held inputs. The Host cleans up RDP holds after an unexpected Worker exit. Action errors also release held inputs except for `window.select` and `window.capture`, which never inject key or mouse events, including releases.
- Capturing screenshots or reading UIA trees is allowed while keys/buttons are held; switching windows, resizing windows, UIA writes, and `input.type` require releasing held inputs first (`input_busy`).

Example `Shift + End` selection in C#:

```csharp
async Task<string> CaptureId() =>
    (await client.CallWorkerAsync("window.capture")).Result.GetProperty("captureId").GetString()!;

var shift = new KeyInput { Key = "SHIFT_L", Transport = "rdp" };
try
{
    await client.KeyDownAsync(await CaptureId(), shift);
    await client.PressAsync(await CaptureId(), new() { Key = "END", Transport = "rdp" });
}
finally
{
    await client.KeyUpAsync(shift);
}
```

## 4. Game Keys and Chinese IME Composition

New child sessions default to `inputMethodPolicy: "preserve"`, keeping the user's normal Chinese/regional IME habits intact.

When games, shortcut-heavy tools, or agents need physical keys without IME candidate popups intercepting keystrokes:

1. **Dynamic per-Worker or per-session lock (recommended)**: call `inputMethod.set` without needing to pause the Worker (provided no inputs are currently held):

```powershell
$state = .\alongdeskctl.exe session.status | ConvertFrom-Json
if (-not $state.ok -or -not $state.result.ready) { throw 'Child desktop must be ready.' }
$sid = $state.result.childSessionId
@{ sessionId = $sid; id = 'plainLayout'; locked = $true; scope = 'worker' } |
    ConvertTo-Json -Compress | .\alongdeskctl.exe inputMethod.set --stdin
```

- `id: "plainLayout"` activates an enabled plain US/Latin layout inside the child session (loading `00000409` via `LoadKeyboardLayoutW` inside the child session if needed, without modifying main-desktop settings or registry defaults).
- `scope: "worker"` automatically unlocks when the current Worker stops; pass `{"sessionId": $sid, "clear": true}` or `id: "none"` to unlock manually, and `inputMethod.list` to inspect available layouts and TSF profiles.
- Note: managed `computer.open` locks `plainLayout` automatically for the duration of the task and restores the previous IME on `computer.close` unless `"inputMethod": "preserve"` is specified.

2. **Global default setting**: set `inputMethodPolicy` to `"plainLayout"` in Host Settings or `settings.set` to lock plain layout on every new child-session connection.

When testing actual IME composition (such as Microsoft Pinyin), select the IME profile via `inputMethod.set` and send individual `input.press` keys (`transport: "rdp"`), observing candidate strings before pressing Space, Enter, or a digit key.

## 5. RDP Input vs. Physical HID Devices

The `rdp` route injects keyboard, mouse, and wheel events through Windows Remote Desktop's [IMsRdpInputSink](https://learn.microsoft.com/en-us/windows/win32/termserv/imsrdpinputsink) rather than `SendInput`. While events travel through the session's RDP input channel rather than Win32 `LLMHF_INJECTED` `SendInput`, [Raw Input device enumeration](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getrawinputdevicelist) still distinguishes RDP devices from local USB HID hardware. Kernel Virtual HID Framework ([VHF](https://learn.microsoft.com/en-us/windows-hardware/drivers/hid/virtual-hid-framework--vhf-)) devices route to the physical console rather than a specific Child Session, so AlongDesk ships no kernel drivers and modifies no system signing policies.
