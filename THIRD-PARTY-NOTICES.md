# 第三方组件与许可证声明

本文件随 DlnRenderer 的每个分发包一起提供（MSIX 包内有副本），说明包内第三方
组件的来源、许可证与获取对应源码的方式。

- 仓库：[tiramission/DlnRenderer](https://github.com/tiramission/DlnRenderer)
- 分发包内容：`DlnRenderer.exe`（单进程，含 UI 与渲染器）、`Assets\`、`LICENSE`、
  `LICENSES\`、本文件。
- 本项目代码的许可证：**GPL-2.0-or-later**，全文见 `LICENSE`。
- 本文档中的每一条结论都注明了核对依据（上游许可证文件 URL 或本地二进制实测方式），
  不依赖记忆或第三方元数据。核对方法与日期见 §6。

## 1. 本项目

```text
DlnRenderer — Windows DLNA Media Renderer
Copyright (C) 2026 DlnRenderer contributors
License: GPL-2.0-or-later
```

DlnRenderer 是自由软件：你可以依据自由软件基金会发布的 GNU 通用公共许可证（第 2 版或
你选择的任何更新版本）的条款重新分发和/或修改它。分发时不提供任何担保，包括适销性或
特定用途适用性的默示担保。详见 `LICENSE`。

从 0.6.0 起，包内不再包含任何 native 媒体组件。播放由 Windows 自带的 Media Foundation
完成，它是操作系统的一部分，不由本项目分发，因此不产生随包分发义务。项目仍保留
GPL-2.0-or-later 作为代码许可证。

## 2. 托管依赖（NuGet）

这些程序集随包分发。宽松型组件的完整许可条款在各自的包内 `LICENSE`/`license.txt`。

| 组件 | 版本 | 许可证 |
| --- | --- | --- |
| Microsoft.WindowsAppSDK | 2.7.0 | MIT |
| CommunityToolkit.Mvvm | 8.4.2 | MIT |
| WinUIEx | 2.9.3 | MIT |
| Microsoft.Windows.SDK.NET.Ref / CsWinRT 等 Windows SDK 投影 | 随 TFM | MIT |
| .NET 运行时 | 由用户机器提供（框架依赖发布） | MIT |

`Microsoft.Windows.SDK.BuildTools` 只用于构建，不随应用分发。

## 3. 由操作系统提供的组件

以下组件随 Windows 提供，本项目既不打包也不修改它们：

| 组件 | 作用 | 说明 |
| --- | --- | --- |
| Media Foundation（`mfplat`、`mfreadwrite`、`mf`、`evr` 等） | 解复用、解码、音视频渲染 | Windows 组件，受 Windows 许可约束 |
| `Windows.Media.Playback.MediaPlayer` / WinUI 3 `MediaPlayerElement` | 播放控制与 XAML 呈现 | Windows App SDK / 系统 API |
| Media Foundation 的可选解码器扩展（HEVC、AV1、MPEG-2、VP9、Web 媒体） | 对应格式的解码 | 由用户从 Microsoft Store 自行安装；部分为付费扩展。本项目不打包、不代为安装 |

这带来一个用户可见的后果：在没有安装对应扩展的 Windows 上，HEVC、AV1、MPEG-2、VP9 与
Vorbis 内容无法播放。`docs/media-matrix.md` 记录了实测结果，`SinkProtocolInfo` 只声明
基线可播的格式，因此控制端不会推送本机无法解码的内容。

## 4. 不随包分发的工具

`docs/licenses.md` §1 列出开发期工具（Node.js、FFmpeg CLI、`winapp` 等）。它们不进入
分发包，因此不在本文件中定义分发义务。FFmpeg CLI 只在测试素材生成与格式测量时使用。

## 5. 本项目的来源可见性

本项目是 GPL 软件：任何人都可以从上述仓库取得与分发包对应的完整源码。分发包**不含**
源码压缩包，这是 GPL §3 允许的"通过同一网络位置提供"的形式；若你收到的是物理介质，
同样可通过仓库取得源码。

## 6. 如何复现本文档的结论

```powershell
# 1. 确认分发包内的文件与本文档记录一致（含包内容清单与哈希）
pwsh tools/package/hash-release.ps1 -Verify

# 2. 确认包内没有 native 媒体组件
#    解包 MSIX 后，以下路径应当都不存在
Test-Path dist\DlnRenderer\libmpv-2.dll     # False
Test-Path dist\DlnRenderer\libvlc           # False

# 3. 查看本机的 Media Foundation 解码器扩展安装情况
Get-AppxPackage Microsoft.HEVCVideoExtension, Microsoft.AV1VideoExtension,
    Microsoft.MPEG2VideoExtension, Microsoft.VP9VideoExtensions, Microsoft.WebMediaExtensions |
    Select-Object Name, Version
```

核对日期：2026-12-01（移除 native 媒体组件后的托管依赖清单）。

## 7. 已知缺口

1. §3 的"由操作系统提供"是按 Windows 的常规分发方式记录的。如果将来改为自带解码器
   （例如为兼容性打包 libmpv 或第三方解码器），本文档必须重新增加对应的 native 章节，
   并在发布前做一次文件级许可证核对。
2. 本文档不是法律意见。分发前如需确认义务边界，请咨询专业人士。
