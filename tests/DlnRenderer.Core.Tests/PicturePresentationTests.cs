using DlnRenderer.Core.Models;

namespace DlnRenderer.Core.Tests;

/// <summary>
/// The predicate both processes use to decide whether a picture is on screen.
/// </summary>
/// <remarks>
/// It is shared on purpose: the service shows its presentation window with it, and the UI hides its
/// standby panel with it. A cast photo that kept its title and file name printed over the picture was
/// the symptom of the two halves being written separately.
/// </remarks>
public sealed class PicturePresentationTests
{
    private static PlaybackStatus Status(MediaKind kind, PlaybackState state) =>
        new() { MediaKind = kind, State = state };

    [Theory]
    [InlineData(PlaybackState.Playing)]
    [InlineData(PlaybackState.Paused)]
    [InlineData(PlaybackState.Buffering)]
    [InlineData(PlaybackState.Transitioning)]
    public void Video_in_a_live_state_counts_as_a_picture_on_screen(PlaybackState state)
        => Assert.True(PicturePresentation.IsPictureOnScreen(Status(MediaKind.Video, state)));

    [Theory]
    [InlineData(PlaybackState.Stopped)]
    [InlineData(PlaybackState.Error)]
    public void Video_in_a_terminal_state_does_not(PlaybackState state)
        => Assert.False(PicturePresentation.IsPictureOnScreen(Status(MediaKind.Video, state)));

    [Theory]
    [InlineData(PlaybackState.Playing)]
    [InlineData(PlaybackState.Paused)]
    public void Audio_never_counts_even_while_playing(PlaybackState state)
    {
        // The screen stays with the user, and the standby panel keeps showing cover and title.
        Assert.False(PicturePresentation.IsPictureOnScreen(Status(MediaKind.Audio, state)));
    }

    [Fact]
    public void Unknown_kind_does_not_count()
    {
        // mpv clears the track list between files; guessing "video" there would flash the panel away.
        Assert.False(PicturePresentation.IsPictureOnScreen(Status(MediaKind.Unknown, PlaybackState.Playing)));
    }

    [Fact]
    public void Null_status_is_rejected()
        => Assert.Throws<ArgumentNullException>(() => PicturePresentation.IsPictureOnScreen(null!));

    [Theory]
    [InlineData("image/jpeg")]
    [InlineData("image/png")]
    [InlineData("IMAGE/JPEG")]
    [InlineData("image/webp")]
    [InlineData("jpeg")]
    [InlineData("jpg")]
    [InlineData("png")]
    public void Image_mime_types_are_still_images(string mime)
        => Assert.True(PicturePresentation.IsStillImage(new MediaInfo(new Uri("http://host/a")) { MimeType = mime }));

    [Theory]
    [InlineData("video/mp4")]
    [InlineData("audio/mpeg")]
    [InlineData("application/octet-stream")]
    [InlineData("")]
    [InlineData(null)]
    public void Everything_else_is_not(string? mime)
        => Assert.False(PicturePresentation.IsStillImage(new MediaInfo(new Uri("http://host/a")) { MimeType = mime }));

    [Fact]
    public void Missing_media_is_not_a_still_image()
    {
        // Failing towards "not a still image" keeps the timeline visible for media whose type the
        // control point never declared, which is the harmless direction.
        Assert.False(PicturePresentation.IsStillImage(null));
    }
}
