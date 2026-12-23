# 应用场景与双桌面协作

[English](scenarios.md) · **简体中文** · [返回首页](../README.zh-CN.md) · [Host 与命令行接口](interfaces.zh-CN.md) · [通用 Agent 接入](computer-agent.zh-CN.md)

AlongDesk 最直接的用法是在子会话内运行需要窗口焦点与键鼠输入的软件，同时主桌面照常办公。更进一步，主子会话中的进程可通过本机命名管道与共享文件系统配合，组成流水线。

## 典型使用方式

| 场景 | 主会话 | 子会话 | 说明 |
| --- | --- | --- | --- |
| 日常工作 + 后台 GUI Agent | 编码、写文档、查阅资料、按需查看状态 | 执行表单填写、文件批处理、弹窗操作 | 主桌面保留物理光标与焦点，可随时暂停并人工接管 |
| 采集与后处理流水线 | 清洗上一批数据、调用模型分析、汇总报表 | 操作仅提供图形界面的软件导出下一批数据 | 直接通过共享磁盘传递文件路径与批次号，两步可重叠运行 |
| 行业/传统桌面软件批处理 | 调度任务队列、校验输出文件 | 逐份打开工程、处理模态提示框、导出结果 | 适用于支持在交互子会话中运行的桌面软件 |
| 文档与多媒体排版导出 | 执行命令行与 API 后处理 | 驱动桌面排版或编辑软件完成格式转换 | 有无头命令行接口的步骤直接在主会话跑，仅界面步骤放子会话 |
| 人工审核 + 后台自动化 | 审阅关键结果、调整参数、决定继续或中止 | 执行耗时界面流程，在审核节点暂停等待 | 通过 `computer.control`、`worker.pause` 或全局接管热键切换控制权 |
| 桌面 UI 自动化回归 | 编译候选构建、收集日志与截图 | 拉起待测 GUI 程序并执行交互验证 | 共用当前账户与软件环境（非全新系统的虚拟机） |

## 会话级并行机制

```mermaid
flowchart LR
    subgraph Main["主会话"]
        A["调度进程 / Agent / 数据后处理"]
        H["AlongDesk Host"]
        U["日常工作或人工审核"]
    end
    subgraph Child["子会话 (Child Session)"]
        B["AlongDesk Worker / 子会话脚本"]
        T["目标 GUI 应用窗口"]
        B --> T
    end
    A <-->|"RPC / MCP / CLI"| H
    H <-->|"命名管道"| B
    A <-->|"Worker 直连管道 / 共享文件"| B
    U --> H
```

同一会话内开多个线程并不会获得两套独立的键鼠焦点环境。AlongDesk 的 GUI 并行来自**两个独立的 Windows 交互会话**，各自拥有独立的前台活动窗口与输入队列。

同一子会话内部的多个前台任务仍共用该子会话的焦点，应按顺序排队执行。Windows 限制同一父会话同时只能维持一个活动且已连接的 Child Session，注销父会话会一并结束子会话（参见 [Microsoft Child Sessions 文档](https://learn.microsoft.com/en-us/windows/win32/termserv/child-sessions)）。

## 流水线示例

1. 主会话准备输入文件，为每项任务分配 `jobId` 与输出路径。
2. 子桌面就绪（`ready`）后，通过 `computer.act`（或 `AlongDeskWorkerBridge` / `AlongDeskClient`）在子会话启动或选中目标软件。
3. 子会话驱动界面完成处理并写出结果文件（也可配合 `message.send` / `message.receive` / `message.ack` 传递进度消息）。
4. 子会话继续执行下一批界面操作的同时，主会话直接读取共享磁盘上的上一批输出文件进行后续计算。
5. 遇到需要人工判断的异常状态时暂停执行器，由用户在查看窗口处理后恢复运行。

## 通信与隔离机制取舍

| 方式 | 用途 | 取舍 |
| --- | --- | --- |
| Host 管道 + Worker 直连双工管道 | 控制指令、托管 `computer.*`、1-hop 低延迟 UIA/键鼠/抓图 | 控制通道与动作通道分离，动作执行中仍可并发发送 `worker.cancel` / `pause` |
| WGC 零拷贝共享内存环形缓冲（`frame.start`） | `Global\AlongDesk-Frame-<SID>-<workerId>` | Python / C# 直接零拷贝读取 30～60 FPS BGRA 帧，省去重复 PNG 编解码 |
| 应用配置目录隔离（`profileName`） | `%LOCALAPPDATA%\AlongDesk\profiles\<name>` | 按进程注入独立 `APPDATA`/`LOCALAPPDATA`/`TEMP`，化解同款软件用户目录锁冲突 |
| 可选文本剪贴板重定向 | 设置中的 `redirectClipboard` | 默认关闭，防止子桌面操作覆盖主桌面剪贴板内容 |

## 运行边界

- **共享账户与全局锁**：系统服务、注册表或跨会话全局互斥体仍会被同机程序感知；使用 `profileName` 或软件自带的数据目录参数（如 `--user-data-dir`）可解决大多数用户配置锁冲突。
- **共享硬件资源**：主子会话共用 CPU、GPU、内存、磁盘与网络带宽。
- **保持显示连接**：运行后台 GUI 自动化时请保持连接并将窗口隐藏至托盘（或使用 `pip` / `ghost` 模式）；断开连接、锁屏或系统休眠会中断图形渲染。
- **幂等与恢复**：带副作用的业务步骤应结合 `operationId` / `jobId` 记录进度，中断后先观察应用实际状态再决定是否补发动作。
