using System;
using DaisyView.Helpers;
using Xunit;

namespace DaisyView.Tests;

public class PlaybackProgressCalculatorTests
{
    [Theory]
    [InlineData(0.0, 10.0, 0.0)]
    [InlineData(2.5, 10.0, 0.25)]
    [InlineData(5.0, 10.0, 0.5)]
    [InlineData(10.0, 10.0, 1.0)]
    [InlineData(-1.0, 10.0, 0.0)]
    [InlineData(12.0, 10.0, 1.0)]
    public void TryCalculateRatio_Seconds_CalculatesAndClamps(double current, double duration, double expected)
    {
        var ok = PlaybackProgressCalculator.TryCalculateRatio(current, duration, out var ratio);

        Assert.True(ok);
        Assert.Equal(expected, ratio, precision: 6);
    }

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(1.0, -5.0)]
    [InlineData(1.0, double.NaN)]
    [InlineData(1.0, double.PositiveInfinity)]
    [InlineData(double.NaN, 10.0)]
    [InlineData(double.NegativeInfinity, 10.0)]
    public void TryCalculateRatio_Seconds_ReturnsFalseForInvalidInputs(double current, double duration)
    {
        var ok = PlaybackProgressCalculator.TryCalculateRatio(current, duration, out var ratio);

        Assert.False(ok);
        Assert.Equal(0.0, ratio);
    }

    [Fact]
    public void TryCalculateRatio_TimeSpan_CalculatesCorrectly()
    {
        var ok = PlaybackProgressCalculator.TryCalculateRatio(
            TimeSpan.FromSeconds(3),
            TimeSpan.FromSeconds(12),
            out var ratio);

        Assert.True(ok);
        Assert.Equal(0.25, ratio, precision: 6);
    }

    [Fact]
    public void TryCalculateRatio_TimeSpan_ReturnsFalseForZeroDuration()
    {
        var ok = PlaybackProgressCalculator.TryCalculateRatio(
            TimeSpan.FromSeconds(1),
            TimeSpan.Zero,
            out var ratio);

        Assert.False(ok);
        Assert.Equal(0.0, ratio);
    }

    [Theory]
    [InlineData(-1, 10, 0.0)]
    [InlineData(0, 10, 0.1)]
    [InlineData(4, 10, 0.5)]
    [InlineData(9, 10, 1.0)]
    [InlineData(15, 10, 1.0)]
    [InlineData(0, 2, 0.5)]
    [InlineData(1, 2, 1.0)]
    public void TryCalculateFrameRatio_MultiFrameGif_CalculatesExpectedRatio(int frameIndex, int frameCount, double expected)
    {
        var ok = PlaybackProgressCalculator.TryCalculateFrameRatio(frameIndex, frameCount, out var ratio);

        Assert.True(ok);
        Assert.Equal(expected, ratio, precision: 6);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 1)]
    [InlineData(0, -3)]
    public void TryCalculateFrameRatio_SingleFrameOrInvalid_ReturnsFalse(int frameIndex, int frameCount)
    {
        var ok = PlaybackProgressCalculator.TryCalculateFrameRatio(frameIndex, frameCount, out var ratio);

        Assert.False(ok);
        Assert.Equal(0.0, ratio);
    }
}
