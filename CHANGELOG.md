# 更新日志

本文件记录每个发布版本的变更。格式参考 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)，
版本号遵循 [语义化版本](https://semver.org/lang/zh-CN/)。

发布流程由 `.github/workflows/release.yml` 自动完成：它从本文件**提取对应版本的条目**作为
GitHub Release 说明，因此**本文件是发布说明的唯一来源**——不要在 GitHub 网页上手工编辑。
发布说明的固定部分（安装步骤、证书说明、升级注意）在 `tools/package/release-notes.template.md`。

## [未发布]

## [0.6.0] - 2026-12-01

播放引擎换成 Windows 自带的 Media Foundation，包体积从 131 MB 降到十几 MB，界面与画面的
层级问题彻底消失。代价是格式覆盖收窄，这一版有明确的能力变化，升级前请读「不兼容的变化」。

### 不兼容的变化

- **播放引擎从 libmpv / libVLC 换成 Media Foundation。** 两套随包 native 引擎全部移除，
  改用 `Windows.Media.Playback.MediaPlayer` + XAML `MediaPlayerElement`。
  - 不再能播放 **FLV** 与 **SWF**：Media Foundation 没有这两个容器的解复用器，装任何
    解码器扩展都无济于事。
  - **HEVC、AV1、MPEG-2、VP9、Vorbis** 改为依赖用户自行安装的 Microsoft Store 解码器扩展，
    其中 HEVC 与 MPEG-2 是付费扩展。没有扩展的机器上这些内容无法播放。
  - 实测：装齐扩展时 18/22 样片可播；干净 Windows 上约 10/22。逐条结果见
    `docs/media-matrix.md`。
  - 音频输出设备选择、实际硬件解码方式查询不再可用。
- **`SinkProtocolInfo` 从 277 条收到 32 条。** 移除了 Media Foundation 完全不支持的容器
  （FLV、SWF）与依赖付费扩展的编码。控制端不会再推送这些内容——这是有意的：与其让手机
  投一个必然失败的格式，不如让它在列表里就看不到。
- **视频不再是原生子窗口。** 画面现在是 XAML 里的普通元素。
- **全屏模式暂缓提供。** 设置页的「全屏」选项已置灰，并注明「尚未实现，后续版本提供」。
  选择只保留「窗口」一种：画面显示在主页舞台里，由下方控制坞操作。
  - 老版本写下的 `displayMode: Fullscreen` 会被当作「窗口」处理，不会把窗口推进一个
    当前版本无法正确呈现的模式。设置文件本身不被改写。
  - 原因是实测发现全屏切换会丢掉画面：无论用 `AppWindow.SetPresenter(FullScreen)` 还是
    去掉边框铺满显示器，`MediaPlayerElement` 的合成表面在窗口状态切换后都不再重绘。
    这个问题尚未解决，所以宁可先不给这个选项，也不发一个点了就黑屏的按钮。
- **「UI 窗口」改名为「窗口」。** 只剩一种模式时，名字里的「UI」不再有区分作用。
- **默认显示方式改为「窗口」。** 之前默认全屏；全屏不可用后，全新安装不应落在它上面。
- **包体积从 131 MB 降到 15.5 MB。**

### 移除

- `VideoPresenter`（1179 行）、`VideoWindowPolicy`、`MonitorInterop`、`MonitorEventsListener`、
  `FullscreenGeometry`、`TopmostWindow`、`VideoTarget` 及其几何契约。
- `src/DlnRenderer.Player/Mpv/`、`Vlc/`、`native/`，`scripts/fetch-libmpv.ps1`、
  `tools/verify-libmpv.ps1`。
- `LibVLCSharp` 与 `VideoLAN.LibVLC.Windows` 两个包引用。
- 设置页的「播放内核」单选组（mpv / VLC），以及 `RendererSettings.PlaybackEngine`。
- **设置页的「硬件解码」开关。** WinRT `MediaPlayer` 没有解码方式开关，也不回报实际用了
  哪种解码器（实测：视频相关属性只有 `IsVideoFrameServerEnabled` 与
  `StereoscopicVideoRenderMode`）。留一个只会改变日志行的开关比没有开关更糟。
- **设置页的「重启播放器」按钮。** 它是为「设备名需要重启才生效」而存在的，而设备名现在
  只需重建 DLNA 宿主：播放中的媒体不中断，`description.xml` 的 `friendlyName` 立即更新，
  URL 与端口不变。剩下的两个设置（设备名、显示方式）都能立即生效，按钮没有存在理由了。
- `hash-release.ps1` 的 `libmpvSha256` 指纹；CI 与发布流程里的 `fetch-libmpv` 与 7z 步骤。
- `LICENSES/` 从 13 份减到 2 份：其余文本只服务于已移除的 native 组件。

### 改进

- **设置页可以下载 libmpv-2.dll。** 存到 `%LOCALAPPDATA%\DlnRenderer\libmpv\`，可删除，并显示已下载的
  版本号。当前版本不加载它——播放仍走 Media Foundation，卡片上写明了这一点。
  下载的是**当时的最新版**，不是固定版本：运行时读 GitHub 的 `/releases/latest` 重定向拿 tag，
  再按发布方的命名规则拼出资产名。校验值取自同一发布里的 `sha256.txt`，不是写死在代码里的常量。
  新增依赖 SharpCompress（MIT，纯托管）用于解压 7z。
- **全屏显示对静态图片可用。** 设置页「投屏显示」选「全屏」后，投图片会开一个独立无边框窗口铺满
  显示器，按 Esc 或点右下角按钮退出。窗口在投屏时抢焦点，否则 Esc 收不到。视频投屏即使选全屏也仍在
  窗口内呈现——`MediaPlayerElement` 的合成表面在窗口状态变化后不重绘，这个问题没有解决（见
  `docs/architecture.md` §7.4）。「全屏」选项因此不再置灰。
- **侧栏底部加了「退出应用」。** 关闭窗口只是隐藏到托盘，此前唯一能真正退出的入口是托盘菜单
  和设置页里的按钮——一个在托盘溢出区里，一个要先找到设置页。现在导航栏底栏有一个电源图标项，
  展开时显示文字，折叠时是图标加悬停提示。
- **控制栏显示当前投屏类型与分辨率。** 投屏时右下角读作「视频 · 640×360」或「图片 · 640×360」，
  停止后消失。视频尺寸来自播放器的 `PlaybackSession.NaturalVideoWidth/Height`；图片不走播放器，
  尺寸来自 `BitmapImage` 解码后的 `PixelWidth/Height`，并忽略已被替换的那张图的迟到回调。
- **静态图片可以投屏了。** 之前是明确拒绝（Media Foundation 打不开图片），现在由 XAML 的
  `Image` 元素呈现，与 `MediaPlayerElement` 互斥显示——`BitmapImage` 能直接从 HTTP URI 解码，
  封面图一直就是这么做的，所以没有引入任何新依赖。播放器侧只做三件事：接受加载、报告
  `PAUSED`（图片没有时间轴，报 `PLAYING` 会让控制端一直轮询一个永远不会动的位置）、
  `Play` 返回成功。
- `SinkProtocolInfo` 重新声明 `image/jpeg`、`image/png`、`image/gif`、`image/bmp` 与 4 个
  JPEG/PNG 的 DLNA profile。声明和实现必须同时存在，先声明再实现会重演「声明了但播不了」。
- **主页顶部的状态横幅移进控制栏。** 单进程之后「已连接」是常态、用户也无事可做，不值得
  占一整行高度。现在它是右下角一个小圆点加短语（`发现已开启 · 播放内核 Media Foundation`），
  舞台因此明显变高。**防火墙警告仍留在顶部**：它有操作按钮、出现频率低，而且是用户自己
  无法从播放器里看出来的那类失败。
- 双进程时代的 `ServiceBuildMismatch`（UI 与服务版本不一致）随单进程一起删除。
- **设置页新增「支持的格式」卡片。** 播放用系统解码器，能否播放取决于本机装了什么，
  而这一点从界面上完全看不出来。卡片分三档写清楚：无需额外安装 / 需要 Store 解码器扩展
  （注明 HEVC 与 MPEG-2 付费）/ 不支持（FLV、SWF、静态图片），并给出跳转 Store 的入口。
- **失败文案改成能看懂的话。** 之前格式不支持只显示 `media playback failed (0xC00D36C4)`；
  现在写成「无法播放该格式：系统缺少对应的解码器。HEVC、AV1、MPEG-2、VP9 与 Vorbis 需要从
  Microsoft Store 安装解码器扩展。（0xC00D36C4）」——HRESULT 保留供诊断，但不再是全部内容。
- **静态图片改为明确拒绝。** 实测 `MediaPlayer` 打开 JPEG 直接 `SourceNotSupported`，且 WinRT
  没有任何图片源 API（`MediaSource` 无 `CreateFromImageFile`）。这是平台缺口，不是能绕过的问题，
  因此在加载前就识别并返回 `Play` 501 与中文原因，而不是让用户看到黑屏加一个错误码。

### 修复

- **连续投多张图片，屏幕始终显示第一张。** `ImageSource` 只在 `IsStillImage` 由假变真时
  被通知，而投第二张图时这个标志早就是真了，setter 短路返回，绑定再也不重算——每张新图
  都被第一张盖住。修复：每次状态更新都无条件通知 `ImageSource`，由 getter 比对 URI 决定
  是否重建 `BitmapImage`（未变时返回缓存实例，所以重复投同一张不会闪）。
- **手机从相册投图片失败，报「系统缺少对应的解码器」。** 手机投图时不发 DIDL 元数据，
  或者发了但不带 `protocolInfo`，于是 `MimeType` 为空，`IsStillImage` 判不出来，图片被当成
  视频交给 Media Foundation，回来的是 `0xC00D36C4`。修复：没有 MIME 时回退到 URI 的扩展名
  （`.jpg`/`.jpeg`/`.png`/`.gif`/`.bmp`/`.webp`/`.tif`/`.heic`/`.avif`），只匹配路径、
  忽略查询串——签名 CDN 链接里什么都可能有，在查询串里匹配会把视频误判成图片。
  声明的 MIME 仍然优先：控制端说 `video/mp4` 的 `.jpg` 链接应当按视频处理。
- **播放中进度条不更新，只在暂停时才跳。** Media Foundation 不提供周期性的位置事件——
  libmpv 会每秒推送几次 `time-pos`，旧引擎因此从不需要定时器。换引擎后位置只在状态切换、
  时长变化等事件发生时被读取，于是播放期间滑块看起来是冻结的，暂停那一刻才补上。
  修复：播放器自己起一个 250 ms 的采样定时器，与发布管线的节流窗口一致；采样走
  `urgent: false` 的普通路径，不会重置节流把限流废掉。实测界面位置 41→43→46→48 秒实时
  推进，暂停后冻结在 00:57。
- **没有 DIDL 元数据的投屏只有声音没有画面。** 控制端可以不发 `CurrentURIMetaData`，
  这时没有 MIME 类型可判断，媒体类型停在 `Unknown`，页面因此一直显示待机面板——而播放
  本身是正常的（状态 PLAYING、进度在走）。开发期一直用带元数据的脚本投屏，所以没发现；
  装成 MSIX 后用手写的裸 SOAP 请求才暴露。修复：源打开后用
  `PlaybackSession.NaturalVideoWidth/Height` 判断真实流构成，检测结果优先于声明的 MIME。
- **投屏时界面一直停在待机页。** `MainPageViewModel` 的 dispatch 委托在播放器线程上调用
  `DispatcherQueue.GetForCurrentThread()`，拿到 null，所有状态更新被静默丢弃。旧实现里画面在
  原生窗口里自己动，所以这个缺陷看不出来；画面搬进 XAML 后立刻暴露。改为在构造时（UI 线程）
  捕获队列。
- **停止后状态到不了 STOPPED。** Media Foundation 没有 Stop，暂停并回原位仍停在 `Paused`。
  改为清空 `Source`——这是到达 `MediaPlaybackState.None` 的唯一途径。会话保留 URI，
  后续 Play 会重新加载同一媒体。
- **播放结束后控制端一直显示暂停按钮。** 会话停在末帧的 `Paused`。现在记录 `_ended` 标志，
  状态解析直接返回 `Stopped`，Play 时清除。
- **`SessionStateLifecycleTests` 超时。** 测试进程没有消息泵，`MediaPlayer` 的事件不投递。
  改为轮询 `PlaybackSession` 状态后三个失败测试通过，整套测试从 77 秒降到 11 秒。

### 文档

- `architecture.md` §4（播放引擎）、§7（投屏呈现）、§9（媒体能力边界）、§11（许可证）、
  §12（迁移记录）重写；§12 由「双播放内核」改为本次迁移的记录。
- `media-matrix.md` 由新工具重新生成：每个样片在独立进程中播放，并记录它加载了哪些解码器
  DLL、这些 DLL 来自系统还是 Store 扩展。「干净 Windows 上能不能播」由此成为证据，而不是
  按编码名猜。
- `tools/media-compat/measure-media.ps1` 改为驱动 `tools/media-compat/MfProbe`；
  `media-matrix.md` 现在可以真正一键重跑。
- `licenses.md`、`THIRD-PARTY-NOTICES.md` 删除 libmpv / libvlc 条目。项目代码的许可证
  **未改动**，仍是 GPL-2.0-or-later——改许可证是项目所有者的决定，不在这次迁移范围内。

### 测试

462 → 360 例。减少的 102 例全部是引擎专属测试（libmpv 调用顺序与信号映射、libvlc 状态映射
与音量 bug、已删除的窗口层）。新增 `SessionStateLifecycleTests`（7 例）覆盖会话状态契约。


## [0.5.0] - 2026-12-01

单个进程、托盘改用 WinUIEx，并修掉三处一直在影响使用的缺陷。这一版有行为变化，升级前请读「不兼容的变化」。

### 不兼容的变化

- **界面与渲染器合并为一个进程。** 之前 `DlnRenderer.exe` 通过命名管道控制独立的
  `DlnRenderer.Service.exe`。拆开的理由（"关闭窗口不能中断播放"）其实由托盘常驻就已满足，
  代价却是实打实的：一套跨进程的窗口几何契约、两份各自维护的播放状态、约 1100 行 IPC 层，
  以及 MSIX 升级后可能残留的旧服务进程。现在只有一个可执行文件。
  - 安装目录里不再有 `DlnRenderer.Service.exe`。
  - 升级后不会有旧服务进程残留，不需要再手动"重启后台服务"。
  - 代价是失去崩溃隔离：解码器若让进程崩溃，界面会一起退出。这是已知且已接受的取舍。
- **"UI 窗口"模式不再提供全屏。** 嵌入播放时画面是宿主窗口的原生子窗口，XAML 控件无法覆盖它，
  所以全屏只能靠再开一个置顶窗口承载控件——那套东西又需要自己处理置顶、圆角裁剪、边框抑制、
  跟随窗口重定位和三条退出路径。现在显示方式直接决定形态：`UI 窗口` 是舞台内播放 + 下方控制坞，
  `全屏` 是覆盖一块屏幕、无控件。要全屏请在设置里改显示方式。

### 修复

- **音量滑块拖不动。** libvlc 的音量变更通知里 `Volume` 是 0.0–1.0 的小数，而属性是 0–100。
  代码把两者当同一套单位，于是 40% 变成 0.4，四舍五入后是 **0**；而这个通知在设置之后才到达，
  每次设音量都被立刻改写成 0 并推回界面，滑块松手就弹到最左。两套单位现在分开处理。
  同时确认：`MediaPlayer.Volume` 的读回值滞后一次写入，不能用来校验。
- **投屏图片上的文字遮挡。** 待机面板（封面、标题、文件名）没有可见性绑定，永远显示，
  在嵌入模式下会浮在画面上。现在按是否有画面折叠。
- **静态图片显示假进度条。** mpv 把 JPEG 当成长度 10 秒的单帧视频，界面因此画了一条
  无法拖动的进度条。现在按控制端声明的 MIME 类型识别静态图片并隐藏时间轴。

### 变更

- **托盘改用 WinUIEx。** Windows App SDK 至今没有托盘 API，之前是手写 `Shell_NotifyIcon` 加
  原生 `TrackPopupMenu`（与应用的 Fluent 视觉完全不搭）；改用 WinUI `MenuFlyout` 后，菜单又被
  Windows 11 的任务栏收纳区挡住——`MenuFlyout` 渲染在宿主窗口拥有的弹出窗口里，被拥有的窗口
  永远不能盖在置顶窗口之上，而收纳区正是 Explorer 的置顶窗口。WinUIEx 的 `TrayIcon` 接管菜单
  呈现，层级正确，菜单仍是普通 XAML，保留主题画刷与圆角。
- Windows App SDK 升到 **2.7.0**。
- 设置页布局：说明文字原本比标题右缩进约 10px（`MaxWidth` 让 TextBlock 把剩余空间均分居中），
  右侧控件各行左边缘不齐（列宽 `Auto` 逐行计算）。现在描述填满所属列，右侧列固定宽度并右对齐。
- 主界面与控制坞的状态文案从"后台服务"改为"渲染器"。

### 内部

- 两个播放内核（mpv / VLC）的发布管线合并为 `PlayerStatusPublisher`，节流、去重与状态机恢复
  规则只存在一份，并首次有了测试覆盖。此前它们分别是两个类的私有方法，测试不到，也容易分叉。
- 视图模型改为构造注入，不再直接访问 `App` 的静态状态。
- `DlnRenderer.Service` 更名为 `DlnRenderer.Renderer`——它早已不是服务，而是类库。
- 测试 448 → 462。

## [0.4.2] - 2026-12-01

发布流程改为由 tag 触发，发布说明统一为中文。没有代码、协议或播放行为的改动。

### 变更

- **推送 tag 即发布**。`release.yml` 改为监听 `push: tags: v*`，不再通过手动输入版本号触发。
  tag 是版本号的唯一来源，workflow 校验它与 `Directory.Build.props`、MSIX identity 与
  `CHANGELOG.md` 四处一致，任一不符就拒绝发布。这也意味着发布对象事后能用 `git describe`
  对回来，而不是“当时在网页上敲了什么”。
- workflow 不再自己创建 tag。`gh release create` 改用 `--verify-tag`：tag 缺失说明触发有问题，
  不应该拿一个新 tag 掩盖。
- 预发布不靠开关判断：版本号带连字符（如 `v0.5.0-beta.1`）自动标记为 pre-release。
- 重复推送同一个 tag 不会重建发布：已存在 release 时仍构建并验证，但不重发。
- **发布说明改为全中文**。之前固定部分（安装、升级、校验、许可）是英文，与 CHANGELOG
  的中文正文混在一起。现在整页中文。

### 文档

- 更新仓库 About 描述：去掉已移除的“绿色包”，改为说明用途（把手机上的视频、音乐投到电脑播放）
  与安装方式（用户级 MSIX，无需管理员）。
- `docs/packaging.md` §7 改为描述 tag 触发流程，并说明为什么用 tag 而不是表单。

## [0.4.1] - 2026-12-01

文档整理与发布流程自动化。没有协议或播放行为的改动。

### 变更

- **分发形式收敛为单一 MSIX 渠道**。移除便携包（`build-dist.ps1` / `install.ps1` /
  `uninstall.ps1`）：两条渠道意味着两套安装/升级/卸载路径要各自验证，而便携包的"干净升级"
  恰恰要求用户每次开管理员 PowerShell 覆盖文件。`stop-service.ps1`、`firewall-rules.ps1`
  保留为维护与排障入口。
- `firewall-rules.ps1` 不再用 `-Program` 把规则绑定到可执行文件路径。MSIX 的安装目录带版本号
  （`WindowsApps\DlnRenderer_<版本>_x64__<id>\`），绑定 exe 的规则会在第一次升级后静默失效。
  改为按端口 + 专用/域网络限定。
- 发布流程全自动：版本号、CHANGELOG 条目、GitHub Release 说明与资产由 CI 一次完成。
- `hash-release.ps1` 默认目标改为 `dist/msix`，并支持对单个 `.msix` 计算哈希；单文件模式下
  仍记录 `libmpvSha256` 指纹。
- `verify-reproducible.ps1` 改为自行复现打包的发布步骤（原脚本调用的 `build-dist.ps1` 已删除），
  并明确比对范围是发布产物而非 `.msix`——zip 容器会记录条目时间戳。
- **libmpv 升级到 `v0.42.0-239-g6a9819831`**（FFmpeg `N-129408`）。原因不是追新：上游
  `zhongfly/mpv-winbuild` 只保留最近若干天的构建，旧的 `2026-10-19` 归档已被删除，CI 拉不到。
  新构建的许可证判定不变（`mpv-configuration` 仍不含 `-Dgpl=false`），哈希已更新到脚本与
  许可证文档。真实播放测试全部通过。

### 文档

- 删除 `ROADMAP.md`、`docs/msix-assessment.md`、`docs/stage-b-evidence.md`。阶段计划已全部
  完成，两份评估/证据文档的结论已合并进 `docs/architecture.md` 与 `docs/testing.md`。
- `AGENTS.md` 从 609 行压缩到 116 行，只保留约束。修正其中与代码不符的内容：IPC 命令表
  （原列 12 条，实际 8 条）、推送事件表（原列 5 个具名事件，实际是承载完整快照的单一 `event`）、
  "仅 libmpv"（实际双内核）、目录树中不存在的目录。
- `docs/architecture.md` 重排为主题章节，删除阶段 0 的中间态记录。修正 §5.2 关于"无媒体时
  Play/Pause/Seek 返回 701"的错误描述——实际是记日志后忽略，这正是部分客户端能投屏的前提。
- `docs/testing.md` 删除便携包的安装/升级/卸载验收表（脚本已不存在，记录无法复现）。
- README 补充第二播放内核（libVLC），测试计数更新为 457。

## [0.4.0] - 2026-10-27

### 新增

- **第二播放内核 libVLC**。播放内核从架构假设变成设置项：`RendererSession` 依赖
  `IMediaPlayer`，服务按 `RendererSettings.PlaybackEngine` 实例化 `MpvPlayer` 或 `VlcPlayer`；
  `--engine mpv|vlc` 可覆盖。内核初始化失败会让启动失败，不会静默回退到另一个内核。
  设置页新增内核单选组，切换需重启服务；当前内核显示在控制坞与全屏控制条上。
- **舞台式播放界面**。投屏画面嵌入服务状态栏与控制坞之间的圆角舞台，投屏期间标题栏、导航栏、
  状态栏与控制坞都保持可用。舞台下方是常驻控制坞（播放/暂停、停止、静音、音量、进度、全屏），
  窗口播放不再弹出悬浮控件；悬浮控制条只在全屏时出现，约 2.5 秒无鼠标活动自动隐藏。

### 修复

- **libVLC 画面绿色伪影**：D3D11 视频输出以 flip 模型向自建子窗口栈呈现，是嵌入式渲染伪影的
  已知来源。引擎锁定 `--vout=direct3d9` 并配对 `--avcodec-hw=dxva2`。
- **libVLC 播放时光标变成沙漏**：探针证实是引擎线程直接 `SetCursor`，窗口消息层拦不住。
  三层修复：禁用 VLC 的鼠标/键盘输入、子类化其 vout 窗口应答 `WM_SETCURSOR`、播放器在视频
  矩形内以 60 ms 定时器纠正光标。实测从投放第 0 秒起 40/40 次采样均为箭头。
- **防火墙发现能力**：入站规则缺失是唯一"应用看起来坏了但日志一切正常"的故障。新增
  `FirewallCoverage`（纯判定，16 个单元测试）、`FirewallPolicyReader`（COM 读策略，几十毫秒）、
  `FirewallRuleInstaller`（一次 UAC 授权添加）。设置页「网络与发现」可检测并一键放行，
  主页在服务已连接但未放行时显示警告。
- **libVLC 投屏卡在 TRANSITIONING**：`Media(LibVLC, string)` 是 path 语义，http URL 被当成本地
  文件打开；改用 `Uri` 重载。加载期间的 `EncounteredError` / `EndReached` 不再被当作旧媒体事件吞掉。

## [0.3.1] - 2026-10-23

### 修复

- **Stop 之后进度条失效**：`Stop` 置位 `_needsReload`，但延后 seek 的判断只看"无媒体"与
  "状态为 Stopped/Error"，漏了它。Stop 之后播放器在拆除上一个文件期间仍报告 Buffering，
  于是延后 seek 以为媒体还在、直接把请求丢了——进度条会动，播放位置不动。

## [0.3.0] - 2026-10-23

### 新增

- **UI 窗口播放模式**。设置页可选「全屏」或「UI 窗口」；后者把画面嵌进主窗口内容区，
  投屏途中仍能操作界面。IPC 新增 `SetVideoTarget`，坐标是物理像素、相对主窗口客户区——
  只有 UI 知道自己的 DPI 与布局，服务端因此不需要处理窗口移动。

### 修复

- **Seek 卡住**：libmpv 的 `loadfile` 会清掉 `pause`，以"加载后暂停"为意图的调用实际得到
  一个卡在 `core-idle` 的播放器，所有等待加载完成的调用方 3×5 秒后超时。现在记住暂停意图并在
  `FILE_LOADED` 重新应用，加载期间发出的 `Play` 优先。
- **全屏悬浮条**：圆角改为裁剪窗口区域（`SetWindowRgn`），关掉系统边框与 NC 渲染（两者都要在
  窗口显示后再设一次，否则会被 WinUI 重刷）；自动隐藏；退出全屏补上 Esc 与投屏结束两条路径。
- 画面矩形改回内容区，全屏态才用整个 `XamlRoot`。

## [0.2.0] - 2026-10-22

### 新增

- **DLNA 协议面对齐参考实现**：设备描述改用默认命名空间（`d:` 前缀会让按元素名匹配的客户端
  判定"这不是渲染器"）；SSDP 应答全部 6 个搜索目标；`GetProtocolInfo` 声明 277 条实测格式
  （通配符会被判为"不接受任何格式"）；SSDP 改单一通配 socket；补 `X_DLNADOC` 与 `Date`。
- **GENA 事件订阅**：`SUBSCRIBE` / 续订 / `UNSUBSCRIBE`，`LastChange` 事件。首帧事件在
  SUBSCRIBE 的 200 响应 flush 之后才发，同一订阅的 NOTIFY 串行且 SEQ 严格递增。
- **RenderingControl**：音量与静音，作用于播放器自身而非 Windows 主音量。
- **投屏窗口**：服务进程持有的全屏置顶窗口，多显示器、DPI 感知、`Escape` 退出。
- **托盘与设置页**：关闭窗口不影响播放；设备名、开机启动、关闭行为、硬件解码持久化到
  `%LOCALAPPDATA%\DlnRenderer\settings.json`。
- **发布基础设施**：可复现构建、哈希清单、固定开发证书、CI 打包与发布。

### 修复

- 无媒体时的 `Play`/`Pause`/`Seek` 不再返回 701，`Seek` 越界改为夹取——客户端在
  `SetAVTransportURI` 之前恢复进度是常规行为，报错会让手机立刻显示投屏失败。
- 静态图片投屏（`image-display-duration=inf`），否则抖音一类的图文投屏会在 1 秒后结束。

## [0.1.0] - 2026-10-22

首个可运行版本：WinUI 3 界面 + 独立后台服务 + SSDP/HTTP/SOAP/AVTransport + libmpv 播放，
用户级 MSIX 分发包。

[未发布]: https://github.com/tiramission/DlnRenderer/compare/v0.4.2...HEAD
[0.4.2]: https://github.com/tiramission/DlnRenderer/compare/v0.4.1...v0.4.2
[0.4.1]: https://github.com/tiramission/DlnRenderer/compare/v0.4.0...v0.4.1
[0.4.0]: https://github.com/tiramission/DlnRenderer/compare/v0.3.1...v0.4.0
[0.3.1]: https://github.com/tiramission/DlnRenderer/compare/v0.3.0...v0.3.1
[0.3.0]: https://github.com/tiramission/DlnRenderer/compare/v0.2.0...v0.3.0
[0.2.0]: https://github.com/tiramission/DlnRenderer/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/tiramission/DlnRenderer/releases/tag/v0.1.0
