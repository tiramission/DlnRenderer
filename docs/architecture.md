# 架构决策记录

本文件记录**为什么这样设计**，以及每个决定在真机上验证到什么程度。凡未在本机验证的内容
一律标注为"未验证"，不做推断性结论。验证的完整证据见 [`testing.md`](testing.md)。

- 最近更新：2026-12-01（播放引擎迁移到 Media Foundation）

| 节 | 内容 |
| --- | --- |
| §1 | 环境与工具链（实测） |
| §2 | 模块划分与依赖方向 |
| §3 | DLNA 协议层为什么自研 |
| §4 | 播放引擎：Media Foundation 的接入、线程模型、状态映射 |
| §5 | DLNA 协议覆盖与关键设计决定 |
| §6 | 局域网发现失败的五个根因（真实手机控制端） |
| §7 | 投屏呈现：XAML 画面、两种显示方式；托盘图标与托盘菜单 |
| §8 | GENA 事件订阅与 RenderingControl |
| §9 | 媒体能力边界 |
| §10 | 分发与运行形态（MSIX 单一渠道） |
| §11 | 许可证与可复现发布 |
| §12 | 0.6.0 迁移记录：双 native 引擎 → Media Foundation |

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
| `DlnRenderer.App` | WinUI 3 界面 + 渲染器宿主：状态展示、设置、托盘、`MediaPlayerElement` | Core, Renderer |
| `DlnRenderer.Core` | 领域模型、播放状态机、`IMediaPlayer`、设置、防火墙判定 | 无（不引用 WinUI） |
| `DlnRenderer.Dlna` | SSDP、HTTP、SOAP、AVTransport、ConnectionManager、RenderingControl、GENA、DIDL | Core |
| `DlnRenderer.Player` | `MediaFoundationPlayer`（唯一的 `IMediaPlayer` 实现） | Core |
| `DlnRenderer.Renderer` | 类库：播放会话、DLNA 宿主（不是可执行文件） | Core, Dlna, Player |

`Core` 不反向依赖任何上层。协议层不引用播放器，因此可以脱离播放引擎测试。

### 2.1 进程职责

**只有一个进程。** `DlnRenderer.App` 持有播放器、视频窗口与 DLNA 宿主；`DlnRenderer.Renderer` 是
它引用的类库，不是可执行文件。

曾经拆成两个进程，理由是「UI 退出不应导致播放停止」。但关闭窗口只是 `Hide()`（托盘图标拥有
进程），UI 并没有退出，所以那条理由从未真正需要第二个进程。代价却很实在：

- 几何契约：UI 算好舞台矩形，通过 IPC 告诉服务端，服务端再跨进程 `SetParent` 嵌进 UI 窗口。
  近期的全屏不覆盖、嵌入错位都源于此。
- 状态双写：两边各持一份播放状态，靠快照同步。
- IPC 层本身：协议、帧、服务端、客户端共约 1100 行，外加一份协议文档。
- 生命周期：MSIX 升级后旧服务进程可能残留，需要手动重启。

合并后 UI 直接订阅会话的状态事件，不再有快照同步。到 0.6.0，视频也不再是独立原生窗口，
而是 XAML 元素（§7.1），跨进程时代留下的几何契约随之消失。

取舍：失去崩溃隔离（原生解码器段错误会带走整个应用），且无法单独重启渲染器。两者均已接受。

### 2.2 状态机是唯一状态源

`PlaybackStateMachine` 守卫所有状态转换，`PlaybackStateRules` 显式列出合法转换表。
同一份 `PlaybackStatus` 同时驱动 GENA 事件与 UI 显示，两者不会互相矛盾。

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
| 许可证 | 高风险：已核实的同类实现为 GPL-3.0 | 可控：全部自有代码，播放走系统组件 |
| Windows 部署 | 需携带 Python 运行时或改造为原生进程，与 MSIX 协调困难 | 单一 .NET 运行时，与 WinUI 3 同栈 |
| 维护成本 | 上游停更 / 分叉后长期维护；跨语言调试成本高 | 全部自有代码，测试可控 |

**决策**：采用方案 B。理由：无法核实候选复用项目的许可证与可剥离性，而"未验证即复用"违反
AGENTS.md 的调研要求；已核实的同类实现为 GPL-3.0；本项目要求协议后端与 UI、播放器解耦。

**明确不承诺**：DLNA 认证合规。设备描述不写入 `X_DLNADOC` 认证标记。

---

## 4. 播放引擎：Media Foundation

### 4.1 为什么从双 native 引擎换成系统引擎

0.5.0 及以前，项目同时打包 libmpv（118 MiB）与 libvlc（108 MiB）两套 native 引擎，
两者都画进 `VideoPresenter` 拥有的 Win32 子窗口。三个问题随版本累积而变重：

| 问题 | 具体表现 |
| --- | --- |
| 包体积 | MSIX 131 MB，其中 227 MB 解包后是两份解码器——而绝大多数内容只用到其中一个 |
| 许可证 | libmpv 是 GPL 构建（§11.1），把整个项目拖进 GPL；这是引入它时才产生的约束，不是项目本意 |
| 窗口复杂度 | 视频是一块原生子窗口，压不住 XAML 层级（§4.3），于是有了 `VideoTarget` 几何契约、置顶、`SetWindowRgn` 圆角、显示器变化监听 |

0.6.0 起改用 Windows 自带的 Media Foundation：`Windows.Media.Playback.MediaPlayer`
做播放，WinUI 3 的 `MediaPlayerElement` 做呈现。视频成为 XAML 合成树里的一个普通元素。

代价写在 §9 和 [`media-matrix.md`](media-matrix.md)：格式覆盖依赖系统解码器，HEVC、AV1、
MPEG-2、VP9、Vorbis 需要用户自行安装 Microsoft Store 的解码器扩展。这个取舍是有意的——
用"包内自带一切"换"包小一半、许可证清爽、UI 层级问题消失"。

### 4.2 模块结构

`src/DlnRenderer.Player`（`net10.0-windows10.0.26100.0`，不依赖 WinUI）：

| 文件 | 职责 |
| --- | --- |
| `MediaFoundationPlayer.cs` | 唯一的 `IMediaPlayer` 实现：`MediaPlayer` 生命周期、命令、状态发布 |
| `PlayerStatusPublisher.cs` | 纯逻辑：节流、状态机跳转、去重、错误恢复（可单测） |
| `PositionThrottle.cs` | 纯逻辑：进度节流（可单测） |

`MediaPlayerElement` 的绑定在 App 侧：`MainPage.xaml` 声明元素，
`MainPage.xaml.cs` 的 `AttachPlayer()` 调用 `SetMediaPlayer(App.Renderer?.Player?.MediaPlayer)`。
播放器对象归 `RendererHost` 所有，页面只是借用——页面卸载时 `SetMediaPlayer(null)`，
不释放播放器，因为播放要继续。

### 4.3 线程模型与那个必须第一个解决的坑

`MediaPlayer` 有 **UI 线程亲和性**：事件回调、`PlaybackSession` 访问都要求在创建它的
Dispatcher 线程上。而渲染器原先是在后台线程启动的（那是独立进程时代的遗留）。

处理方式：

- `RendererHost.StartCoreAsync` 由 `App.xaml.cs` 在 UI 线程发起，`await` 全程
  `ConfigureAwait(true)`，因此 `MediaPlayer` 构造在 UI 线程上。
- 渲染器的网络与协议工作仍然在后台线程，只有播放器调用回到 UI 线程。
- 状态发布走 `PlayerStatusPublisher`，它不关心线程；订阅方（ViewModel）自己
  marshal 回 UI 线程。

**这里踩过一个坑，值得记住**：`MainPageViewModel` 的 dispatch 委托原本写成
`action => DispatcherQueue.GetForCurrentThread()?.TryEnqueue(...)`。这个委托在播放器线程上
被调用，`GetForCurrentThread()` 返回 `null`，于是每一条状态更新都被静默丢弃——表现是
投屏有声音、画面在播，但 UI 一直停在待机页。修复：在构造函数里（UI 线程）先捕获
`DispatcherQueue`，委托只使用捕获到的那个。

### 4.4 状态映射

Media Foundation 没有 DLNA 需要的 `Stopped`：

| DLNA 状态 | Media Foundation 表达 |
| --- | --- |
| `Playing` | `MediaPlaybackState.Playing` |
| `Paused` | `MediaPlaybackState.Paused` |
| `Buffering` | `MediaPlaybackState.Opening` |
| `Stopped` | `MediaPlaybackState.None`（无源） |
| 播放到结尾 | 会话停在 `Paused`，位置在末帧 |

两处因此需要显式处理，否则控制端会看到一个死掉却仍显示"暂停"的会话：

1. **`StopAsync` 清空 `Source`**。这是到达 `None` 的唯一途径；会话仍保留 URI，
   后续 `Play` 会重新加载同一媒体。位置在清空前复位。
2. **播放结束置 `_ended` 标志**。`MediaEnded` 之后状态解析直接返回 `Stopped`，
   而不是去读那个仍为 `Paused` 的会话状态。`Play` 清除该标志，使重播从头开始。

`LoadAsync` 在创建源之前先发布 `Stopped → Transitioning`，与旧的 mpv 适配器同一契约：
`SetAVTransportURI` 必须让控制端看到"正在准备"，而不是继续显示上一个媒体的状态。

### 4.5 与旧实现的行为差异

| 项 | 旧（libmpv / libvlc） | 新（Media Foundation） |
| --- | --- | --- |
| 视频呈现 | 原生子窗口 + 几何契约 | XAML `MediaPlayerElement`，跟随布局 |
| 全屏 | 服务端独立窗口覆盖显示器 | 独立窗口，图片可用（见 §7.4） |
| 硬件解码 | `hwdec=auto-safe`，可查实际方式 | 无开关：WinRT `MediaPlayer` 不暴露解码方式，设置项已移除（§9.3） |
| 格式覆盖 | FFmpeg，几乎全部 | 系统解码器，见 §9；静态图片由 XAML `Image` 呈现（§9.4） |
| 字幕 | libass，ASS/SSA 完整 | 系统字幕渲染，ASS/SSA 支持有限 |
| 音频输出设备 | 可选 | 跟随系统默认 |
| 包体积 | 131 MB | 见 §10 |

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
   - 界面侧同样不伪装：无媒体时 `Play` 返回失败，而不是"成功但状态仍是 Stopped"。
3. **`Stop` 保留当前 URI**（符合 AVTransport 语义），因此 `Play` 需要检测"有 URI 但播放器已卸载"并重新加载。
   这是实测发现的真实缺陷：直接 `Play` 会成功返回，但 mpv 里没有任何媒体。
4. **按网卡给出 LOCATION。**
   每个 SSDP socket 都用自己的本地地址生成 `LOCATION`，HTTP 绑定 `0.0.0.0` 接收所有网卡。
   实测发现本机存在 `198.18.0.1`（VPN/隧道保留段），若被选中，局域网控制端无法访问其描述 URL；
   已在网卡选择中排除 `198.18.0.0/15`、`169.254.0.0/16`、`Tunnel` 类型，并优先以太网/Wi-Fi。

早期版本还有两条 IPC 相关的条目（命名管道缓冲区、`PipeOptions.CurrentUserOnly`），它们随 IPC 层
一并删除。HTTP 端口固定为 18090：描述 URL 必须跨重启保持一致，否则防火墙规则与控制端缓存都会失效。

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
   清单经过两次收缩：先从 392 条收到 277 条（移除没有解码器的格式、DRM profile、占位值、
   静态图片，并修正把音频声明成 `video/*` 的错误条目），换引擎后再收到 32 条（§9.2）。
   依据见 `docs/media-matrix.md`。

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
- 视频窗口与 XAML 的层级关系：子窗口永远画在父窗口内容之上，这一点不随进程合并而改变。
- 无媒体时的 `Play`/`Pause`/`Seek` 明确失败，不再伪装成功。

### 6.4 回归测试

| 测试文件 | 覆盖内容 |
| --- | --- |
| `SsdpDiscoveryTests` | 服务级 ST 必须被应答、应答的 ST 等于请求 ST、`ssdp:all` 返回全部目标、无关目标不应答 |
| `DeviceDescriptionDiscoveryTests` | XML 声明、`X_DLNADOC`、相对服务 URL 及解析结果、三服务顺序、RenderingControl SCPD |
| `ConnectionManagerProtocolInfoTests` | sink 列表非通配、覆盖 mp4/mkv/mp3/flac/avi/ts、含 `DLNA.ORG_PN`、条目均为 http-get |

并保留原有 AVTransport / Player 测试。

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

## 7. 投屏呈现：XAML 与两种显示方式

### 7.1 画面就是 XAML 元素

旧实现把视频画在一块原生 Win32 子窗口里，因此需要一整套机制去协调它与 XAML 的层级：
`VideoPresenter` 的 STA 线程与消息循环、`VideoWindowPolicy` 的显示策略、
`VideoTarget` 的几何契约（物理像素、相对客户区、圆角半径）、`SetWindowRgn` 圆角裁剪、
`TopmostWindow` 置顶、`MonitorEventsListener` 显示器变化、以及"XAML 控件永远压不住子窗口"
带来的控制条绕道方案。

现在只有一行：

```xml
<MediaPlayerElement x:Name="PlayerElement"
                    AreTransportControlsEnabled="False"
                    Stretch="Uniform"
                    Visibility="{x:Bind ViewModel.VideoVisibility, Mode=OneWay}" />
```

它放在 `StageHost` 的 `Grid` 里，所以画面天然被舞台的圆角、边距和尺寸约束；XAML 元素之间
的层级由合成树决定，不需要任何置顶调用；显示器切换、DPI 变化、窗口缩放由布局系统处理。

`VideoVisibility` 来自 `MainPageViewModel.ShowsVideo`（`PlaybackStatus ∈ {Playing, Paused,
Buffering, Transitioning}` 且已有媒体），与待机页的 `StandbyVisibility` 互斥。
待机内容是按状态显式折叠的，不是靠图层遮挡——这一点旧实现也做对了，保留。

### 7.2 两种显示方式

设置页的 `displayMode` 决定窗口形态，一个模式一种界面，没有叠加态：

| 值 | 画面 | 控制面 | 状态 |
| --- | --- | --- | --- |
| `Embedded`（默认，设置页显示为「窗口」） | 舞台内的 `MediaPlayerElement` | 舞台下方的常驻控制坞 | 可用 |
| `Fullscreen`（全屏） | 独立无边框窗口铺满显示器（`StillImageWindow`） | 无控件，仅右下角退出按钮 | 图片可用，视频仍走窗口内（§7.4） |

旧实现里 `Fullscreen` 是"服务端独立窗口覆盖显示器"，因为原生子窗口没法塞进 XAML 全屏。
换成 XAML 后两者本该共用同一棵视觉树、只是窗口状态不同，但实测发现切换窗口状态会丢掉画面（§7.4），
所以这一版先把选项置灰。

### 7.3 为什么删除的东西比新增的多

| 已删除 | 原因 |
| --- | --- |
| `VideoPresenter`（1179 行） | 没有原生窗口要管了 |
| `VideoWindowPolicy` | 显示策略退化为一个布尔可见性 |
| `VideoTarget` 几何契约 | 布局系统知道元素该在哪 |
| `MonitorInterop` / `MonitorEventsListener` | 不再需要枚举显示器、监听 `WM_DISPLAYCHANGE` |
| `FullscreenGeometry` | 全屏矩形由窗口管理器计算 |
| `TopmostWindow` | 没有需要置顶的窗口 |
| `TransportOverlayWindow` | 已在 0.5.0 删除（见下） |

`TransportOverlayWindow` 值得留一句：它曾是"嵌入模式想要全屏控制条"的产物——一个独立无边框
顶层窗口锚定在舞台底边，2.5 秒无鼠标自动隐藏。它解决了控件可见性，却带来置顶与 Z 序、托盘
隐藏时同步隐藏、圆角裁剪、`AppWindow.Changed` 重新定位、三条退出路径。它在 0.5.0 就被删掉了，
因为"显示模式直接决定形态"比"叠加态 + 悬浮条"简单得多。这条判断在换引擎后依然成立。

### 7.4 全屏：图片可用，视频仍暂缓

**当前状态：设置页的「全屏」可选。** 它只对静态图片生效；视频投屏在全屏模式下仍走窗口内呈现。

#### 为什么图片能全屏而视频不能

因为图片根本不经过 `MediaPlayerElement`。它由 XAML `Image` 呈现（§7.6），是普通视觉元素，
窗口状态变化不影响它的绘制。视频走的是 `MediaPlayerElement` 的合成表面，而那个表面在窗口状态
变化后不再重绘——这是换引擎时就记录下来的问题：

| 尝试（视频） | 结果 |
| --- | --- |
| `AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen)` | 窗口进入全屏，`MediaPlayerElement` 空白。退出全屏后画面立刻恢复，且播放位置一直在推进——说明播放从未中断，丢的是呈现 |
| 去掉边框 + `MoveAndResize` 到显示器矩形（不换 presenter） | 同样空白 |

第二次尝试还额外暴露了一个真实的实现错误：折叠 `NavigationView` 来隐藏导航栏会把整个页面一起
折叠，因为 `Frame` 是它的子元素。正确做法是 `IsPaneVisible = false`。修掉之后窗口确实全屏了、
边框也去掉了，但画面仍然空白——所以真正的阻塞点是合成表面，不是布局。

#### 独立窗口，而不是把主窗口切成全屏

全屏图片放在自己的窗口里（`StillImageWindow`），主窗口完全不动。这样做的理由不是省事，而是两者
的职责本来就不同：主窗口负责导航和设置、必须一直可用；全屏窗口只负责显示一张图、投屏结束就销毁。
分开之后主窗口不需要任何全屏处理——没有要隐藏的 chrome、没有要恢复的 presenter、没有会失同步的状态。

顺带也绕开了上面那个合成表面问题：新窗口从创建起就是全屏尺寸，不存在"状态切换"这个动作。

#### 窗口会抢焦点

投屏发生时用户很可能正在别的应用里工作，而 Windows 只允许持有前台窗口的进程改变前台。因此
`StillImageWindow.BringToFront` 用 `AttachThreadInput` 临时附加到前台线程的输入队列，再
`SetForegroundWindow` + `SetFocus`。

代价是会打断用户当前的操作。这是有意的：渲染器的职责就是被控制端要求时接管屏幕。只做
`Activate()` 是不够的——实测窗口会被创建、可见、尺寸正确，但前台仍是别的进程，于是 Esc 收不到。

Esc 用 `RootGrid.KeyDown` 而不是 `KeyboardAccelerator`：加速键只在焦点位于其附加元素内部时才触发，
而 `Grid` 默认不可聚焦。给根元素 `IsTabStop="True"` 并在激活时 `Focus()`，键盘才有落点。

#### 设置如何生效

`MainPageViewModel` 每次收到播放状态时读 `Settings.DisplayMode`，因此保存设置后下一次状态推送
（250 ms 内）就按新模式走，不需要额外的应用步骤。曾经有一个空的 `ApplyDisplayModeAsync` 留在保存
路径里，那是换引擎前的残留，已删除。

#### 已知限制

- 视频投屏在 `Fullscreen` 模式下仍然是窗口内呈现。合成表面问题未解决前不给视频全屏。
- 全屏窗口没有多显示器选择，总是出现在主显示器。
- 投屏结束时窗口直接关闭，没有淡出或过渡。

#### 后续要让视频也能全屏

需要先查清 `MediaPlayerElement` 在窗口 presenter / 尺寸剧变后为什么不重新提交帧。可能的方向：
切换前后重新 `SetMediaPlayer`、把元素移出再移回视觉树、或在 `AppWindow.Changed` 之后显式触发一次
布局。这些都没有验证过，因此不写结论。

### 7.5 托盘图标与托盘菜单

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
- 单击与双击都打开主窗口；退出应用走菜单项，它会先释放渲染器再退进程。
- 菜单里的状态行读取 `RendererSession.CachedStatus`，与 UI 显示同一个状态源。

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

事件源与 UI 显示来自**同一个** `PlaybackStatus`，因此两者不会给出互相矛盾的状态。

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
2. **并发命令乱序**：旧引擎每个命令各自 `Task.Run`，同一属性的并发写入可能后发先至。
   改为取号排队，使「最后调用者胜出」成立。
3. **`SetVolume` 返回时值尚不可读**：旧引擎异步应用属性并回传事件；现在等待值可观测后再返回，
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

协议层原来照抄 392 条 `SinkProtocolInfo`，等于向控制端承诺「这些都能投」。现在清单只声明
**实测能播**的格式，依据是 [`media-matrix.md`](media-matrix.md) 里逐条的真实播放结果。

### 9.1 测量方式

- 样片：`tools/media-compat/make-fixtures.ps1` 生成 22 个（含 2 个负样本），不入库。
- 播放：`tools/media-compat/MfProbe` 把每个样片放进**独立进程**交给
  `Windows.Media.Playback.MediaPlayer`，位置时钟推进才算可播。
  一个进程测多个文件会把前一个文件的解码器算到后一个头上——这是实测踩到的坑。
- 生成：`tools/media-compat/measure-media.ps1` 跑完全部样片并生成 `docs/media-matrix.md`。
- 依赖判定：读进程模块，按 DLL 路径区分 `@system`（随 Windows）与 `@store`（可选扩展）。
  这是证据，不是从编码名推断"这个编码通常需要哪个扩展"。

### 9.2 声明的收缩（392 → 277 → 32）

第一次收缩（392 → 277）发生在 libmpv 时代：

| 移除类别 | 依据 |
| --- | --- |
| 无解码器格式（RealMedia、MIDI、ATRAC3、QCELP） | MIDI 用手工 SMF 实测 `unrecognized file format`；其余无解码器 |
| DRM profile（`WMDRM_*`） | 渲染器没有解密能力，声明即虚假承诺 |
| 占位值（`video/unknown` 等） | 从别的设备抄来的条目 |
| 静态图片（`image/*` 60 余条） | 无幻灯片功能，显示一帧即结束，看起来像投屏失败 |
| 音频写成 `video/*`（`video/mp3` 等） | 声明本身错误，控制端会按错误 MIME 投送 |

第二次收缩（277 → 32）发生在换引擎后：

| 移除类别 | 例子 | 依据 |
| --- | --- | --- |
| Media Foundation 完全不支持的容器 | `video/x-flv`、`video/swf` | 实测 `SourceNotSupported`，装扩展也无法播放 |
| 依赖 Store 扩展的编码 | `audio/ogg`、`audio/opus`、`audio/vorbis`、`audio/x-ms-wma`、`video/x-ms-wmv`、`video/x-msvideo` | 声明它们等于承诺一台干净机器做不到的事 |

保留 32 条：MP4/M4V/MOV/MKV/MPEG/MP2T 容器、MP3/MP4 音频/M4A/AAC/ADTS/FLAC/WAV/L16，
以及 12 个常用 `DLNA.ORG_PN` profile。

**HEVC、AV1、VP9、MPEG-2 的编码本身没有单独声明。** 它们的容器在清单里，控制端按容器投送，
能否解码取决于目标机器是否装了扩展。按容器声明让装了扩展的用户能用；按编码声明则会在
干净机器上制造必败的投送。

`SinkProtocolInfoTests` 把上述类别钉住：下次从别的设备抄清单时，回流会让测试失败。

### 9.3 硬件解码：没有开关了

0.5.0 的设置页有「硬件解码」开关，映射到 libmpv 的 `hwdec=auto-safe`，并且能读回
`hwdec-current` 确认实际用了什么。换成 Media Foundation 后这两件事都做不到了：

| 能力 | libmpv | Media Foundation |
| --- | --- | --- |
| 请求软/硬解 | `hwdec=auto-safe` / `no` | 无 API |
| 查询实际解码方式 | `hwdec-current` | 无 API |

实测确认：WinRT `MediaPlayer` 上与视频相关的属性只有 `IsVideoFrameServerEnabled` 与
`StereoscopicVideoRenderMode`，都不控制解码。Media Foundation 自己决定解码器集合。

因此**设置项被删除，而不是留着一个无效开关**。一个只会改变日志行的开关比没有开关更糟：
用户会以为关掉它解决了花屏，实际上什么都没变。

代价是真实的：驱动导致花屏时，用户没有软件解码的回退手段。这一点记录在此，不掩饰。

### 9.4 静态图片

Media Foundation **不能**打开图片：`MediaPlayer` 对 JPEG 返回 `SourceNotSupported`，WinRT 也没有
任何图片源 API（`MediaSource` 没有 `CreateFromImageFile`，反射确认）。所以图片不走播放器。

呈现由 XAML 完成：舞台里有一个 `Image` 元素与 `MediaPlayerElement` 并存，两者互斥显示。
`BitmapImage` 能直接从 HTTP URI 解码远程图片——封面图一直就是这么做的，因此没有引入任何新依赖。

播放器侧只承担三件事：

| 动作 | 行为 | 原因 |
| --- | --- | --- |
| `LoadAsync` | 不创建源，报告 `Transitioning → Paused` | 没有流可解码，但控制端必须看到「已就绪」 |
| `ResolveDesiredState` | 图片期间固定返回 `Paused` | 无源时 MF 报 `None`，会解析成 `Stopped`，把刚发布的 `Paused` 撤销掉 |
| `PlayAsync` | 直接返回成功 | 控制端要求「显示这张图」，而它已经在屏幕上 |

**为什么报 `PAUSED` 而不是 `PLAYING`。** 图片没有时间轴。报 `PLAYING` 会让控制端持续轮询
`GetPositionInfo`，拿到的位置永远停在 0，看起来像卡死。`PAUSED` 是诚实的描述。

界面侧 `TimelineVisibility` 依据 `PicturePresentation.IsStillImage` 隐藏进度条——这个判定
从 mpv 时代就存在，当时是为了遮住「JPEG 被当成 10 秒视频」的假时间轴，现在语义正好对上。

`SinkProtocolInfo` 因此重新声明 `image/jpeg`、`image/png`、`image/gif`、`image/bmp` 与 4 个
JPEG/PNG 的 DLNA profile。声明和实现必须同时存在：先声明再实现会重演「声明了但播不了」。

### 9.5 字幕与多音轨（决定延后）

双音轨 + 内嵌字幕样片（`video-h264-dualaudio-subrip.mkv`）可播，说明引擎侧无障碍；
但主流控制端只投单个媒体 URI，不会提供字幕 URI，AVTransport 1.0 也没有音轨选择动作。
在没有控制端会发这些请求的前提下实现接口只会得到死代码，因此延后，
重新评估条件：出现会发字幕/音轨选择请求的控制端，或 AVTransport 1.1 被广泛采用。

字幕呈现质量是这次换引擎的已知退步：libass 对 ASS/SSA 的支持远好于系统渲染器。
这一点没有量化测量，因此不做结论。

---
## 10. 分发与运行形态

### 10.1 决定

**只有一条渠道：用户级 MSIX。** 渲染器是 UI 进程内的一个类库，不是后台子进程。

| 渠道 | 安装方式 | 渲染器如何运行 |
| --- | --- | --- |
| MSIX（用户级） | `winapp cert install`（一次性）+ `Add-AppxPackage`（当前用户，不提权） | 与 UI 同进程；托盘「退出应用」时停；关窗后继续运行 |

完整论证、用户可见行为、已知限制与验证记录见 [`packaging.md`](packaging.md)。

**MSIX 不注册 Windows 服务。** 曾实测 `desktop7:Service`（SCM 托管，`LocalSystem`）：起停、自启、
卸载清理都正常，但服务落在 **session 0**，没有用户桌面，播放器无法创建渲染目标，投屏没有画面。
"投屏出画面"是产品的核心，所以放弃；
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
├── DlnRenderer.exe            WinUI 3 UI + 渲染器宿主（单进程）
├── DlnRenderer.Renderer.dll   SSDP、HTTP/SOAP、GENA、播放会话
├── DlnRenderer.Player.dll     Media Foundation 适配
├── DlnRenderer.Dlna.dll       协议实现
├── DlnRenderer.Core.dll       领域模型、状态机、设置
├── Assets\                    窗口标题栏图标与托盘图标（运行时从磁盘加载）
└── *.dll                      WinUI / Windows App SDK 依赖
```

包内没有 native 媒体组件：解码由 Windows 的 Media Foundation 完成。

开发运行（`winapp run`，未打包）与安装形态的差异只在这几处：

| 项 | 开发运行（未打包） | MSIX（用户级） |
| --- | --- | --- |
| 开机启动 | HKCU Run | 清单 `windows.startupTask`，设置页经 `StartupTask` API 开关（`StartupRegistration` 按是否有包标识分流） |
| 框架依赖 | 进程自己引导 Windows App Runtime | 清单必须声明 `Microsoft.WindowsAppRuntime.2`，否则 UI 启动即以 `REGDB_E_CLASSNOTREG` 崩溃 |
| 数据目录 | `%LOCALAPPDATA%\DlnRenderer` | 同左（实测未被虚拟化） |
| 受限能力 | 无 | `runFullTrust` |

`RendererLog.DataDirectory` 固定用 `%LOCALAPPDATA%\DlnRenderer\logs`。SCM 托管的那条路径已随
双进程架构一起删除（§12），不再有 session 0 分支。

### 10.3 端口与防火墙

固定 TCP 端口 **18090**（`DlnaOptions.DefaultHttpPort`）+ UDP 1900。固定端口是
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

正常退出（托盘「退出应用」）先 `await RendererHost.DisposeAsync()`。硬杀会留下
两个问题：SSDP socket 进入 `TIME_WAIT` 导致新起的副本短时间内无法重新加入多播组；视频窗口
与 named pipe 由服务自己持有，异常退出不会释放干净。因此脚本顺序是：
等待播放器释放 → 仅在仍存活时 `Stop-Process` → 进程消失后才动文件（否则 DLL 被锁）。

**升级时要停的恰恰是旧服务**，而旧服务不认识新的线协议版本。`stop-service.ps1` 因此按版本列表
依次尝试（新的在前，已知旧版在后）——版本不匹配时服务端只回错误帧、不断连，所以同一条管道上
可以试多个版本。实测：新服务返回 `service acknowledged shutdown (protocol 1.1)`，日志以
`shutdown requested over ipc` → `service stopped` 收尾；走到 `Stop-Process` 即说明这条路断了。

MSIX 升级没有停服钩子。单进程之后不再有"旧服务残留"问题：进程退出即全部结束。
`stop-service.ps1` 保留为脚本化维护与排障入口（`verify-service.ps1 -Stop` 与手工排查都用它）。

## 11. 许可证与可复现发布

### 11.1 当前状态：GPL-2.0-or-later，包内无 native 组件

**结论**：项目代码仍采用 **GPL-2.0-or-later**，但 0.6.0 起包内不再分发任何 native 媒体组件。

| 项 | 0.5.0 | 0.6.0 |
| --- | --- | --- |
| 包内 native 组件 | `libmpv-2.dll`（GPL-2.0-or-later）+ libvlc 全树（LGPL-2.1-or-later） | 无 |
| 项目代码许可证 | GPL-2.0-or-later | GPL-2.0-or-later（未改） |
| 许可证义务来源 | 随包 GPL 解码器 | 仅自有代码 |
| 可复现的格式能力 | 20 / 22 样片 | 18 / 22（装齐扩展）；干净系统更少（§9） |

**为什么保留 GPL 而不是顺手改成 MIT。** 当初选 GPL 的唯一原因是 libmpv 是 GPL 构建，
把项目拖了进来。移除它之后这个约束确实不再存在，改许可证也就在技术上可行。但那是项目
所有者的决定，不是实现者的：它影响所有下游使用者，且不可逆。因此 `LICENSE` 与既有许可证
声明保持原样，只删除失效的依赖条目。**如果要改，这是需要单独提出并确认的一次决策。**

### 11.2 义务的落实

| 义务 | 落实 |
| --- | --- |
| 项目自身 `LICENSE` | 根目录 `LICENSE`（GPL-2.0-or-later 全文） |
| 逐项第三方组件声明 | `THIRD-PARTY-NOTICES.md`（托管依赖 6 项 + 系统组件） |
| 许可证全文 | `LICENSES/`（GPL-2.0-or-later、MIT） |
| 随包分发 | `stage-legal-files.ps1` 在 `build-msix` 时写入并纳入必需文件清单 |
| 不再需要的 | libmpv / libvlc 的对应源码提供、构建配方说明、逐项静态链接组件清单 |

`LICENSES/` 从 13 份减到 2 份：其余文本（LGPL、BSD、Apache、ISC、MPL、WTFPL、FTL、Zlib、
curl）只服务于已移除的 native 组件，留着会让人以为包内仍有那些组件。

### 11.3 Media Foundation 的分发义务

`Windows.Media.Playback.MediaPlayer`、`MediaPlayerElement` 与 Media Foundation 的解码器都是
Windows 的组成部分，由操作系统分发。本项目不打包、不修改、不转分发它们，因此不产生随包
分发义务。

由此带来的用户可见后果，`THIRD-PARTY-NOTICES.md` §3 与 [`media-matrix.md`](media-matrix.md)
都写明了：HEVC、AV1、MPEG-2、VP9、Vorbis 依赖用户自行安装的 Store 解码器扩展，其中 HEVC 与
MPEG-2 是付费扩展。这是取舍的代价，不是缺陷。

### 11.4 可复现构建与产物校验（F5）

- `tools/package/hash-release.ps1`：生成 `SHA256SUMS.txt`（LF、可被 `sha256sum -c` 消费）
  与 `release-manifest.json`（版本、commit）；`-Verify` 比对并以非零码报错。
  0.5.0 时这里还记录 `libmpvSha256`，随 native 组件一起删除。
- `tools/package/verify-reproducible.ps1`：同状态构建两次，逐文件比较哈希。
- 签名：当前仅 dev 证书（本机）；正式分发需 CA 证书，缺口记在 [`packaging.md`](packaging.md)。

### 11.5 CI

`.github/workflows/ci.yml` 在 windows-latest 上 restore → build → test，并把
`stage-legal-files.ps1` 跑一遍以守住"分发包必带法律文件"的契约。

CI 不再需要供应 native 依赖——播放引擎是操作系统的一部分。唯一还需要的外部工具是
`choco install ffmpeg`：`SessionStateLifecycleTests` 用它生成测试素材。

CI 里不再有任何按测试名排除的过滤条件。0.5.0 时排除过一个"硬件解码必须被选中"的测试，
因为它断言 libmpv 在本机选了硬件解码器；现在没有这样的断言——Media Foundation 不回报
实际解码方式（§9.3），所以没有可断言的等价物。

### 11.6 剩余缺口（不阻塞"可分发"）

1. 正式代码签名证书未获取（F5 签名部分）。
2. 包体积与格式覆盖的取舍尚未在真实干净机器上验证（§9.1）。

**不在此做法律结论**，必要时咨询专业意见。

## 12. 0.6.0 迁移记录：双 native 引擎 → Media Foundation

### 12.1 迁移前的状态

0.5.0 的播放层有两套引擎（libmpv、libvlc）实现同一个 `IMediaPlayer`，由设置页切换。
两套引擎都画进 `VideoPresenter` 拥有的原生子窗口，共享同一份窗口与全屏逻辑。
包内因此有 227 MB 的解码器。

### 12.2 迁移做了什么

按依赖顺序，一次只动一层：

1. **先解决线程亲和性**（§4.3）。这是整个迁移的前置条件：`MediaPlayer` 必须在 UI 线程
   构造，而渲染器当时在后台线程启动。先改启动顺序，再换引擎，否则每一个后续问题都会被
   线程错误掩盖。
2. **写新引擎** `MediaFoundationPlayer`，复用已有的 `PlayerStatusPublisher`（节流、状态机
   跳转、去重、错误恢复），不重写第二份。
3. **删除旧引擎** `Mpv/`、`Vlc/`、`native/`，删除 `fetch-libmpv.ps1` 与 `verify-libmpv.ps1`，
   删除 `LibVLCSharp` 与 `VideoLAN.LibVLC.Windows` 两个包引用。
4. **删除窗口层** `VideoPresenter`、`VideoWindowPolicy`、`MonitorInterop`、
   `MonitorEventsListener`、`FullscreenGeometry`、`TopmostWindow`、`VideoTarget`。
   `RendererSession` 不再持有 presenter，构造参数从四个降到三个。
5. **把画面搬进 XAML**（§7.1）。
6. **收缩声明面**（§9.2），重新测量格式矩阵。

### 12.3 迁移中暴露的四个缺陷

都不是新引擎的 bug，而是旧代码里被掩盖的问题：

1. **ViewModel 的 dispatch 委托在错误的线程解析**（§4.3）。旧引擎在后台线程发布状态，
   `DispatcherQueue.GetForCurrentThread()` 同样返回 null——只是当时没人注意到 UI 不更新，
   因为原生窗口里的画面自己在动。画面搬进 XAML 后，这个缺陷立刻变成"投屏了但界面是待机页"。
2. **`StopAsync` 到达不了 `Stopped`**。Media Foundation 没有 Stop，暂停并回到起点不等于
   `MediaPlaybackState.None`。修法是清空 `Source`（§4.4）。
3. **播放结束不报 `Stopped`**。会话停在 `Paused`，控制端会一直显示暂停按钮（§4.4）。
4. **`SessionStateLifecycleTests` 用事件等待超时**。测试进程没有消息泵，`MediaPlayer` 的
   事件不投递。改为轮询 `PlaybackSession` 状态后，三个失败测试通过，整套测试从 77 秒
   降到 11 秒。

### 12.4 测试数量的变化

从 462 例降到 360 例。减少的 102 例全部是被删除的引擎专属测试：

| 删除的测试 | 数量 | 原因 |
| --- | --- | --- |
| `MpvCommandOrderingTests`、`MpvStateMapperTests`、`MpvPlayerReloadTests` | 约 30 | 测的是 libmpv 的调用顺序与信号映射 |
| `MpvPlayerIntegrationTests`、`MediaCompatibilityTests` | 约 20 | 真机加载 libmpv 并播放 |
| `VlcStateMapperTests`、`VlcVolumeTests` | 约 15 | 测的是 libvlc 的信号映射与那个 0–1 音量 bug |
| `VideoPresenterTests`、`VideoWindowPolicyTests`、`FullscreenGeometryTests` | 约 35 | 测的是已删除的窗口层 |
| `PlaybackEngineTests` | 6 | 引擎选择功能已移除 |

同时新增了 `SessionStateLifecycleTests`（7 例）覆盖会话状态契约，以及
`SinkProtocolInfoTests` 中针对新声明面的断言。这些测试替换的是"引擎怎么实现"，
留下的是"对外行为是什么"——后者才是换引擎时应该保住的。

### 12.5 没有做的事

- **没有重新许可**。项目仍是 GPL-2.0-or-later。移除 libmpv 让这个约束不再必要，但改许可证
  是项目所有者的决定，不由实现者顺手完成。`LICENSE` 与既有许可证声明保持原样，只删除失效
  的依赖条目（§11）。
- **没有重新设计 UI**。除了删除窗口层必须的改动（画面元素、可见性绑定），布局与交互不变。
- **没有改 DLNA 协议**。唯一的协议面变化是 `SinkProtocolInfo` 的收缩（§9.2）。
