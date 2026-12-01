# 更新日志

本文件记录每个发布版本的变更。格式参考 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)，
版本号遵循 [语义化版本](https://semver.org/lang/zh-CN/)。

发布流程由 `.github/workflows/release.yml` 自动完成：它从本文件**提取对应版本的条目**作为
GitHub Release 说明，因此**本文件是发布说明的唯一来源**——不要在 GitHub 网页上手工编辑。
发布说明的固定部分（安装步骤、证书说明、升级注意）在 `tools/package/release-notes.template.md`。

## [未发布]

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
