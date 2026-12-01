using DlnRenderer.Core.Models;

namespace DlnRenderer.Player.Vlc;

/// <summary>Native libvlc transport signals that determine the domain state.</summary>
/// <param name="HasError">The current media reported <c>EncounteredError</c>.</param>
/// <param name="ReachedEnd">The current media ended on its own (not stopped by a command).</param>
/// <param name="IsStopped">libvlc state is <c>Stopped</c> or <c>NothingSpecial</c>.</param>
/// <param name="IsOpening">libvlc state is <c>Opening</c>: a medium was accepted and is being opened.</param>
/// <param name="IsBuffering">A <c>Buffering</c> event reported a cache below 100%.</param>
/// <param name="IsPaused">libvlc state is <c>Paused</c>.</param>
/// <param name="IsPlaying">libvlc state is <c>Playing</c>.</param>
public readonly record struct VlcTransportSnapshot(
    bool HasError,
    bool ReachedEnd,
    bool IsStopped,
    bool IsOpening,
    bool IsBuffering,
    bool IsPaused,
    bool IsPlaying);

/// <summary>
/// Translates native libvlc signals into the domain playback state.
/// Kept pure so the mapping can be unit tested without loading libvlc.
/// </summary>
public static class VlcStateMapper
{
    public static PlaybackState Map(VlcTransportSnapshot snapshot)
    {
        if (snapshot.HasError)
        {
            return PlaybackState.Error;
        }

        if (snapshot.ReachedEnd || snapshot.IsStopped)
        {
            return PlaybackState.Stopped;
        }

        if (snapshot.IsPaused)
        {
            return PlaybackState.Paused;
        }

        if (snapshot.IsBuffering)
        {
            return PlaybackState.Buffering;
        }

        if (snapshot.IsOpening)
        {
            return PlaybackState.Transitioning;
        }

        if (snapshot.IsPlaying)
        {
            return PlaybackState.Playing;
        }

        // No signal at all describes the player before its first medium: idle.
        return PlaybackState.Stopped;
    }
}

/// <summary>
/// Interprets the volume libvlc reports.
/// </summary>
/// <remarks>
/// Kept apart from <see cref="VlcPlayer"/> so the rules can be tested without loading libvlc.
/// </remarks>
public static class VlcVolume
{
    /// <summary>
    /// Converts the volume carried by libvlc's change notification to the renderer's 0-100 scale, or
    /// null when libvlc has no answer to give.
    /// </summary>
    /// <remarks>
    /// Two libvlc facts make this necessary, both verified against libvlc 3.0.21:
    /// <list type="number">
    /// <item>
    /// <see cref="LibVLCSharp.Shared.MediaPlayerVolumeChangedEventArgs.Volume"/> is a <b>fraction</b>
    /// (0.0-1.0), not a percentage, even though <c>MediaPlayer.Volume</c> is 0-100. Reading it as a
    /// percentage made 40% arrive as 0.4 and round to <b>0</b> - so every volume change was
    /// immediately overwritten with silence and pushed back to the UI, which is why the slider
    /// snapped to the far left on release.
    /// </item>
    /// <item>
    /// The notification is raised from libvlc's own thread, so it lands after
    /// <c>SetVolumeAsync</c> stored the requested value. Whatever this returns wins.
    /// </item>
    /// <item>
    /// -1 means "no audio output to ask about" - nothing loaded, or a medium with no audio track.
    /// That is unavailable, not silent, so it must not overwrite the requested value either.
    /// </item>
    /// </list>
    /// </remarks>
    public static int? FromNotification(double reported)
    {
        if (reported < 0)
        {
            return null;
        }

        return (int)Math.Round(Math.Clamp(reported, 0, 1) * 100);
    }

    /// <summary>
    /// Converts a volume read back from <c>MediaPlayer.Volume</c> (0-100), or null when it is
    /// unavailable.
    /// </summary>
    /// <remarks>
    /// Only for the property, never for the notification - the two use different scales. libvlc
    /// reports -1 while no audio output exists, which is not silence.
    /// </remarks>
    public static int? FromProperty(int reported)
    {
        if (reported < 0)
        {
            return null;
        }

        return Math.Min(reported, 100);
    }
}
