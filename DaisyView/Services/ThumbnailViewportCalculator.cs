using System;

namespace DaisyView.Services;

public sealed class ThumbnailViewportRange
{
    public ThumbnailViewportRange(int startIndex, int endIndex)
    {
        StartIndex = startIndex;
        EndIndex = endIndex;
    }

    public int StartIndex { get; }
    public int EndIndex { get; }
}

/// <summary>
/// Calculates visible and prefetched thumbnail index ranges from viewport geometry.
/// </summary>
public static class ThumbnailViewportCalculator
{
    public static ThumbnailViewportRange CalculateRange(
        double tileWidth,
        double tileHeight,
        double panelWidth,
        double verticalOffset,
        double viewportHeight,
        int itemCount,
        int prefetchRows)
    {
        if (itemCount <= 0)
            return new ThumbnailViewportRange(0, -1);

        var safeTileWidth = Math.Max(1, tileWidth);
        var safeTileHeight = Math.Max(1, tileHeight);
        var safePanelWidth = Math.Max(safeTileWidth, panelWidth);
        var itemsPerRow = Math.Max(1, (int)(safePanelWidth / safeTileWidth));

        var firstVisibleRow = Math.Max(
            0,
            (int)(Math.Max(0, verticalOffset) / safeTileHeight));
        var visibleRowCount = Math.Max(
            1,
            (int)Math.Ceiling(Math.Max(0, viewportHeight) / safeTileHeight));
        var safePrefetchRows = Math.Max(0, prefetchRows);

        var startIndex = firstVisibleRow * itemsPerRow;
        var endIndex =
            ((firstVisibleRow + visibleRowCount + safePrefetchRows) * itemsPerRow) - 1;

        startIndex = Math.Clamp(startIndex, 0, itemCount - 1);
        endIndex = Math.Clamp(endIndex, startIndex, itemCount - 1);

        return new ThumbnailViewportRange(startIndex, endIndex);
    }
}
