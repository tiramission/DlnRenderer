## DlnRenderer {{VERSION}}

{{CHANGELOG}}

---

### 安装

面向 Windows 10/11（x64）的 DLNA 媒体渲染器，以**用户级 MSIX 包**分发：安装不需要管理员权限。

包已签名，但使用的是**开发证书**而非 CA 证书。需要先以管理员身份信任一次：

```powershell
Import-Certificate -FilePath DlnRenderer-dev.cer -CertStoreLocation Cert:\LocalMachine\Root
```

**信任之前请先读这段。** 该证书的私钥公开在仓库里，任何人都能签出 Windows 显示为
`CN=AppPublisher` 的包。信任它只是让 Windows 允许安装，**不能证明**这个包来自本项目——
证明来源请核对本页的 `SHA256SUMS-assets.txt`。

证书在各版本间固定不变，所以只需信任一次，后续升级不必重做。

然后无需提权即可安装：

```powershell
Add-AppxPackage -Path DlnRenderer-{{VERSION}}-win-x64.msix
```

### 首次运行：允许发现

Windows 不允许打包应用自行创建入站防火墙规则，而一个无法被发现的 DLNA 渲染器，
看起来和坏掉的一模一样。首次启动时如果应用提示发现被阻断，打开**设置 → 网络与发现**，
点**允许发现**：一次 UAC 授权后，局域网内的控制端就能看到这台电脑。规则只对专用/域网络生效，
公用网络下不会暴露。

### 从旧版本升级

**升级后请重启后台服务。** 界面与后台服务是两个独立的可执行文件，必须来自同一次构建。
旧服务会忽略它不认识的字段、拒绝更新的线协议版本，表现为"本该修好的问题又回来了"，
或者投屏行为与发布说明描述的不一致。

升级后打开设置页，点**重启后台服务**——或者干脆退出应用再打开。两端不一致时，界面状态栏会提示。
MSIX 升级无法停止正在运行的进程，所以这一步只能手动：残留的旧服务正是"新界面看起来坏了"的原因。

两种拒绝是设计如此，不是缺陷：重装**同一版本**会被拒绝（`0x80073CFB`），
把**旧版本**装到新版本之上也会被拒绝（`0x80073D06`）。

### 环境要求

- Windows 10 1809（build 17763）或更高，x64。只在 Windows 11 上实测过。
- .NET 10 桌面运行时。
- Windows App Runtime 2.5.1 或更高。包内已声明该依赖，缺失时会在安装阶段失败，
  而不是装完之后崩溃。

### 校验

下面列出本次发布的全部资产，同样记录在 `SHA256SUMS-assets.txt` 中。校验已下载的文件：

```powershell
Get-FileHash -Algorithm SHA256 -Path .\DlnRenderer-{{VERSION}}-win-x64.msix
```

```
{{SUMS}}
```

### 许可证

DlnRenderer 采用 **GPL-2.0-or-later**。负责播放的 libmpv 是 GPL 构建，随包分发。
许可证全文与第三方组件声明都在包内，其中说明了如何获取对应的源码。

### 尚未验证

本版本的真实控制端互操作性、Windows 10、ARM64，以及 CA 签名。
[`docs/testing.md`](https://github.com/tiramission/DlnRenderer/blob/main/docs/testing.md)
记录了实际测过和没测过的内容。
