using DlnRenderer.Core.Models;
using DlnRenderer.Core.Interfaces;
using System.Diagnostics;

namespace DlnRenderer.Renderer.Tests;

// The renderer tests share process-global media resources (the audio device, ffmpeg's disk usage),
// so the collection stays serialised. The window-specific reason is gone with the window.
[CollectionDefinition("renderer-session", DisableParallelization = true)]
public class SessionCollection
{
}

/// <summary>
/// End-to-end session behaviour driven by the real engine inside the test process.
/// </summary>
/// <remarks>
/// This covers the layer below the UI: <see cref="DlnRenderer.Renderer.Hosting.RendererSession"/>
/// decides what state the device reports, and load-versus-play, pause-versus-stop and media switches
/// are exactly where a regression leaves the control point showing something the renderer does not
/// believe.
/// <para>
/// It used to assert on the presentation window - visible, topmost, embedded into a host, still the
/// same HWND after a media switch. That window no longer exists: the picture is a XAML element owned
/// by the page, so "where is it drawn" is no longer the session's question. What survives is the
/// state contract those assertions were really protecting, and that is what is tested here.
/// </para>
/// <para>
/// Requires <c>ffmpeg</c> on PATH to generate fixtures.
/// </para>
/// </remarks>
[Collection("renderer-session")]
public class SessionStateLifecycleTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly string _work = Path.Combine(
        Path.GetTempPath(),
        "dlnrenderer-session-state",
        Guid.NewGuid().ToString("N"));

    public SessionStateLifecycleTests() => Directory.CreateDirectory(_work);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_work, recursive: true);
        }
        catch (IOException)
        {
            // A failed delete of a scratch directory must not mask a test result.
        }
    }

    [Fact]
    public async Task Loading_media_leaves_the_cast_paused_rather_than_playing()
    {
        var media = CreateVideo();

        await using var ctx = SessionContext.Create();
        await ctx.Session.LoadAsync(new Uri(media), Didl(media), CancellationToken.None);

        await WaitUntil(
            () => ctx.Session.CachedStatus.State == PlaybackState.Paused,
            "media loaded and paused");

        // SetAVTransportURI opened it; nothing was played, and the phone expects exactly this.
        Assert.Equal(PlaybackState.Paused, ctx.Session.CachedStatus.State);

        await ctx.Session.PlayAsync(CancellationToken.None);
        await WaitUntil(() => ctx.Session.CachedStatus.State == PlaybackState.Playing, "playing after Play");
    }

    [Fact]
    public async Task Pause_keeps_the_cast_and_stop_ends_it()
    {
        var media = CreateVideo();

        await using var ctx = SessionContext.Create();
        await ctx.Session.LoadAsync(new Uri(media), Didl(media), CancellationToken.None);
        await ctx.Session.PlayAsync(CancellationToken.None);
        await WaitUntil(() => ctx.Session.CachedStatus.State == PlaybackState.Playing, "playing");

        await ctx.Session.PauseAsync(CancellationToken.None);
        await WaitUntil(() => ctx.Session.CachedStatus.State == PlaybackState.Paused, "paused");

        // Paused is not the end of a cast: a control point that sees Stopped here shows the phone's
        // cast as dropped, which is the failure this assertion exists to catch.
        Assert.NotEqual(PlaybackState.Stopped, ctx.Session.CachedStatus.State);
        var queriedWhilePaused = await ctx.Session.GetStatusAsync(CancellationToken.None);
        Assert.Equal(PlaybackState.Paused, queriedWhilePaused.State);

        await ctx.Session.StopAsync(CancellationToken.None);
        await WaitUntil(() => ctx.Session.CachedStatus.State == PlaybackState.Stopped, "stopped");
    }

    [Fact]
    public async Task Playing_to_the_end_reaches_stopped()
    {
        var media = CreateVideo(seconds: 2);

        await using var ctx = SessionContext.Create();
        await ctx.Session.LoadAsync(new Uri(media), Didl(media), CancellationToken.None);
        await ctx.Session.PlayAsync(CancellationToken.None);
        await WaitUntil(() => ctx.Session.CachedStatus.State == PlaybackState.Playing, "playing");

        // Reaching the end is a terminal state, the same one Stop produces: the renderer runs with
        // the equivalent of keep-open off, so a finished cast goes idle like a stopped one.
        await WaitUntil(() => ctx.Session.CachedStatus.State == PlaybackState.Stopped, "stopped at end of media");
    }

    [Fact]
    public async Task Switching_media_keeps_the_session_usable()
    {
        var first = CreateVideo();
        var second = CreateVideo();

        await using var ctx = SessionContext.Create();
        await ctx.Session.LoadAsync(new Uri(first), Didl(first), CancellationToken.None);
        await ctx.Session.PlayAsync(CancellationToken.None);
        await WaitUntil(() => ctx.Session.CachedStatus.State == PlaybackState.Playing, "playing first");

        await ctx.Session.LoadAsync(new Uri(second), Didl(second), CancellationToken.None);
        await ctx.Session.PlayAsync(CancellationToken.None);
        await WaitUntil(() => ctx.Session.CachedStatus.State == PlaybackState.Playing, "playing second");

        // The session still serves the medium it was last given rather than one it has replaced.
        Assert.Equal(new Uri(second), ctx.Session.CurrentUri);
    }

    [Fact]
    public async Task Seek_then_pause_leaves_the_cast_paused()
    {
        var media = CreateVideo();

        await using var ctx = SessionContext.Create();
        await ctx.Session.LoadAsync(new Uri(media), Didl(media), CancellationToken.None);
        await ctx.Session.PlayAsync(CancellationToken.None);
        await WaitUntil(() => ctx.Session.CachedStatus.State == PlaybackState.Playing, "playing");

        await ctx.Session.SeekAsync(TimeSpan.FromSeconds(3), CancellationToken.None);
        await ctx.Session.PauseAsync(CancellationToken.None);

        await WaitUntil(() => ctx.Session.CachedStatus.State == PlaybackState.Paused, "paused after seek");
    }

    [Fact]
    public async Task The_cached_status_agrees_with_the_queried_one()
    {
        var media = CreateVideo();

        await using var ctx = SessionContext.Create();
        await ctx.Session.LoadAsync(new Uri(media), Didl(media), CancellationToken.None);
        await ctx.Session.PlayAsync(CancellationToken.None);
        await WaitUntil(() => ctx.Session.CachedStatus.State == PlaybackState.Playing, "playing");

        // The UI binds the cached value while the DLNA layer queries. If the two can disagree, the
        // window shows one thing and the phone is told another.
        var cached = ctx.Session.CachedStatus;
        var queried = await ctx.Session.GetStatusAsync(CancellationToken.None);

        Assert.Equal(cached.State, queried.State);
        Assert.NotEqual(PlaybackState.Stopped, queried.State);
    }

    private static async Task WaitUntil(Func<bool> condition, string what)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < Timeout)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(50).ConfigureAwait(false);
        }

        throw new TimeoutException($"timed out waiting for: {what}");
    }

    /// <summary>Short clip generated by ffmpeg.</summary>
    private string CreateVideo(int seconds = 10)
    {
        var path = Path.Combine(_work, $"clip-{Guid.NewGuid():N}.mp4");
        var arguments =
            $"-y -v error -f lavfi -i testsrc=size=160x120:rate=15:duration={seconds} " +
            $"-c:v libx264 -preset ultrafast -pix_fmt yuv420p \"{path}\"";

        var start = new ProcessStartInfo("ffmpeg", arguments)
        {
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("ffmpeg could not be started; install it or drop these tests.");

        process.WaitForExit(60_000);

        Assert.True(
            File.Exists(path) && new FileInfo(path).Length > 0,
            $"ffmpeg could not produce a fixture: {process.StandardError.ReadToEnd()}");

        return path;
    }

    private static string Didl(string uri)
        => $"""
            <DIDL-Lite xmlns="urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/"
                       xmlns:dc="http://purl.org/dc/elements/1.1/"
                       xmlns:upnp="urn:schemas-upnp-org:metadata-1-0/upnp/">
              <item id="1" parentID="0" restricted="1">
                <dc:title>Lifecycle fixture</dc:title>
                <upnp:class>object.item.videoItem</upnp:class>
                <res protocolInfo="http-get:*:video/mp4:*">{uri}</res>
              </item>
            </DIDL-Lite>
            """;
}
