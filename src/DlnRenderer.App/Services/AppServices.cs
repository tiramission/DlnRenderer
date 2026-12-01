using DlnRenderer.Core.Network;
using DlnRenderer.Core.Settings;
using DlnRenderer.Renderer.Hosting;

namespace DlnRenderer.Services;

/// <summary>
/// Adapts <see cref="App"/>'s static state to <see cref="IAppContext"/>.
/// </summary>
/// <remarks>
/// The application owns its services statically - there is one of each for the process, and pages are
/// created by the framework with no injection point of their own. Rather than make the whole
/// application instance-based just to satisfy an interface, this thin adapter is what the view models
/// depend on. Tests supply their own implementation and never touch <see cref="App"/>.
/// </remarks>
internal sealed class AppServices : IAppContext
{
    /// <summary>The instance the pages use.</summary>
    public static AppServices Instance { get; } = new();

    public RendererSession? Session => App.Session;

    public bool DiscoveryActive => App.Renderer?.DiscoveryActive == true;

    public string? ControlUrl => App.Renderer?.ControlUrl;

    public RendererSettings Settings => App.Settings;

    public SettingsStore SettingsStore => App.SettingsStore;

    public IFirewallMonitor Firewall => App.Firewall;

    public void ReloadSettings() => App.ReloadSettings();

    public Task<bool> RenameDeviceAsync(string name) => App.RenameDeviceAsync(name);

    public void ShowStillImageFullscreen(Uri pictureUri) => App.ShowStillImageFullscreen(pictureUri);

    public void HideStillImageFullscreen() => App.HideStillImageFullscreen();

    public Task ExitApplicationAsync() => App.ExitApplicationAsync();

}
