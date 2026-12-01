using DlnRenderer.Core.Models;
using DlnRenderer.Dlna;
using DlnRenderer.Player;
using DlnRenderer.Renderer.Hosting;

namespace DlnRenderer.Renderer.Tests;

/// <summary>
/// A real Media Foundation player and the session that drives it.
/// </summary>
/// <remarks>
/// Shared by the tests that exercise <see cref="RendererSession"/> end to end. Each instance writes
/// its own log file, so a failure can be read back without guessing which test produced which line.
/// <para>
/// There is no presentation object any more: the picture is a XAML element owned by the page, so the
/// session no longer knows where it goes. That is why this context is smaller than it used to be -
/// the window it used to own and position does not exist.
/// </para>
/// </remarks>
internal sealed class SessionContext : IAsyncDisposable
{
    private readonly MediaFoundationPlayer _player;

    private SessionContext(MediaFoundationPlayer player, RendererSession session, string logPath)
    {
        _player = player;
        Session = session;
        LogPath = logPath;
    }

    public RendererSession Session { get; }

    public string LogPath { get; }

    public static SessionContext Create()
    {
        var logPath = Path.Combine(
            Path.GetTempPath(),
            "dlnrenderer-session-tests",
            $"session-{Guid.NewGuid():N}.log");
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        var gate = new object();

        var player = new MediaFoundationPlayer();

        var session = new RendererSession(
            player,
            new DlnaOptions(),
            message =>
            {
                lock (gate)
                {
                    File.AppendAllText(logPath, $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
                }
            });

        return new SessionContext(player, session, logPath);
    }

    public async ValueTask DisposeAsync()
    {
        await Session.DisposeAsync();
        await _player.DisposeAsync();
    }
}
