namespace DlnRenderer.Core.Models;

/// <summary>Pixel dimensions of a picture.</summary>
/// <remarks>
/// A plain pair rather than <c>Windows.Graphics.SizeInt32</c>: Core does not reference WinRT, and this
/// travels through the domain model to the UI, which is the only place that needs to format it.
/// </remarks>
public readonly record struct VideoSize(int Width, int Height)
{
    /// <summary>True when both dimensions are positive, i.e. this describes a real picture.</summary>
    public bool IsKnown => Width > 0 && Height > 0;
}
