using DlnRenderer.Core.Models;
using DlnRenderer.Services;
using DlnRenderer.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace DlnRenderer;

/// <summary>
/// Player page. Playback and DLNA discovery run in the renderer service, so this page only shows the
/// pushed state and forwards transport commands over the local pipe.
/// </summary>
/// <remarks>
/// In "UI window" mode the page also owns the geometry contract: it tells the service that the video
/// may cover the whole stage, in physical pixels. Only the UI knows its DPI and how much room the
/// title bar and dock take, so the service never has to guess.
/// <para>
/// There is no fullscreen inside this page. The picture is a Win32 child window painted above the
/// XAML, so a page cannot put controls over it - and a fullscreen that hides the navigation chrome
/// only to have the child window own the screen duplicates what the service's own fullscreen
/// window already does. The display mode decides: embedded draws into the stage, fullscreen lets
/// the service cover a monitor. The dock below the stage is the only control surface either way.
/// </para>
/// </remarks>
public sealed partial class MainPage : Page
{
    /// <summary>Corner radius of an embedded picture, in DIPs; matches the cards around it.</summary>
    private const double PictureCornerRadius = 8;

    private bool _suppressPositionSync;
    private bool _suppressVolumeSync;

    /// <summary>
    /// True while the user's finger is on the volume slider.
    /// </summary>
    /// <remarks>
    /// Every volume change is a round trip: the command is queued behind the previous one on the
    /// service side, and the player waits for mpv to confirm before answering. Sending one per
    /// pixel of drag therefore queues dozens of commands, and each snapshot that comes back
    /// rewrites the slider to an older value - the handle fights the pointer and the control looks
    /// broken. While dragging, only the local value moves; one command is sent on release.
    /// </remarks>
    private bool _volumeDragging;
    private bool _initialized;

    public MainPageViewModel ViewModel { get; }

    public MainPage()
    {
        // Constructed before InitializeComponent so the XAML's x:Bind targets exist when the first
        // binding pass runs. The renderer may still be starting, in which case the view model has no
        // session yet and reports "starting" until RebindToRenderer attaches one.
        ViewModel = new MainPageViewModel();

        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;

        // A Slider marks its own pointer events as handled while dragging, so the XAML attributes
        // would never fire. handledEventsToo is what makes the drag boundaries observable.
        VolumeSlider.AddHandler(
            UIElement.PointerPressedEvent,
            new Microsoft.UI.Xaml.Input.PointerEventHandler(OnVolumeSliderPointerPressed),
            handledEventsToo: true);
        VolumeSlider.AddHandler(
            UIElement.PointerReleasedEvent,
            new Microsoft.UI.Xaml.Input.PointerEventHandler(OnVolumeSliderDragCompleted),
            handledEventsToo: true);
        VolumeSlider.AddHandler(
            UIElement.PointerCaptureLostEvent,
            new Microsoft.UI.Xaml.Input.PointerEventHandler(OnVolumeSliderDragCompleted),
            handledEventsToo: true);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;


        try
        {
            await ViewModel.InitializeAsync();
        }
        catch (Exception ex)
        {
            // A silent, permanently-disconnected UI is worse than a visible error.
            DiagnosticsLog.Write($"service connect failed: {ex}");
        }

        AttachPlayer();

        // The sliders are not bound: their values are pushed in code so a user drag and a snapshot
        // update cannot feed each other. The first snapshot may carry the values the view model
        // already had (100% volume), which raises no property change, so sync once explicitly.
        SyncControls();

        // The service may still be starting when the first report was sent; repeat once the
        // connection is up so a cast that starts immediately still lands in the window.

        // The title bar's height is what the picture must leave free, and it is only known after the
        // first layout pass. One extra report once that pass has happened keeps the first cast of a
        // session from covering the window controls.
        LayoutUpdated += OnFirstLayoutUpdated;
    }

    private void OnFirstLayoutUpdated(object? sender, object e)
    {
        LayoutUpdated -= OnFirstLayoutUpdated;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        // Navigating to settings unloads this page; staying subscribed would leak one handler per
        // visit and keep updating a view nobody can see.
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;

        // Detach without disposing: the player keeps playing, and leaving it attached would leave
        // this element referencing a player that the next page is about to attach to as well.
        PlayerElement.SetMediaPlayer(null);

        ViewModel.Dispose();
    }

    /// <summary>
    /// Re-binds the page after the settings page restarted the renderer.
    /// </summary>
    /// <remarks>
    /// The session object is replaced on restart, so the old binding points at a disposed player.
    /// The page itself is kept: only the source of status changed.
    /// </remarks>
    public void RebindToRenderer()
    {
        ViewModel.Attach(App.Session);
        AttachPlayer();
    }

    /// <summary>
    /// Hands the renderer's MediaPlayer to the element that shows it.
    /// </summary>
    /// <remarks>
    /// The two are separate objects on purpose: the player outlives the page (closing the window
    /// must not stop playback), while the element lives in this page's visual tree and is replaced
    /// every time the user navigates back. MediaPlayerElement does not take ownership, so detaching
    /// on unload is what keeps the player playing when the page goes away.
    /// </remarks>
    private void AttachPlayer()
    {
        PlayerElement.SetMediaPlayer(App.Renderer?.Player?.MediaPlayer);
    }

    /// <summary>Shows why the renderer could not start, instead of a page that looks merely idle.</summary>
    public void ReportStartupFailure(string message)
        => ViewModel.ReportStartupFailure(message);

    /// <summary>
    /// The firewall warning cannot be fixed from here, and the fix needs a UAC prompt that belongs on
    /// the settings page next to its explanation.
    /// </summary>
    private void OnOpenSettingsClick(object sender, RoutedEventArgs e) => App.MainWindow?.ShowSettings();
    private async void OnPlayPauseClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.IsPlaying)
        {
            await ViewModel.PauseAsync();
        }
        else
        {
            await ViewModel.PlayAsync();
        }
    }

    private async void OnStopClick(object sender, RoutedEventArgs e) => await ViewModel.StopAsync();

    private async void OnMuteClick(object sender, RoutedEventArgs e) => await ViewModel.ToggleMuteAsync();

    private void OnMuteToggleChanged(object sender, RoutedEventArgs e)
        => MuteIcon.Glyph = MuteButton.IsChecked == true ? "\uE74F" : "\uE767";

    private async void OnPositionSliderChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_suppressPositionSync || !_initialized)
        {
            return;
        }

        // Ignore sub-second drift caused by periodic position snapshots.
        if (Math.Abs(e.NewValue - ViewModel.PositionSeconds) < 1.0)
        {
            return;
        }

        await ViewModel.SeekAsync(e.NewValue);
    }

    private async void OnVolumeSliderChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_suppressVolumeSync || !_initialized)
        {
            return;
        }

        // Dragging only moves the local value; the commit happens on release. Sending every
        // intermediate value queues commands faster than the player can confirm them, and the
        // snapshots that arrive meanwhile rewrite the slider under the pointer.
        if (_volumeDragging)
        {
            return;
        }

        await ViewModel.SetVolumeAsync(e.NewValue);
    }

    /// <summary>
    /// Commits the volume once, when the drag ends.
    /// </summary>
    /// <remarks>
    /// Attached to the slider's own pointer events rather than a XAML <c>PointerReleased</c>
    /// handler, because the Slider captures the pointer while dragging and a handler on the page
    /// would not see the release.
    /// </remarks>
    /// <summary>
    /// Marks the start of a drag so intermediate values stop being sent.
    /// </summary>
    /// <remarks>
    /// Both the start and the end are wired from the page's constructor with
    /// <c>AddHandler(..., handledEventsToo: true)</c>. A Slider marks its own pointer events as
    /// handled while dragging, so an attribute on the element in XAML would never fire.
    /// </remarks>
    private void OnVolumeSliderPointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        => _volumeDragging = true;

    private async void OnVolumeSliderDragCompleted(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (!_volumeDragging)
        {
            return;
        }

        _volumeDragging = false;

        if (!_initialized)
        {
            return;
        }

        await ViewModel.SetVolumeAsync(VolumeSlider.Value);
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainPageViewModel.PositionSeconds):
            case nameof(MainPageViewModel.DurationSeconds):
                SyncPosition();
                break;
            case nameof(MainPageViewModel.Volume):
                _suppressVolumeSync = true;
                VolumeSlider.Value = ViewModel.Volume;
                _suppressVolumeSync = false;
                break;
            case nameof(MainPageViewModel.IsPlaying):
                PlayPauseIcon.Glyph = ViewModel.IsPlaying ? "\uE769" : "\uE768";
                break;
        }
    }

    private void SyncControls()
    {
        SyncPosition();

        _suppressVolumeSync = true;
        VolumeSlider.Value = ViewModel.Volume;
        _suppressVolumeSync = false;
    }

    private void SyncPosition()
    {
        _suppressPositionSync = true;
        PositionSlider.Maximum = Math.Max(1, ViewModel.DurationSeconds);
        PositionSlider.Value = ViewModel.PositionSeconds;
        _suppressPositionSync = false;
    }
}
