# 架构决策记录

本文件记录**为什么这样设计**，以及每个决定在真机上验证到什么程度。凡未在本机验证的内容
一律标注为"未验证"，不做推断性结论。验证的完整证据见 [`testing.md`](testing.md)。

- 最近更新：2026-12-01（分发形式收敛为单一 MSIX 渠道）

| 节 | 内容 |
| --- | --- |
| §1 | 环境与工具链（实测） |
| §2 | 模块划分与依赖方向 |
| §3 | DLNA 协议层为什么自研 |
| §4 | libmpv 接入：来源、许可证判定、渲染方案、线程模型 |
| §5 | DLNA 协议覆盖与关键设计决定 |
| §6 | 局域网发现失败的五个根因（真实手机控制端） |
| §7 | 投屏窗口：全屏、置顶、嵌入；托盘图标与托盘菜单 |
| §8 | GENA 事件订阅与 RenderingControl |
| §9 | 媒体能力边界 |
| §10 | 分发与运行形态（MSIX 单一渠道） |
| §11 | 许可证与可复现发布 |
| §12 | 双播放内核与播放界面重构 |

---

## 1. 环境与工具链（实测）

| 项目 | 实测值 | 验证方式 |
| --- | --- | --- |
| 操作系统 | Windows 11 专业版，Build 26300 | `Get-CimInstance Win32_OperatingSystem` |
| 进程架构 | win-x64 | `dotnet --info` |
| .NET SDK | 10.0.402（`global.json` 固定，允许滚动 feature band） | `dotnet --list-sdks` |
| .NET 运行时 | Microsoft.NETCore.App 10.0.13 | `dotnet --info` |
| Windows SDK | 仅 10.0.28000.0 | `ls "C:\Program Files (x86)\Windows Kits\10\Include"` |
| Visual Studio / Build Tools | **未安装** | `C:\Program Files\Microsoft Visual Studio` 不存在 |
| winapp CLI | 0.7.1（CI 钉 0.7.1） | `winapp --version` |
| Windows App Runtime | 2.7.0.0（x64/x86）已安装 | `Get-AppxPackage *WindowsAppRuntime*` |

**结论**：没有 Visual Studio 也能构建与运行 WinUI 3 —— `Microsoft.Windows.SDK.BuildTools` 与
`Microsoft.WindowsAppSDK` 以 NuGet 形式提供 MSBuild 目标与工具。

### 1.1 winapp 的可用命令与模板

`winapp --help` 实际列出：`init`、`new`、`restore`、`update`、`package`、`sign`、`az-sign`、`cert`、
`manifest`、`embed-identity`、`create-external-catalog`、`create-debug-identity`、`store`、`tool`、
`get-winapp-path`、`run`、`unregister`、`target`、`find-api`、`find-ui`、`ui`。

`winapp new --list` 可用模板：`winui`、`winui-lib`、`winui-mvvm`、`winui-navview`、`winui-tabview`、
`winui-unittest`，以及实验性 Reactor 模板。

本仓库实际使用：`new`、`run`、`unregister`、`package`、`cert`、`tool`、`get-winapp-path`、`ui`。

### 1.2 一个值得记住的坑：`winapp new --output .` 无输出

**不是卡死，也不是模板损坏**：命令因"输出目录非空"被拒绝，退出码 `2`，而错误信息**只写到 stderr**。

| 场景 | 退出码 | 结果 |
| --- | --- | --- |
| 非空目录（哪怕只有一个 `out.log`） | 2 | stderr 报"目录非空"，未生成任何文件 |
| 真正空目录 | 0 | 正常生成 |
| 非空目录 + `--force` | 0 | 正常生成，**且不删除原有文件** |

因此不要把 stdout/stderr 重定向到待生成目录内；也不要只捕获 stdout 就判断"命令没反应"。

**本项目采用的做法**是把 App 工程生成到子目录：

```powershell
winapp new --template winui-mvvm --name DlnRenderer --output src/DlnRenderer.App
```

`--name DlnRenderer`（而非 `DlnRenderer.App`）是有意为之：模板会把带点的名称转义成
`RootNamespace = DlnRenderer_App`，污染所有命名空间。

### 1.3 依赖版本锁定

模板生成的工程使用 `Version="*"` 浮动版本，已全部改为 `Directory.Packages.props` 集中固定。

`packages.lock.json` **只对 App 项目启用**：

- WinUI 工程的还原始终带 `RuntimeIdentifier`（模板默认 win-x64，`winapp` 还会额外传 `-r win-x64`），
  锁文件因此稳定；
- 类库/测试项目会被 `winapp` 以带 RID 和不带 RID 两种方式还原，锁文件必然产生 `NU1004`。
  它们的版本由中央包管理精确固定。

升级流程：改 `Directory.Packages.props` → `dotnet restore src/DlnRenderer.App/DlnRenderer.csproj --force-evaluate`
→ 审查锁文件 diff → `dotnet restore DlnRenderer.sln --locked-mode` + 完整构建与测试。

---

## 2. 模块划分与依赖方向

| 项目 | 职责 | 依赖 |
| --- | --- | --- |
| `DlnRenderer.App` | WinUI 3 界面：状态展示、设置、托盘、IPC 客户端。**不持有播放器，不承载视频** | Core |
| `DlnRenderer.Core` | 领域模型、播放状态机、`IMediaPlayer`、IPC 契约、设置、防火墙判定 | 无（不引用 WinUI 或 native） |
| `DlnRenderer.Dlna` | SSDP、HTTP、SOAP、AVTransport、ConnectionManager、RenderingControl、GENA、DIDL | Core |
| `DlnRenderer.Player` | `MpvPlayer`（P/Invoke libmpv）与 `VlcPlayer`（LibVLCSharp），实现 `IMediaPlayer` | Core |
| `DlnRenderer.Service` | 后台进程：播放会话、DLNA 宿主、IPC 服务端、原生视频窗口 | Core, Dlna, Player |

`Core` 不反向依赖任何上层。协议层不引用原生播放器，因此可以脱离 libmpv 测试。

### 2.1 进程职责

`DlnRenderer.Service.exe` 是常驻后台进程，持有播放器与视频窗口。`DlnRenderer.App` 只做展示与
IPC 控制。理由：AGENTS.md 要求「UI 退出不应导致服务停止，服务负责播放引擎协调」。若视频仍渲染在
UI 进程里，关闭窗口就必然中断画面，两种要求无法同时成立。

实测：关闭 UI 后服务仍存活、仍可被发现与描述；重新打开 UI 会**复用**同一服务实例。

### 2.2 状态机是唯一状态源

`PlaybackStateMachine` 守卫所有状态转换，`PlaybackStateRules` 显式列出合法转换表。
同一份 `PlaybackStatus` 同时驱动 IPC 快照、GENA 事件与 UI 显示，三者不会互相矛盾。

设计取舍：

- 同状态重复转换视为幂等空操作 —— 控制端常重复下发 Play/Pause，拒绝会产生虚假 DLNA 错误。
- `Error` 不允许直接回到 `Playing`，必须先 `Transitioning`（重新加载）或 `Stopped`。
- 枚举有效性检查在"同状态即合法"之前 —— 否则未定义值 `(PlaybackState)42` 自比较会被放行
  （实测缺陷，已有测试覆盖）。

---

## 3. DLNA 协议层为什么自研

AGENTS.md 要求先评估"复用现成开源 renderer"。调研限制与结论：

**调研限制**：本机 DNS 把 `github.com` 解析到保留地址 `198.18.0.99`，无法访问 GitHub 源码与
许可证文件。因此**无法核实 AGENTS.md 提到的 MiniCast 的源码结构、许可证与维护状态**，
故不将其作为已核实的复用方案。

可用于交叉印证的同类实现是 **Macast**（Python + mpv 的 DLNA Media Renderer）：
PyPI 元数据实测 `license = GPL3`，版本 0.65.post1。

| 维度 | A. 复用现成 renderer 后端 | B. C# 自研（采用） |
| --- | --- | --- |
| 协议覆盖 | 起点较高 | 需自行实现，但可精确控制支持范围 |
| 与进程模型的契合 | 差：Macast/minicast 一类把"协议 + 托盘 UI + 播放"耦合在同一进程，剥离 UI 需改源码 | 好：协议层天然可放进独立 Service 进程 |
| 许可证 | 高风险：已核实的同类实现为 GPL-3.0 | 可控：仅受 libmpv 构建方式约束 |
| Windows 部署 | 需携带 Python 运行时或改造为原生进程，与 MSIX 协调困难 | 单一 .NET 运行时，与 WinUI 3 同栈 |
| 维护成本 | 上游停更 / 分叉后长期维护；跨语言调试成本高 | 全部自有代码，测试可控 |

**决策**：采用方案 B。理由：无法核实候选复用项目的许可证与可剥离性，而"未验证即复用"违反
AGENTS.md 的调研要求；已核实的同类实现为 GPL-3.0；本项目要求协议后端与 UI、播放器解耦并独立进程运行。

**明确不承诺**：DLNA 认证合规。设备描述不写入 `X_DLNADOC` 认证标记。

---

## 4. libmpv 接入

### 4.1 二进制来源与许可证（实测，非推断）

| 项 | 结论 |
| --- | --- |
| 使用中的二进制 | `libmpv-2.dll`，118 MiB，x64（PE `Machine=0x8664`） |
| 版本 | `mpv v0.42.0-239-g6a9819831`（Scoop `mpv-dev` 包 `20261130-git-6a98198312`） |
| 上游来源 | `zhongfly/mpv-winbuild` 的 `mpv-dev-x86_64-20261019-...7z`（第三方构建） |
| SHA-256 | `e5812fbab5c376a7a05cd7065b9934bc92854bf8f94dadf69e6a544a8a62f7a1` |
| 构建选项 | `mpv-configuration` 实测**不含** `-Dgpl=false` → **GPL-2.0-or-later** |
| 本地存放 | `src/DlnRenderer.Player/native/x64/`，已被 `.gitignore` 排除，不入库 |
| 获取方式 | `scripts/fetch-libmpv.ps1`（校验哈希 + 写 `libmpv.provenance.json`） |

头文件 `client.h` 为 ISC 许可（允许任意绑定），而 mpv core 默认仍是 GPLv2+，除非以 `-Dgpl=false`
构建。本项目只使用头文件中的 C API 声明，因此绑定代码本身不受 GPL 传染；受约束的是链接/分发的
native DLL。

**已排除的"看似 LGPL"来源**：NuGet 包 `Endpne.LibMPV.Windows` 0.41.0 的 nuspec 声明
`LGPL-2.1-or-later`，但下载并实测其 `build/x64/libmpv-2.dll` 的 `mpv-configuration`
**同样不含** `-Dgpl=false`，即实际为 GPL 构建。
**结论：不能以 NuGet 元数据判断 native 许可证，必须以构建选项为准。**

另：Scoop `mpv` 包是**静态单文件构建**（`mpv.exe`），不含 `libmpv-2.dll`，不能用于嵌入；
必须用 `mpv-dev` 包或自行拉取。

### 4.2 播放器模块结构

`src/DlnRenderer.Player`（`net10.0-windows`，不依赖 WinUI）：

| 文件 | 职责 |
| --- | --- |
| `Mpv/MpvNative.cs` | 仅声明实际用到的 C API；UTF-8 参数编组；错误文本 |
| `Mpv/MpvInteropTypes.cs` | event/property/end-file 结构体与枚举镜像 |
| `Mpv/MpvPlayer.cs` | `IMediaPlayer` 实现：初始化、事件循环、状态机接入、命令、释放 |
| `Mpv/MpvPlayerOptions.cs` | 窗口句柄、vo/ao 覆盖、硬解、节流间隔、日志级别 |
| `Mpv/MpvStateMapper.cs` | 纯函数：native 信号 → 领域状态（可单测） |
| `Mpv/PositionThrottle.cs` | 纯逻辑：进度节流（可单测） |
| `Mpv/MpvVideoSurface.cs` | Win32 子窗口，作为 mpv 的 `wid` 输出目标 |
| `Vlc/*` | 第二内核，见 §12 |

接口为 Core 中的 `IMediaPlayer`，UI 与 DLNA 层只看到领域模型，不接触 native API。

### 4.3 视频渲染方案对比

| 方案 | 结果 |
| --- | --- |
| libmpv render API（`render.h` + D3D11/ANGLE + `SwapChainPanel`） | 合成效果最好，但需要 Composition/交换链互操作层，代码量与失败面显著增加；首版不采用 |
| **HWND 子窗口 + `wid`**（已采用） | 实现最小：创建 Win32 子窗口作为视频区域，mpv 直接绘制；已验证可播放、可缩放、可释放 |
| 独立顶层窗口同步位置 | 需要自行管理激活、层级、生命周期；不比子窗口简单 |
| 直接把顶层 WinUI HWND 交给 mpv | mpv 会占据整个窗口绘制区，与 XAML 内容冲突 |

已知约束（实测）：WinUI 3 把 XAML 内容托管在 `Microsoft.UI.Content.DesktopChildSiteBridge` 子窗口中；
视频窗口与其同级，**层级会互相覆盖**。已通过在每个尺寸/可见性变更时 `SetWindowPos(HWND_TOP)` 置顶。
视频区域**不能被 XAML 覆盖**——这正是嵌入模式把控制面放在舞台下方、而不是叠在画面上的原因（§7.7）。

### 4.4 状态同步与线程模型

- mpv 事件循环跑在专用后台线程，只在该线程读取 native 事件。
- 领域状态由 `PlaybackStateMachine` 守卫；native 信号先经 `MpvStateMapper` 映射，再 `TryTransitionTo`，
  非法跳转被拒绝并记录。
- 加载期间使用显式 `_loadPending` 标记：`idle-active` 在新文件加载完成前仍是旧值，
  直接映射会把状态错误地拉回 `Stopped`（实测并修复）。
- 进度事件按 250 ms 节流；状态/轨道/音量变化立即发布；相同状态记录去重。
- `StatusChanged` 在 mpv 线程触发，App 通过 `DispatcherQueue.TryEnqueue` 回到 UI 线程。
- 命令在 `Task.Run` 中执行，UI 线程不阻塞。
- 释放：置位停止标记 → `mpv_wakeup` → 有界等待（3 s）事件线程退出 → `mpv_terminate_destroy`；
  重复调用安全。

### 4.5 接入时发现并修复的缺陷

1. 加载竞态：`LoadAsync` 在 mpv 尚未上报新文件前就发布了状态，`idle-active=true` 把 `Transitioning` 拉回 `Stopped`。
2. 轨道判定：用 `vid`/`aid` 判断音视频类型不可靠——它们是选择项（默认 `auto`），纯音频文件也被判为视频；
   改为解析 `track-list` 并忽略 `albumart`。
3. 替换播放：旧文件结束事件会清掉"加载中"标记，使新媒体卡在 `Stopped`；已区分替换与真实结束/错误。
4. 层级：WinUI 内容桥接窗口会盖住视频子窗口；已在尺寸/可见性变化时重新置顶。

---

## 5. DLNA 协议覆盖与关键设计决定

### 5.1 协议覆盖（仅声明已实现的部分）

| 能力 | 状态 |
| --- | --- |
| SSDP 应答：`ssdp:all`、`upnp:rootdevice`、`MediaRenderer:1`、`uuid:<udn>`、三个服务类型 | 已实现；6 个目标全应答，真实客户端已验证 |
| `ssdp:alive` / `ssdp:byebye` 公告 | 已实现（启动、周期 30 s、优雅退出） |
| 设备描述、AVTransport / ConnectionManager / RenderingControl 的 SCPD | 已实现 |
| AVTransport：`SetAVTransportURI`、`Play`、`Pause`、`Stop`、`Seek`、`GetTransportInfo`、`GetPositionInfo`、`GetMediaInfo`、`GetDeviceCapabilities`、`GetTransportSettings`、`GetCurrentTransportActions`、`Next`、`Previous`、`SetPlayMode` | 已实现（后三者为 no-op） |
| ConnectionManager：`GetProtocolInfo`（277 条格式声明）、`GetCurrentConnectionIDs`、`GetCurrentConnectionInfo` | 已实现 |
| RenderingControl：`GetVolume`、`SetVolume`、`GetMute`、`SetMute`、`ListPresets`、`SelectPreset` | 已实现；`GetVolumeDB` 系列未实现且未声明 |
| GENA：`SUBSCRIBE` / 续订 / `UNSUBSCRIBE`，`LastChange` 事件 | 已实现；**真实客户端订阅仍失败**（§8.7） |

**不声明**：`SetNextAVTransportURI`（无播放队列）、DLNA 认证标记（未做认证）。
协议面的兼容性取舍细节见 [`protocol.md`](protocol.md)。

### 5.2 关键设计决定

1. **媒体 URI 只允许 `http` / `https`。**
   `file:` 与裸 Windows 路径（`C:\...`）都会被 `Uri` 解析为 file scheme，若放行，DLNA 控制接口就变成了
   任意本地文件读取入口。实测两个用例（`file:///...`、`C:\media\a.mp4`）均被拒绝。
2. **错误码如实上报，但"命令宽容、状态诚实"。**
   - `InstanceID != 0` → `718`；非法 URI / 参数 → `600` / `402`；未知 action → `401`。
   - **未设置媒体时的 `Play`/`Pause`/`Seek` 不报错**：客户端会在 `SetAVTransportURI` 之前恢复进度、
     续播上次会话，报 `701` 等于让手机立刻显示投屏失败。实现是记日志后忽略。
   - 但所有 `Get*` 的返回值仍来自播放器实时快照 —— 命令被宽容了，状态没有被伪装。
   - IPC 侧同样不伪装：无媒体时 `Play` 返回失败，而不是"成功但状态仍是 Stopped"。
3. **`Stop` 保留当前 URI**（符合 AVTransport 语义），因此 `Play` 需要检测"有 URI 但播放器已卸载"并重新加载。
   这是实测发现的真实缺陷：直接 `Play` 会成功返回，但 mpv 里没有任何媒体。
4. **按网卡给出 LOCATION。**
   每个 SSDP socket 都用自己的本地地址生成 `LOCATION`，HTTP 绑定 `0.0.0.0` 接收所有网卡。
   实测发现本机存在 `198.18.0.1`（VPN/隧道保留段），若被选中，局域网控制端无法访问其描述 URL；
   已在网卡选择中排除 `198.18.0.0/15`、`169.254.0.0/16`、`Tunnel` 类型，并优先以太网/Wi-Fi。
5. **命名管道缓冲必须显式设置。**
   `PipeOptions.Asynchronous` 的默认缓冲区很小；服务端推送快照与客户端下发命令同时发生时，
   两个方向都会被填满并互相等待，表现为 IPC 测试挂起。服务端统一使用
   `IpcProtocol.PipeBufferBytes`（256 KiB）。
6. **IPC 安全**：`PipeOptions.CurrentUserOnly`，只允许当前用户连接；消息带版本、请求 ID、
   4 字节长度前缀、64 KiB 上限与 30 s 读超时。

完整契约（消息形状、命令表、版本协商、`VideoTarget` 字段语义、排查日志行）见
[`ipc-protocol.md`](ipc-protocol.md)。这里只记一条容易重犯的运维约束：**UI 与服务是两个可执行文件，
必须同版本**。旧服务会静默忽略不认识的字段（如 `VideoTarget.Enabled`），于是"已修好的缺陷看起来没修好"；
线协议版本不匹配会被明确拒绝，快照里的 `ServiceBuild` 让界面主动报"版本不一致"，但两者都只能靠重启
后台服务解决。

---

## 6. 局域网发现失败的五个根因

### 6.1 现象

协议脚本（同一台机器上的 SSDP/SOAP/HTTP 探针）全部通过，但真实手机上的控制端搜不到设备：
BubbleUPnP 的设备列表为空，视频 App 的「投屏」列表里也没有 DlnRenderer。
同一台手机上 MiniCast 可以被发现，说明网络、防火墙与手机侧均正常。

### 6.2 证据链

抓包在本机不可行（本机发出的多播不会回到本机监听器），因此以**服务端行为日志 + 真实客户端回访**作为证据：

| 观测点 | 结论 |
| --- | --- |
| 手机发出 `M-SEARCH`（`ssdp:all`、`MediaRenderer:1`、`service:AVTransport:1` 等） | 服务**收到**，日志含来源、ST、MX |
| 服务应答 | 已向请求源的单播地址与端口发出 `HTTP/1.1 200 OK` |
| 手机回访 `GET /description.xml` | **多次**取到描述（HTTP 200、XML 合法） |
| 手机随后请求 SCPD / SOAP | **从不发生** → 说明客户端解析描述后判定「这不是可用渲染器」 |

即故障点在 **C/D 类（响应已发出，但内容不被接受）**，不在网络层。

### 6.3 五个根因（按影响排序）

1. **设备描述使用了 `d:` 前缀命名空间**（决定性原因）
   生成结果是 `<d:root><d:device><d:deviceType>`。这在 XML 上等价于默认命名空间，
   但部分投屏 App 的解析器按**元素名字符串**匹配，`d:device` 无法识别为 `device`。
   改为与 MiniCast 一致的默认命名空间写法（`<device>`，`xmlns=` 声明在 root）后，
   BubbleUPnP 与视频 App **立即可以发现并投屏**。

2. **只应答设备级搜索目标，不应答服务级目标**
   客户端的发现策略不同：BubbleUPnP 会搜 `urn:schemas-upnp-org:service:AVTransport:1`。
   原实现只认 `MediaRenderer:1` / `upnp:rootdevice` / `uuid` / `ssdp:all`，
   对服务级 ST 一律「not answered」。
   现应答全部 6 个目标（rootdevice、udn、设备类型、三个服务类型），与 MiniCast 的注册集合一致。

3. **`GetProtocolInfo` 只返回通配符 `http-get:*:*:*`**
   多数控制端在投屏前用该动作协商格式，通配符会被判为「不接受任何格式」，导致
   **设备可见但无法投送**。现采用格式声明清单（含 DLNA.ORG_PN），作为嵌入资源随程序分发。
   用 ffmpeg 自生成样片实测 libmpv 后，把清单从 392 条收紧到 277 条：移除了没有解码器的
   格式（RealMedia、MIDI、ATRAC3、QCELP）、DRM profile、占位值和无法显示的静态图片，
   并修正了把音频声明成 `video/*` 的错误条目。依据见 `docs/media-matrix.md`。

4. **SSDP 绑定到了每个网卡的精确地址**
   原实现为每块网卡各绑一个 `地址:1900`。Windows 对同一精确地址分桶，
   当 Windows 自身的 `SSDPSRV` 已占用该地址时，多播只会投递给桶内的某一个 socket。
   改为单个通配 socket `0.0.0.0:1900`（与 MiniCast 相同），并在每块可用网卡上加入多播组。

5. **缺少 `dlna:X_DLNADOC` 与 `Date` 响应头**
   前者是 DLNA 设备能力标记，后者是 RFC 7231 对源服务器的要求；两者都会让严格客户端
   判定响应不规范。

另外修复：

- SSDP 应答的 `ST` 现在**等于请求的 ST**（`ssdp:all` 除外），不再对任何搜索都回全部目标。
- 同一请求被多个网卡重复收到时按 250 ms 窗口去重（窗口过大会吞掉客户端的正常重试）。
- 多播发送显式绑定出口网卡（`IP_MULTICAST_IF` 需**网络字节序**的接口索引，
  传主机字节序会报 `AddressNotAvailable`）。
- 网卡排序优先有默认网关的接口，避免选中 Hyper-V/WSL 虚拟网卡作为 `LOCATION`。
- 服务默认使用固定端口 18090（而非每次随机），便于防火墙规则与客户端缓存。
- IPC 命名管道缓冲区显式设置，修复服务端推送与客户端请求并发时的双向写死锁。
- 无媒体时的 `Play`/`Pause`/`Seek` 明确失败，不再伪装成功。

### 6.4 回归测试

| 测试文件 | 覆盖内容 |
| --- | --- |
| `SsdpDiscoveryTests` | 服务级 ST 必须被应答、应答的 ST 等于请求 ST、`ssdp:all` 返回全部目标、无关目标不应答 |
| `DeviceDescriptionDiscoveryTests` | XML 声明、`X_DLNADOC`、相对服务 URL 及解析结果、三服务顺序、RenderingControl SCPD |
| `ConnectionManagerProtocolInfoTests` | sink 列表非通配、覆盖 mp4/mkv/mp3/flac/avi/ts、含 `DLNA.ORG_PN`、条目均为 http-get |

并保留原有 AVTransport / Player / IPC 测试。

### 6.5 验证方法（可复现）

```powershell
# 结构校验：逐项对照 UPnP 设备架构的必需元素
pwsh tools/control-point/validate-description.ps1 -Location "http://<本机LAN地址>:18090/description.xml"

# 观察客户端实际发了哪些 ST、是否取描述、发了哪些 SOAP 动作
#   （服务日志已记录：M-SEARCH received / ssdp answered / not answered / http GET / soap action）
```

### 6.6 尚未解决

- 手机端「系统投屏」（控制中心里的投屏）通常是 Miracast/Wi-Fi Direct，与 DLNA 不是同一套协议；
  本机 WLAN 处于断开状态（仅有以太网），因此该系统功能看不到设备属预期行为，与渲染器无关。
- **网络接口变化的真实拔插未验证**：`SsdpServer` 已订阅 `NetworkChange.NetworkAddressChanged`，接口变化时
  只做增量 join/leave（不重建 socket，重建会丢掉让发现可靠的通配桶），差异计算抽成纯函数
  `MembershipDelta.Compute` 并有 9 个单元测试。但没有真实拔插网线/切换 Wi-Fi 的验证记录。
---

## 7. 投屏窗口：全屏、置顶、嵌入

### 7.1 职责归属

窗口状态由服务进程独占：`VideoPresenter` 拥有顶层 HWND 与其消息循环，`VideoWindowPolicy` 决定「此刻该不该显示」。
WinUI 进程完全不参与——UI 关闭后窗口与播放继续工作，这一点由 `SessionWindowLifecycleTests` 与真实服务端到端验证覆盖。

```
mpv 状态事件 ──► VideoWindowPolicy（纯策略，可测）
DLNA/IPC 命令 ─►        │
                        ▼
              VideoPresenter（自带 STA 线程）
                 ├─ 显示器选择 FullscreenGeometry（纯几何，可测）
                 ├─ 窗口放置 SetWindowPos
                 └─ 置顶 TopmostWindow（唯一权威实现）
```

### 7.2 决策：mpv 不管理窗口

`fullscreen=no`、`ontop=no`、`border=no` 在初始化时显式固定。
若同时让 mpv 的 `fullscreen`/`ontop` 生效，两套系统会在每次尺寸变化时争夺同一窗口的几何与焦点。
**单一权威**：窗口布局只由 `VideoPresenter` 决定，mpv 只负责在给定的 `wid` 子窗口里绘制。

### 7.3 显示策略（`VideoWindowPolicy`）

| 状态 | 窗口 |
| --- | --- |
| `SetAVTransportURI`（libmpv 以 paused 打开） | 隐藏——未按播放前不抢占屏幕 |
| `Play` → Playing / Buffering / Transitioning | 全屏 + 置顶 |
| 用户 `Pause`（Play 之后） | 保持全屏 + 置顶 |
| `Seek` / 切换媒体 | 复用同一窗口，状态不变 |
| `Stop` / 播放自然结束 / 错误 | 隐藏并退出置顶 |

「paused」的两种含义必须区分：**预加载**（尚未 Play）与**用户暂停**。
由 `playbackStarted` 标记区分，仅在 `Play` 置位、`Stop` 清除。

### 7.4 全屏与置顶机制

- **矩形**来自 `EnumDisplayMonitors` 的整块显示器，而非工作区或固定 1920x1080；
  多显示器按窗口所在显示器选择，未拔插时保持原选择。
- **样式**：`WS_POPUP`（无标题栏/边框/阴影）+ `WS_EX_TOOLWINDOW`（不进 Alt+Tab，
  避免出现无法用键盘关掉的条目）。
- **置顶**：窗口可见之后调用 `SetWindowPos(HWND_TOPMOST)` 并**回读 `WS_EX_TOPMOST` 验证**。
  对隐藏窗口提前设置该样式会被系统丢弃，这是实现时定位到的真实缺陷。
- **焦点**：窗口当前不是前台时带 `SWP_NOACTIVATE`，不抢用户焦点；没有任何定时器轮询置顶。
- **显示器变化**：`MonitorEventsListener` 接收 `WM_DISPLAYCHANGE`/`WM_SETTINGCHANGE`，
  250 ms 去抖后重算矩形。
- **退出**：`Escape` 隐藏窗口（回到播放器外层），不影响 AVTransport 状态；
  其余按键（Alt+Tab、Win）一律交给 `DefWindowProc`。
- **隐藏**：先退出置顶再 `SW_HIDE` 并缩到 1x1。非前台进程调用 `ShowWindow(SW_HIDE)`
  可能只改内部标志而不清屏，缩窗能保证从屏幕上消失。
- **显示**：顶层与 mpv 子窗口必须一起恢复。`Hide` 隐藏的是子窗口（真正承载画面），
  因此 `ShowFullscreen` 先 `ShowWindow(child, SW_SHOW)` 再放置顶层，
  且幂等快速路径必须同时校验「顶层可见 && 子窗口可见 && 矩形正确」。
  只检查顶层时，Stop 之后再投屏会出现「有声音、无画面」——这是实际发生过的回归。
- **验证口径**：判断「是否有画面」不能只看顶层窗口的 `IsWindowVisible`，
  必须检查 mpv 子窗口的可见性与尺寸。

### 7.5 DPI

应用清单声明 `PerMonitorV2`。这是必需的而非可选：进程未声明 DPI 感知时，
2560x1440@150% 的显示器只会报告 1707x960，全屏窗口便只覆盖屏幕 2/3。
运行时调用无效——.NET 启动阶段已经创建过窗口，Windows 会拒绝之后的感知级别变更。

### 7.6 播放器侧的配套修复

1. 加载入口显式经过 `Stopped -> Transitioning`，并从 `Error` 恢复（状态机唯一合法出口）。
2. `loadfile` 之后强制发布一次状态：重播同一媒体时状态对象与上次完全相同，去重会吞掉 Transitioning 边沿。
3. 按 libmpv 的 playlist entry 编号丢弃过期 end-file：Stop 与新加载交错时，旧文件的结束事件不得改写新文件的状态。
4. `FILE_LOADED` 是「该文件现已加载」的权威事件，同时清除 `loadPending`。
5. 重载带 3 次有界重试，失败时抛出明确错误（`Play` 不得在无法播放时返回成功）。
6. 服务把 mpv 日志转发到服务日志：被拒绝的文件从此有可诊断的原因。

上述改动均有回归测试；`SessionWindowLifecycleTests` 专门覆盖快速 Play/Stop/重播序列。

### 7.7 显示方式：全屏 / UI 窗口

用户在设置页可选两种呈现方式，保存在 `settings.json` 的 `displayMode`：

| 值 | 行为 |
| --- | --- |
| `Fullscreen`（默认） | 无边框全屏覆盖一块显示器，置顶。界面关到托盘后继续播出。 |
| `Embedded` | 画面接管**窗口内容区**（导航栏右侧、标题栏下方）的舞台，控制由舞台下方的常驻控制坞提供。 |

**契约**：UI 通过 IPC `SetVideoTarget` 上报 `{mode, hostWindow, x, y, w, h, enabled, cornerRadius}`，
坐标是**物理像素、相对主窗口客户区**。只有 UI 知道自己的 DPI、布局和标题栏高度，
把窗口位置从契约里去掉之后，服务端不需要在用户拖动窗口时做任何坐标换算。

字段语义（尤其 `enabled` 与"没有 host"的区别）、版本协商与排查日志见
[`docs/ipc-protocol.md`](ipc-protocol.md) §5、§7。

**矩形来源**：取**舞台自身的 bounds**（`TransformToVisual(null)`）——它天然排除标题栏、导航栏、
状态栏和控制坞，布局怎么变都不用页面去理解窗口结构。标题栏与导航栏仍然可用，所以投屏途中
还能切到设置页。

**实现**：`VideoPresenter.ApplyEmbedded` 用 `SetStyle(WS_CHILD)` + `SetParent(host)` 把视频窗口
变成主窗口的子窗口，再 `SetWindowPos` 到上报的矩形。

- mpv 的 `wid` 是**视频窗口的子窗口**，因此重挂父窗口时它自动跟随：不重启播放器、不重建 `wid`。
- 子窗口天然被父窗口裁剪、随父窗口最小化、随父窗口销毁——这正是「嵌入」该有的行为，
  而不是把一个置顶窗口摆在主窗口上面。
- **圆角**：`VideoTarget.CornerRadius`（物理像素）由 UI 算出（8 DIP × 缩放），
  服务端用 `SetWindowRgn` 裁自己的窗口——窗口圆角会连带裁掉里面的 mpv 子窗口，所以画面本身
  就是圆角。方形画面塞在圆角布局里像在窗口上开了个洞。
- 进入嵌入前先 `TopmostWindow.Leave`：窗口是子窗口之后置顶 Z 序调用已无意义，
  残留的 `WS_EX_TOPMOST` 会让它在下次脱离时又盖住所有窗口（真实缺陷，已有测试覆盖）。

#### 为什么控件不能浮在画面上

Win32 的绘制顺序是确定的：**子窗口永远画在父窗口的 XAML 内容之上**，且不参与 XAML 的合成树。
因此「XAML 控件浮在视频上」在嵌入模式里无法实现。

结论是**嵌入模式没有全屏**。早期版本为了给全屏一个控制面，额外做了 `TransportOverlayWindow`
（独立无边框顶层窗口，锚定舞台底边，2.5 秒无鼠标自动隐藏）。它解决了「控件看不见」，
却带来一整套需要长期维护的代价：窗口置顶与 Z 序、托盘隐藏时同步隐藏、圆角 `SetWindowRgn`、
`DWMWA_BORDER_COLOR` 关边框、`AppWindow.Changed` 重新定位、Esc 与按钮与 4 秒宽限三条退出路径、
`DidPresenterChange` 回同步——而它复制的正是服务端全屏窗口已经做过的事。

现在显示模式直接决定形态，一个模式一种界面，没有叠加态：

| `DisplayMode` | 画面 | 控制面 |
| --- | --- | --- |
| `Embedded`（窗口 UI） | 舞台内的原生子窗口 | 舞台下方常驻的控制坞 |
| `Fullscreen`（全屏） | 服务端独立窗口覆盖一台显示器 | 无 |

全屏模式由 `VideoPresenter.ApplyFullscreen` 自己完成：`WS_POPUP` 无边框、覆盖显示器矩形、
置顶并校验置顶是否真的生效。它不依赖 UI 是否运行，这也是它作为默认模式的原因。

#### 离开播放页 = 暂停呈现，不是换地方播

`VideoTarget.Enabled=false` 表示「UI 现在没有地方画」。挂起在**导航事件**里发出
（`MainWindow.OnNavigationSelectionChanged`），不是等页面 `Unloaded`——那样才不依赖框架的
卸载/加载顺序，服务端一定在新页面出现之前收到。

| 情况 | 结果 |
| --- | --- |
| `Enabled=false`（用户在设置页） | 隐藏画面，投屏继续，音频不断 |
| `Embedded` 但没有可用矩形 | 隐藏，等待 UI 补齐 |
| `Fullscreen` 且没有 host | 全屏浮层（服务独立运行时的唯一选择） |

**嵌入式模式永不回退全屏**。早期版本让"没有 host/没有矩形"退回全屏，想着"总比什么都没有好"，
结果一次页面导航、一次尚未布局的启动都变成了"画面突然铺满整屏"——比短暂没画面更吓人。

#### 全屏

嵌入模式**没有全屏**。用户要全屏时改 `DisplayMode` 为 `Fullscreen`，画面交给服务端的独立窗口
覆盖一台显示器，UI 窗口退到后面。这条路径不需要 UI 参与，也不需要任何额外控件。

由此消失的复杂度：不再有 `MainWindow.SetFullScreen`、`AppWindowPresenterKind.FullScreen` 切换、
标题栏/导航栏的折叠还原、`Esc` 快捷键、`DidPresenterChange` 回同步，也没有「投屏结束 4 秒后
自动退出全屏」的宽限期——那套宽限原本只是为了让悬浮条不在换集时闪掉。

嵌入模式下 `VideoPresenter` 不再把 `Esc` 当成"关掉画面"：画面是应用窗口的一部分，
背着会话把它撤掉，下一条状态事件又会让它回来——用户看到的是闪一下。

#### 失败方向

`Embedded` 拿不到矩形时**隐藏**，等 UI 补齐（见上）。`SetParent` 被系统拒绝时退回全屏：
那时窗口根本进不了主窗口，只有两个选择——全屏或者什么都不显示，而"拒绝"通常意味着
host 窗口有问题，让用户看见画面并去排查比黑屏好。

#### 生命周期

- 离开播放页时上报 `Enabled=false` 的目标，服务端**隐藏画面并保留会话**（不脱离、不换地方播）。
  挂起由 `MainWindow` 的导航事件发出，页面自己的 `Unloaded` 还会再发一次；两次内容一致，
  重复发送无害，但只有导航事件那一次是权威的——它不依赖框架的卸载/加载顺序。
- IPC 客户端全部断开时服务端主动脱离：子窗口会随父窗口销毁，留着一个指向已销毁 HWND 的
  播放器会把画面画进不存在的窗口。
- 服务启动时先按设置里的模式初始化，host 与矩形等 UI 上报后补齐。

### 7.8 托盘图标与托盘菜单

**Windows App SDK 没有托盘 API。** `TrayIcon` 这个类型在 WinUI 3 里不存在，因此托盘必然要靠
`Shell_NotifyIcon` 完成。这不是可以绕开的实现选择，而是平台现状。

难点不在图标，在菜单的**层级**。`MenuFlyout` 渲染在一个由宿主窗口拥有的弹出窗口里，而被拥有的
窗口永远不能盖在置顶窗口之上。Windows 11 的托盘收纳区（"隐藏的图标"面板）正是 Explorer 的置顶
窗口，于是菜单从下面弹出来，只露出下半截。

试过并否掉的三种做法：

| 做法 | 问题 |
| --- | --- |
| 手写 `TrackPopupMenu` 原生菜单 | 层级天然正确，但没有亚克力、没有主题画刷、没有圆角，深色主题下完全是另一个年代的样子 |
| 枚举本进程可见顶层窗口，把弹出窗口提升到置顶层 | 靠"排除主窗口后剩下的就是它"猜 WinUI 内部窗口，框架改了创建方式就静默失效 |
| 自建 1×1 置顶宿主窗口承载 flyout | 方向对，但 `XamlRoot` 在 `AppWindow.Show()` 返回时仍为 null，且多显示器下要自己处理 DPI |

**最终采用 WinUIEx 的 `TrayIcon`（MIT）。** 它的 `ContextMenu` 事件接收一个 WinUI `Flyout`，
由库自己负责呈现——菜单从托盘图标的位置弹出，层级由库处理，应用侧不需要任何 Z 序操作。菜单
本身仍是普通 XAML，保留主题画刷与圆角。

取舍：

- 只为托盘引入一个第三方依赖，但它填的是"WinUI 没有托盘"这个无法绕开的空洞。
- 图标从磁盘加载（`AppContext.BaseDirectory/Assets/AppIcon.ico`），不走 `ms-appx:`：打包后的
  安装目录就是基目录，`.ico` 也正是因此才被作为 content 复制到输出。
- 单击与双击都打开主窗口；退出应用走菜单项，它会先通过 IPC 停服务再退进程。

#### 版本兼容是硬约束

曾试过 `H.NotifyIcon.WinUI 2.4.1`：它在 SDK 2.7.0 上启动即崩，实测 `0xC000027B`，WER 报告
`80040111` (`CLASS_E_CLASSNOTAVAILABLE`)、故障模块 `combase.dll`；同一份代码在 SDK 2.5.1 上
正常启动。原因是该库编译期绑定 `Microsoft.WindowsAppSDK 1.6`，跨 11 个 minor 后类型激活失败，
且其 2.5.0 线只有预发布版。

**教训：升级 `Microsoft.WindowsAppSDK` 前先确认托盘库有对应稳定版本。** 这类失败发生在启动
最早期，`try/catch` 抓不到 stowed exception，表现只是"双击没反应"。升级后必须先确认进程存活，
再看托盘图标是否真的注册，不能只看编译通过。

---

## 8. GENA 事件订阅与 RenderingControl

### 8.1 结构

```
控制端 ──SUBSCRIBE/UNSUBSCRIBE──► DlnaDeviceHost ──► GenaEventing
                                                      ├─ GenaRequestParser（头校验、超时钳制）
                                                      ├─ GenaCallbackPolicy（SSRF 防护）
                                                      ├─ GenaSubscriptionRegistry（生命周期、配额）
                                                      └─ GenaNotifier（有界投递）
RendererSession ──TransportEventRaised/RenderingEventRaised──► GenaEventing ──► NOTIFY
```

事件源与 IPC 快照、UI 显示来自**同一个** `PlaybackStatus`，因此三者不会给出互相矛盾的状态。

### 8.2 事件变量

| 服务 | 事件化变量 | 说明 |
| --- | --- | --- |
| AVTransport | `LastChange` | AV 规范要求的唯一事件变量；`TransportState`、`TransportStatus`、`CurrentTrackURI`、`CurrentTrackDuration`、`CurrentTransportActions` 位于其内层转义 XML |
| RenderingControl | `LastChange` | 含 `Volume`、`Mute`，均带 `channel="Master"` |
| ConnectionManager | 无 | 本渲染器没有需要事件化的连接管理状态 |

SCPD 中只有 `LastChange` 标记 `sendEvents="yes"`，其余变量保持 `no`——这与 AV 规范一致，
也避免客户端收到它无法解析的裸变量通知。

### 8.3 协议语义

- **SEQ**：每个订阅独立计数，初始事件为 0，此后每次 +1。多订阅者不共享计数器，否则会看到缺号。
- **初始事件**：订阅成功后立即发送，包含全部事件化变量的当前值。
- **状态码**：缺/错头 → `412`；`SID` 与 `CALLBACK`/`NT` 混用 → `400`；未知或过期 `SID` → `412`；
  超出配额 → `500`；非 SUBSCRIBE/UNSUBSCRIBE 方法 → `405`。
- **续订**：保留 SID 与 SEQ，只更新截止时间；过期订阅不可复活。
- **位置不推送**：AV 规范期望客户端轮询 `GetPositionInfo`；每秒推送会让每个订阅者收到
  4 次 HTTP 请求，而控制端本来就已轮询该值。

### 8.4 回调安全（SSRF）

`GenaCallbackPolicy` 只接受：

- `http` scheme（拒绝 https：没有为该客户端配置信任；拒绝 file/ftp 等任何非 HTTP 操作）；
- 无凭据的 URL；
- **IP 字面量**而非域名（不对攻击者提供的名称做 DNS 解析）；
- 拒绝 loopback、未指定地址、组播/广播、以及 `169.254.0.0/16`（云元数据地址）；
  IPv4-mapped IPv6 会先被还原为 IPv4 再判定，避免绕过；
- 私有网段**默认允许**：真实控制端就是局域网内的手机，若按「同子网」限制会切断经第二个网卡
  或 VPN 接入的客户端。可用 `GenaOptions.AllowPrivateNetworkCallbacks` 收紧。
- 不跟随重定向、不走系统代理、限制响应体大小。

### 8.5 投递与故障隔离

- 发布是 fire-and-forget：播放/暂停/SOAP 路径**不会等待**任何回调。
- 并发闸门限制在途 NOTIFY 数量；连接超时与总超时分开设置。
- 每个订阅独立记录连续失败次数，达到上限即丢弃该订阅；一个客户端失败不影响其他订阅者。
- 服务关闭时先关闭 HTTP 端点，再取消在途投递，避免通知比服务活得久。

### 8.6 实现时修复的缺陷

1. **`<m:Name>` 构建失败**：`XName` 不允许本地名含冒号，事件体构建抛异常导致所有通知丢失。
   改为用事件命名空间 + 本地名创建元素。
2. **并发命令乱序**：`MpvPlayer` 每个命令各自 `Task.Run`，同一属性的并发写入可能后发先至。
   改为取号排队，使「最后调用者胜出」成立。
3. **`SetVolume` 返回时值尚不可读**：libmpv 异步应用属性并回传事件；现在等待值可观测后再返回，
   使「设置后立即读取」成立。
4. **`DesiredMute` 接受了 `yes`/`no`**：UPnP 布尔只允许 `0/1`、`false/true`，
   宽松解析会发明客户端没发过的值。
5. **投递闸门满时静默跳过**：改为计入失败预算，避免僵死回调永久占用配额。
6. **过期清理周期可能长于超时**：改为不超过最短可授予超时的一半。

### 8.7 尚未解决

- **真实第三方控制端的事件订阅仍失败（最高风险）**：SUBSCRIBE 被接受，但初始 NOTIFY 全部返回
  HTTP 412 / 超时，没有任何一次 2xx。音量/静音也没有真实客户端调用记录。GENA 目前只有本机回调与
  `verify-eventing.ps1`（22 项）的验证。见 [`testing.md`](testing.md) §5.3。
- **音量/静音的协议面未经真实客户端验证**：实现与测试都在，缺的是第三方客户端的调用记录。

---

## 9. 媒体能力边界

协议层原来照抄 392 条 `SinkProtocolInfo`，等于向控制端承诺「这些都能投」。用 ffmpeg 自生成样片逐个实测 libmpv，把承诺改成了事实。

### 9.1 测量方式

- 样片：`tools/media-compat/make-fixtures.ps1` 生成 22 个（含 2 个负样本），不入库。
- 播放：`MediaCompatibilityTests` 通过 libmpv 真实加载、播放并观察位置推进；
  `invalid-*` / `unsupported-*` 必须失败，其余必须播放——失败即测试红，不会静默写进文档。
- 渲染：`tools/media-compat/measure-media.ps1` 跑测试并生成 `docs/media-matrix.md`。

### 9.2 声明的收缩（392 → 277）

| 移除类别 | 依据 |
| --- | --- |
| 无解码器格式（RealMedia、MIDI、ATRAC3、QCELP） | MIDI 用手工 SMF 实测 `unrecognized file format`；其余 libavcodec 无解码器 |
| DRM profile（`WMDRM_*`） | 渲染器没有解密能力，声明即虚假承诺 |
| 占位值（`video/unknown` 等） | 从别的设备抄来的条目 |
| 静态图片（`image/*` 60 余条） | 无幻灯片功能，mpv 显示一帧即结束，看起来像投屏失败 |
| 音频写成 `video/*`（`video/mp3` 等） | 声明本身错误，控制端会按错误 MIME 投送 |

`SinkProtocolInfoTests` 把这些类别钉住：下次从别的设备抄清单时，回流会让测试失败。

### 9.3 硬件解码

`MpvPlayer.CurrentHardwareDecodingMethod` 读 mpv 的 `hwdec-current`，反映**实际**解码方式：
H.264/VP9/HEVC 10bit/AV1 → `d3d11va-copy`，VP8 → `nvdec-copy`，MPEG-2/MPEG-4 → 软件。
显式请求不存在的 `vaapi` 时 mpv 自动回退软解并正常播放，不会让文件失败。

### 9.4 字幕与多音轨（决定延后）

样片 `video-h264-dualaudio-subrip.mkv`（双音轨 + 内嵌字幕）可播，说明引擎侧无障碍；
但主流控制端只投单个媒体 URI，不会提供字幕 URI，AVTransport 1.0 也没有音轨选择动作。
在没有控制端会发这些请求的前提下实现接口只会得到死代码，因此延后，
重新评估条件：出现会发字幕/音轨选择请求的控制端，或 AVTransport 1.1 被广泛采用。

---

## 10. 分发与运行形态

### 10.1 决定

**只有一条渠道：用户级 MSIX。** 服务是 UI 在用户会话里拉起的后台子进程。

| 渠道 | 安装方式 | 服务如何运行 |
| --- | --- | --- |
| MSIX（用户级） | `winapp cert install`（一次性）+ `Add-AppxPackage`（当前用户，不提权） | UI 拉起；托盘「退出应用」时停；关窗后继续运行 |

完整论证、用户可见行为、已知限制与验证记录见 [`packaging.md`](packaging.md)。

**MSIX 不注册 Windows 服务。** 曾实测 `desktop7:Service`（SCM 托管，`LocalSystem`）：起停、自启、
卸载清理都正常，但服务落在 **session 0**，没有用户桌面，libmpv 报
`Failed to create swapchain (0x887a0022)`，投屏没有画面。"投屏出画面"是产品的核心，所以放弃；
同时 `windows.service` 需要机器级受限能力（`packagedServices` / `localSystemServices`），
与"用户级 MSIX"互斥。`build-msix.ps1` 的解包回验会断言清单里**没有**这些声明。

### 10.1.1 清单 schema 事实

来自本机 Windows SDK 的 schema（`Windows Kits\10\Include\10.0.28000.0\winrt\` 下的
`DesktopManifestSchema*.xsd`、`AppxManifestTypes.xsd`、`UapManifestSchema_v10.xsd`）：

| 项 | 事实 |
| --- | --- |
| `CT_StartupTask` | `TaskId` 必需，`Enabled`、`DisplayName` 可选 |
| `uap10:PackageIntegrity` | `Content Enforcement="off"` 允许替换包内文件 |
| `windows.fullTrustProcess` / `runFullTrust` | 打包的桌面应用以完全信任运行，不受 AppContainer 限制 |
| `windows.service`（`CT_Service`） | 需要受限能力 `packagedServices`；`StartAccount="localSystem"` 还需 `localSystemServices`。属于机器级部署，**本项目不使用** |

`runFullTrust` 是唯一需要的受限能力。清单还必须声明 `Microsoft.WindowsAppRuntime.2` 框架依赖，
否则打包后的进程拿不到 Windows App Runtime，首次 WinRT 激活即以
`REGDB_E_CLASSNOTREG (0x80040154)` 崩溃——没有窗口，也没有托盘图标。

### 10.2 进程拓扑（安装后）

```text
<安装目录>\                    MSIX: %ProgramFiles%\WindowsApps\DlnRenderer_<版本>_x64__<发布者ID>\
├── DlnRenderer.exe            WinUI 3 UI：窗口、托盘、设置页
├── DlnRenderer.Service.exe    后台服务：SSDP、HTTP/SOAP、GENA、播放、IPC 服务端
├── libmpv-2.dll               只有服务进程加载它
├── libvlc\win-x64\            第二播放内核（libvlc + plugins）
├── Assets\                    窗口标题栏图标与托盘图标（运行时从磁盘加载）
└── *.dll                      WinUI / Windows App SDK 依赖
```

UI 启动时按 `ServiceClient.ResolveServicePath()` 的优先级查找服务：**先看自己所在目录**
（安装后的布局），找不到再回退到开发布局。

开发运行（`winapp run`，未打包）与安装形态的差异只在这几处：

| 项 | 开发运行（未打包） | MSIX（用户级） |
| --- | --- | --- |
| 开机启动 | HKCU Run | 清单 `windows.startupTask`，设置页经 `StartupTask` API 开关（`StartupRegistration` 按是否有包标识分流） |
| 框架依赖 | 进程自己引导 Windows App Runtime | 清单必须声明 `Microsoft.WindowsAppRuntime.2`，否则 UI 启动即以 `REGDB_E_CLASSNOTREG` 崩溃 |
| 数据目录 | `%LOCALAPPDATA%\DlnRenderer` | 同左（实测未被虚拟化） |
| 受限能力 | 无 | `runFullTrust` |

`ServiceStatusReporter`（`StartServiceCtrlDispatcher` + `SERVICE_RUNNING` / `SERVICE_STOPPED` 回报）
是为 SCM 托管写的；用户级路径上它检测到"不是 SCM 启动"就不介入，但对被 SCM 启动的场景
（如用户自行 `sc create`）仍然正确，并有 `ServiceLaunchDetectorTests` 覆盖。
`ServiceLog.DataDirectory` 同理：session 0 才改用 `%ProgramData%`，用户会话走 `%LOCALAPPDATA%`。


### 10.3 端口与防火墙

固定 TCP 端口 **18090**（`ServiceStartupOptions.DefaultHttpPort`）+ UDP 1900。固定端口是
防火墙规则、控制端缓存与书签能跨重启生效的前提。规则只对专用/域网络放行，公网配置文件下不开放。

端口能不能被控制端看到，界面自己回答：`Core/Network/FirewallCoverage` 是纯函数（规则 × 当前网络配置
→ Covered / Missing / ProfileBlocked），`App/Services/FirewallPolicyReader` 用防火墙的自动化对象读一次
策略（IDispatch 按名取成员；`Get-NetFirewallRule` 逐条查端口过滤在 ~700 条规则上要 4.7 秒，COM 是几十毫秒），
`App/Services/FirewallRuleInstaller` 把补齐规则交给一次 UAC 授权下的 PowerShell。读策略失败一律是
**Unknown 而不是 Blocked**：读不出来时保持安静，不用猜测去打扰已经配好的用户。

`tools/package/firewall-rules.ps1` 是同一件事的手工兜底（同名规则、同样只对专用/域网络开放），
用于规则被手工删改、或界面读不出策略的机器。正常路径是设置页的一键放行：MSIX 没有安装期
提权钩子，用户级包也不能在安装时创建入站规则。

### 10.4 停止顺序（为什么不是 kill）

正常退出（托盘「退出应用」、界面重连前的重启）先通过 IPC `Shutdown` 请求服务退出。硬杀会留下
两个问题：SSDP socket 进入 `TIME_WAIT` 导致新起的副本短时间内无法重新加入多播组；视频窗口
与 named pipe 由服务自己持有，异常退出不会释放干净。因此脚本顺序是：
IPC 请求 → 等待退出 → 仅在仍存活时 `Stop-Process` → 进程消失后才动文件（否则 DLL 被锁）。

**升级时要停的恰恰是旧服务**，而旧服务不认识新的线协议版本。`stop-service.ps1` 因此按版本列表
依次尝试（新的在前，已知旧版在后）——版本不匹配时服务端只回错误帧、不断连，所以同一条管道上
可以试多个版本。实测：新服务返回 `service acknowledged shutdown (protocol 1.1)`，日志以
`shutdown requested over ipc` → `service stopped` 收尾；走到 `Stop-Process` 即说明这条路断了。

MSIX 升级没有停服钩子，所以跨协议版本升级后旧进程可能残留，需用户在设置页点"重启后台服务"。
`stop-service.ps1` 保留为脚本化维护与排障入口（`verify-service.ps1 -Stop` 与手工排查都用它）。

## 11. 许可证与可复现发布

### 11.1 F1 决策：采用 GPL-2.0-or-later，libmpv 随包分发

**结论**：项目采用 **GPL-2.0-or-later**；`libmpv-2.dll` 随 MSIX 包分发，不再"仅本机"。

**两个选项与取舍**：

| 路线 | 代价 | 结论 |
| --- | --- | --- |
| **A：GPL**（选中） | 随包提供对应源码或获取方式、GPL 全文、逐项组件声明 | 义务清晰，已实测的 277 种格式能力不受损 |
| B：LGPL | 上游不提供 Windows `-Dgpl=false` 构建，需自行交叉编译；x264/x265 消失后必须重测格式矩阵 | 代价高于收益，§11.3 记录重开条件 |

**为什么不是 LGPL**（§11.3）：已用 22 个自生成样例实测 277 种格式，其中 H.264/HEVC
编解码依赖 x264/x265（二者均为 GPL）。改用 LGPL 构建意味着这部分能力缺失，须重跑矩阵、
重写兼容性文档，而收益只是"可闭源分发"——本项目不打算闭源。

### 11.2 GPL 义务的落实（F3/F4）

| 义务 | 落实 |
| --- | --- |
| 项目自身 `LICENSE` | 根目录 `LICENSE`（GPL-2.0-or-later 全文） |
| 逐项第三方组件声明 | `THIRD-PARTY-NOTICES.md`（36 项，含许可与依据链接） |
| 许可证全文 | `LICENSES/`（13 份，GPL/LGPL/MIT/BSD/Apache/ISC/MPL/WTFPL/FTL/Zlib/curl） |
| libmpv 对应源码（GPL §3） | `THIRD-PARTY-NOTICES.md` §2.1：mpv commit `6a9819831`、FFmpeg commit `b26a28e9f`、构建配方，含 3 年书面提供承诺 |
| 随包分发 | `stage-legal-files.ps1` 在 `build-msix` 时写入并纳入必需文件清单 |

**GPL 判定依据（实测）**：`tools/verify-libmpv.ps1` 读取 `mpv-configuration`，不含
`-Dgpl=false`；二进制内含 x264/x265 构建标识 → FFmpeg 亦为 `--enable-gpl`。

### 11.3 重开 LGPL 的条件与代价

仅在以下情况重开：(1) 需要闭源或专有许可分发；(2) 上游开始提供经核实的 Windows
LGPL 预编译产物。代价：自行交叉编译、保留构建脚本与源码归档、按同样的方法重测格式
矩阵（H.264/HEVC 能力变化最大）。

### 11.4 可复现构建与产物校验（F5）

- `tools/package/hash-release.ps1`：生成 `SHA256SUMS.txt`（LF、可被 `sha256sum -c` 消费）
  与 `release-manifest.json`（版本、commit、libmpv 指纹）；`-Verify` 比对并以非零码报错。
- `tools/package/verify-reproducible.ps1`：同状态构建两次，比较 86 个文件哈希，实测**全部
  字节一致**。
- 签名：当前仅 dev 证书（本机）；正式分发需 CA 证书，缺口记在 [`packaging.md`](packaging.md)。

### 11.5 CI（F6）

`.github/workflows/ci.yml` 在 windows-latest 上 restore → build → test，并把
`stage-legal-files.ps1` 跑一遍以守住"分发包必带法律文件"的契约。CI **自己供应原生依赖**：
`scripts/fetch-libmpv.ps1 -Download` 拉取本节锁定的那个构建（先校验 7z 归档哈希、再校验解出的
DLL 哈希），`choco install ffmpeg` 供应窗口测试生成素材所需的重编码器——这样播放器相关集成测试
在 CI 上是真实执行而非跳过。下载 GPL 二进制用于 CI 不属于再分发，也没有任何内容被提交。
不涉及真实设备项，那些仍留在 [`testing.md`](testing.md) 的手工验收清单。

### 11.6 剩余缺口（不阻塞"可分发"）

1. VapourSynth / Lua / bzip2 三项未取到上游 LICENSE 文件（`THIRD-PARTY-NOTICES.md` §8）。
2. 正式代码签名证书未获取（F5 签名部分）。

**不在此做法律结论**，必要时咨询专业意见。

## 12. 双播放内核与播放界面重构

### 12.1 G1 决策：引入 LibVLCSharp 作为第二播放内核

**结论**：`DlnRenderer.Player` 新增 `Vlc/VlcPlayer`（libVLC 适配器），与 `MpvPlayer` 并列实现
`Core.Interfaces.IMediaPlayer`；用户在设置页选择内核，服务启动时实例化其一，切换需重启服务。

**包选型核实（2026-10-27，nuget.org 包页 + 包内 nuspec 实测）**：

| 候选 | 核实结果 | 结论 |
| --- | --- | --- |
| **LibVLCSharp 3.10.2**（选中） | VideoLAN 官方项目（code.videolan.org/videolan/libvlcsharp）；LGPL-2.1-or-later；原生支持 net10.0，无托管依赖 | 采用；原生二进制来自官方 `VideoLAN.LibVLC.Windows 3.0.24`（同 LGPL，见 §12.4） |
| 手写 P/Invoke 绑定（沿用 mpv 的做法） | libvlc 表面约 60+ 函数 + 回调生命周期管理，成本远高于 mpv 的 ~10 函数 | 不采用：LibVLCSharp 是官方绑定且许可证无冲突，自写只增加风险 |
| Vlc.DotNet 等社区封装 | 维护停滞（官方迁移文档即为其停止维护的说明） | 不采用 |

**架构要点**：

- `IMediaPlayer` 本就是为引擎可替换设计的，本次未改接口。会话层（`RendererSession`）从
  `MpvPlayer` 改为依赖 `IMediaPlayer`，新增的引擎参数只用于快照展示（`PlaybackEngineInfo.Id`）。
- 两个引擎画进**同一个** `VideoPresenter` 子 HWND：mpv 用 `wid`，libvlc 用
  `libvlc_media_player_set_hwnd`。窗口所有权、跨进程嵌入、全屏/置顶逻辑（§7）完全复用。
- `MpvCommandException` 的基类改为 `Core.Models.PlayerCommandException`；会话层的"seek 被拒→
  延迟到重载后"逻辑改抓基类，对两个引擎一视同仁。`VlcCommandException` 同样继承它。
- libvlc 没有"加载即暂停"模式：`VlcPlayer.LoadAsync` 以 `Play()+Pause()` 模拟（输入以暂停态
  创建），`Playing` 事件回调里再按 `_desiredPause` 补一次暂停，复刻 mpv 适配器的意图记忆。
  这与 `SetAVTransportURI 不自动播放` 的协议要求一致。
- libvlc 事件不携带媒体标识：以 `_loadPending` 标志吞掉加载期间的旧状态事件（对应 mpv 的
  playlist-entry-id 过滤），会话层仍有按 `MediaInfo` 比对的第二道滤网。
- 引擎初始化失败**让启动失败**，不静默回退 mpv：用户选了 VLC 而服务悄悄跑 mpv，所有症状
  都会指向错误的方向。失败信息在服务日志与 UI 上可见，设置页可切回。

**已知取舍**：`Play()+Pause()` 在极少数慢打开的流上可能出现一声极短的音频泄漏（mpv 因原生
支持 open-paused 无此问题）；libvlc 3 的 `Stop()`/`EndReached` 后复用行为由适配器显式重新
`LoadAsync` 保证，不依赖未定义行为。

**端到端修复记录（`tools/control-point/renderer-check.ps1` + HTTP 媒体源实测）**：首个实现的
真机投屏全部卡死在 TRANSITIONING，本地文件冒烟却全绿——三个叠加缺陷，恰好都被"本地路径"
掩盖：

1. `Media(LibVLC, string)` 构造函数默认 **path 语义**（`FromType.Path`），http URL 被当成本地
   文件打开（`filesystem: cannot open file ...http:\...`）。改用 `Media(LibVLC, Uri)` 重载：
   file 走 `new_path`、远程走 `new_location`。
2. 打开失败的 `EncounteredError`/`EndReached` 被 `_loadPending` 当作旧媒体事件吞掉，会话永远
   等不到状态收敛。修正：`Stop()` 在替换媒体前同步执行，加载期间的失败事件必属新媒体——
   `EncounteredError` 一律上报；`EndReached` 清除 `_loadPending` 并发布，让重载等待能够收敛。
3. 媒体已 `Ended` 时 `StopAsync` 不再调用 `Stop()`，也没有任何事件可把状态机带回 Stopped。
   修正：Stop 成功后显式复位位置/轨道并强制发布（与 mpv 适配器的 Stop 语义一致）。

另修一个暂停态问题：libvlc 暂停时应用 `Time` 不发 `TimeChanged`，Seek 后进度会读到旧值，
`SeekAsync` 现在在成功后直接更新缓存并发布（与 `SetVolumeAsync` 同一"调用后即可见"契约）。

服务新增 `--engine mpv|vlc` 启动参数：显式参数优先于设置文件，让内核选择可以脱离设置被
诊断脚本与 CI 复现。

### 12.2 G2 播放界面重构（舞台式布局）

原布局里嵌入画面覆盖整个页面区域，待机元数据与画面争同一块地方，控制条浮在窗口底边。
重构后：

- **舞台（stage）**：主页新增 `StageHost` 圆角容器（服务状态栏与控制坞之间）。`BuildVideoTarget`
  上报的矩形是舞台边界的物理像素——标题栏、导航栏、状态栏、控制坞在投屏时全部保持可用。
- **控制坞（dock）**：舞台下方常驻一行典型播放控件（播放/暂停合并按钮、停止、静音、音量、
  进度），是窗口播放唯一的控制区——画面嵌在舞台里、控制坞始终可见可点；待机时它同样是
  唯一的控制面。（当时还额外有一个仅全屏出现的悬浮控制条，现已删除，见 §7.7。）
- **全屏模式无控件**：`DisplayMode=Fullscreen` 时画面由服务端独立窗口覆盖显示器，UI 窗口在
  后面，屏幕上只有画面本身。
- **待机页**：舞台内居中展示封面/状态/标题/提示；投屏开始后原生视频窗口覆盖整个舞台，
  XAML 待机内容按 `ShowsVideo` 显式折叠（`StandbyVisibility`），不靠图层遮挡。
- **内核徽标**：快照 `Engine` 字段 → 主页控制坞的 "播放内核 mpv（libmpv）/ VLC（libvlc）"
  文案；旧服务无字段时徽标隐藏。

### 12.3 设置与 IPC 演进

- `RendererSettings.PlaybackEngine`（枚举，默认 Mpv），`TryValidate` 拒绝越界值；设置页
  "播放"卡片新增单选组，保存后提示需重启服务（与设备名同策略），复用现有"重启后台服务"按钮。
- `RendererSnapshot.Engine`（`"mpv"`/`"vlc"`）为加法字段，协议版本保持 1.1：旧服务缺字段时
  UI 隐藏徽标而非假设 mpv（见 `docs/ipc-protocol.md` §4）。
- 服务启动参数同步增加 engine 读取（`ServiceStartupOptions.ApplySettings`）。

### 12.4 许可证与分发的增补

- LibVLCSharp 3.10.2（LGPL-2.1-or-later）与 VideoLAN.LibVLC.Windows 3.0.24（LGPL-2.1-or-later）
  均为 VideoLAN 官方构建；`THIRD-PARTY-NOTICES.md` §3/§4 记录版本、哈希与源码地址。
- `VideoLAN.LibVLC.Windows` 在 AnyCPU 下默认复制 x86/x64/arm64 三套（约 450 MB）；项目只发
  x64，已在 `DlnRenderer.Player.csproj` 用 `VlcWindowsX64Enabled` 等属性裁剪到 108 MB。
- `build-msix.ps1` 的必需文件清单增加 `libvlc\win-x64\libvlc.dll`、
  `libvlccore.dll` 与 `plugins\`，防止打包回归悄悄丢掉第二内核。
- 许可证义务对比 libmpv 更轻（LGPL：提供全文 + 源码地址 + 可替换的库目录即可），`docs/licenses.md`
  [`licenses.md`](licenses.md) §2.1 记录判定依据。

### 12.5 测试

- `VlcStateMapperTests`（9 例）：libvlc 信号 → 域状态映射全组合，含 Error 优先级与 End>Pause。
- `PlaybackEngineTests`（6 例）：默认引擎、枚举校验、设置文件往返、引擎 id 往返、快照字段
  对旧服务的兼容解析。
- 播放器真机集成测试仍以 mpv 为准（CI 有 libmpv 供应）；libvlc 侧的真机投屏验收属
  [`testing.md`](testing.md) 的手工清单（需真实控制端）。

### 12.6 0.4.0 修复记录：libVLC 画面伪影与光标异常

真机反馈的两个 libVLC 播放问题，定位与修复（`tools/control-point/renderer-check.ps1` +
Win32 探针实测）：

**画面绿色阴影**：libVLC 3 的 Direct3D11 视频输出以 flip 模型向其自建子窗口栈呈现，
是嵌入式渲染伪影的已知来源（宿主窗口移动时的残影、未清屏的 letterbox 区域读取未初始化
显存呈绿色、D3D11VA 表面绿色损坏）。修复：引擎锁定 `--vout=direct3d9`（VLC 自身多年
的嵌入式呈现路径，普通 blit 呈现、正确清屏），并配对 `--avcodec-hw=dxva2`（默认 "any"
会让 D3D11VA 解码器胜出，其表面无法喂给 D3D9 呈现，每次投放都要经历一次解码器协商绕道）。
画质优先的播放属于 mpv 引擎；VLC 引擎定位是兼容性回退，正确性优先。

**播放时光标变成 loading**：探针证实播放期视频区域的光标为共享 IDC_WAIT，且 VLC 3.0
全源码不存在 IDC_WAIT（`events.c` 只用 arrow/空光标）、窗口无悬挂（`IsHungAppWindow`
= False、消息延迟 0ms）——沙漏由某一线程直接 `SetCursor` 绕过窗口消息设置，任何针对
VLC 窗口的 WM_SETCURSOR 拦截（`VlcCursorGuard`）都无法覆盖。修复分三层：

1. `EnableMouseInput/EnableKeyInput = false`：渲染器的一切交互都经自己的 UI，VLC 不再
   拿到鼠标键盘，其光标自动隐藏（空光标）不再生效；
2. `VlcCursorGuard`：对 VLC 自建窗口子类化，`WM_SETCURSOR` 一律返回标准箭头；
3. `VideoPresenter` 光标强制（引擎无关，兜底层）：窗口类光标 = 箭头、`WM_SETCURSOR`
   直接以箭头应答，并且视频可见期间以 60ms 定时器把视频矩形内出现的任何非箭头光标纠正
   回箭头。实测从投放第 0 秒起 40/40 次采样全部为 ARROW。

**验证**：完整 SOAP 投屏链路（SetAVTransportURI → Play → Pause → Seek 30s 精确命中 →
Stop）在 D3D9 路径下全部通过——同一检查在此前的 D3D11 路径上 Seek 会丢失。
