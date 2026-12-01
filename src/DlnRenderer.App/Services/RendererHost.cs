using DlnRenderer.Core.Interfaces;
using DlnRenderer.Core.Models;
using DlnRenderer.Core.Settings;
using DlnRenderer.Dlna;
using DlnRenderer.Player;
using DlnRenderer.Renderer.Hosting;

namespace DlnRenderer.Services;

/// <summary>
/// Owns the renderer for the lifetime of the UI process: the video surface, the playback engine, the
/// DLNA host and the session that binds them.
/// </summary>
/// <remarks>
/// This used to be a separate executable reached over a named pipe. The reason for that split was
/// "closing the window must not stop playback" - but the window is only hidden when it is closed
/// (the tray icon owns the process), so the requirement never needed a second process. What the
/// split did cost was real: a geometry contract negotiated over a pipe, two copies of playback state
/// that could disagree, and a cross-process <c>SetParent</c> that Windows is allowed to refuse.
/// <para>
/// Startup is awaited before the window is shown, so the UI never has to render a "connecting"
/// state that cannot make progress: when <see cref="StartAsync"/> returns, discovery is listening.
/// </para>
/// </remarks>
public sealed class RendererHost : IAsyncDisposable
{
    /// <summary>
    /// Stable default HTTP port. Mirrors the value the standalone service used to take on the
    /// command line, so existing firewall rules and control-point entries keep working.
    /// </summary>
    private const int DefaultHttpPort = 18090;

    private readonly Action<string> _log;

    private IMediaPlayer? _player;
    private RendererSession? _session;
    private DlnaDeviceHost? _host;
    private bool _disposed;

    private RendererHost(Action<string> log) => _log = log;

    /// <summary>
    /// The Media Foundation player, for the page to bind its MediaPlayerElement to.
    /// </summary>
    /// <remarks>
    /// Presentation is the page's job now: the picture is a XAML element, so the page owns where it
    /// goes. This is the single surface that leaks out of the engine.
    /// </remarks>
    public MediaFoundationPlayer? Player => _player as MediaFoundationPlayer;

    /// <summary>The session the UI binds to. Valid only after <see cref="StartAsync"/> succeeded.</summary>
    public RendererSession Session => _session
        ?? throw new InvalidOperationException("RendererHost 尚未启动。");

    /// <summary>True once discovery is answering on the network.</summary>
    public bool DiscoveryActive => _host?.SsdpActive == true;

    /// <summary>The device description URL, or null before startup.</summary>
    public string? ControlUrl => _host?.ControlUrl;

    /// <summary>
    /// Creates every component in dependency order and starts serving.
    /// </summary>
    /// <param name="settings">Persisted settings; the UI has already loaded them.</param>
    /// <param name="log">Receives one line per event. Runs on whichever thread produced it.</param>
    public static async Task<RendererHost> StartAsync(RendererSettings settings, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(log);

        var host = new RendererHost(log);
        try
        {
            await host.StartCoreAsync(settings).ConfigureAwait(false);
            return host;
        }
        catch
        {
            // A half-started host would leak a video window and a bound socket; the caller gets the
            // exception and nothing else.
            await host.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task StartCoreAsync(RendererSettings settings)
    {
        var uuid = DeviceIdentity.LoadOrCreate(RendererPaths.DeviceStateFile);
        DeviceIdentity.Save(RendererPaths.DeviceStateFile, uuid, settings.DeviceName);

        var build = typeof(RendererHost).Assembly.GetName().Version?.ToString(3) ?? "unknown";
        _log($"renderer starting (pid {Environment.ProcessId}, build {build}, udn uuid:{uuid:D})");
        _log($"state directory {RendererPaths.DataDirectory}");
        _log($"settings: device name '{settings.DeviceName}', display={settings.DisplayMode}");

        _player = CreatePlayer();

        var options = new DlnaOptions
        {
            FriendlyName = settings.DeviceName,
            Uuid = uuid,

            // A fixed port keeps the advertised LOCATION identical across restarts, which is what
            // firewall rules, control-point caches and bookmarks key on. Zero would ask the OS for
            // an ephemeral port, and the description URL would change on every launch.
            HttpPort = DefaultHttpPort,
        };

        _session = new RendererSession(_player, options, _log);

        _host = new DlnaDeviceHost(options, _session, _log);
        ConnectEventing(_session, _host);

        _host.Start();
        _session.DiscoveryActive = _host.SsdpActive;
        _session.ControlUrl = _host.ControlUrl;

        _log($"device description: {_host.DescriptionUrl}");
        _log($"ssdp active: {_host.SsdpActive} on {string.Join(", ", _host.SsdpAddresses)}");
    }

    /// <summary>
    /// Creates the playback engine.
    /// </summary>
    /// <remarks>
    /// A failed initialisation fails startup rather than falling back to something else: a renderer
    /// that quietly runs a different engine than the one it reports looks like the settings were
    /// honoured while every symptom points somewhere else.
    /// </remarks>
    private IMediaPlayer CreatePlayer()
    {
        var player = new MediaFoundationPlayer();
        _log("Media Foundation player created");
        return player;
    }


    /// <summary>Feeds GENA from the session's own state changes.</summary>
    /// <remarks>
    /// One <see cref="PlaybackStatus"/> drives both the UI and the events, so a control point and the
    /// window can never disagree about what is playing.
    /// </remarks>
    private static void ConnectEventing(RendererSession session, DlnaDeviceHost host)
    {
        var eventing = host.Eventing;

        session.TransportEventRaised += status =>
            eventing.UpdateAvTransport(status.State, status.ErrorMessage, status.Duration);
        session.RenderingEventRaised += (volume, muted) => eventing.UpdateRenderingControl(volume, muted);
        session.MediaReplaced += eventing.NoteMediaChanged;
    }

    /// <summary>
    /// Re-advertises the device under a new name without touching the player.
    /// </summary>
    /// <remarks>
    /// The friendly name is baked into the DLNA options, so changing it means rebuilding the host -
    /// but not the player or the session. Rebuilding only the host keeps a cast running: the session
    /// is what owns playback state, and the new host is wired to the same session object.
    /// <para>
    /// This is why the settings page no longer needs a "restart player" button. The name is the only
    /// setting that needs a restart at all, and it needs a much smaller one than the whole renderer.
    /// </para>
    /// </remarks>
    public async Task RenameDeviceAsync(string name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_session is null)
        {
            throw new InvalidOperationException("渲染器尚未启动。");
        }

        var previous = _host;
        _host = null;
        await DisposeOneAsync(previous).ConfigureAwait(false);

        var options = new DlnaOptions
        {
            FriendlyName = name,
            Uuid = _session.DeviceUuid,
            HttpPort = DefaultHttpPort,
        };

        var host = new DlnaDeviceHost(options, _session, _log);
        ConnectEventing(_session, host);
        host.Start();

        _host = host;
        _session.DiscoveryActive = host.SsdpActive;
        _session.ControlUrl = host.ControlUrl;

        _log($"device renamed to '{name}'; description {host.DescriptionUrl}");
    }

    /// <summary>
    /// Stops serving and releases every component in reverse creation order.
    /// </summary>
    /// <remarks>
    /// Each step is isolated: a failure in one must not prevent the others from releasing sockets or
    /// the native player, or the process would not exit cleanly.
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _log("renderer stopping");

        await DisposeOneAsync(_host).ConfigureAwait(false);
        await DisposeOneAsync(_session).ConfigureAwait(false);
        await DisposeOneAsync(_player).ConfigureAwait(false);

        _log("renderer stopped");
    }

    private static async ValueTask DisposeOneAsync(IAsyncDisposable? disposable)
    {
        if (disposable is null)
        {
            return;
        }

        try
        {
            await disposable.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Teardown must run to completion.
        }
    }
}
