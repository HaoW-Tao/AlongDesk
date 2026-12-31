# RDP Child Session compatibility

**English** · [简体中文](rdp-child-session.zh-CN.md) · [README](../README.md) · [Controls and status](interfaces.md#rdp-frame-buffer-redirection) · [Earlier experiments](rdp-evidence.md)

Live measurements below are from the RDP build before integration. The 1.0.0 offline checks do not remeasure performance.

## Usage

This build keeps the native RDP ActiveX viewer, Child Sessions, manual interaction and automation from AlongDesk 0.9.0. The original viewer is the default. The following preferences are independent.

- **Frame buffer redirection (FBR)** offers System default, On and Off for the next connection. System default leaves the optional property untouched. A failed write triggers a fresh control before login. Unknown or mismatched readback after login keeps the connection open and displays a warning.
- **GPU shared texture preview** supports normal, PiP and ghost windows, crop and 1:1 sizing. Hiding stops capture. The RDP viewer stays in place until the first GPU frame. Capture failures return to RDP and expose a code in `preview.fallback`.
- **RDP refresh rate & connection frame interval** leaves Windows unchanged by default. Selecting a preset or custom refresh rate in `Hz` (`rdpRefreshHz`, or legacy `rdpFrameIntervalMs`) temporarily sets `DisplayRefreshRate` and `DWMFRAMEINTERVAL` (`max(1, 1000 / hz)` ms) under WinStations when connecting or reconnecting. Other simultaneous remote connections may be affected. The Host restores the original DWORDs or removes previously absent values on readiness, failure, disconnect or timeout. A 20-second timer, recovery helper and startup journal cover interrupted operations. Reattaching preserves apps without signing out. Actual refresh rates vary by hardware and OS scheduling.

Use `AlongDesk.exe --portable` for separate preferences in `%LOCALAPPDATA%\AlongDesk\rdp-lab.json` without installation or on-demand task registration. Builds still share account credentials, a single-instance lock and a pipe. Verify the active Host first.

## Login startup and input during tests

`AlongDesk.exe --preview-test` starts hidden and view-only with audio redirection off and in-memory preferences (`settingsPath` is null). Showing a view-only test viewer requests no activation. Check the Host and existing session first. Call `session.connect` as needed and reuse the session for viewer comparisons. The child requests `plainLayout`. Verify the effective keyboard layout and lock with `inputMethod.list` before keyboard tests.

Before a new login, the Host records eligible Run, Run32 and Startup folder entries, temporarily disables them through Windows StartupApproved and verifies the markers. Entries that are already disabled, controlled by policy or in an unfamiliar state are preserved. This does not cover every scheduled task, service or app restoration mechanism. Existing user processes are left alone.

Keep the session connected until automatic restoration about 90 seconds after readiness. Avoid calling `startup.restore` at ready. Check `appliedStartupPolicy`, `startupSettling`, `startupRestoreDue` and `recoveryError`. Only matching temporary markers are restored to their previous value or absence. Disconnect, logoff and exit can restore entries early.

## Implementation

Standard WGC in an opaque RDP GPU viewer checks the monitor under the viewer once a second. The child's reported refresh seeds the initial choice. Every half second the Host compares successful submissions with the monitor rate. It follows refresh at 97% or above and switches to immediate submission below 85%. The gap prevents frequent switches due to jitter. If at least a fifth of submissions take over 1.5 refresh periods, the Host backs off for four sampling windows. The timed interval starts after acquiring the texture and ends when Present returns. It includes CPU-side waiting and excludes the wait for the child.

The shared GPU WGC producer waits for the single texture to be available before draining buffered updates to the newest frame. A size change rebuilds the preview and resets its measurements. There is no resolution table or fixed sampling target. A display mode does not guarantee an application will provide that many distinct frames. The historical measurements below predate adaptive pacing.

`native/Preview.cpp` captures the entire RDP child desktop. WGC keeps the newest frame when updates accumulate. DXGI duplicates the primary output and composites separate pointers on the GPU, uploading shape changes only. Low latency submits immediately. Synchronized mode uses three buffers, a sync interval of 1 and a two-frame queue limit. DXGI failures trigger a WGC attempt before returning to RDP. See [controls and fallback](interfaces.md#rdp-frame-buffer-redirection).

Both processes select the same GPU by LUID. A D3D11 shared BGRA texture restricted to the current user and a keyed mutex transfer frames to the Host swap chain. The separate helper leaves the automation Worker stream available. Manual keyboard, mouse and wheel input stays on RDP. The viewer releases held input on focus loss, hiding and handoff. No per-window input messages, desktop switching or covering windows are involved.

## Built-in comparison and RDP-only throughput

[Usage](usage.md#compare-previews) · [API and metrics](interfaces.md#viewer-benchmark)

On 2026-12-21 the tests used one RDP Child Session, reconnecting to that session to change interval and FBR. The tool itself only switches previews. Each mode samples distinct IDs on the composed main desktop for three seconds after warmup. The scrolling pattern fills the child desktop. FBR was on. The source ran at 240 FPS except for the default interval at 144 FPS. The client measured 640×360 except for the 640×480 test at 1:1. Slashes separate two runs.

| Child desktop | Interval | Child Hz | Native RDP output FPS | RDP-only visible FPS |
|---|---:|---:|---:|---:|
| 2560×1440 | Default | 32 | 31.90 | 32.33 |
| 2560×1440 | 4 ms | 250 | 86.73 / 88.51 | 78.33 / 84.33 |
| 1920×1080 | 4 ms | 250 | 95.09 / 99.70 | 92.67 / 96.67 |
| 1280×720 | 4 ms | 250 | 107.72 / 118.83 | 108.00 / 118.67 |
| 2560×1440 | 3 ms | 333 | 79.25 | 68.33 |
| 1920×1080 | 3 ms | 333 | 108.06 | 103.33 |
| 1280×720 | 3 ms | 333 | 104.47 | 103.00 |
| 640×480 | 3 ms | 333 | 105.26 / 102.80 | 105.00 / 102.67 |

WGC also showed only 32.00 FPS at the default interval. Higher refresh exposed processing and presentation constraints. In the first 1440p run at 4 ms, [RemoteFX graphics counters](https://learn.microsoft.com/en-us/azure/virtual-desktop/remotefx-graphics-performance-counters) reported 229.64 input FPS, 142.25 server skips per second and 86.73 output FPS. The main desktop showed 78.33 distinct FPS. The skip category cannot identify a single hardware bottleneck. Sampling windows differ slightly. Reducing child resolution helped, but the peak of 118.67 FPS is specific to these short runs.

In the same 4 ms run WGC showed 203.00 FPS with 31.13 native FPS and 27.14% utilization on the busiest GPU engine. RDP alone used 33.15%. View-only eco brought the native counter to zero while the preview dropped to 32.67 FPS and the busiest engine to 15.63%. At 3 ms with FBR off, low-latency DXGI reached 217.67 FPS and WGC reached 215.00 FPS with native output at 32.80 / 32.52 FPS. Measurements include the pattern, sampling and background work. They cannot isolate the cost of RDP. Retest on the intended device.

PiP trials covered all five modes, resolution changes, cancellation by hiding and restoring preview settings. During the normal viewer retest the main desktop stopped delivering samples. An independent reader also reported zero samples over three seconds. Affected comparisons were excluded. The subsequent scoped display request, missing desktop update warning and incomplete sample checks passed build and offline tests. A full normal viewer retest with the display continuously on is still needed. Keep the display on and unlocked for sampling.

## Release build with the main display on

On 2026-12-21 we ran the release build in one RDP Child Session with a 2560×1440 scrolling test pattern. A 640×360 PiP client was visible on a 3840×2160, 240 Hz display. Each six-second run counted distinct frame IDs matched to source submissions on the composed main desktop. Median and P95 measure milliseconds from source submission through desktop composition, excluding panel response. Native FPS comes from Windows RemoteFX Graphics. GPU utilization and power average five whole-card samples per run including the generator, monitoring and background work.

| Mode | Source FPS | Interval ms | FBR | Visible FPS | Median ms | P95 ms | Native FPS | GPU % | GPU W |
|---|---:|---:|---|---:|---:|---:|---:|---:|---:|
| `wgc` | 144 | 3 | Off | 143.67 | 5.76 | 9.10 | 26.86 | 26.20 | 68.74 |
| `eco` | 144 | 3 | Off | 55.83 | 7.68 | 11.37 | 0.00 | 12.00 | 60.85 |
| `dxgi` | 144 | 3 | Off | 144.17 | 5.74 | 9.05 | 30.55 | 27.60 | 69.65 |
| `dxgi` | 240 | 3 | Off | 191.17 | 5.23 | 9.23 | 27.61 | 35.60 | 74.96 |
| `dxgi` | 240 | 3 | Off | 207.00 | 5.69 | 7.71 | 27.15 | 35.20 | 75.29 |
| `dxgiSync` | 240 | 3 | Off | 182.50 | 17.76 | 21.66 | 30.89 | 39.00 | 77.00 |
| `dxgi` | 240 | 3 | On | 165.67 | 5.50 | 8.74 | 21.71 | 27.40 | 72.11 |
| `dxgiSync` | 240 | 3 | On | 160.50 | 15.43 | 19.64 | 21.43 | 30.40 | 72.87 |
| `dxgi` | 240 | 4 | On | 193.33 | 6.91 | 8.27 | 22.40 | 26.80 | 71.00 |
| `dxgiSync` | 240 | 4 | On | 199.00 | 10.72 | 18.82 | 21.99 | 27.60 | 72.03 |
| `wgc` | 240 | 4 | On | 201.33 | 7.26 | 8.00 | 22.04 | 25.60 | 71.01 |
| `dxgi` | 240 | 4 | Off | 203.83 | 7.59 | 8.89 | 27.77 | 35.20 | 76.04 |
| `dxgiSync` | 240 | 4 | Off | 204.50 | 16.32 | 20.85 | 27.83 | 35.80 | 76.37 |

- **View-only power saving**. With a 144 FPS source, switching WGC to `eco` reduced native output from 26.86 FPS to zero and whole-card power by 7.89 W. Preview throughput also fell from 143.67 to 55.83 FPS, contributing to the power difference. Hiding the native control alone left graphics output active.
- **High refresh**. Two low-latency DXGI runs at 3 ms with FBR off showed 1,147 and 1,242 distinct frames. In the faster run the P99 interval between new frames was 9.08 ms, missing some refreshes at 240 Hz. WGC at 4 ms with FBR on showed 1,208 frames at lower power than either run. Synchronized presentation sometimes increased throughput and also added latency. Reducing native output alone does not guarantee high refresh.
- **Limits**. The earlier Show result of 238.71 FPS used a 2560×1440 viewer at 1:1, 3 ms, FBR on and synchronized presentation. Native output was about 97.5 FPS. The smaller viewer did not reproduce that result. A sample boundary can add one frame. All 13 runs passed occlusion, viewer activation and four reference patch checks. Two invalid IDs were excluded from the 3 ms FBR-on synchronized run. Some runs had one coalesced sample. These checks cannot establish game performance or rule out green and purple flashing.
- **Regression checks**. A fresh session passed 9/9 feature checks and 10/10 input checks each with `eco` and `dxgi`. Starting the Worker restores native output, so the tests do not establish interactivity while output is paused. Both new sessions verified 17 temporary startup disable markers and matching digests after automatic restoration. The test sessions were signed out and both temporary refresh values returned to their original absent state.

## Native display pause and high refresh

**Focus recovery**. An invisible system window can retain the foreground. The previous WinForms helper could stall selection and shutdown by posting a continuation to a thread with no message loop. If the foreground is empty or ordinary activation fails, the Worker now creates an off-screen Win32 tool window and checks that it owns the foreground. It verifies the target while the input queues are attached, then detaches, destroys the helper and checks the foreground and minimized state again. A failed attempt returns `focus_not_acquired` with [window diagnostics](executor-interface.md#windows-and-ui-automation) and sends no keyboard or mouse events.

On 2026-12-21 we checked the [RDP display update flag](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-rdpbcgr/0be71491-0b01-402c-947d-080706ccf91b) and [FreeRDP implementation](https://github.com/FreeRDP/FreeRDP/blob/master/libfreerdp/gdi/gdi.c). The flag selects stop or resume. The Host sends minimize or restore size notifications only to its own hidden ActiveX control. The measurements use Windows RemoteFX Graphics counters. They cannot identify specific messages on the wire.

**Visible comparison**. Same child session, 2560×1440 synthetic scroll at 144 FPS, 3 ms and FBR on. Each five-second run counted distinct frame IDs in a 640×360 view-only viewer on the composed main screen. Power is the whole GPU average.

| Control state | Child display | RDP output FPS | Visible FPS | GPU power |
|---|---:|---:|---:|---:|
| Temporary DisplayRefreshRate of 5 | 5 Hz | 6.23 | 11.0 | 61.70 W |
| WGC, output paused | 333 Hz | 0 | 56.6 | 62.03 W |
| WGC, output resumed | 333 Hz | 21.94 | 139.8 | 70.41 W |

`DisplayRefreshRate` also affected the child display. It was restored and remains outside the product. Power saving requests a pause after the first frame during view-only monitoring with no Worker, no takeover and no held inputs. Hiding, stopping, switching paths or registering a Worker restores output. Focus can change. Use a different mode when high refresh or continued interaction matters. Results vary by OS. The `rdpPauseRequested` field reports only the request.

**Host receipt comparison**. The main display went to sleep. A measurement build sampled two complementary frame ID rows asynchronously from the back buffer before presentation. Six seconds per run, 3 ms, FBR off. Distinct frames received by the Host cannot establish visible FPS. Latency ends at enqueueing the Host sample command, before display.

| Mode | Source FPS | Distinct frames/s at Host | Median ms | Native RDP output FPS | GPU power |
|---|---:|---:|---:|---:|---:|
| WGC | 144 | 143.5 | 3.84 | 26.86 | 56.00 W |
| WGC view-only power saving | 144 | 55.5 | 6.22 | 0 | 49.75 W |
| DXGI low latency | 144 | 144.0 | 3.50 | 31.08 | 55.62 W |
| DXGI low latency, two runs | 240 | 229.5 / 236.5 | 3.42 / 3.46 | 27.62 / 31.06 | 62.78 / 64.06 W |
| DXGI synchronized | 240 | 186.0 | 8.61 | 30.32 | 64.57 W |

Before duplicate pointer filtering, low-latency DXGI reached 237.5 / 236.0 FPS at the Host. No sustained gain from filtering was established. With FBR on, low-latency DXGI reached 167.83 FPS and RDP output reached 21.72 FPS. The earlier Show test used different software to measure 238.71 visible FPS. This build has yet to demonstrate sustained visible 240 FPS or zero native output at high refresh. The release omits the temporary measurement instrumentation.

## Initial compatibility build measurements

On 2026-12-21 a synthetic 2560×1440 scene scrolled at 144 FPS in a 1:1 picture-in-picture viewer. Each row used one session, sampling GPU first and RDP second for six seconds each. The original `tests/PreviewProbe.cpp` used GDI to read two complementary rows of frame IDs from the main screen and counted distinct IDs. Latency is measured in ms from submission to ID detection, including sampling overhead. Physical panel response and input latency were outside this measurement.

| New interval | FBR | Child display | Visible RDP FPS | Visible GPU FPS | RDP median / P95 | GPU median / P95 |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| System | On | 32 Hz | 30.33 | 31.50 | 12.07 / 18.63 | 11.02 / 14.84 |
| 3 ms | On | 333 Hz | 78.17 | 141.33 | 9.77 / 14.29 | 9.14 / 11.78 |
| 3 ms | System | 333 Hz | 67.83 | 141.67 | 17.51 / 27.36 | 8.33 / 12.06 |

The default child refresh rate constrained both paths on this PC. At the higher rate the GPU preview approached the 144 FPS source. The effective FBR value at system default was unknown. Single short runs cannot establish every cause or predict game performance.

Other live checks covered hidden reconnects with FBR on, default and off, fallback with a missing capture executable, switching between 1080p and 1440p, hiding, takeover state changes and RDP key and click receipt in the fixture. Early startup restoration during these runs prevented verification of the full suppression period.

## Reconnection and preview checks

Reconnecting can recreate the RDP display. On this machine reattaching without applying the 3 ms preference again dropped the reported rate from 333 to 32 Hz. The revised Host applies a custom interval on every connection and restores the machine setting at readiness. Reattachment preserved the same session and apps, with no new startup suppression cycle.

The monitor ran at 4K 240 Hz. The child desktop was 2560×1440 with FBR confirmed on. A 640×360 view-only PiP showed a pattern with complementary IDs. The DXGI reader copied only the ID and color strip from the composed screen and matched presentation timestamps to source submissions. FPS counts distinct IDs. Times are in milliseconds. Coalesced samples can undercount frames. Keep these measurements separate from the earlier GDI readings.

| Interval | Child display | Source FPS | Visible GPU FPS | GPU median / P95 | RDP FPS | RDP median / P95 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 15 ms | 66 Hz | 60 | 56.00 | 10.48 / 18.24 | — | — |
| 8 ms | 125 Hz | 120 | 114.00 | 6.94 / 10.61 | — | — |
| 4 ms | 250 Hz | 144 | 109.00 | 6.97 / 11.44 | — | — |
| 4 ms | 250 Hz | 240 | 203.33 | 5.71 / 9.78 | — | — |
| 3 ms | 333 Hz | 120 | 119.83 | 7.02 / 11.14 | 86.33 | 8.37 / 15.64 |
| 3 ms | 333 Hz | 144 | 138.67 | 7.18 / 10.55 | 82.50 | 9.82 / 14.95 |
| 3 ms | 333 Hz | 240 | 151.83 | 4.11 / 8.13 | — | — |

Each path ran for 12 seconds at 3 ms with the 120 FPS source and six seconds elsewhere. Dashes indicate unmeasured combinations. Rows were collected in stages with the same capture and presentation path. After fixing scaling on live resize, the final 120 FPS comparison yielded 2,040 GPU and 1,522 RDP composition samples with no invalid tags, occlusion, major color deviations or foreground activation of the preview.

On this PC 3 ms worked well with the 144 FPS source. At 240 FPS the 4 ms setting displayed more distinct frames than 3 ms. Reducing presentation queueing cut the median at 3 ms with a 240 FPS source from 23.39 to 4.11 ms, with visible throughput dropping from 170.83 to 151.83 FPS. This build favors latency. The system frame interval was restored.

- All 17 eligible startup entries had matching temporary markers. After automatic restoration the startup data matched its original digest. Reattachment left startup entries untouched. The restoration timer now starts after input method initialization. The foreground child app confirmed the plain English layout. View-only test windows request no activation until takeover.
- Nine successive reconnections across five settings retained the session without control errors or recovery failures. Missing capture helper, cropping and ghost mode returned to RDP. After six rapid switches and hiding the viewer there were no capture processes remaining at 1.2 seconds. A live resize now reapplies smart sizing.
- All 19 offline suites, 10 live input checks and 9 live feature checks passed. Coverage included SendInput and RDP, drag and drop, key chords, cleanup on exit, clipboard isolation and popup handling.

Build the fixture with `tests/build-preview-probe.cmd`. In a dedicated child test session launch `PreviewProbe draw SESSION FPS SECONDS source.csv` via `process.launch`. Run `PreviewProbe read HOST_PID SECONDS visible.csv` on the main desktop with a full-, half- or quarter-size client area. Keep the sampling window inside the draw period. Exclude obscured samples, invalid IDs and incorrect layouts. The color check covers only the four reference patches. It flags samples where at least two patches have a channel differing from its reference by more than 48.

Green and purple flashing has not been reproduced or confirmed fixed. Outstanding coverage includes affected devices, real workloads, sustained use, abrupt power loss, other Windows versions and GPUs, and physical keyboard and pointer use.
