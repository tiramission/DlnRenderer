# DlnRenderer — 项目实施规范

面向 Windows 10/11 的开源 DLNA Media Renderer：让手机、平板或其他 DLNA 控制端把视频、音乐
"投放"到这台电脑播放，界面用 WinUI 3。

**不是** Media Server（不共享本地媒体库），**不是** Miracast / AirPlay / Chromecast 接收器，
不做账号、云同步、遥测，不自行实现编解码器。不得把 Python 托盘程序套壳当作原生应用。

> 本文只写**约束**：做什么、不做什么、什么算完成。设计理由与验证证据在 `docs/`，
> 不要在本文重复。当前实现状态以 `README.md` 为准。

## 1. 技术栈

| 层 | 约束 |
| --- | --- |
| 语言 / 运行时 | C#，.NET 10（`global.json` 固定 SDK，允许滚动 feature band） |
| 界面 | WinUI 3 + Windows App SDK + XAML + MVVM；不得用 WebView 充当主界面 |
| 目标平台 | `net10.0-windows10.0.26100.0`，`TargetPlatformMinVersion` 17763；实际只发 x64 |
| 播放引擎 | libmpv（默认）与 libVLC，二者实现同一个 `IMediaPlayer`；UI 不得直接调用 native API |
| 依赖 | 版本集中在 `Directory.Packages.props`，不得浮动；新增依赖须记录用途、版本、许可证 |

不得为追新引入未经验证的预览版 SDK。**不得假设某个 libmpv/libvlc NuGet 包是官方包**——
引入前必须核实维护状态、许可证、原生二进制来源；native 许可证以构建选项为准，不看 NuGet 元数据。

## 2. 架构约束

```text
DlnRenderer.App        WinUI 3 界面：展示、设置、托盘、IPC 客户端。不持有播放器，不承载视频
DlnRenderer.Core       领域模型、播放状态机、IMediaPlayer、IPC 契约、设置
DlnRenderer.Dlna       SSDP、HTTP、SOAP、AVTransport、ConnectionManager、RenderingControl、GENA、DIDL
DlnRenderer.Player     MpvPlayer / VlcPlayer，实现 IMediaPlayer
DlnRenderer.Service    后台进程：播放会话、DLNA 宿主、IPC 服务端、原生视频窗口
```

依赖方向：`App → Core`；`Service → Core, Dlna, Player`；`Dlna → Core`；`Player → Core`。

- **Core 不得反向依赖 UI、网络实现或 native 代码。**
- 协议层不得引用原生播放器，否则无法脱离 libmpv 测试。
- 播放器与视频窗口归服务进程。**UI 退出不得中断播放**，重新打开 UI 必须复用已有服务。
- 同一份 `PlaybackStatus` 同时驱动 IPC 快照、GENA 事件与界面显示，三者不得各自维护状态。

## 3. IPC 约束

Windows Named Pipes，`PipeOptions.CurrentUserOnly`。

- 必带版本字段、请求 ID、4 字节长度前缀、消息大小上限、读超时。
- 线协议版本不匹配时**必须明确拒绝**，不得宽容处理——旧服务静默忽略新字段会让"已修好的缺陷"
  看起来没修好。快照带 build 号，界面据此提示"版本不一致"。
- 未实现的命令必须返回不支持错误，**不得静默成功**。
- 命令表与契约的单一来源是 `src/DlnRenderer.Core/Ipc/IpcProtocol.cs`，
  语义说明见 `docs/ipc-protocol.md`。**不要在本文维护命令清单**——它会过期。

播放状态模型必须区分：`Stopped` / `Playing` / `Paused` / `Buffering` / `Transitioning` / `Error`。

## 4. DLNA 协议约束

必须覆盖：SSDP 发现与公告、设备/服务描述、SOAP、DIDL-Lite、AVTransport、RenderingControl、
ConnectionManager 能力声明、事件通知、网络接口变化。

- **不得在未验证的情况下宣称符合 DLNA 认证。** 设备描述不写认证标记。
- **不得返回虚假状态。** 命令可以宽容（客户端时序古怪），但所有 `Get*` 必须来自播放器实时快照。
  未实现的能力（如 `SetNextAVTransportURI`）不得出现在 SCPD 里。
- 音量/静音作用于**播放器自身**，不得未经授权修改 Windows 主音量。
- 媒体 URI 只允许 `http`/`https`。放行 `file:` 或裸路径等于把 DLNA 接口变成任意本地文件读取入口。
- 不得把任意远程 URL 直接交给有本地文件访问能力的播放器而不做安全评估；不得为兼容性关闭 TLS 校验。
- 必须容忍元数据缺失、编码差异、未知 MIME、不完整 XML。XML 解析必须禁用外部实体。
- 协议面的兼容性取舍**每一条都有真实客户端故障背景**，改之前先读 `docs/protocol.md`。

## 5. 界面约束

- 现代 Windows 11 观感，不是 WinForms/WPF 风格的托盘工具。合理使用 Mica，注意版本兼容。
- 原生 WinUI 控件优先；统一颜色、间距、圆角、图标；支持深色/浅色/跟随系统。
- 必须有清晰空状态、加载状态、错误状态；支持高 DPI 与窗口尺寸变化。
- 关键交互支持键盘导航与无障碍语义（`AutomationProperties.Name`）。
- 设置必须持久化并校验无效输入。版本信息必须可见；许可证信息随安装包分发（`LICENSE`、
  `LICENSES/`、`THIRD-PARTY-NOTICES.md`），不要求做成界面。
- **UI 线程规则**：不在 UI 线程做阻塞网络请求或长时间播放初始化；不从后台线程改 XAML；
  使用 MVVM 与异步命令。

## 6. 生命周期与分发约束

- 服务是 UI 在用户会话里拉起的**普通后台子进程**。
- **不要安装 Windows Service**：SCM 托管会落到 session 0，没有桌面，建不出 GPU 交换链，
  投屏没有画面（已实测）。若确需，必须单独设计交互式会话、媒体输出、权限与安装卸载。
- 分发形式只有一种：**用户级 MSIX**。不为兼容性额外维护第二套安装方式。
- 停止服务必须先走 IPC `Shutdown`，不得直接 kill——硬杀会让 SSDP socket 进入 `TIME_WAIT`。
- 仅在必要时请求管理员权限。防火墙规则必须用途明确、可撤销，且只对专用/域网络开放。

## 7. 工作规则

1. **修改前先看实际代码与仓库结构**，不得假设文件存在或凭记忆假设 CLI 子命令存在。
2. **不得用空方法、硬编码成功、Mock 结果冒充真实功能**；不得为了通过编译禁用分析器、
   删除测试或吞掉异常。
3. **不得在没有实际执行的情况下声称构建、测试或打包成功。** 报告必须给出命令与结果。
4. 每个改动完成后执行构建与相关测试；交付时说明改动、验证命令、结果、已知问题。
5. 优先完成一个端到端可运行的小功能，而不是一次生成大量未验证代码。
6. 新增依赖记录用途、许可证、版本；重要架构选择记录理由与替代方案。
7. 遇到环境/网络/工具链问题，先给可复现的诊断信息，不得无限重试。
8. 需求有歧义时先说明影响并给出选项；非关键细节可采用合理默认值继续。

## 8. 测试约束

自动化测试必须覆盖：播放状态转换、IPC 消息解析与错误处理、DIDL-Lite 解析、SOAP 请求响应、
SSDP 报文解析、MIME 与协议能力匹配、服务启停与 UI 重连、播放器初始化释放、HTTP 媒体播放。

**真机验收**必须用至少两个不同实现的真实控制端（如 VLC、BubbleUPnP），覆盖发现、视频、音乐、
暂停恢复、停止、Seek、音量、元数据、网络中断恢复。

- 客户端没提供某项功能时，写"客户端未发送"，不得写"渲染器不支持"。
- **"代码存在" ≠ "测试通过" ≠ "真机验证通过"**，三者不得混用。
- 验证记录带日期与证据写入 `docs/testing.md`。

## 9. 完成的标准

一个功能只有在**构建通过、相关测试通过、并在真实链路上验证过**时才算完成。
未验证的部分必须如实标注为"未验证"，写在 `README.md` 的已知限制里，不得省略。
