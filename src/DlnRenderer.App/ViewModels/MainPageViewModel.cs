using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using DlnRenderer.Core.Models;
using DlnRenderer.Renderer.Hosting;
using DlnRenderer.Core.Network;
using DlnRenderer.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace DlnRenderer.ViewModels;

/// <summary>
/// Projects the renderer session onto bindable properties.
/// </summary>
/// <remarks>
/// The session lives in this process and raises its status event from the player's own thread, so
/// every update is marshalled through the captured dispatcher. Commands are awaited against the
/// session directly - there is no request/response round trip to model any more, and no snapshot to
/// keep in sync with the renderer.
/// </remarks>
public sealed class MainPageViewModel : ObservableObject, IDisposable
{
    /// <summary>
    /// Runs <paramref name="action"/> on the UI thread.
    /// </summary>
    /// <remarks>
    /// A delegate rather than a DispatcherQueue: the status event arrives on the player's thread and
    /// must be marshalled, but taking the queue out of the constructor is what lets the view model be
    /// constructed without a running WinUI application.
    /// </remarks>
    private readonly Action<Action> _dispatch;
    private readonly IAppContext _app;
    private RendererSession? _session;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _disposed;

    private string _serviceText = "正在启动渲染器…";
    private string _statusText = "待机";
    private string _detailText = "等待 DLNA 控制端推送媒体";
    private string _titleText = "未加载媒体";
    private string _artistText = string.Empty;
    private string _statusGlyph = "\uE71A";
    private string _positionText = "00:00";
    private string _durationText = "00:00";
    private double _positionSeconds;
    private double _durationSeconds;
    private double _volume = 100;
    private bool _muted;
    private bool _hasError;
    private string _errorText = string.Empty;
    private bool _hasMedia;
    private bool _isPlaying;
    private bool _showsVideo;
    private bool _isStillImage;
    private ImageSource? _imageSource;
    private Uri? _imageSourceUri;
    private Uri? _mediaUri;
    private VideoSize? _stillImageSize;
    private VideoSize? _playerVideoSize;
    private bool _isConnected;
    private ImageSource? _coverImage;
    private Uri? _coverUri;

    /// <summary>Creates the view model over the running application.</summary>
    public MainPageViewModel()
        : this(AppServices.Instance, dispatch: CaptureUiDispatcher())
    {
    }

    /// <summary>
    /// Captures this thread's dispatcher and returns a marshaller that uses it.
    /// </summary>
    /// <remarks>
    /// The queue has to be captured here, on the UI thread. Asking for "the current thread's"
    /// dispatcher inside the returned delegate resolves it on whichever thread raised the event -
    /// the engine's - where there is none, so every status update was silently dropped and the page
    /// kept showing the standby panel over a playing cast.
    /// </remarks>
    private static Action<Action> CaptureUiDispatcher()
    {
        var queue = DispatcherQueue.GetForCurrentThread();
        return action => queue?.TryEnqueue(() => action());
    }

    /// <summary>
    /// Creates the view model over <paramref name="app"/>.
    /// </summary>
    /// <remarks>
    /// The dependency is explicit so a test can construct this without a WinUI application, a live
    /// player or a real firewall probe.
    /// </remarks>
    public MainPageViewModel(IAppContext app, Action<Action> dispatch)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(dispatch);

        _app = app;
        _dispatch = dispatch;

        _app.Firewall.Changed += OnFirewallChanged;

        // Bound here rather than at construction so a renderer restart can hand over a new session
        // without rebuilding the page - and therefore without re-running every x:Bind in the XAML.
        Attach(_app.Session);
    }

    /// <summary>
    /// Binds the page to <paramref name="session"/> and drops the previous binding.
    /// </summary>
    /// <remarks>
    /// Called again when the settings page restarts the renderer. The page itself survives: only the
    /// object that produces status changed.
    /// </remarks>
    public void Attach(RendererSession? session)
    {
        if (_session is not null)
        {
            _session.TransportEventRaised -= OnStatusChanged;
        }

        _session = session;

        if (session is null)
        {
            // The renderer is still starting, or failed to. The page shows that instead of binding
            // to nothing; Attach runs again once it exists.
            IsConnected = false;
            ServiceText = "正在启动…";
            return;
        }

        // The session raises this from the player's thread on every status change, position ticks
        // included - which is exactly the cadence the progress bar wants.
        session.TransportEventRaised += OnStatusChanged;

        ApplyStatus(session.CachedStatus);
    }

    private void OnStatusChanged(PlaybackStatus status)
        => _dispatch(() => ApplyStatus(status));

    public string ServiceText { get => _serviceText; private set => SetProperty(ref _serviceText, value); }

    public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }

    public string DetailText { get => _detailText; private set => SetProperty(ref _detailText, value); }

    public string TitleText { get => _titleText; private set => SetProperty(ref _titleText, value); }

    /// <summary>Artist and album, joined only when the control point supplied them.</summary>
    public string ArtistText { get => _artistText; private set => SetProperty(ref _artistText, value); }

    /// <summary>Segoe Fluent glyph matching the transport state.</summary>
    public string StatusGlyph { get => _statusGlyph; private set => SetProperty(ref _statusGlyph, value); }

    public string PositionText { get => _positionText; private set => SetProperty(ref _positionText, value); }

    public string DurationText { get => _durationText; private set => SetProperty(ref _durationText, value); }

    public double PositionSeconds { get => _positionSeconds; private set => SetProperty(ref _positionSeconds, value); }

    public double DurationSeconds { get => _durationSeconds; private set => SetProperty(ref _durationSeconds, value); }

    public double Volume { get => _volume; private set => SetProperty(ref _volume, value); }

    /// <summary>Player mute state, as reported by the renderer.</summary>
    public bool IsMuted { get => _muted; private set => SetProperty(ref _muted, value); }

    public bool HasError { get => _hasError; private set => SetProperty(ref _hasError, value); }

    public string ErrorText { get => _errorText; private set => SetProperty(ref _errorText, value); }

    public bool HasMedia { get => _hasMedia; private set { if (SetProperty(ref _hasMedia, value)) { OnPropertyChanged(nameof(IsIdle)); } } }

    public bool IsIdle => !HasMedia;

    public bool IsPlaying { get => _isPlaying; private set => SetProperty(ref _isPlaying, value); }

    /// <summary>
    /// True while a video is being presented, i.e. while the renderer is drawing a picture somewhere.
    /// </summary>
    /// <remarks>
    /// Used to show and hide the floating transport bar that sits over an embedded cast. It is
    /// deliberately independent of the display mode: the mode decides where the picture goes, this
    /// decides whether there is one.
    /// </remarks>
    public bool ShowsVideo
    {
        get => _showsVideo;
        private set
        {
            if (!SetProperty(ref _showsVideo, value))
            {
                return;
            }

            OnPropertyChanged(nameof(StandbyVisibility));
            OnPropertyChanged(nameof(PlayerElementVisibility));
            OnPropertyChanged(nameof(ImageVisibility));
            OnPropertyChanged(nameof(MediaKindText));
            OnPropertyChanged(nameof(MediaKindVisibility));
        }
    }

    /// <summary>
    /// True when the cast medium is a still image, so the transport timeline is meaningless.
    /// </summary>
    public bool IsStillImage
    {
        get => _isStillImage;
        private set
        {
            if (!SetProperty(ref _isStillImage, value))
            {
                return;
            }

            OnPropertyChanged(nameof(TimelineVisibility));
            OnPropertyChanged(nameof(ImageVisibility));
            OnPropertyChanged(nameof(PlayerElementVisibility));
            OnPropertyChanged(nameof(ImageSource));
        }
    }

    /// <summary>Whether the position slider and the elapsed/total labels belong on screen.</summary>
    public Visibility TimelineVisibility => IsStillImage ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>
    /// Whether the standby panel (cover, title, file name) should be visible.
    /// </summary>
    /// <remarks>
    /// The inverse of <see cref="ShowsVideo"/>, but kept as its own property: it is bound to a
    /// different element, and a name that says what the element does reads better at the XAML side
    /// than <c>!ShowsVideo</c> would.
    /// </remarks>
    public Visibility StandbyVisibility => ShowsVideo ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>
    /// Whether the video element is on screen.
    /// </summary>
    /// <remarks>
    /// Collapsed rather than transparent while nothing is playing: an element with no source still
    /// paints black, and a black rectangle behind the standby panel looks like a failed cast.
    /// <para>
    /// Hidden for still images as well. The picture element has no source then - Media Foundation
    /// cannot open a JPEG - so leaving it visible would paint the black rectangle this comment
    /// warns about, on top of the image.
    /// </para>
    /// </remarks>
    public Visibility PlayerElementVisibility
        => ShowsVideo && !IsStillImage ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// Whether the still-image element is on screen.
    /// </summary>
    /// <remarks>
    /// A separate element from the player, not a replacement for it: Media Foundation cannot decode
    /// an image, while a XAML <see cref="BitmapImage"/> decodes one straight from its URI - the same
    /// mechanism the cover art already uses. Two elements that never show at the same time is the
    /// whole of the integration.
    /// </remarks>
    public Visibility ImageVisibility
        => ShowsVideo && IsStillImage ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// The picture being cast, when the medium is a still image.
    /// </summary>
    /// <remarks>
    /// Read from the same URI the control point sent. Decoded lazily by the element, so an image that
    /// fails to decode shows nothing rather than blocking the cast.
    /// </remarks>
    public ImageSource? ImageSource
    {
        get
        {
            if (!IsStillImage || _imageSourceUri == _mediaUri)
            {
                return _imageSource;
            }

            _imageSourceUri = _mediaUri;
            _imageSource = _mediaUri is null ? null : CreateBitmap(_mediaUri);
            return _imageSource;
        }
    }

    /// <summary>
    /// Builds the bitmap and picks up its pixel size once it has decoded.
    /// </summary>
    /// <remarks>
    /// <c>BitmapImage</c> decodes asynchronously, so <c>PixelWidth</c> is zero until <c>ImageOpened</c>
    /// fires. The size is read then and pushed into the status line, which is why the caption can show
    /// a picture's resolution without the player ever seeing the image.
    /// </remarks>
    private BitmapImage CreateBitmap(Uri uri)
    {
        var bitmap = new BitmapImage(uri);
        bitmap.ImageOpened += (sender, _) =>
        {
            if (sender is not BitmapImage opened)
            {
                return;
            }

            // Ignore a late decode of a picture that has already been replaced: casting several
            // images in a row would otherwise show the previous one's size.
            if (!ReferenceEquals(opened, _imageSource))
            {
                return;
            }

            ImageSize = new VideoSize((int)opened.PixelWidth, (int)opened.PixelHeight);
        };

        bitmap.ImageFailed += (_, _) => ImageSize = null;
        return bitmap;
    }

    /// <summary>Whether the media-type caption belongs on screen.</summary>
    public Visibility MediaKindVisibility
        => string.IsNullOrEmpty(MediaKindText) ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Pixel size of the picture on screen, from whichever side produced it.</summary>
    /// <remarks>
    /// Video sizes come from the player through <see cref="PlaybackStatus.VideoSize"/>; still images
    /// never reach the player, so their size arrives from the decoded bitmap instead. One property so
    /// the view has a single thing to format.
    /// </remarks>
    public VideoSize? ImageSize
    {
        get => IsStillImage ? _stillImageSize : _playerVideoSize;
        private set
        {
            if (IsStillImage)
            {
                if (_stillImageSize == value)
                {
                    return;
                }

                _stillImageSize = value;
            }
            else
            {
                if (_playerVideoSize == value)
                {
                    return;
                }

                _playerVideoSize = value;
            }

            OnPropertyChanged(nameof(ImageSize));
            OnPropertyChanged(nameof(MediaKindText));
        }
    }

    /// <summary>
    /// The status-line caption: what is on screen, and at what size.
    /// </summary>
    /// <remarks>
    /// Reads as "视频 · 1920×1080" or "图片 · 640×360". Built here rather than in XAML because it is a
    /// sentence assembled from three values, and a StackPanel of three TextBlocks with separators is
    /// harder to keep right than one string.
    /// </remarks>
    public string MediaKindText
    {
        get
        {
            if (!ShowsVideo)
            {
                return string.Empty;
            }

            var kind = IsStillImage ? "图片" : "视频";
            var size = ImageSize;

            return size is { IsKnown: true } known
                ? $"{kind} · {known.Width}×{known.Height}"
                : kind;
        }
    }

    public bool IsConnected { get => _isConnected; private set => SetProperty(ref _isConnected, value); }

    /// <summary>
    /// True when the service is connected but the Windows firewall does not let control points reach
    /// it: discovery silently fails, which from the user's side is indistinguishable from a crash.
    /// </summary>
    public bool ShowsFirewallWarning => IsConnected && _app.Firewall.Exposure.NeedsAttention;

    /// <summary>Names the ports that are not open, so the fix is obvious without reading logs.</summary>
    public string FirewallWarningText
    {
        get
        {
            var exposure = _app.Firewall.Exposure;
            var ports = new List<string>(2);
            if (exposure.Ssdp is FirewallPortState.Missing or FirewallPortState.ProfileBlocked)
            {
                ports.Add($"UDP {FirewallCoverage.SsdpPort}");
            }

            if (exposure.Http is FirewallPortState.Missing or FirewallPortState.ProfileBlocked)
            {
                ports.Add($"TCP {exposure.HttpPort}");
            }

            var list = string.Join(" / ", ports);
            return exposure.IsProfileRestricted
                ? $"防火墙未对当前网络放行 {list}：规则只对“专用/域”网络生效，手机在“公用”网络上发现不了这台电脑。"
                : $"防火墙未放行 {list}：手机等控制端可能发现不了这台电脑。可在设置页一键放行。";
        }
    }

    /// <summary>Cover art from the control point's DIDL metadata, null when it supplied none.</summary>
    public ImageSource? CoverImage { get => _coverImage; private set => SetProperty(ref _coverImage, value); }

    /// <summary>
    /// Names the playback kernel the service is running, e.g. "播放内核 mpv（libmpv）". Empty while the
    /// service predates the field, which the dock hides rather than guessing a kernel.
    /// </summary>
    public string EngineText
    {
        get => _engineText;
        private set
        {
            if (SetProperty(ref _engineText, value))
            {
                OnPropertyChanged(nameof(EngineVisibility));
            }
        }
    }

    public Microsoft.UI.Xaml.Visibility EngineVisibility => string.IsNullOrEmpty(EngineText)
        ? Microsoft.UI.Xaml.Visibility.Collapsed
        : Microsoft.UI.Xaml.Visibility.Visible;

    private string _engineText = string.Empty;

    /// <summary>
    /// Publishes the renderer state the page was constructed with. Kept async for the call site,
    /// which awaits it during page load.
    /// </summary>
    public Task InitializeAsync()
    {
        if (_session is { } session)
        {
            ApplyStatus(session.CachedStatus);
        }

        return Task.CompletedTask;
    }

    /// <summary>The bound session, or an exception the caller can report as a command failure.</summary>
    private RendererSession Session => _session
        ?? throw new InvalidOperationException("播放器尚未启动完成，请稍候重试。");

    public Task PlayAsync() => RunAsync("play", token => Session.PlayAsync(token));

    public Task PauseAsync() => RunAsync("pause", token => Session.PauseAsync(token));

    public Task StopAsync() => RunAsync("stop", token => Session.StopAsync(token));

    public Task SeekAsync(double seconds)
        => RunAsync("seek", token => Session.SeekAsync(TimeSpan.FromSeconds(Math.Max(0, seconds)), token));

    public Task SetVolumeAsync(double volume)
        => RunAsync("volume", token => Session.SetVolumeAsync((int)Math.Round(volume), token));

    public Task SetMuteAsync(bool muted)
        => RunAsync("mute", token => Session.SetMuteAsync(muted, token));

    /// <summary>Flips the player mute state from the current status.</summary>
    public Task ToggleMuteAsync() => SetMuteAsync(!IsMuted);

    /// <summary>
    /// Runs one command against the session and reports a refusal in the page.
    /// </summary>
    /// <remarks>
    /// A rejected command is a normal outcome - Seek before any media was set, for instance - so it
    /// is shown as an error line rather than thrown into the UI event that triggered it. The session
    /// publishes the resulting state itself, so nothing has to be re-read here.
    /// </remarks>
    private async Task RunAsync(string operation, Func<CancellationToken, Task> command)
    {
        try
        {
            await command(_lifetime.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ReportError(ex.Message);
            DiagnosticsLog.Write($"{operation} failed: {ex.Message}");
        }
    }

    private void OnFirewallChanged(object? sender, EventArgs e)
        => _dispatch(NotifyFirewallChanged);

    private void NotifyFirewallChanged()
    {
        OnPropertyChanged(nameof(ShowsFirewallWarning));
        OnPropertyChanged(nameof(FirewallWarningText));
    }


    private void ApplyConnection(bool connected)
    {
        IsConnected = connected;
        ServiceText = connected ? "已就绪" : "未就绪";
        OnPropertyChanged(nameof(ServiceDotBrush));
        NotifyFirewallChanged();
    }

    /// <summary>
    /// Colour of the status dot beside the transport controls.
    /// </summary>
    /// <remarks>
    /// The dot replaced a full-width InfoBar. In a single-process application "connected" is the
    /// normal state and nothing the user can act on, so it does not deserve a row of its own - but
    /// "not ready" still has to be visible at a glance, which is what the colour carries.
    /// </remarks>
    public Brush ServiceDotBrush => IsConnected
        ? (Brush)Application.Current.Resources["SystemFillColorSuccessBrush"]
        : (Brush)Application.Current.Resources["SystemFillColorCautionBrush"];

    private void ApplyStatus(PlaybackStatus status)
    {
        IsConnected = true;
        NotifyFirewallChanged();

        // Short enough to sit in a corner. The device name used to be repeated here, which was
        // the one part of the banner a user could actually see change - and it is already the
        // device name in the discovery list, so it said nothing new.
        ServiceText = _app.DiscoveryActive ? "发现已开启" : "发现未开启";

        OnPropertyChanged(nameof(ServiceDotBrush));

        var media = status.Media;

        EngineText = "播放内核 Media Foundation";

        HasMedia = media is not null;
        IsPlaying = status.State == PlaybackState.Playing;

        // The same verdict the presenter uses to show its window: a picture is on screen from the
        // moment a video starts until Stop or an error. The page needs it to hide its own standby
        // panel, which the picture does not cover in embedded mode.
        ShowsVideo = PicturePresentation.IsPictureOnScreen(status);

        (StatusText, StatusGlyph) = status.State switch
        {
            PlaybackState.Playing => ("播放中", ""),
            PlaybackState.Paused => ("已暂停", ""),
            PlaybackState.Buffering => ("缓冲中", ""),
            PlaybackState.Transitioning => ("正在加载", ""),
            PlaybackState.Error => ("播放错误", ""),
            PlaybackState.Stopped => (HasMedia ? "已停止" : "待机", ""),
            _ => ("待机", ""),
        };

        TitleText = media?.Title ?? media?.MediaUri.ToString() ?? "未加载媒体";
        ArtistText = string.Join(
            " · ",
            new[] { media?.Artist, media?.Album }.Where(value => !string.IsNullOrWhiteSpace(value)));

        DetailText = status.MediaKind switch
        {
            MediaKind.Video => "视频 · 画面显示在渲染器窗口中",
            MediaKind.Audio => "音频",
            _ => _app.DiscoveryActive
                ? $"等待投屏 · 设备名 {_app.Settings.DeviceName}"
                : "等待 DLNA 控制端推送媒体",
        };

        UpdateCover(media?.CoverUri);

        // A still image arrives as a one-frame video with a synthetic duration (mpv says ten
        // seconds for a JPEG), so a progress bar over it would describe a timeline that does not
        // exist and cannot be scrubbed meaningfully.
        // The URI has to be recorded before IsStillImage is set: its setter raises ImageSource, and a
        // getter that runs while the URI is still null caches null and never retries.
        var stillImage = PicturePresentation.IsStillImage(media);
        _mediaUri = stillImage ? media?.MediaUri : null;
        IsStillImage = stillImage;

        // The player reports the opened stream's size; a still image never reaches it, so that side is
        // filled in by ImageOpened instead. Cleared on a new medium so a stale size cannot linger.
        _playerVideoSize = stillImage ? null : status.VideoSize;
        if (stillImage && _imageSourceUri != _mediaUri)
        {
            _stillImageSize = null;
        }

        OnPropertyChanged(nameof(MediaKindText));

        // Raised unconditionally, not left to the IsStillImage setter. Casting a second picture keeps
        // that flag true, so the setter short-circuits and the binding would never re-evaluate
        // ImageSource - every picture after the first showed the first one. The getter is cheap and
        // returns the cached instance when the URI has not changed.
        OnPropertyChanged(nameof(ImageSource));

        // The fullscreen window follows what is actually on screen, not merely what was loaded. After
        // Stop the medium is still recorded, so IsStillImage alone stays true and the window would
        // never close; ShowsVideo is what drops to false there.
        var wantsFullscreen = _app.Settings.DisplayMode == DisplayMode.Fullscreen;
        if (wantsFullscreen && stillImage && ShowsVideo && _mediaUri is { } pictureUri)
        {
            _app.ShowStillImageFullscreen(pictureUri);
        }
        else
        {
            _app.HideStillImageFullscreen();
        }

        PositionText = Format(status.Position);
        DurationText = status.Duration is { } duration ? Format(duration) : "00:00";
        PositionSeconds = status.Position.TotalSeconds;
        DurationSeconds = status.Duration?.TotalSeconds ?? 0;
        Volume = status.Volume;
        IsMuted = status.Muted;

        if (status.State == PlaybackState.Error)
        {
            ReportError(status.ErrorMessage ?? "播放失败。");
        }
        else
        {
            HasError = false;
            ErrorText = string.Empty;
        }

        RefreshFirewall(_app.ControlUrl);
    }


    /// <summary>
    /// Probes the firewall once the service names its real port, and again if that port changes
    /// (a service restarted with <c>--http-port</c>).
    /// </summary>
    private void RefreshFirewall(string? controlUrl)
    {
        var port = PortFromControlUrl(controlUrl);
        if (port is { } value && value != _app.Firewall.HttpPort)
        {
            _app.Firewall.HttpPort = value;
            _ = _app.Firewall.RefreshAsync();
            return;
        }

        if (!_app.Firewall.Exposure.IsKnown && !_app.Firewall.IsProbing)
        {
            _ = _app.Firewall.RefreshAsync();
        }
    }

    private static int? PortFromControlUrl(string? controlUrl)
        => Uri.TryCreate(controlUrl, UriKind.Absolute, out var uri) && uri.Port is > 0 and <= 65535
            ? uri.Port
            : null;

    /// <summary>
    /// Rebuilds the cover image only when the URI actually changed, so a position tick does not
    /// recreate the bitmap every quarter second.
    /// </summary>
    private void UpdateCover(Uri? coverUri)
    {
        if (coverUri == _coverUri)
        {
            return;
        }

        _coverUri = coverUri;
        if (coverUri is null || !coverUri.IsAbsoluteUri)
        {
            CoverImage = null;
            return;
        }

        try
        {
            CoverImage = new BitmapImage(coverUri);
        }
        catch (Exception ex)
        {
            // A malformed or unsupported cover URL must not break the status display.
            DiagnosticsLog.Write($"cover art rejected ({coverUri}): {ex.Message}");
            CoverImage = null;
        }
    }

    /// <summary>
    /// Shows why the renderer could not start. Distinct from <see cref="ReportError"/> only in
    /// wording: a failed startup also leaves the connection state false, which the banner reflects.
    /// </summary>
    public void ReportStartupFailure(string message)
    {
        IsConnected = false;
        ServiceText = "启动失败";
        OnPropertyChanged(nameof(ServiceDotBrush));
        ReportError($"渲染器启动失败：{message}");
    }

    private void ReportError(string message)
    {
        HasError = true;
        ErrorText = message;
        DiagnosticsLog.Write($"error {message}");
    }

    private static string Format(TimeSpan value)
        => value.TotalHours >= 1
            ? value.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : value.ToString(@"mm\:ss", CultureInfo.InvariantCulture);

    /// <summary>
    /// Detaches from the session. The session itself is owned by <see cref="App"/> and outlives the
    /// page, otherwise navigating to settings would stop the window from updating on return.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_session is { } session)
        {
            session.TransportEventRaised -= OnStatusChanged;
        }

        _app.Firewall.Changed -= OnFirewallChanged;

        // Cancelled but not disposed: an in-flight connection attempt may still read the token, and
        // a completed attempt would then observe ObjectDisposedException on the way out.
        _lifetime.Cancel();
    }
}
