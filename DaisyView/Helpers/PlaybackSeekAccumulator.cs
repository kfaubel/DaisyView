using System;

namespace DaisyView.Helpers;

/// <summary>
/// Tracks rapid consecutive seek commands (e.g., tapping 's' or 'b' multiple times)
/// so each tap accumulates from the latest target position rather than a stale
/// pre-seek media position while asynchronous seeking is in flight.
/// </summary>
public sealed class PlaybackSeekAccumulator
{
    private readonly TimeSpan _accumulationWindow;
    private readonly TimeSpan _catchUpTolerance;
    private TimeSpan? _pendingTarget;
    private DateTime _lastSeekUtc;

    public PlaybackSeekAccumulator(
        TimeSpan? accumulationWindow = null,
        TimeSpan? catchUpTolerance = null)
    {
        _accumulationWindow = accumulationWindow ?? TimeSpan.FromSeconds(1);
        _catchUpTolerance = catchUpTolerance ?? TimeSpan.FromMilliseconds(600);
    }

    public TimeSpan? PendingTarget => _pendingTarget;

    public void Reset()
    {
        _pendingTarget = null;
        _lastSeekUtc = default;
    }

    /// <summary>
    /// Computes the next seek target given the current media position, duration, and delta.
    /// Accumulates onto the pending target if a recent seek is still active (or while paused).
    /// </summary>
    public TimeSpan Accumulate(
        TimeSpan currentMediaPosition,
        TimeSpan duration,
        TimeSpan delta,
        bool isPaused,
        DateTime utcNow)
    {
        if (duration <= TimeSpan.Zero)
        {
            Reset();
            return TimeSpan.Zero;
        }

        var usePending = _pendingTarget.HasValue
            && (isPaused || (utcNow - _lastSeekUtc) <= _accumulationWindow);

        var basePosition = usePending ? _pendingTarget!.Value : currentMediaPosition;
        var rawTarget = basePosition + delta;

        // Clamp slightly before exact EOF to prevent unwanted EOF stalls or accidental unpause.
        var maxTarget = duration > TimeSpan.FromMilliseconds(50)
            ? duration - TimeSpan.FromMilliseconds(50)
            : duration;

        TimeSpan clamped;
        if (rawTarget <= TimeSpan.Zero)
        {
            clamped = TimeSpan.Zero;
        }
        else if (rawTarget >= maxTarget)
        {
            clamped = maxTarget;
        }
        else
        {
            clamped = rawTarget;
        }

        _pendingTarget = clamped;
        _lastSeekUtc = utcNow;
        return clamped;
    }

    /// <summary>
    /// Resolves the position to display on the progress bar, holding the pending seek target
    /// until the underlying media player catches up or the accumulation window expires.
    /// </summary>
    public TimeSpan GetDisplayPosition(TimeSpan actualMediaPosition, bool isPaused, DateTime utcNow)
    {
        if (!_pendingTarget.HasValue)
            return actualMediaPosition;

        if (isPaused)
            return _pendingTarget.Value;

        if (HasCaughtUp(actualMediaPosition) || (utcNow - _lastSeekUtc) > _accumulationWindow)
        {
            _pendingTarget = null;
            return actualMediaPosition;
        }

        return _pendingTarget.Value;
    }

    /// <summary>
    /// Returns true while an asynchronous seek is still settling so loop timers do not
    /// trigger false wrap-arounds from stale pre-seek positions.
    /// </summary>
    public bool IsSeekInFlight(TimeSpan actualMediaPosition, bool isPaused, DateTime utcNow)
    {
        if (!_pendingTarget.HasValue)
            return false;

        if (isPaused)
            return true;

        if (HasCaughtUp(actualMediaPosition) || (utcNow - _lastSeekUtc) > _accumulationWindow)
        {
            _pendingTarget = null;
            return false;
        }

        return true;
    }

    private bool HasCaughtUp(TimeSpan actualMediaPosition)
    {
        if (!_pendingTarget.HasValue)
            return true;

        return Math.Abs((actualMediaPosition - _pendingTarget.Value).TotalSeconds) <= _catchUpTolerance.TotalSeconds;
    }
}
