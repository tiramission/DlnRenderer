namespace DlnRenderer.Core.Models;

/// <summary>
/// Whether a picture is currently being presented, judged from a playback status alone.
/// </summary>
/// <remarks>
/// Both processes need this answer and they must agree: the service uses it to decide whether the
/// presentation window is shown, and the UI uses it to decide whether its own standby panel (cover,
/// title, file name) may be drawn.
/// <para>
/// The UI half is not cosmetic. The video is a native child window that sits beside the XAML
/// content, so in embedded mode the standby panel is not reliably covered by the picture - a cast
/// photo ended up with a title and a file name printed over it. Hiding the panel needs the same
/// verdict the service used to show the window, which is why this lives in Core rather than being
/// written out twice.
/// </para>
/// </remarks>
public static class PicturePresentation
{
    /// <summary>
    /// True when the current status describes a picture that should be on screen.
    /// </summary>
    /// <param name="status">Status reported by the player.</param>
    /// <remarks>
    /// Deliberately identical to the video branch of the service's window policy: video media, and
    /// not in a terminal state. A paused or buffering cast still counts - the frame stays up - while
    /// Stop and Error take it away. Audio has no picture, so the standby panel keeps its place.
    /// </remarks>
    public static bool IsPictureOnScreen(PlaybackStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);

        return status.MediaKind == MediaKind.Video
            && status.State is not (PlaybackState.Stopped or PlaybackState.Error);
    }

    /// <summary>
    /// True when the loaded medium is a still image rather than a video.
    /// </summary>
    /// <remarks>
    /// A still image reaches the player as a one-frame video with a synthetic duration (mpv reports
    /// ten seconds for a JPEG), so the transport position and the progress bar describe nothing the
    /// user can act on. The renderer pins the image duration to infinity, which keeps it on screen,
    /// but the timeline still ticks - hence this predicate, used to hide the timeline instead of
    /// showing a progress bar that never means anything.
    /// <para>
    /// Decided from the MIME type the control point declared, because the player's own report is
    /// indistinguishable from a very short video. A wrong or missing MIME only costs a hidden
    /// progress bar on an unusual still-image format, which is the harmless direction to fail in.
    /// </para>
    /// </remarks>
    public static bool IsStillImage(MediaInfo? media)
    {
        if (media is null)
        {
            return false;
        }

        var mime = media.MimeType;
        if (!string.IsNullOrWhiteSpace(mime))
        {
            // image/* covers the gallery case; the bare JPEG/PNG names show up in DIDL from some
            // control points that omit the type prefix.
            return mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
                || mime.Equals("jpeg", StringComparison.OrdinalIgnoreCase)
                || mime.Equals("jpg", StringComparison.OrdinalIgnoreCase)
                || mime.Equals("png", StringComparison.OrdinalIgnoreCase);
        }

        // No MIME type: the control point sent no DIDL metadata, or sent it without protocolInfo.
        // That is not rare - a phone casting from its gallery does exactly this - and without a
        // fallback the file was treated as video, handed to Media Foundation, and rejected with
        // 0xC00D36C4. The path is all that is left to go on, and for a still image it is reliable
        // enough: these extensions are images everywhere, not just in this app.
        return IsImagePath(media.MediaUri);
    }

    /// <summary>Image file extensions, checked against the URI's path only.</summary>
    private static readonly string[] ImageExtensions =
        [".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".heic", ".avif"];

    /// <remarks>
    /// The query string is ignored: media URLs routinely carry one, and a signed CDN link can put
    /// anything in it - matching there would turn a video with <c>?format=.jpg</c> into a picture.
    /// </remarks>
    private static bool IsImagePath(Uri uri)
    {
        if (!uri.IsAbsoluteUri)
        {
            return false;
        }

        var path = uri.AbsolutePath;
        foreach (var extension in ImageExtensions)
        {
            if (path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
