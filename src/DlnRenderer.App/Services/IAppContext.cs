using DlnRenderer.Core.Network;
using DlnRenderer.Core.Settings;
using DlnRenderer.Renderer.Hosting;

namespace DlnRenderer.Services;

/// <summary>
/// The application-level services a page's view model is allowed to use.
/// </summary>
/// <remarks>
/// The view models used to reach into <see cref="App"/> directly - eighteen call sites between them -
/// which meant neither could be constructed without starting a WinUI application, a live player and a
/// real firewall probe. This boundary is what makes them constructible in a test with fakes.
/// <para>
/// It is deliberately narrow: only what the two view models actually read or call. Adding a member
/// here is a decision about what the UI is allowed to know, so it should be a deliberate one.
/// </para>
/// </remarks>
public interface IAppContext
{
    /// <summary>
    /// The live playback session, or null while the renderer is starting or after it was disposed.
    /// Re-read on every use: a settings restart replaces it.
    /// </summary>
    RendererSession? Session { get; }

    /// <summary>True once SSDP is answering on the network.</summary>
    bool DiscoveryActive { get; }

    /// <summary>Device description URL, or null before the renderer started listening.</summary>
    string? ControlUrl { get; }

    /// <summary>Settings as currently in effect.</summary>
    RendererSettings Settings { get; }

    /// <summary>Where settings are persisted.</summary>
    SettingsStore SettingsStore { get; }

    /// <summary>Local firewall state; both pages read it to decide whether to warn.</summary>
    IFirewallMonitor Firewall { get; }

    /// <summary>Re-reads the settings file after it was saved.</summary>
    void ReloadSettings();

    /// <summary>
    /// Re-advertises the device under a new name, keeping playback and the session alive.
    /// </summary>
    /// <returns>True when the new name is being advertised.</returns>
    Task<bool> RenameDeviceAsync(string name);

    /// <summary>
    /// Shows a cast picture in its own fullscreen window, or updates the one already open.
    /// </summary>
    /// <remarks>
    /// The window belongs to the application, not to the page: it must survive navigating away from
    /// the player page, and it must close when the cast ends even if the page is not on screen.
    /// </remarks>
    void ShowStillImageFullscreen(Uri pictureUri);

    /// <summary>Closes the fullscreen picture window, if one is open.</summary>
    void HideStillImageFullscreen();

    /// <summary>Stops the renderer and exits the application.</summary>
    Task ExitApplicationAsync();


}
