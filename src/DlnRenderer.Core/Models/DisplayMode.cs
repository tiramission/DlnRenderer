namespace DlnRenderer.Core.Models;

/// <summary>Where a cast's picture is presented.</summary>
public enum DisplayMode
{
    /// <summary>
    /// The window covers a monitor with no chrome, leaving only the picture.
    /// </summary>
    /// <remarks>
    /// Disabled in the settings UI until it is finished; the value is still persisted so a later
    /// version can turn it on without a migration. <see cref="Embedded"/> is the default.
    /// </remarks>
    Fullscreen,

    /// <summary>
    /// The picture fills the stage inside the application window, with the dock below it.
    /// </summary>
    Embedded,
}
