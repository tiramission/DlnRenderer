# Measure what Media Foundation really plays (0.6.0+)

`measure-media.ps1` drives this project. It exists because Media Foundation has no queryable
"can you decode X" API: the only honest answer comes from loading a file and watching the clock
move. It is not part of the solution, so `dotnet build DlnRenderer.sln` never builds it.

## Why one process per file

Media Foundation keeps every decoder it has loaded for the life of the process. Probing many files
in one process therefore attributes the previous file's decoder to the next one — the first run of
this tool did exactly that and reported an Opus decoder for WAV. A fresh process per file is the
only way to know which DLL a given file needed.

## Why it reports module origins

The point of the matrix is not "this machine can play it" but "a clean Windows can play it".
Decoder DLLs under `WindowsApps` come from an optional Store package (`@store`); the rest ship with
Windows (`@system`). That distinction is evidence, not inference from a codec name.

## Usage

```powershell
dotnet build tools/media-compat/MfProbe/MfProbe.csproj -c Release -v q
tools/media-compat/MfProbe/bin/Release/net10.0-windows10.0.26100.0/win-x64/MfProbe.exe <file>
```

Output is one tab-separated line:

```
PLAY	video-h264-aac.mp4	PLAYS pos=1.45s state=Playing	msmpeg2vdec.dll@system
FAIL	video-h264-aac.flv	failed SourceNotSupported
```

`PLAY`/`FAIL` is the verdict, then the file name, the detail, and the decoder modules it loaded.
