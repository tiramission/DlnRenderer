# 分发形式与发布

状态：**只有一条渠道：用户级 MSIX 包**（2026-12-01 起）。MSIX 是**用户级**包，不注册 Windows 服务。

| 渠道 | 产物 | 安装方式 | 服务如何运行 | 状态 |
| --- | --- | --- | --- | --- |
| MSIX（用户级） | `dist/msix/DlnRenderer-x64.msix` | `winapp cert install`（一次性，管理员）+ `Add-AppxPackage`（**当前用户，无需提权**） | UI 在用户会话里拉起 `DlnRenderer.Service.exe` | 已验证（见 §6） |

## 1. 决定

**MSIX 是唯一的分发形式，服务不由 SCM 托管。** 这是实测后改变的结论，原因见 §2。

- 出包：`tools/package/build-msix.ps1` 发布 App/Service → 复制 libmpv 与 Assets → 暂存法律文件 →
  `winapp package` + 签名 → **解包回验**。
- 安装：`winapp cert install`（一次性信任 dev 证书）+ `Add-AppxPackage`（当前用户）。
- 卸载：系统"设置 → 应用 → 卸载"。
- 开机启动：清单里的 `windows.startupTask`，由设置页通过 `StartupTask` API 开关。
- 防火墙：清单能力不保证创建入站规则，也没有安装期提权钩子，改由设置页「网络与发现」一次 UAC 授权补齐（§5）。

### 1.1 为什么放弃便携式（绿色包）

早期有第二条渠道：`build-dist.ps1` 产出一个文件夹，`install.ps1` 复制到 `%ProgramFiles%\DlnRenderer`
并补防火墙规则、快捷方式与 HKCU Run，`uninstall.ps1` 成对清理。2026-12-01 移除，理由：

1. **两条渠道 = 两套要各自验证的安装/升级/卸载路径**，而两者共享同一份产物，收益是"不用信任证书"，
   成本是每次改动都要在两处回归。那套脚本的安装/升级/卸载三步实测记录已随脚本一并移除
   与 MSIX 的验收（§11）几乎不重叠。
2. **绿色包的"干净升级"依赖提权脚本，而 MSIX 恰恰做不到这一点**——这不是绿色包的优势而是它的
   唯一独有功能：`install.ps1` 先调 `stop-service.ps1` 停旧服务再覆盖文件。但这要求用户每次升级都
   开管理员 PowerShell，与"桌面应用应该能自己升级"的预期相反；实际使用中用户会直接覆盖文件夹，
   于是反而更容易留下旧服务进程。
3. **MSIX 解决了绿色包解决不了的事**：系统级卸载入口、版本化安装目录、升级时旧目录不被复用、
   `startupTask` 由系统管理（用户可在"设置 → 应用 → 启动"里改）。
4. **少一条渠道就少一类"文档说的和实际不一样"**：两条渠道的差异表（开机启动机制、框架依赖、
   数据目录、卸载入口）本身就是维护负担，而差异对用户没有价值——行为被刻意做成一致的。

**保留的能力**：`stop-service.ps1`（干净停服，供脚本化维护与排障使用）、`firewall-rules.ps1`
（手工兜底，见 §3）、`verify-service.ps1`（MSIX 体检）、`hash-release.ps1`、`stage-legal-files.ps1`、
`verify-reproducible.ps1`。这些都不是"便携式渠道"专属。

**代价（如实记录）**：开发期重打包必须先 `Remove-AppxPackage`（同版本号内容不同会被拒绝），
且必须有已签名的包才能运行"打包形态"。日常开发用 `winapp run`（未打包）不受影响。

## 2. 为什么不用 `windows.service`（实测教训）

上一版把服务注册成 SCM 托管的打包服务（`desktop7:Service`，`LocalSystem`）。服务的起停、
自启、卸载清理都验证通过，**但投屏没有画面**：

```
mpv fatal: Failed to create swapchain: ... (0x887a0022)
mpv error: Failed initializing any suitable GPU context!
player status Error ... no audio or video data played
```

SCM 托管的服务运行在 **session 0**，那里没有用户桌面，GPU 交换链建不出来，mpv 无法输出视频。
本产品的核心用途就是"投屏出画面"，所以这条路在当前架构下不成立。

另一个事实：用户级包（`Add-AppxPackage` 不提权）**不能**注册 `windows.service`——该扩展需要
受限能力 `packagedServices` / `localSystemServices`，属于机器级部署。想要"用户级 MSIX"就必须放弃它。

改成用户级后的收益：

| 项 | 用户级 MSIX |
| --- | --- |
| 视频窗口 | ✅ 服务在用户会话（session 1）里，窗口、GPU、全屏置顶都与开发运行一致 |
| 数据目录 | ✅ `%LOCALAPPDATA%\DlnRenderer`，无需 ProgramData、无需 ACL |
| 安装权限 | ✅ 安装包本身不需要管理员（只有首次信任开发证书需要） |
| 卸载 | ✅ 系统卸载即可 |
| 需要的受限能力 | 仅 `runFullTrust` |

代价：服务不再"开机即在"，而是随用户登录（`windows.startupTask`）或手动打开 UI 才起来。
这与 AGENTS.md §4 对首版的要求一致（普通后台子进程，不装 Windows Service）。

## 3. 实际交付物

| 文件 | 作用 |
| --- | --- |
| `tools/package/build-msix.ps1` | 发布 Service 再发布 App 到同一暂存目录 → 复制 libmpv 与 Assets → 暂存法律文件 → `winapp package` + 签名 → **解包回验** |
| `tools/package/verify-service.ps1` | MSIX 体检：包已装、**无 SCM 服务**、清单含运行时依赖、UI 启动且不崩溃、服务在**用户会话**（非 session 0）、`description.xml` 可达 |
| `tools/package/stop-service.ps1` | 通过 IPC `Shutdown` 干净停止服务（与托盘"退出应用"同一路径）。**按协议版本列表依次尝试**：它要停的往往是尚未升级的旧服务，而版本不匹配时服务端只回错误帧、不断连，所以同一条管道上可以试多个版本。升版时同步脚本里的版本列表 |
| `tools/package/firewall-rules.ps1` | UDP 1900（SSDP）+ TCP 18090（描述/SOAP/GENA），限定专用/域网络。**手工兜底**：正常路径是设置页的一键放行，此脚本用于规则被手工删改、或界面读不出策略的机器 |
| `tools/package/hash-release.ps1` | 为 `.msix`（或任意产物路径）生成/校验 `SHA256SUMS.txt` 与 `release-manifest.json` |
| `tools/package/stage-legal-files.ps1` | 把 `LICENSE`、`LICENSES/`、`THIRD-PARTY-NOTICES.md` 写入暂存目录 |
| `tools/package/verify-reproducible.ps1` | 两次发布同一 git 状态并逐文件比对哈希（比对**发布产物**而非 `.msix`，见 §7.6） |

`build-msix.ps1` 的解包回验会断言：清单**没有** `windows.service` / `packagedServices` /
`localSystemServices`；**有** `Microsoft.WindowsAppRuntime.2` 依赖、`runFullTrust`、`startupTask`；
包里有两个 exe、`libmpv-2.dll`、`libvlc\win-x64\`、`AppIcon.ico`。断言前会先剥掉 XML 注释，避免清单里
解释性文字被误匹配。

## 4. 用户可见行为

| 行为 | MSIX（用户级） |
| --- | --- |
| 服务生命周期 | UI 拉起；托盘"退出应用"时停；关窗后继续运行 |
| 开机启动 | `windows.startupTask`（设置页开关；用户也可在"设置 → 应用 → 启动"改） |
| 安装 | `Add-AppxPackage`（当前用户）；首次需信任证书（管理员一次） |
| 安装位置 | `%ProgramFiles%\WindowsApps\DlnRenderer_<版本>_x64__<发布者ID>\`（受保护，用户不可写） |
| 升级 | 提高版本号后 `Add-AppxPackage`（**同版本号内容不同会被拒绝**，见 §5）。**没有提权钩子停旧服务进程** |
| 升级后 | 新 UI 拉起新服务，若失败需在设置页"重启后台服务"；旧进程可能残留，见 §5 |
| 数据目录 | `%LOCALAPPDATA%\DlnRenderer`（未被虚拟化） |
| 卸载 | "设置 → 应用 → 卸载" |

## 5. 已知限制与未验证项

- **防火墙入站规则不保证自动创建。** manifest 的 `internetClientServer` / `privateNetworkClientServer`
  不保证生成入站规则（本机上 MSIX 产生了 `AllCapabilities` / `ServerCapability` 形态的规则，但不能当作
  跨机器保证）。MSIX 渠道没有安装期提权钩子，因此由界面兜住：设置页「网络与发现」读取本机防火墙策略
  判断 UDP 1900 / TCP 18090 是否被当前网络放行，缺失时给出一次 UAC 授权的「允许发现」，按与
  `firewall-rules.ps1` 同名的规则创建（TCP 规则按包族名限定，只对专用/域网络开放）。主页在服务已连接
  但未放行时会显示警告并可跳到设置页。
  **检测与脚本生成已用真实策略、真实 cmdlet（`-WhatIf`）验证；真实 UAC 添加未在本机跑过。**
- **同版本号重装会被拒绝**（`0x80073CFB`）。开发期重打包需先 `Remove-AppxPackage` 再安装；
  发布时必须递增版本号。
- **依赖的 Windows App Runtime 必须已安装。** 清单声明了对 `Microsoft.WindowsAppRuntime.2 ≥ 2.5.1`
  的框架依赖；缺失时 `Add-AppxPackage` 会失败而不是装完再崩。干净机器上的行为**未验证**。
- **服务不再开机即起**，只在用户登录后（启用开机启动时）或手动打开 UI 后可用。
- **UI 与后台服务必须同版本，升级后要重启服务。** 两者是独立可执行文件：旧服务会静默忽略它不
  认识的 IPC 字段（例如 `VideoTarget.Enabled`），线协议版本不匹配时则直接拒绝请求——表现为"修好
  的缺陷又出现了"。MSIX 没有停服钩子，跨协议版本升级后旧进程会残留，界面会提示"版本不一致"，
  需用户在设置页重启后台服务。契约与排查见 [`ipc-protocol.md`](ipc-protocol.md) §3、§6。
- **"开机启动"未做重启实测。** `StartupTask` 的 API 路径编译通过，但没有真正注销/重启验证。
- **正式代码签名。** 当前是**固定在仓库中**的 dev 证书（`tools/package/devcert.*`，
  指纹 `8781E2D1…`，有效期至 2027-10-22）；分发给其他机器仍需 CA 证书。
- 只测了 x64；没有 ARM64/x86 的 libmpv 构建（见 [licenses.md](licenses.md)）。

## 6. 用户级 MSIX 验证记录（2026-10-22）

| 检查项 | 结果 |
| --- | --- |
| 清单无 SCM 服务、含运行时依赖/`runFullTrust`/`startupTask` | ✅ `build-msix.ps1` 解包回验通过 |
| `Add-AppxPackage`（当前用户，无提权）安装 | ✅ `Status: Ok`，`Get-Service DlnRenderer.Service` 无结果 |
| UI 启动且不崩溃 | ✅ session 1，响应正常，窗口句柄有效，无 Application 1000 崩溃事件 |
| 服务由 UI 拉起，运行在用户会话 | ✅ `DlnRenderer.Service` session 1 |
| 日志与状态目录 | ✅ `C:\Users\jaign\AppData\Local\DlnRenderer\logs\`，日志标注 `launch: interactive/ui` |
| 视频窗口创建 | ✅ `video surface created (hwnd …)`，投送时 `video presenter fullscreen/hidden` 切换 |
| 真实控制端（192.168.1.72）发现 → 取描述/SCPD → 订阅 → `SetAVTransportURI` → `Play` | ✅ 日志完整 |
| 投送期间 mpv 错误（swapchain / GPU context） | ✅ **无**（上一版 session 0 下每次必现） |
| `description.xml` → 200，含 `AVTransport` | ✅ |

> 未覆盖：画面是否真的显示在屏幕上我没有做截图确认，只确认了窗口创建、presenter 切换和播放状态为
> `Playing`、无 mpv 报错。需要你目视确认一次。

## 7. CI 打包与发布（`release.yml`）

打包曾经只在一台机器上手工跑过，"能发布"于是依赖那台机器。现在整条路径在 CI 上可复现，
而且**版本号与发布说明都由仓库声明**，不需要在 GitHub 网页上编辑任何东西。

### 7.1 触发：推送 tag

**推送 `v<版本>` 的 tag 就是发布。** 没有表单要填，也没有按钮要点。

```powershell
# 1) 改三处，然后提交
#    Directory.Build.props      <Version>0.4.2</Version>
#    Package.appxmanifest       Version="0.4.2.0"
#    CHANGELOG.md               ## [0.4.2] - <日期>
git commit -am "release: 0.4.2"

# 2) 打 tag 并推送 —— 这一步就是发布
git tag -a v0.4.2 -m "DlnRenderer 0.4.2"
git push origin main v0.4.2
```

**为什么用 tag 触发而不是表单**：tag 本身就是不可变的版本标识。用表单输入版本号时，
"发的是 0.4.1 还是 0.4.2" 取决于操作者在网页上敲了什么；用 tag 时，发布对象就是仓库里那个
提交点，事后也能用 `git describe` 对回来。

workflow 会校验 tag 与仓库一致，任一不符就拒绝发布：

| 校验 | 不符时的含义 |
| --- | --- |
| tag 名形如 `v1.2.3` | 不是发布 tag（如 `v0.5.0-beta` 会先被拒） |
| `Directory.Build.props` 的 `<Version>` | tag 说的版本仓库构建不出来 |
| `Package.appxmanifest` 的 identity（三位 + `.0`） | 包会装不上或无法升级 |
| `CHANGELOG.md` 有该版本条目 | 发布页会是空的 |

重复推送同一个 tag 不会重建发布：已存在 release 时，workflow 仍会构建并验证，但不重发。

**只看发布说明、不发布**：`gh workflow run release.yml -f dry_run=true`。它会用当前 ref 的版本名
构建全部产物并打印说明，在创建 release 前停下，也不创建任何 tag。

预发布不靠开关判断：版本号带连字符（如 `v0.5.0-beta.1`）自动标记为 pre-release。

**若本版本包含 IPC 线协议版本变更**（`IpcProtocol.Version`），还要：

- 同步 `tools/control-point/ipc-check.ps1` 的 `$protocolVersion` 与 `tools/package/stop-service.ps1`
  的版本列表——两者自己拼消息，过期会让脚本命令全被拒绝；
- 在 `CHANGELOG` 条目里写明"升级后需重启后台服务"，因为旧进程不会自己退出（§5）。

### 7.2 步骤

1. 读 tag 并校验：tag 格式、`Directory.Build.props`、`Package.appxmanifest`、`CHANGELOG.md` 四处一致；
   已存在 release 时记下并跳过最后的发布。
2. 从 `CHANGELOG.md` 提取该版本条目，空条目直接失败。
3. `microsoft/setup-WinAppCli@v0.2`（钉 `v0.7.1`）——官方文档指定的 CI 安装方式，优于自己下载。
4. 预热打包工具链：`winapp tool -- makeappx /?` 与 `signtool /?`，**按输出横幅判断**而不是退出码
   （`makeappx /?` 即使成功也返回 1）。缺 Build Tools 时 winapp 会自行下载。
5. `fetch-libmpv.ps1 -Download`（双哈希）与 `choco install 7zip`。
6. 使用**仓库内固定的** dev 证书 `tools/package/devcert.pfx`：校验它与 `devcert.cer` 指纹一致、且未临近过期，不一致或即将过期直接失败。不会再生成新证书。
7. `build-msix.ps1 -Cert <本次证书>` → `hash-release.ps1 -Path dist/msix/DlnRenderer-x64.msix`。
8. 组装资产 + 导出 `.cer` + 写 `SHA256SUMS-assets.txt`。
9. 合成发布说明：**CHANGELOG 条目在前**（本次变了什么），固定部分在后（安装、升级、校验、许可）。
10. `gh release create --verify-tag --notes-file`——`--verify-tag` 让 gh 拒绝自己建 tag；
    tag 缺失说明触发有问题，不应拿一个新 tag 掩盖。

### 7.3 发布说明的组成

| 部分 | 来源 | 是否每个版本都变 |
| --- | --- | --- |
| 版本标题、本次变更 | `CHANGELOG.md` 的 `## [<版本>]` 条目 | 是 |
| 安装、首次运行、升级注意、校验、许可 | `tools/package/release-notes.template.md` | 否 |
| 资产哈希列表 | `SHA256SUMS-assets.txt` | 是（自动填入） |

模板里的 `{{VERSION}}` / `{{CHANGELOG}}` / `{{SUMS}}` 未全部替换时 workflow 直接失败——
发布页上出现 `{{VERSION}}` 是没人会注意到的那类错误。

**发布说明全中文**，包括固定部分。这是面向中文用户的项目，发布页中英混杂只会降低可信度。

**`CHANGELOG.md` 是发布说明的唯一来源，不要在 GitHub 网页上编辑 release。**
网页上的修改不会被下次构建继承，也不在仓库历史里。

### 7.3 发布资产

| 资产 | 用途 |
| --- | --- |
| `DlnRenderer-<ver>-win-x64.msix` | 用户级 MSIX（唯一安装包） |
| `DlnRenderer-dev.cer` | **公钥证书**（与仓库中的 `tools/package/devcert.cer` 逐字节相同），用户只需信任一次，后续版本无需重做 |
| `SHA256SUMS-assets.txt` | 上面每个资产的哈希 |
| `release-manifest.json` | 版本、commit、libmpv 指纹、包内文件清单 |

`.pfx`（含私钥）不挂在 Release 上，但**它在公开仓库里**（`tools/package/devcert.pfx`，密码 `password`）。
这是为了固定签名身份而做的取舍，后果必须说清楚：

- **好处**：MSIX 升级要求签名身份不变且证书已受信任；固定证书让用户只信任一次，`.cer` 在每次
  发布中字节一致（哈希也不变）。
- **代价**：任何拿到仓库的人都能签出 Windows 会显示为 `CN=AppPublisher` 的包。因此这个证书
  **只证明身份标签，不证明来源**。验证来源请用 `SHA256SUMS-assets.txt` 里的哈希，或 GitHub
  Release 页面的 asset digest。
- **期限**：证书有效期至 **2027-10-22**。workflow 在剩余不足 14 天时会直接失败，提醒续期
  （`-ForceCert` 重新生成后需同步导出新的 `.cer`，并接受旧安装无法升级）。
- **正式发布**仍应换成 CA 证书；届时 Publisher 会变化，属于一次性的破坏性切换，需要写进升级说明。

### 7.4 用户如何装（dev 证书）

```powershell
# 1. 一次性信任（管理员）
Import-Certificate -FilePath .\DlnRenderer-dev.cer -CertStoreLocation Cert:\LocalMachine\Root
# 2. 安装（当前用户，无需提权）
Add-AppxPackage -Path .\DlnRenderer-<版本>-win-x64.msix
```

### 7.5 实测（2026-10-22）

证书固定在 `8781E2D1…` 之后，连续发了 `v0.1.0`（run `39714170910`）与正式版 `v0.2.0`
（run `39715222046`），均全部步骤通过、零 annotation。`v0.2.0` 是首个**正式版**（非 pre-release），
GitHub 已标记为 `Latest`。

| 检查 | 结果 |
| --- | --- |
| 两个版本签名者指纹 | ✅ 均为 `8781E2D1…` |
| `DlnRenderer-dev.cer` 哈希跨版本 | ✅ 两版均为 `c2c4554f…`，与仓库内 `devcert.cer` 一致 |
| 下载后 `sha256sum -c` 重算 | ✅ `OK`，与 GitHub 自报的 asset digest 一致 |
| 信任 `.cer` 后签名状态 | ✅ `UnknownError` → `Valid` |
| `Add-AppxPackage` 安装发布包 | ✅ `Status: Ok` |
| **0.1.0 → 0.2.0 原地升级**（不先卸载） | ✅ 安装后版本变为 `0.2.0.0`，`Status: Ok` |
| 正式版**全新安装**（无旧版本） | ✅ `0.2.0.0`，`Status: Ok`；签名 `Valid`，签名者 = `8781E2D1…` |
| 旧版本回装被系统拒绝（防降级） | ✅ `0x80073D06`，提示已装更高版本 `0.2.0.0`（预期行为，非缺陷） |
| 发布说明 markdown 渲染 | ✅ 行内代码与代码块正常（不再出现 ```` `` ````） |
| 清理（卸载 + 移除证书信任） | ✅ 残留包 0，根存储中 AppPublisher 证书 0 |

「原地升级」这一项是固定证书存在的主要理由：如果用每次新生成的证书，上表这一行必然失败。

**未覆盖**：干净机器（无 .NET 10 桌面运行时、无 Windows App Runtime）的安装体验；
ARM64；CA 签名。发布说明里已如实声明这些未知项。

### 7.6 可复现构建的范围

`verify-reproducible.ps1` 比对的是**发布产物**（App + Service + libmpv + Assets + 法律文件），
不是 `.msix` 本身。原因：MSIX 是 zip 容器，会记录每个条目的创建时间，同一份输入两次打包得到
两个不同的包文件。因此可声明的是"进入包的二进制与数据可复现"，包本身的完整性由另外两道检查覆盖：

- `build-msix.ps1` 解包后断言清单与必需文件（§3）；
- `hash-release.ps1` 为发布出来的 `.msix` 记录哈希，写进 Release 的 `SHA256SUMS-assets.txt`。

若将来需要连 `.msix` 字节都可复现，需要引入确定性的打包步骤（固定条目时间戳），目前没有做。
