# 依赖与许可证清单

状态：**许可证已确定**。本项目代码采用 **GPL-2.0-or-later**，见仓库根目录 `LICENSE`。
分发包内的第三方组件声明见 [`THIRD-PARTY-NOTICES.md`](../THIRD-PARTY-NOTICES.md)。

决策与理由记录在 [`architecture.md`](architecture.md) §11。

> 0.6.0 起包内不再有 native 媒体组件：播放改用 Windows 自带的 Media Foundation。
> 因此 libmpv（GPL）与 libvlc（LGPL）两个条目已从本文件删除——它们不再被引用，也不再被分发。

## 1. 托管依赖

全部版本由 `Directory.Packages.props` 集中固定。

| 组件 | 版本 | 许可证 | 用途 | 备注 |
| --- | --- | --- | --- | --- |
| .NET SDK / Runtime | 10.0.402 / 10.0.13 | MIT | 运行时与构建 | 框架依赖发布，运行时由用户机器提供 |
| Microsoft.WindowsAppSDK | 2.7.0 | MIT | WinUI 3 / 窗口 / 打包 / `MediaPlayerElement` | nuspec 内含 `license.txt` |
| Microsoft.Windows.SDK.BuildTools | 10.0.28000.2705 | Microsoft Windows SDK 许可条款 | 构建工具 | **非** OSI 开源；仅构建期使用，不随包分发 |
| Microsoft.Windows.SDK.BuildTools.WinApp | 0.7.1 | Microsoft 许可条款 | `dotnet run` 包身份支持 | 仅开发期 |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | MVVM（`ObservableObject`） | App |
| WinUIEx | 2.9.3 | MIT | 托盘图标与托盘菜单 | App；WinUI 无托盘 API，该库提供 `TrayIcon`，`ContextMenu` 事件接收 WinUI `Flyout`，由库负责在正确层级呈现 |
| Microsoft.NET.Test.Sdk | 17.14.1 | MIT | 测试宿主 | 测试项目 |
| xunit | 2.9.3 | Apache-2.0 | 单元/集成测试 | 测试项目 |
| xunit.runner.visualstudio | 3.1.4 | Apache-2.0 | 测试适配器 | 测试项目 |
| coverlet.collector | 6.0.4 | MIT | 覆盖率收集 | 测试项目 |
| SharpCompress | 0.50.12 | MIT | 解压 7z（libmpv 的发布格式） | Renderer；纯托管，无 native 组件。.NET 本身不支持 7z |

`DlnRenderer.Core`、`DlnRenderer.Dlna` 与 `DlnRenderer.Player` **没有直接引入任何第三方 NuGet 依赖**：
SSDP 用 `System.Net.Sockets`，HTTP 用 `TcpListener`，SOAP/DIDL 用 `System.Xml.Linq`，
播放用 Windows SDK 投影的 Media Foundation。

`DlnRenderer.Renderer` 只有一个：SharpCompress，用于解压 libmpv 的 7z 发布包（见 §4）。

开发用工具（**不随产品分发**，因此不产生分发义务）：

| 组件 | 版本 | 许可证 | 用途 |
| --- | --- | --- | --- |
| Node.js | 24.22.0 | MIT | `tools/control-point/media-server.js` 媒体源与验证脚本 |
| FFmpeg（`ffmpeg`/`ffprobe`） | 9.0.2 | LGPL/GPL（取决于构建） | 仅用于生成测试媒体 |

## 2. 系统组件（不随包分发）

播放链路由 Windows 提供，本项目既不打包也不修改：

| 组件 | 许可证 | 分发状态 |
| --- | --- | --- |
| Media Foundation（`mfplat`、`mfreadwrite`、`mf`、`evr` 等） | Windows 许可条款 | 操作系统自带 |
| `Windows.Media.Playback.MediaPlayer` / WinUI 3 `MediaPlayerElement` | Windows 许可条款 | 操作系统 / Windows App SDK 自带 |
| Media Foundation 可选解码器扩展（HEVC、AV1、MPEG-2、VP9、Web 媒体） | 各自条款；HEVC 与 MPEG-2 为付费扩展 | 由用户自行从 Microsoft Store 安装 |

这类组件不产生随包分发义务，但有一个用户可见的后果：未安装对应扩展的 Windows 无法播放
HEVC、AV1、MPEG-2、VP9 与 Vorbis 内容。实测结果见 [`media-matrix.md`](media-matrix.md)，
声明面的对应收缩见 [`architecture.md`](architecture.md) §9.2。

## 3. 已评估但未采用

| 组件 | 声称许可证 | 结论 |
| --- | --- | --- |
| libmpv（zhongfly 构建） | GPL-2.0-or-later（构建选项实测） | 0.5.0 前随包分发。移除原因见 §4 |
| VideoLAN.LibVLC.Windows 3.0.24 | LGPL-2.1-or-later（nuspec） | 0.5.0 前随包分发。移除原因见 §4 |
| NuGet `Endpne.LibMPV.Windows` 0.41.0 | LGPL-2.1-or-later（nuspec） | 实测其 `libmpv-2.dll` 同为 GPL 构建，**元数据不可信**，未采用 |
| NuGet `HanumanInstitute.LibMpv` 0.10.1 | MIT（托管封装） | 本身合规，但只需约 10 个函数，自写 P/Invoke 更小，未引入 |
| Macast（Python DLNA renderer） | GPL-3.0（PyPI 元数据实测） | 与本项目定位/许可冲突，未复用 |

## 4. 为什么移除 native 播放引擎

| 维度 | 保留双引擎 | 改用 Media Foundation |
| --- | --- | --- |
| 包体积 | 131 MB（227 MB 解包后） | 十几 MB |
| 许可证 | 随包 GPL 解码器，把项目拖进 GPL | 仅自有代码 |
| 窗口复杂度 | 原生子窗口 + 几何契约 + 置顶 + 圆角裁剪 | XAML 元素 |
| 格式覆盖 | 20 / 22 样片 | 18 / 22（装齐扩展），干净系统更少 |

代价明确记录在 [`media-matrix.md`](media-matrix.md) 与 [`architecture.md`](architecture.md) §9。
这不是"免费变好"，而是一次有明确取舍的交换。

**注意**：项目代码的许可证**没有因此改变**。改许可证是项目所有者的决定，不在这次迁移的
范围内，理由见 [`architecture.md`](architecture.md) §11.1。

## 4.1 设置页的 libmpv 下载

设置页可以把 `libmpv-2.dll` 下载到 `%LOCALAPPDATA%\DlnRenderer\libmpv\`。**当前版本不加载它**，
播放仍走 Media Foundation；这个功能只是让想要 libmpv 的用户不必自己去找构建。

分发性质要说清楚：

- 下载的是 zhongfly/mpv-winbuild 的 `mpv-dev-x86_64` 构建，**GPL**。取当时的最新版，不固定版本。
- 它由用户在本机主动下载，**不随 MSIX 分发**，因此不给本项目增加分发义务。
- 校验值取自**同一发布**里的 `sha256.txt`，不是写死在代码里的常量——写死的常量只能证明文件与
  代码里那份一致，证明不了与发布方发布的一致。
- 下载后仅在本地存放，不上传、不上报。

若将来真的把它接成可选播放引擎，那个版本的许可证结论必须重新评估：**分发** GPL 二进制与
**让用户自行下载** GPL 二进制，义务完全不同。这一点是 [`architecture.md`](architecture.md) §11.1
留给项目所有者的决定。

## 5. 分发前必须补齐 → 已完成的清单

| # | 义务 | 状态 | 落实位置 |
| --- | --- | --- | --- |
| 1 | 项目自身 `LICENSE` | ✅ | 根目录 `LICENSE`，GPL-2.0-or-later 全文 |
| 2 | 包含 GPL-2.0 许可证全文 | ✅ | `LICENSES/GPL-2.0-or-later.txt` |
| 3 | 逐项第三方组件声明 | ✅ | `THIRD-PARTY-NOTICES.md`（托管依赖 + 系统组件） |
| 4 | 说明构建工具仅用于构建、不随应用分发 | ✅ | `THIRD-PARTY-NOTICES.md` §2、本文件 §1 |
| 5 | 分发包内含法律文件（不能只在仓库里） | ✅ | `build-msix.ps1` 复制 `LICENSE`、`LICENSES/`、`THIRD-PARTY-NOTICES.md` 并校验存在 |
| 6 | 发布产物的哈希清单，可校验 | ✅ | `tools/package/hash-release.ps1`（生成/校验 `SHA256SUMS.txt`） |
| 7 | 构建可重复的自动化检查（CI） | ✅ | `.github/workflows/ci.yml`：restore/build/test + 法律文件暂存 |

**遗留缺口**（不阻塞"可分发"，但对外发布前应补）：正式代码签名证书未获取，
见 [`packaging.md`](packaging.md)。
