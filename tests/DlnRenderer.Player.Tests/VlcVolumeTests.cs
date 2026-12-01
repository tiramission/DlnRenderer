using DlnRenderer.Player.Vlc;

namespace DlnRenderer.Player.Tests;

/// <summary>
/// libvlc's change notification and its property use different scales; mixing them silenced the
/// renderer.
/// </summary>
/// <remarks>
/// Verified against libvlc 3.0.21: <c>MediaPlayerVolumeChangedEventArgs.Volume</c> is a 0.0-1.0
/// fraction while <c>MediaPlayer.Volume</c> is 0-100. Treating the notification as a percentage
/// turned 40% into 0.4 and rounded it to <b>0</b>, so every volume change was overwritten with
/// silence and pushed back to the UI - the slider jumped to the far left on release, which users
/// reported as "volume does not work".
/// </remarks>
public class VlcVolumeTests
{
    [Theory]
    [InlineData(0.0, 0)]
    [InlineData(0.01, 1)]
    [InlineData(0.3, 30)]
    [InlineData(0.4, 40)]
    [InlineData(0.5, 50)]
    [InlineData(0.999, 100)]
    [InlineData(1.0, 100)]
    public void Notification_fractions_become_percentages(double reported, int expected)
        => Assert.Equal(expected, VlcVolume.FromNotification(reported));

    [Fact]
    public void Notification_above_one_is_clamped()
        => Assert.Equal(100, VlcVolume.FromNotification(1.5));

    [Theory]
    [InlineData(-1)]
    [InlineData(-2)]
    public void Notification_negative_means_unavailable(double reported)
        => Assert.Null(VlcVolume.FromNotification(reported));

    [Theory]
    [InlineData(0, 0)]
    [InlineData(40, 40)]
    [InlineData(100, 100)]
    [InlineData(150, 100)]
    public void Property_is_already_a_percentage(int reported, int expected)
        => Assert.Equal(expected, VlcVolume.FromProperty(reported));

    [Fact]
    public void Property_negative_means_unavailable()
        => Assert.Null(VlcVolume.FromProperty(-1));

    [Fact]
    public void The_two_scales_are_not_interchangeable()
    {
        // The bug in one assertion: the same wire value means different things depending on where it
        // came from. 0.4 is 40% as a notification, but 0 as a property - and 40 as a property is
        // 40%, not 4000%.
        Assert.Equal(40, VlcVolume.FromNotification(0.4));
        Assert.Equal(40, VlcVolume.FromProperty(40));

        // Feeding a notification value to the property converter is what silenced the renderer.
        Assert.Equal(0, VlcVolume.FromProperty(0));
    }
}
