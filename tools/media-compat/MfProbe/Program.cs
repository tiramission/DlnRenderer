using Windows.Media.Core;
using Windows.Media.Playback;

// One file per process. Media Foundation keeps every decoder it ever loaded, so a single process
// probing many files attributes the previous file's decoder to the next one; a fresh process is
// the only way to know which DLL a given file needed.
var file = args[0];
var name = Path.GetFileName(file);

var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
var player = new MediaPlayer { AutoPlay = false, CommandManager = { IsEnabled = false } };

player.MediaOpened += (_, _) => tcs.TrySetResult("opened");
player.MediaFailed += (_, e) => tcs.TrySetResult($"failed {e.Error} {e.ErrorMessage}");

var storage = await Windows.Storage.StorageFile.GetFileFromPathAsync(Path.GetFullPath(file));
player.Source = MediaSource.CreateFromStorageFile(storage);
player.Play();

var done = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(8)));
string result;
if (done != tcs.Task)
{
    result = $"timeout state={player.PlaybackSession.PlaybackState}";
}
else
{
    result = await tcs.Task;
    if (result == "opened")
    {
        // Opened is not decoding: wait for the clock to move.
        var start = player.PlaybackSession.Position;
        await Task.Delay(1500);
        var pos = player.PlaybackSession.Position;
        var state = player.PlaybackSession.PlaybackState;
        result = pos > start
            ? $"PLAYS pos={pos.TotalSeconds:F2}s state={state}"
            : $"opened-but-stalled pos={pos.TotalSeconds:F2}s state={state}";
    }
}

var decoders = System.Diagnostics.Process.GetCurrentProcess().Modules
    .Cast<System.Diagnostics.ProcessModule>()
    .Select(m => m.FileName)
    .Where(IsDecoder)
    .Select(Origin)
    .Distinct()
    .OrderBy(x => x)
    .ToArray();

Console.WriteLine($"{(result.StartsWith("PLAYS") ? "PLAY" : "FAIL")}\t{name}\t{result}\t{string.Join(",", decoders)}");

static bool IsDecoder(string path)
{
    var n = Path.GetFileName(path);
    return n.Contains("decoder", StringComparison.OrdinalIgnoreCase)
        || n.Contains("hevcd", StringComparison.OrdinalIgnoreCase)
        || n.Contains("av1dec", StringComparison.OrdinalIgnoreCase)
        || n.Contains("vp9dec", StringComparison.OrdinalIgnoreCase)
        || n.Contains("mpeg2vdec", StringComparison.OrdinalIgnoreCase)
        || n.Contains("ffmpeg", StringComparison.OrdinalIgnoreCase)
        || n.Contains("opus", StringComparison.OrdinalIgnoreCase);
}

// Under WindowsApps means a Store package: an optional download, not part of a clean Windows.
static string Origin(string path)
{
    var n = Path.GetFileName(path);
    var store = path.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase);
    return n + (store ? "@store" : "@system");
}
