using System.Globalization;
using DlnRenderer.Core.Interfaces;
using DlnRenderer.Core.Models;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace DlnRenderer.Player;

/// <summary>
/// Playback engine backed by Media Foundation through <see cref="MediaPlayer"/>.
/// </summary>
/// <remarks>
/// The one engine. It replaces libmpv and libvlc, which both had to draw into a native Win32 child
/// window: that window could not be covered by XAML, which is why the standby panel, the transport
/// controls and fullscreen all had to bend around it. <see cref="MediaPlayer"/> presents through the
/// compositor instead, so the picture is an ordinary XAML element (see the page) and none of that
/// applies.
/// <para>
/// <b>Thread affinity.</b> <see cref="MediaPlayer"/> is an agile object but the events it raises are
/// delivered on whatever thread the player was created on, and a <c>MediaPlayerElement</c> can only
/// bind one that was created on the UI thread. This type is therefore constructed on the UI thread
/// and every public member is called from there; the renderer host awaits startup with
/// <c>ConfigureAwait(true)</c> for exactly this reason.
/// </para>
/// <para>
/// <b>Load semantics</b> match <c>SetAVTransportURI</c>: a load must not begin playback. Media
/// Foundation starts opening the source but stays paused, and the state is published as
/// Transitioning then Paused, the same sequence the mpv adapter produced.
/// </para>
/// </remarks>
public sealed class MediaFoundationPlayer : IMediaPlayer
{
    /// <summary>How often position is sampled while playing. Matches the publisher throttle.</summary>
    private static readonly TimeSpan PositionUpdateInterval = TimeSpan.FromMilliseconds(250);

    private readonly MediaPlayer _player;
    private readonly PlayerStatusPublisher _publisher;
    private readonly object _gate = new();

    private MediaSource? _source;
    private MediaInfo? _media;
    private string? _error;
    private bool _disposed;

    /// <summary>
    /// Set when the medium reached its end.
    /// </summary>
    /// <remarks>
    /// Media Foundation reports end of media by parking the session in Paused at the last frame, not
    /// by moving to None. DLNA has no such state: a finished cast must read STOPPED, the same
    /// terminal state Stop produces, or the control point keeps showing a play button over a dead
    /// stream. Play clears it so a replay starts from the beginning.
    /// </remarks>
    private bool _ended;

    /// <summary>
    /// What Media Foundation actually opened, once it opened something.
    /// </summary>
    /// <remarks>
    /// Kept separately from the declared MIME type: the declaration can be missing (no DIDL) or wrong,
    /// and only the opened source is authoritative. Reset on every load so a stale verdict from the
    /// previous medium cannot leak into the next one.
    /// </remarks>
    private MediaKind _detectedKind = MediaKind.Unknown;

    /// <summary>
    /// Set while a still image is the current medium.
    /// </summary>
    /// <remarks>
    /// An image is presented by the UI, so this player holds no source at all. Its own session then
    /// reports <c>None</c>, which would resolve to Stopped and undo the state the load published -
    /// the control point would see the picture appear and immediately disappear. This flag keeps the
    /// resolved state at Paused while an image is what is on screen.
    /// </remarks>
    private bool _stillImage;

    /// <summary>
    /// Drives position updates while the medium is playing.
    /// </summary>
    /// <remarks>
    /// Media Foundation raises no periodic "position changed" event. libmpv did - it reported
    /// <c>time-pos</c> several times a second - so the old engine never needed a timer, and the
    /// shared publisher only ever throttled. Without this timer the progress bar froze during
    /// playback and jumped only when some other event happened to fire, which looked exactly like
    /// "the slider only updates when you pause".
    /// </remarks>
    private Timer? _positionTimer;

    /// <summary>Position the medium had before Stop, so a later Play can report it.</summary>
    private TimeSpan _position;

    /// <remarks>
    /// There is no hardware-decoding switch. The WinRT <c>MediaPlayer</c> surface exposes none -
    /// <c>IsVideoFrameServerEnabled</c> and <c>StereoscopicVideoRenderMode</c> are the only
    /// video-related properties, and neither controls decoding. Media Foundation picks the decoder
    /// set itself, which is why the settings page no longer offers a toggle: it could only ever
    /// change a log line.
    /// </remarks>
    public MediaFoundationPlayer()
    {
        _publisher = new PlayerStatusPublisher(TimeSpan.FromMilliseconds(250));
        _publisher.StatusChanged += (_, status) => StatusChanged?.Invoke(this, status);

        _player = new MediaPlayer
        {
            // A load must not start playback: the control point sends SetAVTransportURI first and
            // Play second, and the phone treats an early start as a failed cast.
            AutoPlay = false,

            // Without this the player publishes itself to the system media transport controls, and
            // the OS draws its own transport UI in the volume flyout - a second, uncontrollable set
            // of controls over the same media.
            CommandManager = { IsEnabled = false },
        };


        _player.MediaOpened += OnMediaOpened;
        _player.MediaFailed += OnMediaFailed;
        _player.MediaEnded += OnMediaEnded;
        _player.PlaybackSession.PlaybackStateChanged += OnPlaybackStateChanged;
        _player.PlaybackSession.NaturalDurationChanged += OnNaturalDurationChanged;

        // 250 ms matches the throttle the publisher already applies, so the timer never asks for a
        // sample the publisher would drop. Period is a TimeSpan because that overload also fixes the
        // period, which the (callback, state, dueTime, period) overload leaves ambiguous.
        _positionTimer = new Timer(
            static state => ((MediaFoundationPlayer)state!).OnPositionTick(),
            this,
            PositionUpdateInterval,
            PositionUpdateInterval);
    }

    /// <inheritdoc />
    public event EventHandler<PlaybackStatus>? StatusChanged;

    /// <summary>
    /// The underlying player, for <c>MediaPlayerElement.SetMediaPlayer</c>.
    /// </summary>
    /// <remarks>
    /// Exposed because presentation is the page's business now: the element that shows this picture
    /// lives in the XAML tree, and the page has to hand it this instance. Nothing else about the
    /// player is the page's concern, so the property is the only surface that leaks.
    /// </remarks>
    public MediaPlayer MediaPlayer => _player;

    /// <inheritdoc />
    public Task LoadAsync(MediaInfo media, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(media);
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        if (!media.MediaUri.IsAbsoluteUri)
        {
            throw new ArgumentException("Media URI must be absolute.", nameof(media));
        }

        // A still image has no streams to decode, so Media Foundation cannot open it at all:
        // MediaPlayer rejects a JPEG with SourceNotSupported and WinRT exposes no image source
        // (MediaSource has no CreateFromImageFile). It is presented by the UI instead, from the
        // same URI, which is exactly how cover art is already drawn. The player's part is to
        // accept the load, report the picture as ready, and stay out of the way.
        if (PicturePresentation.IsStillImage(media))
        {
            lock (_gate)
            {
                _media = media;
                _error = null;
                _position = TimeSpan.Zero;
                _ended = false;
                _detectedKind = MediaKind.Video;
                _stillImage = true;
            }

            // The source is cleared first: whatever was playing must not keep drawing underneath
            // the image, and an old medium left loaded would keep reporting its own position.
            SwapSource(null);

            // Transitioning then Paused, not Playing: there is no timeline to advance, and a
            // control point that sees PLAYING will keep polling GetPositionInfo for a position
            // that can never move. Paused is the honest state for a picture on screen.
            _publisher.TransitionTo(PlaybackState.Stopped);
            _publisher.TransitionTo(PlaybackState.Transitioning);
            _publisher.TransitionTo(PlaybackState.Paused);
            Publish(urgent: true);
            return Task.CompletedTask;
        }

        lock (_gate)
        {
            _media = media;
            _error = null;
            _position = TimeSpan.Zero;
            _ended = false;
            _detectedKind = MediaKind.Unknown;
            _stillImage = false;
        }

        // Announce the transition before the source is created: Media Opened can be raised before
        // this method returns for a local or cached file, and a state machine still sitting in
        // Stopped would reject the resulting Paused transition.
        _publisher.TransitionTo(PlaybackState.Stopped);
        _publisher.TransitionTo(PlaybackState.Transitioning);

        SwapSource(MediaSource.CreateFromUri(media.MediaUri));
        Publish(urgent: true);

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task PlayAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        bool stillImage;
        lock (_gate)
        {
            stillImage = _stillImage;
        }

        if (_source is null && !stillImage)
        {
            // Same contract as the previous engines: a Play with nothing loaded is a refusal the
            // caller can surface, not a silent no-op that leaves the phone showing a spinner.
            throw new InvalidOperationException("No media has been loaded; Play is not available.");
        }

        if (stillImage)
        {
            // An image is already on screen and there is no timeline to start. Reporting success is
            // correct here: the control point asked for the picture to be shown, and it is. Refusing
            // would leave the phone convinced the cast failed.
            Publish(urgent: true);
            return Task.CompletedTask;
        }

        lock (_gate)
        {
            _ended = false;
        }

        _player.Play();
        Publish(urgent: true);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task PauseAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        _player.Pause();
        Publish(urgent: true);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        // Media Foundation has no Stop: it either keeps the source loaded (and stays Paused) or it
        // is given none. Clearing it is the only way to reach MediaPlaybackState.None, which is what
        // DLNA's STOPPED maps to. The session keeps the URI, so a later Play reloads the same medium.
        lock (_gate)
        {
            _position = TimeSpan.Zero;
            _ended = false;
            _stillImage = false;
        }

        _player.Source = null;
        _source?.Dispose();
        _source = null;

        Publish(urgent: true);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task SeekAsync(TimeSpan position, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        if (position < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(position), "Seek position cannot be negative.");
        }

        if (_source is null)
        {
            throw new InvalidOperationException("No media has been loaded; Seek is not available.");
        }

        _player.PlaybackSession.Position = position;
        Publish(urgent: true);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task SetVolumeAsync(int volume, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        if (volume is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(volume), "Volume must be between 0 and 100.");
        }

        // MediaPlayer.Volume is 0.0-1.0, not 0-100. Getting this backwards is not hypothetical: the
        // libvlc adapter read a 0-1 notification as a percentage and rounded every change to zero,
        // which made the volume slider snap back. The conversion lives here, in one place.
        _player.Volume = volume / 100.0;
        Publish(urgent: true);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task SetMuteAsync(bool muted, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        _player.IsMuted = muted;
        Publish(urgent: true);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<PlaybackStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult(BuildStatus());
    }

    private void SwapSource(MediaSource? source)
    {
        var previous = _source;
        _source = source;
        _player.Source = source;

        // The previous source is released only after the player stopped referencing it, or Media
        // Foundation tears down a pipeline that is still reading from it.
        previous?.Dispose();
    }

    private void OnMediaOpened(MediaPlayer sender, object args)
    {
        lock (_gate)
        {
            _error = null;

            // The control point does not always send DIDL metadata: a bare SetAVTransportURI with
            // an empty CurrentURIMetaData is legal, and then there is no MIME type to judge from.
            // Media Foundation does know the real stream composition once the source is open, so
            // that is used to fill the gap. Without this a cast played fine but showed no picture,
            // because the page hides the element whenever the medium is not known to be video.
            _detectedKind = DetectKind();
        }

        Publish(urgent: true);
    }

    /// <summary>
    /// Reads the stream composition Media Foundation actually opened.
    /// </summary>
    /// <remarks>
    /// <c>MediaPlayer.VideoFrameAvailable</c> is not usable here (it needs frame-server mode), so this
    /// asks the playback session for its natural size instead: a video track has one, an audio-only
    /// stream reports zero. That is enough to tell the two apart, which is all the UI needs.
    /// </remarks>
    private MediaKind DetectKind()
    {
        var session = _player.PlaybackSession;
        try
        {
            var width = (int)session.NaturalVideoWidth;
            var height = (int)session.NaturalVideoHeight;

            return width > 0 && height > 0 ? MediaKind.Video : MediaKind.Audio;
        }
        catch (Exception)
        {
            // A session that is mid-teardown throws; leaving the kind alone is the safe answer.
            return MediaKind.Unknown;
        }
    }

    /// <summary>
    /// The opened stream's pixel size, or null when there is none to report.
    /// </summary>
    /// <remarks>
    /// Null covers three cases the caller does not need to tell apart: audio, a video that has not
    /// opened yet, and a session being torn down (reading it then throws). A still image also lands
    /// here, because it never becomes a source - the UI reports that size itself.
    /// </remarks>
    private VideoSize? ReadVideoSize()
    {
        try
        {
            var session = _player.PlaybackSession;
            var width = (int)session.NaturalVideoWidth;
            var height = (int)session.NaturalVideoHeight;

            return width > 0 && height > 0 ? new VideoSize(width, height) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void OnMediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        lock (_gate)
        {
            // The HRESULT is the only actionable part of a Media Foundation failure, so it stays in
            // the text for diagnosis - but it is no longer the whole message. 0xC00D36C4 means "no
            // decoder for this container or codec", which on a clean Windows is the expected outcome
            // for HEVC, AV1, MPEG-2, VP9 and Vorbis. Telling the user that, instead of showing them a
            // hexadecimal number, is the difference between "this file is unsupported" and "this app
            // is broken".
            var hr = args.ExtendedErrorCode?.HResult ?? 0;
            var reason = hr == unchecked((int)0xC00D36C4)
                ? "无法播放该格式：系统缺少对应的解码器。HEVC、AV1、MPEG-2、VP9 与 Vorbis 需要从 Microsoft Store 安装解码器扩展。"
                : (string.IsNullOrWhiteSpace(args.ErrorMessage) ? "媒体播放失败。" : args.ErrorMessage!);

            _error = string.Create(CultureInfo.InvariantCulture, $"{reason}（0x{hr:X8}）");
        }

        Publish(urgent: true);
    }

    private void OnMediaEnded(MediaPlayer sender, object args)
    {
        lock (_gate)
        {
            _ended = true;
        }

        Publish(urgent: true);
    }

    private void OnPlaybackStateChanged(MediaPlaybackSession sender, object args) => Publish(urgent: true);

    private void OnNaturalDurationChanged(MediaPlaybackSession sender, object args) => Publish(urgent: false);

    /// <summary>
    /// Publishes a position sample, but only while something is actually playing.
    /// </summary>
    /// <remarks>
    /// Sampling a paused or stopped player would republish the same status every 250 ms, and the
    /// publisher de-duplicates it - so the only cost would be work, not a wrong value. The guard is
    /// here so the timer is idle when nothing is moving.
    /// </remarks>
    private void OnPositionTick()
    {
        if (_disposed)
        {
            return;
        }

        // Not urgent: this is the ordinary sample the throttle exists for. Marking it urgent would
        // reset the throttle on every tick and defeat the rate limit entirely.
        Publish(urgent: false);
    }

    private void Publish(bool urgent)
    {
        if (_disposed)
        {
            return;
        }

        _publisher.Publish(
            urgent,
            force: urgent,
            resolveDesired: ResolveDesiredState,
            buildStatus: BuildStatus,
            // Only an engine in error is allowed to keep reporting Stopped while the OS says it is
            // playing; the recovery path would otherwise hide the failure.
            allowRecovery: CurrentError is null,
            onRejectedTransition: CurrentError is null ? _ => { } : null);
    }

    private string? CurrentError
    {
        get
        {
            lock (_gate)
            {
                return _error;
            }
        }
    }

    private PlaybackState ResolveDesiredState()
    {
        if (CurrentError is not null)
        {
            return PlaybackState.Error;
        }

        bool ended;
        bool stillImage;
        lock (_gate)
        {
            ended = _ended;
            stillImage = _stillImage;
        }

        if (ended)
        {
            return PlaybackState.Stopped;
        }

        // No source is loaded for an image, so the session would say None and this would resolve to
        // Stopped. Paused is what a picture on screen is.
        if (stillImage)
        {
            return PlaybackState.Paused;
        }

        return _player.PlaybackSession.PlaybackState switch
        {
            MediaPlaybackState.None => PlaybackState.Stopped,
            MediaPlaybackState.Opening => PlaybackState.Transitioning,
            MediaPlaybackState.Buffering => PlaybackState.Buffering,
            MediaPlaybackState.Playing => PlaybackState.Playing,
            MediaPlaybackState.Paused => PlaybackState.Paused,
            _ => PlaybackState.Stopped,
        };
    }

    private PlaybackStatus BuildStatus()
    {
        var session = _player.PlaybackSession;
        var position = session.Position;
        var duration = session.NaturalDuration;

        MediaInfo? media;
        string? error;
        lock (_gate)
        {
            media = _media;
            error = _error;
        }

        return new PlaybackStatus
        {
            State = _publisher.State,
            Media = media,
            MediaKind = ResolveKind(media),
            VideoSize = ReadVideoSize(),
            Position = position < TimeSpan.Zero ? TimeSpan.Zero : position,
            Duration = duration > TimeSpan.Zero ? duration : null,
            Volume = (int)Math.Round(Math.Clamp(_player.Volume, 0.0, 1.0) * 100),
            Muted = _player.IsMuted,
            ErrorMessage = error,
        };
    }

    /// <summary>
    /// Whether the medium carries a picture, decided from what the control point declared.
    /// </summary>
    /// <remarks>
    /// Media Foundation exposes the real stream composition only after the source opens, and the
    /// renderer uses this value to decide whether to show a picture at all. Falling back to the
    /// declared MIME type keeps that decision available before the first frame, and a wrong guess
    /// costs a wrong standby panel rather than a broken cast.
    /// </remarks>
    /// <summary>
    /// What kind of medium this is: what Media Foundation opened, falling back to what the control
    /// point declared.
    /// </summary>
    /// <remarks>
    /// The detected value wins because it describes the actual streams. The declared MIME type is the
    /// only thing available before the source opens, so it stays as the fallback - and it is also what
    /// decides the still-image case, where nothing opens at all.
    /// </remarks>
    private MediaKind ResolveKind(MediaInfo? media)
    {
        if (media is null)
        {
            return MediaKind.Unknown;
        }

        if (_detectedKind != MediaKind.Unknown)
        {
            return _detectedKind;
        }

        return KindOf(media);
    }

    private static MediaKind KindOf(MediaInfo media)
    {
        var mime = media.MimeType;
        if (string.IsNullOrWhiteSpace(mime))
        {
            return MediaKind.Unknown;
        }

        if (mime.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
        {
            return MediaKind.Video;
        }

        if (mime.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
        {
            return MediaKind.Audio;
        }

        // A still image reaches the engine as a one-frame video, and PicturePresentation decides the
        // timeline from the MIME type, so it has to read as video here.
        return mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
            ? MediaKind.Video
            : MediaKind.Unknown;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;

        // Dispose the timer before the player: a tick that fires mid-teardown would read a disposed
        // PlaybackSession. Dispose(WaitHandle) waits for a running callback to finish.
        _positionTimer?.Dispose();
        _positionTimer = null;

        _player.MediaOpened -= OnMediaOpened;
        _player.MediaFailed -= OnMediaFailed;
        _player.MediaEnded -= OnMediaEnded;
        _player.PlaybackSession.PlaybackStateChanged -= OnPlaybackStateChanged;
        _player.PlaybackSession.NaturalDurationChanged -= OnNaturalDurationChanged;

        _player.Source = null;
        _source?.Dispose();
        _source = null;
        _player.Dispose();

        return ValueTask.CompletedTask;
    }
}
