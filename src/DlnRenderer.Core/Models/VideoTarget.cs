namespace DlnRenderer.Core.Models;

/// <summary>
/// Where the video picture may be drawn, as decided by the page that owns the layout.
/// </summary>
/// <remarks>
/// This used to be the payload of an IPC command: the UI knew its DPI and its stage rectangle, the
/// service owned the window, and the two had to agree over a pipe. Both sides are now the same
/// process, so the values are handed over directly - but the type survives because it still
/// describes the one thing the page and the presenter have to agree on.
/// </remarks>
public sealed record VideoTarget
{
    /// <summary>Embedded but with nothing usable: the UI connects before it has laid out video.</summary>
    public static VideoTarget Default { get; } = new();

    public DisplayMode Mode { get; init; } = DisplayMode.Fullscreen;

    public long HostWindow { get; init; }

    public int X { get; init; }

    public int Y { get; init; }

    public int Width { get; init; }

    public int Height { get; init; }

    /// <summary>
    /// False while the UI has nowhere to show the picture - the player page is not on screen.
    /// </summary>
    /// <remarks>
    /// Distinct from "no host". Embedded mode never falls back to the fullscreen overlay, so both
    /// states hide the picture - the difference is what happens when the UI comes back: a suspended
    /// target is a deliberate pause that resumes on navigation, a host-less one is a target the UI
    /// has not filled in yet. Either way the cast keeps running and the audio never stops, which is
    /// the point: navigating away must not throw a film onto the whole screen.
    /// </remarks>
    public bool Enabled { get; init; } = true;

    /// <summary>True when there is a window to embed into.</summary>
    public bool HasHost => HostWindow != 0;

    /// <summary>True when the reserved area is large enough to draw into.</summary>
    public bool HasArea => Width > 1 && Height > 1;

    /// <summary>
    /// Corner radius for the embedded picture, in physical pixels. 0 leaves it square (fullscreen).
    /// </summary>
    /// <remarks>
    /// The UI computes this because it is the only side that knows both the design radius and the
    /// DPI scale. The presenter rounds its own window, so the video is clipped to the same shape the
    /// page would otherwise draw - a square picture inside a rounded layout reads as a hole punched
    /// in the window.
    /// </remarks>
    public int CornerRadius { get; init; }

    /// <summary>True when this target can actually be honoured in embedded mode.</summary>
    public bool CanEmbed => Enabled && Mode == DisplayMode.Embedded && HasHost && HasArea;
}
