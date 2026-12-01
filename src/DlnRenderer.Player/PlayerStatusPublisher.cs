using System.Diagnostics;
using DlnRenderer.Core.Models;
using DlnRenderer.Core.State;

namespace DlnRenderer.Player;

/// <summary>
/// The publish pipeline shared by every playback engine: rate-limit, apply the domain transition,
/// build the status, drop it if nothing changed, raise it.
/// </summary>
/// <remarks>
/// Both adapters had this as a private method, about eighty per cent identical, and the part that
/// differed was only how a native snapshot becomes a <see cref="PlaybackState"/>. That meant the
/// rules every engine has to obey - the throttle, the de-duplication, and the recovery transition -
/// lived twice, were tested nowhere, and could drift: an engine-specific fix to one of them left the
/// other behaving differently, which is how the two kernels came to disagree about volume.
/// <para>
/// The engine supplies two functions and this class owns everything else:
/// <list type="number">
/// <item><c>resolveDesired</c> reads the engine's own state and says what the transition should be.</item>
/// <item><c>buildStatus</c> reads the engine's own state and produces the published status. It is
/// only called once the throttle has admitted the sample, so an engine that mirrors native state
/// field by field does not pay for it on every event.</item>
/// </list>
/// </para>
/// <para>
/// Not thread safe beyond the guards it owns. The caller serialises access, because every engine
/// calls this from its own event thread and nowhere else.
/// </para>
/// </remarks>
internal sealed class PlayerStatusPublisher
{
    private readonly PlaybackStateMachine _stateMachine = new();
    private readonly PositionThrottle _throttle;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Lock _publishGate = new();

    private PlaybackStatus _lastPublished = PlaybackStatus.Empty;

    public PlayerStatusPublisher(TimeSpan positionUpdateInterval)
        => _throttle = new PositionThrottle(positionUpdateInterval);

    /// <summary>The authoritative transport state.</summary>
    public PlaybackState State => _stateMachine.Current;

    /// <summary>Raised with each status that survives throttling and de-duplication.</summary>
    public event EventHandler<PlaybackStatus>? StatusChanged;

    /// <summary>
    /// Applies a state without publishing a status.
    /// </summary>
    /// <remarks>
    /// For the load path, which announces <see cref="PlaybackState.Transitioning"/> before the engine
    /// has been told to open anything: there is no new status to report yet, but the machine must not
    /// still claim the previous medium's state when the engine starts emitting events.
    /// </remarks>
    public void TransitionTo(PlaybackState desired) => _stateMachine.TryTransitionTo(desired);

    /// <summary>
    /// Runs one publish cycle.
    /// </summary>
    /// <param name="urgent">
    /// Bypasses the throttle and resets it, so the next ordinary sample is published too. Used for
    /// state edges, which a UI must see immediately.
    /// </param>
    /// <param name="force">
    /// Skips de-duplication. Needed where subscribers must observe an edge even though every field is
    /// unchanged - replaying the same medium produces a status identical to the previous one, and
    /// dropping it would hide the transition.
    /// </param>
    /// <param name="resolveDesired">Reads engine state and returns the state it should be in.</param>
    /// <param name="buildStatus">Reads engine state and returns the status to publish.</param>
    /// <param name="allowRecovery">
    /// Whether the Stopped-to-playing recovery below may run. False while the engine reports an
    /// error: a stopped machine and a playing engine are consistent there, and forcing the machine
    /// forward would hide the failure the user needs to see.
    /// </param>
    /// <param name="onRejectedTransition">
    /// Receives a description when a transition was refused. A refusal is not an error: engines
    /// report states that the domain rules correctly reject, and the previous state is kept.
    /// </param>
    public void Publish(
        bool urgent,
        bool force,
        Func<PlaybackState> resolveDesired,
        Func<PlaybackStatus> buildStatus,
        bool allowRecovery = true,
        Action<string>? onRejectedTransition = null)
    {
        ArgumentNullException.ThrowIfNull(resolveDesired);
        ArgumentNullException.ThrowIfNull(buildStatus);

        if (urgent)
        {
            _throttle.Reset();
        }
        else if (!_throttle.ShouldPublish(_clock.Elapsed))
        {
            return;
        }

        ApplyTransition(resolveDesired(), allowRecovery, onRejectedTransition);

        var status = buildStatus();

        lock (_publishGate)
        {
            if (!force && status == _lastPublished)
            {
                return;
            }

            _lastPublished = status;
        }

        StatusChanged?.Invoke(this, status);
    }

    /// <summary>
    /// Moves to <paramref name="desired"/>, allowing one specific recovery.
    /// </summary>
    /// <remarks>
    /// Never bypasses the domain rules: an impossible jump (Error to Playing, say) is refused and the
    /// previous state kept. The single exception is recovery - an engine reporting real playback
    /// while the machine sits in Stopped. That happens when a Stop lands between "open this file" and
    /// the events describing it, leaving Stopped recorded for a medium that then plays; refusing it
    /// would leave the renderer claiming Stopped with video on screen. Routing through
    /// Transitioning once keeps the transition table authoritative instead of adding a special case
    /// to it.
    /// </remarks>
    private void ApplyTransition(PlaybackState desired, bool allowRecovery, Action<string>? onRejectedTransition)
    {
        if (_stateMachine.TryTransitionTo(desired))
        {
            return;
        }

        if (allowRecovery
            && desired is PlaybackState.Buffering or PlaybackState.Playing
            && _stateMachine.Current == PlaybackState.Stopped)
        {
            _stateMachine.TryTransitionTo(PlaybackState.Transitioning);
            if (_stateMachine.TryTransitionTo(desired))
            {
                return;
            }
        }

        onRejectedTransition?.Invoke($"rejected transport transition to {desired}");
    }
}
