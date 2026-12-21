# Earlier RDP experiments

**English** · [简体中文](rdp-evidence.zh-CN.md) · [Current changes and verification](rdp-child-session.md) · [README](../README.md)

The following measurements came from separate lab programs on December 20–21, 2026. The test PC ran Windows 11 25H2 with a 9800X3D, RTX 5070 Ti, 4K 240 Hz monitor and a mostly 2560×1440 child workload. Paths are relative to the original `AlongDeskLab` directory. Reports and run data remain there. See [current measurements](rdp-child-session.md) for the compatibility build.

| Original report | Observation | Design implication |
| --- | --- | --- |
| `实测报告.md`, `Lab.cs` | Explicit FBR off, on, on, off. Full-screen scrolling median submission-to-observation latency went from 19.18 to 15.00 ms and 31.21 to 31.38 FPS. Viewer 3D load rose. | Separate graphics function sampling supported a path change on that PC. This Host only reads the control property. Green/purple flicker was never reproduced. Cause and remedy remain open. |
| `帧率与数据路径实测.md`, `Bridge/实测报告.md` | The child reported 32 Hz by default. Shared texture reception was 31.50 FPS and 31.75 FPS after restoring defaults and creating another session. A temporary 8 ms interval with a 120 FPS source delivered 119.90 FPS to the receiver. | Child composition limits new frames. Count visible frames separately. |
| `Show/实测报告.md` | With a temporary 3 ms interval, distinct visible frames reached 119.95 and 143.81 FPS, or 238.71 FPS under stress. Minimization disrupted capture and control. | Short synthetic runs. Hiding the control and minimizing the Host behaved differently. |
| `Target/实测报告.md`, `Pointer/实测报告.md` | A static cover and hidden pointer reduced original output counters to zero in some runs. Dynamic topmost content resumed updates. One two-window trial stalled for about 738 ms. | Exclude covers, pointer suppression and attached input queues. |
| `Solo/实测报告.md` | With a temporary 3 ms interval, hidden control, no cover, child input and event-driven monitor WGC, visible rates were 119.67 and 142.79 FPS. RDP still reported about 31.62 FPS. Disconnect lost active display paths and system input. | Keep RDP connected. Chrome and game results measured capture changes only. Drop same-session desktop objects and per-window input. |

See the original `native/Beam.cpp` in each experiment, `Pointer/native/Pointer.inl`, `Solo/Active.cs` and `Solo/Preview.cs`. The Host excludes the experimental viewers, fixed adapter and size assumptions, measurement markers and input probes. Assess the separate headless architecture independently.
