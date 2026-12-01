using DlnRenderer.Core.Models;
using DlnRenderer.Core.Settings;
using DlnRenderer.Renderer.Hosting;
using DlnRenderer.Services;
using Microsoft.UI.Xaml;

namespace DlnRenderer;

/// <summary>
/// Application entry point. Owns the long-lived pieces the window, the tray icon and the settings
/// page share: the settings snapshot and the renderer.
/// </summary>
/// <remarks>
/// The renderer runs in this process. It used to be a separate executable reached over a named pipe,
/// but the only reason for that split - "closing the window must not stop playback" - is already
/// covered by the tray icon keeping the process alive. See <see cref="RendererHost"/> for what the
/// split cost.
/// </remarks>
public partial class App : Application
{
    /// <summary>The main application window.</summary>
    public static Window Window { get; private set; } = null!;

    /// <summary>The UI thread dispatcher; used to marshal renderer callbacks onto the UI thread.</summary>
    public static Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; private set; } = null!;

    /// <summary>The native window handle (HWND).</summary>
    public static nint WindowHandle => WinRT.Interop.WindowNative.GetWindowHandle(Window);

    public static MainWindow? MainWindow { get; private set; }

    /// <summary>Settings as last loaded or saved.</summary>
    public static RendererSettings Settings { get; private set; } = RendererSettings.Default;

    public static SettingsStore SettingsStore { get; } = new();

    /// <summary>
    /// The renderer, once started. Null while startup is in flight and after shutdown, so callers
    /// must not assume it is reachable at construction time.
    /// </summary>
    public static RendererHost? Renderer { get; private set; }

    /// <summary>The playback session the UI binds to, or null before startup completed.</summary>
    public static RendererSession? Session => Renderer?.Session;

    /// <summary>
    /// Whether the firewall lets control points reach us. Discovery needs inbound rules that no
    /// manifest capability can create, so both pages read this one probe.
    /// </summary>
    public static FirewallMonitor Firewall { get; private set; } = null!;

    /// <summary>
    /// Dated file the renderer writes to. Separate from <see cref="DiagnosticsLog"/>, which is
    /// silent unless a path is given: the renderer always has something worth recording (device
    /// description, SSDP state, rejected media), and losing it would make a failed cast
    /// undiagnosable.
    /// </summary>
    private static RendererLog? _rendererLog;

    /// <summary>The fullscreen picture window, while one is open. Owned here so it outlives page navigation.</summary>
    private static StillImageWindow? _stillImageWindow;

    internal static TrayIcon? Tray { get; private set; }

    /// <summary>True once the user asked to exit; the window must then really close.</summary>
    public static bool IsExiting { get; private set; }

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        var commandLine = Environment.GetCommandLineArgs();
        DiagnosticsLog.Configure(GetOptionValue(commandLine, "--log"));

        DispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        Settings = SettingsStore.Load();

        Firewall = new FirewallMonitor(DispatcherQueue);

        MainWindow = new MainWindow();
        Window = MainWindow;

        // A tray failure must not prevent the window from opening: the app is still usable without
        // it, and the reason is recorded instead of crashing at launch.
        try
        {
            Tray = new TrayIcon();
            Tray.OpenRequested += ShowMainWindow;
            Tray.ExitRequested += () => _ = ExitApplicationAsync();
            Tray.SetState("DlnRenderer", "正在启动");
        }
        catch (Exception ex)
        {
            DiagnosticsLog.Write($"tray icon unavailable: {ex.Message}");
            Tray = null;
        }

        Window.Activate();

        // Startup runs after the window is up so a slow renderer start cannot look like a hang: the
        // shell appears first and the status banner reports progress.
        _ = StartRendererAsync();

        // Discovery is the whole product, so ask about it before the first cast rather than when the
        // settings page happens to be opened.
        _ = Firewall.RefreshAsync();
    }

    /// <summary>
    /// Starts the renderer and publishes it. Failures are surfaced rather than thrown: a launch
    /// handler that throws leaves the user with a window that does nothing.
    /// </summary>
    private static async Task StartRendererAsync()
    {
        try
        {
            _rendererLog ??= new RendererLog(RendererPaths.NewLogFile());
            Renderer = await RendererHost.StartAsync(Settings, WriteRendererLog).ConfigureAwait(true);

            if (Renderer.Session is { } session)
            {
                // The tray mirrors the same status the window shows; one source, two surfaces.
                session.TransportEventRaised += status =>
                    DispatcherQueue.TryEnqueue(() => Tray?.SetPlaybackState(status));
            }

            Tray?.SetState("DlnRenderer", "已就绪");

            // The page was constructed while this was still starting, so it is bound to nothing.
            // Telling it now is what makes the window show playback that began before the renderer
            // finished coming up - and without it the banner stayed on "starting" forever.
            MainWindow?.RebindToRenderer();
        }
        catch (Exception ex)
        {
            DiagnosticsLog.Write($"renderer start failed: {ex}");
            Tray?.SetState("DlnRenderer", "启动失败");
            MainWindow?.ReportStartupFailure(ex.Message);
        }
    }

    /// <summary>Brings the window back from the tray.</summary>
    public static void ShowMainWindow()
    {
        if (MainWindow is null)
        {
            return;
        }

        MainWindow.AppWindow.Show();
        MainWindow.Activate();
    }

    /// <summary>Reloads settings after the settings page saved them.</summary>
    public static void ReloadSettings() => Settings = SettingsStore.Load();

    /// <summary>
    /// Shows a cast picture in its own fullscreen window, reusing the window if it is already open.
    /// </summary>
    /// <remarks>
    /// Reusing the window matters for a slideshow-like sequence of casts: destroying and recreating a
    /// window for every picture makes the screen flash black between them.
    /// </remarks>
    public static void ShowStillImageFullscreen(Uri pictureUri)
    {
        if (IsExiting || !DispatcherQueue.HasThreadAccess)
        {
            return;
        }

        if (_stillImageWindow is { } open)
        {
            open.Show(pictureUri);
            open.BringToFront();
            return;
        }

        try
        {
            var window = new StillImageWindow();
            window.Closed += (_, _) => _stillImageWindow = null;
            window.Show(pictureUri);
            window.BringToFront();
            _stillImageWindow = window;
        }
        catch (Exception ex)
        {
            // A fullscreen window that cannot be created must not take the cast down with it: the
            // picture is still on the main window.
            DiagnosticsLog.Write($"fullscreen picture window failed: {ex.Message}");
        }
    }

    /// <summary>Closes the fullscreen picture window, if one is open.</summary>
    public static void HideStillImageFullscreen()
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            return;
        }

        var window = _stillImageWindow;
        _stillImageWindow = null;

        try
        {
            window?.Close();
        }
        catch (Exception ex)
        {
            DiagnosticsLog.Write($"fullscreen picture window close failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Re-advertises the device under a new name without restarting the player.
    /// </summary>
    /// <remarks>
    /// The friendly name is baked into the DLNA advertisement, so changing it means rebuilding the
    /// DLNA host - but not the player or the session. A cast that is running keeps running.
    /// <para>
    /// This replaced the "restart player" button. The name was the only setting that needed a
    /// restart at all, and it needed a much smaller one than the whole renderer.
    /// </para>
    /// </remarks>
    /// <returns>True when the new name is being advertised.</returns>
    public static async Task<bool> RenameDeviceAsync(string name)
    {
        if (Renderer is not { } renderer)
        {
            return false;
        }

        try
        {
            await renderer.RenameDeviceAsync(name).ConfigureAwait(true);
            return true;
        }
        catch (Exception ex)
        {
            DiagnosticsLog.Write($"device rename failed: {ex}");
            return false;
        }
    }

    /// <summary>
    /// Disposes the renderer and starts a fresh one from the saved settings.
    /// </summary>
    /// <remarks>
    /// Kept as the fallback when an in-place change cannot be made: disposing and rebuilding the
    /// renderer always applies every setting, at the cost of dropping a cast that was playing.
    /// The window and tray stay up either way.
    /// </remarks>
    /// <returns>True when the renderer came back up.</returns>
    public static async Task<bool> RestartRendererAsync()
    {
        if (Renderer is { } previous)
        {
            Renderer = null;

            try
            {
                await previous.DisposeAsync().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                DiagnosticsLog.Write($"renderer stop before restart failed: {ex.Message}");
            }
        }

        Settings = SettingsStore.Load();

        try
        {
            _rendererLog ??= new RendererLog(RendererPaths.NewLogFile());
            Renderer = await RendererHost.StartAsync(Settings, WriteRendererLog).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            DiagnosticsLog.Write($"renderer restart failed: {ex}");
            Tray?.SetState("DlnRenderer", "启动失败");
            return false;
        }

        Tray?.SetState("DlnRenderer", "已就绪");
        MainWindow?.RebindToRenderer();
        return true;
    }

    /// <summary>
    /// Stops the renderer and exits. This is the only path that stops playback: closing the window
    /// hides it, and the tray menu's "open" brings it back.
    /// </summary>
    public static async Task ExitApplicationAsync()
    {
        if (IsExiting)
        {
            return;
        }

        IsExiting = true;

        HideStillImageFullscreen();

        Tray?.Dispose();
        Tray = null;

        if (Renderer is { } renderer)
        {
            Renderer = null;

            try
            {
                await renderer.DisposeAsync().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                DiagnosticsLog.Write($"renderer shutdown failed: {ex.Message}");
            }
        }

        _rendererLog?.Dispose();
        _rendererLog = null;

        MainWindow?.Close();
        Current.Exit();
    }

    /// <summary>Sends a renderer line to its own log and to the diagnostic log when that is on.</summary>
    private static void WriteRendererLog(string message)
    {
        _rendererLog?.Write(message);
        DiagnosticsLog.Write(message);
    }

    private static string? GetOptionValue(string[] commandLine, string name)
    {
        for (var i = 1; i < commandLine.Length - 1; i++)
        {
            if (string.Equals(commandLine[i], name, StringComparison.OrdinalIgnoreCase))
            {
                return commandLine[i + 1];
            }
        }

        return null;
    }
}
