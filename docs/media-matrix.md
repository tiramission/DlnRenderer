# 媒体兼容性矩阵（实测）

> 本文件由 `pwsh tools/media-compat/measure-media.ps1` 生成，数据来自**真实播放**：
> 样片用 ffmpeg 自生成（无版权、单个 < 300 KB，不入库），每个都在**独立进程**里交给
> `Windows.Media.Playback.MediaPlayer` 加载，位置时钟推进才算可播。
>
> "干净 Windows" 一栏来自解码器 DLL 的来源（`@store` = 可选 Store 包，其余随 Windows），
> 不是从编码名推断的。

## 测量环境

| 项 | 值 |
| --- | --- |
| 日期 | 2026-12-01 |
| 系统 | Microsoft Windows NT 10.0.26300.0 |
| 播放引擎 | Media Foundation（`Windows.Media.Playback.MediaPlayer`） |
| ffmpeg（生成样片） | 9.0.2-full_build-www.gyan.dev |
| 样片数 | 22（18 可播 / 4 不可播） |

本机安装的可选解码器扩展：

| 扩展 | 版本 |
| --- | --- |
| Microsoft.MPEG2VideoExtension | 1.2.32.0 |
| Microsoft.WebMediaExtensions | 2.1.51.0 |
| Microsoft.AV1VideoExtension | 2.0.35.0 |
| Microsoft.HEVCVideoExtension | 2.5.48.0 |
| Microsoft.VP9VideoExtensions | 1.2.48.0 |

复现：

```powershell
pwsh tools/media-compat/make-fixtures.ps1   # 生成样片到 artifacts/media-fixtures
pwsh tools/media-compat/measure-media.ps1   # 重新测量并覆盖本文件
```

## 视频

| 样片 | 编码 · 容器 | 实际加载的解码器 | 结论 | 干净 Windows |
| --- | --- | --- | --- | --- |
| `invalid-not-media.mp4` | not-media · mp4 | — | 不可播（SourceNotSupported） | 不可播 |
| `video-av1-opus.webm` | av1-opus · webm | av1decodermft_store.dll@store, MSOpusDecoder.dll@system | 可播 | 需扩展 |
| `video-flv1-mp3.swf` | flv1-mp3 · swf | — | 不可播（SourceNotSupported） | 不可播 |
| `video-h264-aac.flv` | h264-aac · flv | — | 不可播（SourceNotSupported） | 不可播 |
| `video-h264-aac.mkv` | h264-aac · mkv | msmpeg2vdec.dll@system | 可播 | **可播** |
| `video-h264-aac.mov` | h264-aac · mov | msmpeg2vdec.dll@system | 可播 | **可播** |
| `video-h264-aac.mp4` | h264-aac · mp4 | msmpeg2vdec.dll@system | 可播 | **可播** |
| `video-h264-dualaudio-subrip.mkv` | h264-dualaudio-subrip · mkv | msmpeg2vdec.dll@system | 可播 | **可播** |
| `video-hevc10-aac.mp4` | hevc10-aac · mp4 | HEVCDECODER_STORE.dll@store | 可播 | 需扩展 |
| `video-mpeg2-ac3.mkv` | mpeg2-ac3 · mkv | msmpeg2vdec_store.dll@store | 可播 | 需扩展 |
| `video-mpeg2-mp2.ts` | mpeg2-mp2 · ts | msmpeg2vdec_store.dll@store | 可播 | 需扩展 |
| `video-mpeg4-mp3.avi` | mpeg4-mp3 · avi | — | 可播 | **可播** |
| `video-vp8-opus.webm` | vp8-opus · webm | MSOpusDecoder.dll@system, msvp9dec_store.dll@store | 可播 | 需扩展 |
| `video-vp9-opus.mkv` | vp9-opus · mkv | MSOpusDecoder.dll@system, msvp9dec_store.dll@store | 可播 | 需扩展 |

## 音频

| 样片 | 编码 · 容器 | 实际加载的解码器 | 结论 | 干净 Windows |
| --- | --- | --- | --- | --- |
| `audio-aac.m4a` | aac · m4a | — | 可播 | **可播** |
| `audio-ac3.ac3` | ac3 · ac3 | — | 可播 | **可播** |
| `audio-flac.flac` | flac · flac | MSFlacDecoder.dll@system | 可播 | **可播** |
| `audio-mp3.mp3` | mp3 · mp3 | — | 可播 | **可播** |
| `audio-opus.opus` | opus · opus | FFmpegInterop.dll@store, MSOpusDecoder.dll@system | 可播 | 需扩展 |
| `audio-pcm.wav` | pcm · wav | — | 可播 | **可播** |
| `audio-vorbis.ogg` | vorbis · ogg | FFmpegInterop.dll@store | 可播 | 需扩展 |
| `unsupported-midi.mid` | midi · mid | — | 不可播（SourceNotSupported） | 不可播 |

## 与 0.5.0（libmpv）的对比

| 项 | libmpv（0.5.0） | Media Foundation（0.6.0） |
| --- | --- | --- |
| 可播样片（装齐扩展） | 20 / 22 | 18 / 22 |
| 干净 Windows 上可播 | 20 / 22（解码器随包） | 见上表 干净 Windows 列 |
| FLV / SWF | 可播 | 不可播 |
| HEVC / MPEG-2 / AV1 / VP9 / Vorbis | 可播（随包解码器） | 依赖 Store 扩展 |
| 硬件解码查询 | `hwdec-current` 可查 | 系统内部处理，不暴露 |

这个代价换来的是：包从 131 MB 降到十几 MB，且不再因为随包 GPL 解码器而受制于其许可证。

## 声明的收缩（第二次）

`SinkProtocolInfo` 从 277 条收到 32 条。第一次收缩（392 → 277）移除了无解码器格式、
DRM profile、占位值和静态图片；这次按新引擎的实际能力再收一次：

| 类别 | 例子 | 依据 |
| --- | --- | --- |
| Media Foundation 完全不支持的容器 | `video/x-flv`、`video/swf`、`application/x-shockwave-flash` | 实测 `SourceNotSupported`，装扩展也无法播放 |
| 依赖 Store 扩展的编码 | `audio/ogg`、`audio/opus`、`audio/vorbis`、`audio/x-ms-wma`、`video/x-ms-wmv`、`video/x-ms-asf`、`video/x-msvideo` | 声明它们等于向控制端承诺一台干净机器做不到的事 |
| 静态图片（延续第一次收缩） | `image/*` | 没有幻灯片功能 |

保留的 32 条覆盖 MP4/M4V/MOV/MKV/MPEG/MP2T、MP3/MP4 音频/M4A/AAC/ADTS/FLAC/WAV/L16，
以及 12 个常用 DLNA.ORG_PN profile。

**HEVC、AV1、VP9、MPEG-2 的编码本身没有单独声明**：它们的容器（MP4、MKV、WebM）在清单里，
控制端按容器投送，能否解码取决于目标机器是否装了扩展。按容器声明让装了扩展的用户能用，
按编码声明则会在干净机器上制造必败的投送。

## FLV 与 SWF 的丢失

libmpv 时代这两个容器可播（FFmpeg 有完整解复用器），Media Foundation 完全打不开——
装任何解码器扩展都没用，因为缺的是容器解析而不是解码器。这是换引擎后真实丢失的能力，
`SinkProtocolInfo` 已移除这两个声明，控制端不会再推送它们。

## 未覆盖 / 已知限制

- 只测了本机。"干净 Windows" 一栏是从解码器 DLL 来源推出来的结论，**没有在真正未装扩展的机器上跑过**。
- 只测 2.5 秒自生成样片，验证的是"能不能解码与推进"，不是长片、码率上限或 seek 精度。
- 内嵌字幕与双音轨样片可以播放，但渲染器尚未暴露字幕/音轨选择（见 docs/architecture.md §9.4）。ASS/SSA 复杂字幕的呈现质量未测。
- 硬件解码不可控也不可查：WinRT `MediaPlayer` 没有解码方式开关，也不回报实际用了哪种解码器。

