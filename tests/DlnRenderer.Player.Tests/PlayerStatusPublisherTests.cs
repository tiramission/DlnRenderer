using DlnRenderer.Core.Models;
using DlnRenderer.Player;

namespace DlnRenderer.Player.Tests;

/// <summary>
/// The publish pipeline every engine shares: throttle, transition, de-duplicate, raise.
/// </summary>
/// <remarks>
/// These rules used to live privately inside each adapter, so they were tested nowhere. That is how
/// the two kernels came to disagree: a fix applied to the mpv copy of the de-duplication or the
/// transition recovery left the libvlc copy behaving as before.
/// </remarks>
public class PlayerStatusPublisherTests
{
    /// <summary>An interval long enough that no timer-dependent test can flake.</summary>
    private static readonly TimeSpan LongInterval = TimeSpan.FromHours(1);

    private static PlaybackStatus Status(
        PlaybackState state = PlaybackState.Playing,
        double positionSeconds = 0)
        => new()
        {
            State = state,
            Position = TimeSpan.FromSeconds(positionSeconds),
        };

    [Fact]
    public void The_first_sample_is_always_published()
    {
        var publisher = new PlayerStatusPublisher(LongInterval);
        var published = new List<PlaybackStatus>();
        publisher.StatusChanged += (_, status) => published.Add(status);

        publisher.Publish(urgent: false, force: false, () => PlaybackState.Playing, () => Status());

        Assert.Single(published);
    }

    [Fact]
    public void An_identical_status_is_not_published_twice()
    {
        var publisher = new PlayerStatusPublisher(TimeSpan.Zero);
        var published = new List<PlaybackStatus>();
        publisher.StatusChanged += (_, status) => published.Add(status);

        var status = Status();
        publisher.Publish(true, false, () => PlaybackState.Playing, () => status);
        publisher.Publish(true, false, () => PlaybackState.Playing, () => status);

        Assert.Single(published);
    }

    [Fact]
    public void Force_publishes_an_identical_status()
    {
        // Replaying the same medium produces a status equal to the previous one; the Transitioning
        // edge is the only thing that tells a subscriber the load started, so it must get through.
        var publisher = new PlayerStatusPublisher(LongInterval);
        var published = new List<PlaybackStatus>();
        publisher.StatusChanged += (_, status) => published.Add(status);

        var status = Status();
        publisher.Publish(true, force: false, () => PlaybackState.Playing, () => status);
        publisher.Publish(true, force: true, () => PlaybackState.Playing, () => status);

        Assert.Equal(2, published.Count);
    }

    [Fact]
    public void A_different_status_is_published()
    {
        var publisher = new PlayerStatusPublisher(LongInterval);
        var published = new List<PlaybackStatus>();
        publisher.StatusChanged += (_, status) => published.Add(status);

        publisher.Publish(true, false, () => PlaybackState.Playing, () => Status(positionSeconds: 1));
        publisher.Publish(true, false, () => PlaybackState.Playing, () => Status(positionSeconds: 2));

        Assert.Equal(2, published.Count);
    }

    [Fact]
    public void The_state_follows_the_resolved_state()
    {
        var publisher = new PlayerStatusPublisher(LongInterval);

        publisher.Publish(true, true, () => PlaybackState.Playing, () => Status());

        Assert.Equal(PlaybackState.Playing, publisher.State);
    }

    [Fact]
    public void TransitionTo_moves_the_state_without_publishing()
    {
        var publisher = new PlayerStatusPublisher(LongInterval);
        var published = new List<PlaybackStatus>();
        publisher.StatusChanged += (_, status) => published.Add(status);

        publisher.TransitionTo(PlaybackState.Transitioning);

        Assert.Equal(PlaybackState.Transitioning, publisher.State);
        Assert.Empty(published);
    }

    [Fact]
    public void An_impossible_transition_is_refused_and_the_state_kept()
    {
        // Error -> Playing is not a legal edge. The status is still published (it describes the
        // engine), but the domain state must not follow it.
        var publisher = new PlayerStatusPublisher(LongInterval);
        publisher.Publish(true, true, () => PlaybackState.Error, () => Status(PlaybackState.Error));

        publisher.Publish(true, true, () => PlaybackState.Playing, () => Status(PlaybackState.Playing));

        Assert.Equal(PlaybackState.Error, publisher.State);
    }

    [Fact]
    public void A_refused_transition_is_reported()
    {
        var publisher = new PlayerStatusPublisher(LongInterval);
        publisher.Publish(true, true, () => PlaybackState.Error, () => Status(PlaybackState.Error));

        var reported = new List<string>();
        publisher.Publish(
            true, true, () => PlaybackState.Playing, () => Status(PlaybackState.Playing),
            allowRecovery: false,
            onRejectedTransition: reported.Add);

        Assert.Single(reported);
        Assert.Contains("Playing", reported[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Playing_from_stopped_recovers_through_transitioning()
    {
        // A Stop that lands between "open this file" and its events leaves the machine Stopped for a
        // medium that then really plays. Refusing would leave the renderer claiming Stopped with
        // video on screen.
        var publisher = new PlayerStatusPublisher(LongInterval);
        Assert.Equal(PlaybackState.Stopped, publisher.State);

        publisher.Publish(true, true, () => PlaybackState.Playing, () => Status());

        Assert.Equal(PlaybackState.Playing, publisher.State);
    }

    [Fact]
    public void Buffering_from_stopped_recovers_the_same_way()
    {
        var publisher = new PlayerStatusPublisher(LongInterval);

        publisher.Publish(true, true, () => PlaybackState.Buffering, () => Status(PlaybackState.Buffering));

        Assert.Equal(PlaybackState.Buffering, publisher.State);
    }

    [Fact]
    public void Recovery_is_refused_while_the_engine_reports_an_error()
    {
        // An engine in error is consistent with a stopped machine; forcing the state forward would
        // hide the failure the user needs to see.
        var publisher = new PlayerStatusPublisher(LongInterval);

        publisher.Publish(
            true, true, () => PlaybackState.Playing, () => Status(),
            allowRecovery: false);

        Assert.Equal(PlaybackState.Stopped, publisher.State);
    }

    [Fact]
    public void A_throttled_sample_builds_no_status()
    {
        // The point of gating before building: an adapter that mirrors native state field by field
        // should not pay for that on every event libvlc raises.
        var publisher = new PlayerStatusPublisher(LongInterval);
        var builds = 0;

        // The first sample passes because the throttle has never published. The second is refused
        // because the interval has not elapsed.
        publisher.Publish(false, true, () => PlaybackState.Playing, () => { builds++; return Status(); });
        publisher.Publish(false, true, () => PlaybackState.Playing, () => { builds++; return Status(); });

        Assert.Equal(1, builds);
    }

    [Fact]
    public void An_urgent_sample_validates_the_next_ordinary_one()
    {
        // Reset() clears the throttle's last-published mark, so the sample after an urgent publish
        // is admitted too. The adapters rely on this: a state edge must not swallow the position
        // update that follows it.
        var publisher = new PlayerStatusPublisher(LongInterval);
        var published = 0;
        publisher.StatusChanged += (_, _) => published++;

        publisher.Publish(false, true, () => PlaybackState.Playing, () => Status(positionSeconds: 1));
        publisher.Publish(true, true, () => PlaybackState.Playing, () => Status(positionSeconds: 2));
        publisher.Publish(false, true, () => PlaybackState.Playing, () => Status(positionSeconds: 3));

        Assert.Equal(3, published);
    }

    [Fact]
    public void Arguments_are_required()
    {
        var publisher = new PlayerStatusPublisher(LongInterval);

        Assert.Throws<ArgumentNullException>(
            () => publisher.Publish(true, true, null!, () => Status()));
        Assert.Throws<ArgumentNullException>(
            () => publisher.Publish(true, true, () => PlaybackState.Playing, null!));
    }
}
