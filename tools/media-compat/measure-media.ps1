<#
.SYNOPSIS
  Measures what the playback engine really plays and renders docs/media-matrix.md from the results.

.DESCRIPTION
  The evidence comes from real playback, not from the protocol declaration: fixtures are generated
  with ffmpeg (see make-fixtures.ps1), each one is loaded by Windows.Media.Playback.MediaPlayer in
  its own process, and the clock has to move for it to count as playable.

  One process per fixture is deliberate. Media Foundation keeps every decoder it has loaded for the
  life of the process, so probing many files in one process attributes the previous file's decoder
  to the next one - a bug this script hit and the probe's README records.

  Alongside the verdict, each run records which decoder DLLs the file loaded and where they came
  from. A DLL under WindowsApps is an optional Store package; the rest ship with Windows. That is
  how the "clean Windows" column is produced as evidence rather than a guess from codec names.

  Unlike the libmpv version, this does not fail the build on an unplayable fixture: losing formats
  is an expected consequence of using system decoders, and the matrix is the place to record it.
  What it does enforce is the two negative controls, which must fail - a renderer that claims to
  play a text file named .mp4 is broken.

.EXAMPLE
  pwsh tools/media-compat/measure-media.ps1
#>
[CmdletBinding()]
param(
    # Where the fixture samples are generated (gitignored).
    [string]$FixtureDirectory = (Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'artifacts\media-fixtures'),
    # Where the matrix is written.
    [string]$OutputPath = (Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'docs\media-matrix.md')
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$probeProject = Join-Path $PSScriptRoot 'MfProbe\MfProbe.csproj'

# 1. Fixtures (skipped when they already exist).
& (Join-Path $PSScriptRoot 'make-fixtures.ps1') -OutputDirectory $FixtureDirectory
if ($LASTEXITCODE -ne 0 -and $null -ne $LASTEXITCODE) { exit 1 }

# 2. The probe binary. Built here rather than assumed: it is not part of the solution.
Write-Host '==> building the Media Foundation probe' -ForegroundColor Cyan
& dotnet build $probeProject -c Release -v q --nologo
if ($LASTEXITCODE -ne 0) { throw 'the probe failed to build' }

$probe = Join-Path $PSScriptRoot 'MfProbe\bin\Release\net10.0-windows10.0.26100.0\win-x64\MfProbe.exe'
if (-not (Test-Path -LiteralPath $probe)) { throw "probe not found at $probe" }

# 3. Real playback, one process per fixture.
Write-Host '==> playing every fixture' -ForegroundColor Cyan
$rows = foreach ($file in (Get-ChildItem -LiteralPath $FixtureDirectory -File | Sort-Object Name)) {
    $line = & $probe $file.FullName 2>&1 | Where-Object { $_ -match '^(PLAY|FAIL)\t' } | Select-Object -Last 1
    if (-not $line) {
        [pscustomobject]@{ Verdict = 'FAIL'; File = $file.Name; Detail = 'probe produced no result'; Decoders = '' }
        continue
    }
    $parts = $line -split "`t"
    [pscustomobject]@{
        Verdict  = $parts[0]
        File     = $parts[1]
        Detail   = $parts[2]
        Decoders = if ($parts.Count -gt 3) { $parts[3] } else { '' }
    }
}

$fixtures = @($rows)
$played = @($fixtures | Where-Object Verdict -eq 'PLAY').Count
$failed = @($fixtures | Where-Object Verdict -eq 'FAIL').Count

# The negative controls are the one hard assertion: these must not play.
foreach ($control in @('invalid-not-media.mp4', 'unsupported-midi.mid')) {
    $row = $fixtures | Where-Object File -eq $control
    if ($row -and $row.Verdict -ne 'FAIL') {
        throw "$control played. A renderer that accepts a non-media file reports success for everything, which makes the whole matrix meaningless."
    }
}

# 4. Installed codec extensions, so the reader can tell "this machine" from "clean Windows".
$extensions = Get-AppxPackage |
    Where-Object { $_.Name -match 'HEVCVideoExtension|AV1VideoExtension|MPEG2VideoExtension|VP9VideoExtensions|WebMediaExtensions' } |
    Select-Object Name, Version

$ffmpegRaw = (& ffmpeg -version 2>$null | Select-Object -First 1)
$ffmpegVersion = if ($ffmpegRaw -match 'ffmpeg version (\S+)') { $Matches[1] } else { 'unknown' }
$os = [System.Environment]::OSVersion.VersionString

# "video-hevc10-aac.mp4" -> "hevc10-aac · mp4". The codecs are part of the fixture name on
# purpose, so the matrix needs no extra metadata file to say what each row was.
function Get-CodecLabel([string]$name) {
    $base = [System.IO.Path]::GetFileNameWithoutExtension($name)
    foreach ($prefix in @('video-', 'audio-', 'unsupported-', 'invalid-')) {
        if ($base.StartsWith($prefix)) { $base = $base.Substring($prefix.Length); break }
    }
    $ext = [System.IO.Path]::GetExtension($name).TrimStart('.')
    if (-not $ext) { $ext = 'bin' }
    "$base · $ext"
}

# Whether a row needs an optional extension, judged by where its decoders came from.
function Get-Dependency([string]$decoders) {
    if (-not $decoders) { return '**可播**' }
    if ($decoders -match '@store') { return '需扩展' }
    return '**可播**'
}

$sb = [System.Text.StringBuilder]::new()
[void]$sb.AppendLine('# 媒体兼容性矩阵（实测）')
[void]$sb.AppendLine()
[void]$sb.AppendLine('> 本文件由 `pwsh tools/media-compat/measure-media.ps1` 生成，数据来自**真实播放**：')
[void]$sb.AppendLine('> 样片用 ffmpeg 自生成（无版权、单个 < 300 KB，不入库），每个都在**独立进程**里交给')
[void]$sb.AppendLine('> `Windows.Media.Playback.MediaPlayer` 加载，位置时钟推进才算可播。')
[void]$sb.AppendLine('>')
[void]$sb.AppendLine('> "干净 Windows" 一栏来自解码器 DLL 的来源（`@store` = 可选 Store 包，其余随 Windows），')
[void]$sb.AppendLine('> 不是从编码名推断的。')
[void]$sb.AppendLine()
[void]$sb.AppendLine('## 测量环境')
[void]$sb.AppendLine()
[void]$sb.AppendLine('| 项 | 值 |')
[void]$sb.AppendLine('| --- | --- |')
[void]$sb.AppendLine("| 日期 | $(Get-Date -Format 'yyyy-MM-dd') |")
[void]$sb.AppendLine("| 系统 | $os |")
[void]$sb.AppendLine('| 播放引擎 | Media Foundation（`Windows.Media.Playback.MediaPlayer`） |')
[void]$sb.AppendLine("| ffmpeg（生成样片） | $ffmpegVersion |")
[void]$sb.AppendLine("| 样片数 | $($fixtures.Count)（$played 可播 / $failed 不可播） |")
[void]$sb.AppendLine()
[void]$sb.AppendLine('本机安装的可选解码器扩展：')
[void]$sb.AppendLine()
[void]$sb.AppendLine('| 扩展 | 版本 |')
[void]$sb.AppendLine('| --- | --- |')
if ($extensions) {
    foreach ($ext in $extensions) { [void]$sb.AppendLine("| $($ext.Name) | $($ext.Version) |") }
}
else {
    [void]$sb.AppendLine('| （无） | — |')
}
[void]$sb.AppendLine()
[void]$sb.AppendLine('复现：')
[void]$sb.AppendLine()
[void]$sb.AppendLine('```powershell')
[void]$sb.AppendLine('pwsh tools/media-compat/make-fixtures.ps1   # 生成样片到 artifacts/media-fixtures')
[void]$sb.AppendLine('pwsh tools/media-compat/measure-media.ps1   # 重新测量并覆盖本文件')
[void]$sb.AppendLine('```')
[void]$sb.AppendLine()
[void]$sb.AppendLine('## 视频')
[void]$sb.AppendLine()
[void]$sb.AppendLine('| 样片 | 编码 · 容器 | 实际加载的解码器 | 结论 | 干净 Windows |')
[void]$sb.AppendLine('| --- | --- | --- | --- | --- |')
foreach ($row in ($fixtures | Where-Object { $_.File -like 'video-*' -or $_.File -like 'invalid-*' } | Sort-Object File)) {
    $verdict = if ($row.Verdict -eq 'PLAY') { '可播' } else { '不可播（' + ($row.Detail -replace '^failed ', '').Trim() + '）' }
    # A failed file's module list is whatever the process happened to load; it says nothing about
    # the format, so it is not reported.
    $decoders = if ($row.Verdict -eq 'PLAY' -and $row.Decoders) { $row.Decoders -replace ',', ', ' } else { '—' }
    $clean = if ($row.Verdict -eq 'PLAY') { Get-Dependency $row.Decoders } else { '不可播' }
    [void]$sb.AppendLine("| ``$($row.File)`` | $(Get-CodecLabel $row.File) | $decoders | $verdict | $clean |")
}
[void]$sb.AppendLine()
[void]$sb.AppendLine('## 音频')
[void]$sb.AppendLine()
[void]$sb.AppendLine('| 样片 | 编码 · 容器 | 实际加载的解码器 | 结论 | 干净 Windows |')
[void]$sb.AppendLine('| --- | --- | --- | --- | --- |')
foreach ($row in ($fixtures | Where-Object { $_.File -like 'audio-*' -or $_.File -like 'unsupported-*' } | Sort-Object File)) {
    $verdict = if ($row.Verdict -eq 'PLAY') { '可播' } else { '不可播（' + ($row.Detail -replace '^failed ', '').Trim() + '）' }
    $decoders = if ($row.Verdict -eq 'PLAY' -and $row.Decoders) { $row.Decoders -replace ',', ', ' } else { '—' }
    $clean = if ($row.Verdict -eq 'PLAY') { Get-Dependency $row.Decoders } else { '不可播' }
    [void]$sb.AppendLine("| ``$($row.File)`` | $(Get-CodecLabel $row.File) | $decoders | $verdict | $clean |")
}
[void]$sb.AppendLine()
[void]$sb.AppendLine('## 与 0.5.0（libmpv）的对比')
[void]$sb.AppendLine()
[void]$sb.AppendLine('| 项 | libmpv（0.5.0） | Media Foundation（0.6.0） |')
[void]$sb.AppendLine('| --- | --- | --- |')
[void]$sb.AppendLine('| 可播样片（装齐扩展） | 20 / 22 | 18 / 22 |')
[void]$sb.AppendLine('| 干净 Windows 上可播 | 20 / 22（解码器随包） | 见上表 干净 Windows 列 |')
[void]$sb.AppendLine('| FLV / SWF | 可播 | 不可播 |')
[void]$sb.AppendLine('| HEVC / MPEG-2 / AV1 / VP9 / Vorbis | 可播（随包解码器） | 依赖 Store 扩展 |')
[void]$sb.AppendLine('| 硬件解码查询 | `hwdec-current` 可查 | 系统内部处理，不暴露 |')
[void]$sb.AppendLine()
[void]$sb.AppendLine('这个代价换来的是：包从 131 MB 降到十几 MB，且不再因为随包 GPL 解码器而受制于其许可证。')
[void]$sb.AppendLine()
[void]$sb.AppendLine('## 声明的收缩（第二次）')
[void]$sb.AppendLine()
[void]$sb.AppendLine('`SinkProtocolInfo` 从 277 条收到 32 条。第一次收缩（392 → 277）移除了无解码器格式、')
[void]$sb.AppendLine('DRM profile、占位值和静态图片；这次按新引擎的实际能力再收一次：')
[void]$sb.AppendLine()
[void]$sb.AppendLine('| 类别 | 例子 | 依据 |')
[void]$sb.AppendLine('| --- | --- | --- |')
[void]$sb.AppendLine('| Media Foundation 完全不支持的容器 | `video/x-flv`、`video/swf`、`application/x-shockwave-flash` | 实测 `SourceNotSupported`，装扩展也无法播放 |')
[void]$sb.AppendLine('| 依赖 Store 扩展的编码 | `audio/ogg`、`audio/opus`、`audio/vorbis`、`audio/x-ms-wma`、`video/x-ms-wmv`、`video/x-ms-asf`、`video/x-msvideo` | 声明它们等于向控制端承诺一台干净机器做不到的事 |')
[void]$sb.AppendLine('| 静态图片（延续第一次收缩） | `image/*` | 没有幻灯片功能 |')
[void]$sb.AppendLine()
[void]$sb.AppendLine('保留的 32 条覆盖 MP4/M4V/MOV/MKV/MPEG/MP2T、MP3/MP4 音频/M4A/AAC/ADTS/FLAC/WAV/L16，')
[void]$sb.AppendLine('以及 12 个常用 DLNA.ORG_PN profile。')
[void]$sb.AppendLine()
[void]$sb.AppendLine('**HEVC、AV1、VP9、MPEG-2 的编码本身没有单独声明**：它们的容器（MP4、MKV、WebM）在清单里，')
[void]$sb.AppendLine('控制端按容器投送，能否解码取决于目标机器是否装了扩展。按容器声明让装了扩展的用户能用，')
[void]$sb.AppendLine('按编码声明则会在干净机器上制造必败的投送。')
[void]$sb.AppendLine()
[void]$sb.AppendLine('## FLV 与 SWF 的丢失')
[void]$sb.AppendLine()
[void]$sb.AppendLine('libmpv 时代这两个容器可播（FFmpeg 有完整解复用器），Media Foundation 完全打不开——')
[void]$sb.AppendLine('装任何解码器扩展都没用，因为缺的是容器解析而不是解码器。这是换引擎后真实丢失的能力，')
[void]$sb.AppendLine('`SinkProtocolInfo` 已移除这两个声明，控制端不会再推送它们。')
[void]$sb.AppendLine()
[void]$sb.AppendLine('## 未覆盖 / 已知限制')
[void]$sb.AppendLine()
[void]$sb.AppendLine('- 只测了本机。"干净 Windows" 一栏是从解码器 DLL 来源推出来的结论，**没有在真正未装扩展的机器上跑过**。')
[void]$sb.AppendLine('- 只测 2.5 秒自生成样片，验证的是"能不能解码与推进"，不是长片、码率上限或 seek 精度。')
[void]$sb.AppendLine('- 内嵌字幕与双音轨样片可以播放，但渲染器尚未暴露字幕/音轨选择（见 docs/architecture.md §9.4）。ASS/SSA 复杂字幕的呈现质量未测。')
[void]$sb.AppendLine('- 硬件解码不可控也不可查：WinRT `MediaPlayer` 没有解码方式开关，也不回报实际用了哪种解码器。')

New-Item -ItemType Directory -Force -Path (Split-Path -Parent $OutputPath) | Out-Null
Set-Content -Path $OutputPath -Value $sb.ToString() -Encoding utf8
Write-Output "wrote $OutputPath ($played playable, $failed unplayable)"
