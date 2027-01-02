using System;
using DaisyView.Helpers;
using Xunit;

namespace DaisyView.Tests;

public class PlaybackSeekAccumulatorTests
{
    [Fact]
    public void Accumulate_RapidForwardTaps_AccumulatesBeyond10SecondsDespiteStaleMediaPosition()
    {
        var accumulator = new PlaybackSeekAccumulator();
        var duration = TimeSpan.FromSeconds(120);
        var stalePosition = TimeSpan.FromSeconds(5);
        var t0 = new DateTime(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        var target1 = accumulator.Accumulate(stalePosition, duration, TimeSpan.FromSeconds(10), isPaused: false, t0);
        var target2 = accumulator.Accumulate(stalePosition, duration, TimeSpan.FromSeconds(10), isPaused: false, t0.AddMilliseconds(150));
        var target3 = accumulator.Accumulate(stalePosition, duration, TimeSpan.FromSeconds(10), isPaused: false, t0.AddMilliseconds(300));

        Assert.Equal(TimeSpan.FromSeconds(15), target1);
        Assert.Equal(TimeSpan.FromSeconds(25), target2);
        Assert.Equal(TimeSpan.FromSeconds(35), target3);
    }

    [Fact]
    public void Accumulate_RapidBackwardTaps_AccumulatesAndClampsAtZero()
    {
        var accumulator = new PlaybackSeekAccumulator();
        var duration = TimeSpan.FromSeconds(120);
        var stalePosition = TimeSpan.FromSeconds(22);
        var t0 = new DateTime(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        var target1 = accumulator.Accumulate(stalePosition, duration, TimeSpan.FromSeconds(-10), isPaused: false, t0);
        var target2 = accumulator.Accumulate(stalePosition, duration, TimeSpan.FromSeconds(-10), isPaused: false, t0.AddMilliseconds(120));
        var target3 = accumulator.Accumulate(stalePosition, duration, TimeSpan.FromSeconds(-10), isPaused: false, t0.AddMilliseconds(240));

        Assert.Equal(TimeSpan.FromSeconds(12), target1);
        Assert.Equal(TimeSpan.FromSeconds(2), target2);
        Assert.Equal(TimeSpan.Zero, target3);
    }

    [Fact]
    public void Accumulate_ForwardPastEnd_ClampsNearDuration()
    {
        var accumulator = new PlaybackSeekAccumulator();
        var duration = TimeSpan.FromSeconds(25);
        var t0 = new DateTime(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        var target = accumulator.Accumulate(TimeSpan.FromSeconds(20), duration, TimeSpan.FromSeconds(10), isPaused: false, t0);

        Assert.Equal(TimeSpan.FromMilliseconds(24_950), target);
    }

    [Fact]
    public void Accumulate_WhilePaused_AccumulatesEvenAfterWindowElapses()
    {
        var accumulator = new PlaybackSeekAccumulator(accumulationWindow: TimeSpan.FromSeconds(1));
        var duration = TimeSpan.FromSeconds(120);
        var stalePosition = TimeSpan.FromSeconds(10);
        var t0 = new DateTime(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        var target1 = accumulator.Accumulate(stalePosition, duration, TimeSpan.FromSeconds(10), isPaused: true, t0);
        var target2 = accumulator.Accumulate(stalePosition, duration, TimeSpan.FromSeconds(10), isPaused: true, t0.AddSeconds(5));

        Assert.Equal(TimeSpan.FromSeconds(20), target1);
        Assert.Equal(TimeSpan.FromSeconds(30), target2);
    }

    [Fact]
    public void GetDisplayPosition_HoldsPendingTargetUntilMediaCatchesUp()
    {
        var accumulator = new PlaybackSeekAccumulator();
        var duration = TimeSpan.FromSeconds(120);
        var t0 = new DateTime(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        accumulator.Accumulate(TimeSpan.FromSeconds(5), duration, TimeSpan.FromSeconds(10), isPaused: false, t0);

        // Stale pre-seek position should not overwrite displayed progress
        Assert.Equal(
            TimeSpan.FromSeconds(15),
            accumulator.GetDisplayPosition(TimeSpan.FromSeconds(5.1), isPaused: false, t0.AddMilliseconds(100)));
        Assert.True(accumulator.IsSeekInFlight(TimeSpan.FromSeconds(5.1), isPaused: false, t0.AddMilliseconds(100)));

        // Once media catches up near 15s, live position is used again
        Assert.Equal(
            TimeSpan.FromSeconds(15.2),
            accumulator.GetDisplayPosition(TimeSpan.FromSeconds(15.2), isPaused: false, t0.AddMilliseconds(250)));
        Assert.False(accumulator.IsSeekInFlight(TimeSpan.FromSeconds(15.2), isPaused: false, t0.AddMilliseconds(250)));
    }

    [Fact]
    public void Reset_ClearsPendingTarget()
    {
        var accumulator = new PlaybackSeekAccumulator();
        var t0 = new DateTime(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        accumulator.Accumulate(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(10), isPaused: false, t0);
        Assert.NotNull(accumulator.PendingTarget);

        accumulator.Reset();
        Assert.Null(accumulator.PendingTarget);
    }
}
