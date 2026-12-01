# 开发指南

本文件中的命令均在本仓库实际执行过（Windows 11 build 26300，.NET SDK 10.0.402）。

## 1. 环境要求

| 组件 | 版本 | 说明 |
| --- | --- | --- |
| Windows | 10 1809+ / 11 | 实测环境为 Windows 11 build 26300 |
| .NET SDK | 10.0.4xx | `global.json` 固定 10.0.402，允许滚动到更高 feature band |
| Windows SDK | 10.0.28000.0 | 通过 NuGet 的 SDK BuildTools 提供，无需安装 Visual Studio |
| winapp CLI | 0.7.1 | 创建/运行 Windows 应用、注册开发包 |
| 音频设备 | 可选 | 无设备时播放器仍可运行，但听不到声音 |

不需要安装 Visual Studio 或 VS Build Tools。

## 2. 首次准备

**不需要准备任何 native 依赖。** 播放引擎是 Windows 自带的 Media Foundation，仓库与分发包
都不含解码器二进制。

0.6.0 之前这里有一节说明如何获取 `libmpv-2.dll`（`scripts/fetch-libmpv.ps1`、两层哈希校验、
`libmpv.provenance.json`）。这些脚本随引擎一起删除了。

如果你的机器上缺少某些格式的解码器，那是 Windows 层面的问题，不是构建问题：见
[`media-matrix.md`](media-matrix.md) 里"干净 Windows"一列，以及
[`architecture.md`](architecture.md) §9。

## 3. 构建与测试

```powershell
dotnet restore DlnRenderer.sln
dotnet restore DlnRenderer.sln --locked-mode   # 验证锁文件未漂移
dotnet build DlnRenderer.sln -c Debug
dotnet test DlnRenderer.sln -c Debug
```

预期结果（2026-12-01 实测）：构建 0 警告 / 0 错误，测试 **457 通过 / 0 失败 / 0 跳过**（Core 67、Player 34、Dlna 230、Service 126）。

测试分两类：

- **纯单元测试**：状态机、状态映射、进度节流、SSDP/SOAP/DIDL 解析 —— 无外部依赖。
- **集成测试**：真实启动 Media Foundation 播放、回环 HTTP。会话状态测试用 `ffmpeg` 现生成
  素材，缺 ffmpeg 时跳过并说明原因。

### 3.1 CI 上的同一套测试

`.github/workflows/ci.yml` 在 `windows-latest` 上跑与上面完全相同的命令，只需额外
`choco install ffmpeg` 供应测试素材。CI 里没有按测试名排除的过滤条件。细节见
[`testing.md`](testing.md) §12。

## 4. 运行

```powershell
winapp run src/DlnRenderer.App -c Debug
```

启动即开始监听 SSDP（UDP 1900）与 HTTP（TCP 18090），不需要额外步骤。设置从
`%LOCALAPPDATA%\DlnRenderer\settings.json` 读取（设置页写入）。

> **改了渲染器代码之后重新构建即可生效。** 渲染器与界面在同一个进程里，不存在"旧服务"残留；
> 构建后重新启动应用就行。

### 4.1 UI 自动化验收（`winapp ui`）

窗口改动不用靠肉眼：`winapp ui` 用 UI Automation 读取与操作控件，与屏幕阅读器同一通道。

```powershell
winapp run src/DlnRenderer.App -c Debug -- --log "$env:TEMP\dln-ui.log"   # 另开一个终端窗口

winapp ui inspect -a <PID> --depth 8 -i      # 交互元素树（含控件名称、位置）
winapp ui search "后台服务" -a <PID>          # 按文本找元素
winapp ui set-value DeviceNameBox "名字" -a <PID>
winapp ui invoke <按钮 slug> -a <PID>
winapp ui screenshot -a <PID> --json         # 窗口截图
winapp ui invoke "显示隐藏的图标" -a explorer  # 托盘图标在隐藏图标区
winapp ui search "DlnRenderer" -a explorer
```

具体验收项与实测结果见 [`testing.md`](testing.md) §8。

附加诊断日志（`--log` 仅在显式指定时写文件）：

```powershell
winapp run src/DlnRenderer.App -c Debug -- --log "$env:TEMP\dln-ui.log"
```

关闭界面只是隐藏窗口：播放与 DLNA 发现会继续运行（这是设计要求）。
要停止整个应用，请在设置页点“退出整个应用”或在托盘菜单选“退出应用”（都会先释放渲染器
再退进程）。

> 重复启动时，第二个实例会因为无法占用同一 SSDP / HTTP 端口而明确失败，而不是静默并行运行。

清理开发包：

```powershell
winapp unregister --manifest src/DlnRenderer.App/Package.appxmanifest
```

## 5. 依赖与锁文件

- 所有版本集中在 `Directory.Packages.props`，`PackageReference` 不再写 `Version`。
- `src/DlnRenderer.App/packages.lock.json` 已生成，需提交到版本控制。
- 为什么只有 App 有锁文件：WinUI 工程的还原始终带 `RuntimeIdentifier`，锁文件稳定；类库/测试项目会被
  `winapp` 以带 RID 和不带 RID 两种方式还原，任何一侧带 RID 都会让另一侧报 `NU1004`。
  这些项目由中央包管理精确固定版本。

升级依赖的标准流程：

1. 修改 `Directory.Packages.props` 中的版本。
2. `dotnet restore src/DlnRenderer.App/DlnRenderer.csproj --force-evaluate`
3. 审查 `packages.lock.json` 的 diff。
4. `dotnet restore DlnRenderer.sln --locked-mode` + 完整构建与测试。

**不要**在未验证的情况下升级 Windows App SDK 或 MVVM Toolkit。

## 6. 常见问题

| 现象 | 原因 / 处理 |
| --- | --- |
| `Output directory ... is not empty`（退出码 2） | `winapp new --output .` 要求空目录；错误只写 stderr。用 `--force` 或指定子目录 |
| 某些格式提示无法播放 | 本机缺少对应解码器扩展；见 [`media-matrix.md`](media-matrix.md) |
| 投屏有声音但界面停在待机页 | 状态事件没有回到 UI 线程；检查 `MainPageViewModel` 的 dispatch 是否在构造时捕获队列 |
| `NU1004` 锁文件与项目不一致 | 依赖或 RID 变更后未更新锁文件；按上节流程重新生成并审查 |
| 播放时没有声音 | 确认系统输出设备；这是环境问题，不是播放器错误 |
| 画面没有出现 | 确认 `PlayerElement.SetMediaPlayer` 已绑定到播放器实例（`AttachPlayer`），且 `ShowsVideo` 为真 |

## 7. 版本控制

仓库根目录即 `.git` 所在目录，默认分支 `main`。首次基线提交为
`chore: initialize DlnRenderer project baseline`（提交哈希见 `git log -1`）。

被忽略、**不入库**的内容：

- 所有 `bin/`、`obj/`、`.vs/`、测试结果与日志/转储。
- 本地媒体文件（mp4/mkv/webm/mp3/flac/wav 等），用于手工播放验证。
- 机器特定的本地配置（`*.local.json`、`*.secrets.json`、`.env`）。

明确**入库**的例外：

- `tests/DlnRenderer.Player.Tests/Media/sample-video.mp4`（2 秒、约 13 KB 的测试夹具）。
- `src/DlnRenderer.App/packages.lock.json`（App 的依赖锁文件）。
- `src/DlnRenderer.App/Properties/PublishProfiles/*.pubxml`（仅描述目标 RID，无凭据）。

本仓库未配置远程仓库。

## 8. 目录说明

```text
src/DlnRenderer.App/         WinUI 3 UI + 渲染器宿主（RendererHost）+ 诊断日志
src/DlnRenderer.Core/        领域模型、播放状态机、IMediaPlayer、设置
src/DlnRenderer.Dlna/        SSDP、HTTP、SOAP、AVTransport、ConnectionManager、DIDL、UpnpTime
src/DlnRenderer.Player/      Media Foundation 适配、状态发布、进度节流
src/DlnRenderer.Renderer/    渲染器类库：RendererSession、DLNA 宿主（不是可执行文件）
tests/DlnRenderer.Core.Tests/
tests/DlnRenderer.Player.Tests/    含 13 KB 视频夹具 Media/sample-video.mp4
tests/DlnRenderer.Dlna.Tests/
tests/DlnRenderer.Renderer.Tests/
tools/control-point/         ssdp-discover / renderer-check / media-server / capture-window
tools/package/               build-dist / install / uninstall / firewall-rules / build-msix / verify-service
tools/assets/                make-icons（生成应用图标与 MSIX 瓦片/启动图）
src/DlnRenderer.App/Assets/  AppIcon.ico、瓦片与启动图（均由 make-icons 生成）
docs/                        architecture（决策） / testing（验证记录） / development（本文件）
                             packaging（分发与发布） / protocol（DLNA/UPnP 侧）
                             media-matrix / licenses
```

## 9. 图标与图片资源

`src/DlnRenderer.App/Assets/` 里的 PNG/ICO **不是手绘后丢进去的二进制**，由脚本生成：

```powershell
pwsh tools/assets/make-icons.ps1              # 重新生成全部资源
pwsh tools/assets/make-icons.ps1 -Preview artifacts/icon-preview   # 另外导出各尺寸对比图
```

- `AppIcon.ico` 含 16/20/24/32/40/48/64/96/128/256 十个 32bpp DIB 帧（标题栏与托盘都读这个文件）；
- 小于 24px 的尺寸只用播放标记，24px 起用“屏幕边框 + 标记”：更小的尺寸上边框会细到一个像素以下，
  糊成一团；
- 瓦片、启动图与 Store 图标比例写在脚本的 `$assets` 表里，尺寸必须与文件名里的 `scale-200` /
  `targetsize-*` 限定符一致，否则打包后系统挑不到该变体。

改图标时不要只改 PNG：先改脚本里的几何与配色，再重新生成，否则下次生成会把改动覆盖掉。

## 10. 调试 DLNA 的实用命令

```powershell
# 发现
pwsh tools/control-point/ssdp-discover.ps1 -SearchTarget "urn:schemas-upnp-org:device:MediaRenderer:1"

# 完整 AVTransport 流程（需要媒体源）
node tools/control-point/media-server.js "$env:TEMP\dln-media" 18777
pwsh tools/control-point/renderer-check.ps1 -MediaUrl "http://<本机LAN地址>:18777/long.mp4"





# 抓取渲染器视频窗口的内容（不受其他窗口遮挡影响）
pwsh tools/control-point/capture-window.ps1 -Hwnd 0x<窗口句柄>
```

服务日志默认写入 `%LOCALAPPDATA%\DlnRenderer\logs\service-<日期>.log`。两行对排查特别有用：

```text
# 启动横幅带 build 号与进程号，便于对齐日志与任务管理器
service starting (pid 41360, build 0.3.0, udn uuid:...)

# 每次页面上报显示目标都记一行 —— 画面位置问题的第一手证据
video target: mode=Embedded enabled=False host=0x1A2B3C rect=240,120 1200x680
```

这两行的含义见 [architecture.md](architecture.md) §7。
