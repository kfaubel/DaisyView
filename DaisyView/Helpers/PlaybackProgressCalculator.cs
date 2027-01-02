using System;

namespace DaisyView.Helpers;

/// <summary>
/// Pure helper methods for calculating normalized [0.0, 1.0] playback progress
/// for animated media (videos and multi-frame GIFs).
/// </summary>
public static class PlaybackProgressCalculator
{
    /// <summary>
    /// Attempts to calculate normalized progress in [0.0, 1.0] from position and duration.
    /// Returns false when duration is not positive.
    /// </summary>
    public static bool TryCalculateRatio(TimeSpan position, TimeSpan duration, out double ratio)
    {
        if (duration <= TimeSpan.Zero)
        {
            ratio = 0.0;
            return false;
        }

        return TryCalculateRatio(position.TotalSeconds, duration.TotalSeconds, out ratio);
    }

    /// <summary>
    /// Attempts to calculate normalized progress in [0.0, 1.0] from elapsed and total seconds.
    /// Returns false when duration is not finite or not positive, or position is not finite.
    /// </summary>
    public static bool TryCalculateRatio(double currentSeconds, double durationSeconds, out double ratio)
    {
        if (!double.IsFinite(durationSeconds) || durationSeconds <= 0.0 || !double.IsFinite(currentSeconds))
        {
            ratio = 0.0;
            return false;
        }

        ratio = Math.Clamp(currentSeconds / durationSeconds, 0.0, 1.0);
        return true;
    }

    /// <summary>
    /// Attempts to calculate normalized progress in [0.0, 1.0] from a 0-based frame index and frame count.
    /// Returns false for non-animated (single-frame or invalid) sequences where frameCount &lt;= 1.
    /// </summary>
    public static bool TryCalculateFrameRatio(int currentFrameIndex, int frameCount, out double ratio)
    {
        if (frameCount <= 1)
        {
            ratio = 0.0;
            return false;
        }

        if (currentFrameIndex < 0)
        {
            ratio = 0.0;
            return true;
        }

        ratio = Math.Clamp((currentFrameIndex + 1.0) / frameCount, 0.0, 1.0);
        return true;
    }
}
