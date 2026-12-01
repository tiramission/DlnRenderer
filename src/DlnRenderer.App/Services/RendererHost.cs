using DlnRenderer.Core.Interfaces;
using DlnRenderer.Core.Models;
using DlnRenderer.Core.Settings;
using DlnRenderer.Dlna;
using DlnRenderer.Player.Mpv;
using DlnRenderer.Player.Vlc;
using DlnRenderer.Service.Hosting;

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
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private VideoPresenter? _presenter;
    private IMediaPlayer? _player;
    private RendererSession? _session;
    private DlnaDeviceHost? _host;
    private bool _disposed;

    private RendererHost(Action<string> log) => _log = log;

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
        var uuid = DeviceIdentity.LoadOrCreate(ServicePaths.DeviceStateFile);
        DeviceIdentity.Save(ServicePaths.DeviceStateFile, uuid, settings.DeviceName);

        var build = typeof(RendererHost).Assembly.GetName().Version?.ToString(3) ?? "unknown";
        _log($"renderer starting (pid {Environment.ProcessId}, build {build}, udn uuid:{uuid:D})");
        _log($"state directory {ServicePaths.DataDirectory}");
        _log($"settings: device name '{settings.DeviceName}', hwdec={settings.HardwareDecoding}, " +
             $"display={settings.DisplayMode}, engine={PlaybackEngineInfo.Id(settings.PlaybackEngine)}");

        _presenter = await VideoPresenter.StartAsync().ConfigureAwait(false);
        _log($"video surface created (hwnd 0x{_presenter.ChildHandle:X})");

        _player = CreatePlayer(settings, _presenter.ChildHandle);

        var options = new DlnaOptions
        {
            FriendlyName = settings.DeviceName,
            Uuid = uuid,

            // A fixed port keeps the advertised LOCATION identical across restarts, which is what
            // firewall rules, control-point caches and bookmarks key on. Zero would ask the OS for
            // an ephemeral port, and the description URL would change on every launch.
            HttpPort = DefaultHttpPort,
        };

        _session = new RendererSession(
            _player, PlaybackEngineInfo.Id(settings.PlaybackEngine), _presenter, options, _log);

        // The display mode is known now; the host window and the reserved rectangle are not - those
        // arrive from the page once it has laid out. Until then the presenter stays fullscreen,
        // which is also the correct behaviour for a cast that starts before the UI is up.
        _session.SetVideoTarget(new VideoTarget { Mode = settings.DisplayMode });

        _host = new DlnaDeviceHost(options, _session, _log);
        ConnectEventing(_session, _host);

        _host.Start();
        _session.DiscoveryActive = _host.SsdpActive;
        _session.ControlUrl = _host.ControlUrl;

        _log($"device description: {_host.DescriptionUrl}");
        _log($"ssdp active: {_host.SsdpActive} on {string.Join(", ", _host.SsdpAddresses)}");
    }

    /// <summary>
    /// Creates the playback engine selected in the settings, bound to the video surface.
    /// </summary>
    /// <remarks>
    /// A failed engine initialisation fails startup rather than falling back to the other engine: a
    /// renderer that quietly runs a different kernel than the one the user chose looks like the
    /// choice was honoured while every symptom points somewhere else.
    /// <para>
    /// <c>DLN_MPV_LOGLEVEL</c> exists so a developer can raise mpv's verbosity without rebuilding;
    /// a rejected file is otherwise only visible as "loading failed".
    /// </para>
    /// </remarks>
    private IMediaPlayer CreatePlayer(RendererSettings settings, nint videoWindow)
    {
        if (settings.PlaybackEngine == PlaybackEngine.Vlc)
        {
            var vlc = new VlcPlayer(new VlcPlayerOptions
            {
                VideoWindowHandle = videoWindow,
                HardwareDecoding = settings.HardwareDecoding,
            });

            vlc.LogMessage += (_, message) => _log($"libvlc {message.Level}: {message.Text}");
            _log("libvlc initialised (engine: vlc)");

            return vlc;
        }

        var player = new MpvPlayer(new MpvPlayerOptions
        {
            VideoWindowHandle = videoWindow,
            HardwareDecoding = settings.HardwareDecoding,
            LogLevel = Environment.GetEnvironmentVariable("DLN_MPV_LOGLEVEL") ?? "warn",
        });

        // A rejected file is only diagnosable through mpv's own log: the player reports "loading
        // failed" and Windows does not say why.
        player.LogMessage += (_, message) => _log($"mpv {message.Level}: {message.Text}");
        _log("libmpv initialised (engine: mpv)");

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
        await DisposeOneAsync(_presenter).ConfigureAwait(false);

        _stopped.TrySetResult();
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
