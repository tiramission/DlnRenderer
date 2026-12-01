namespace DlnRenderer.Core.Network;

/// <summary>
/// Reports whether the local firewall lets control points reach this machine.
/// </summary>
/// <remarks>
/// An interface rather than the concrete monitor so the two view models can be constructed without
/// a <c>DispatcherQueue</c> and a live firewall. Everything here is read by the UI: the concrete
/// implementation reads the OS policy, which is neither cheap nor available in a unit test.
/// </remarks>
public interface IFirewallMonitor
{
    /// <summary>Raised when <see cref="Exposure"/> or <see cref="IsProbing"/> changed.</summary>
    event EventHandler? Changed;

    /// <summary>What the OS currently allows. <see cref="FirewallExposure.Unknown"/> until probed.</summary>
    FirewallExposure Exposure { get; }

    /// <summary>True while a probe is running.</summary>
    bool IsProbing { get; }

    /// <summary>
    /// Port the renderer serves on. Settable because the description URL is only known once the
    /// renderer has started listening, and the probe has to look at the real port.
    /// </summary>
    int HttpPort { get; set; }

    /// <summary>Re-reads the OS policy. Completes when <see cref="Exposure"/> is up to date.</summary>
    Task RefreshAsync();

    /// <summary>
    /// Adds the inbound rules through one elevation prompt and re-probes.
    /// </summary>
    /// <returns>A message to show either way; a cancelled prompt must not look like success.</returns>
    Task<(bool Succeeded, string Message)> AllowDiscoveryAsync();
}
