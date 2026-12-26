using DaisyView.Services;
using Xunit;

namespace DaisyView.Tests;

public class ThumbnailViewportCalculatorTests
{
    [Fact]
    public void CalculateRange_ReturnsVisibleAndPrefetchRows()
    {
        var range = ThumbnailViewportCalculator.CalculateRange(
            tileWidth: 316,
            tileHeight: 194,
            panelWidth: 632,
            verticalOffset: 194,
            viewportHeight: 582,
            itemCount: 30,
            prefetchRows: 2);

        Assert.Equal(2, range.StartIndex);
        Assert.Equal(11, range.EndIndex);
    }

    [Fact]
    public void CalculateRange_ClampsToItemCount()
    {
        var range = ThumbnailViewportCalculator.CalculateRange(
            tileWidth: 316,
            tileHeight: 194,
            panelWidth: 632,
            verticalOffset: 194,
            viewportHeight: 582,
            itemCount: 5,
            prefetchRows: 2);

        Assert.Equal(2, range.StartIndex);
        Assert.Equal(4, range.EndIndex);
    }

    [Fact]
    public void CalculateRange_UsesOneColumnWhenPanelIsNarrow()
    {
        var range = ThumbnailViewportCalculator.CalculateRange(
            tileWidth: 316,
            tileHeight: 194,
            panelWidth: 100,
            verticalOffset: 0,
            viewportHeight: 194,
            itemCount: 10,
            prefetchRows: 2);

        Assert.Equal(0, range.StartIndex);
        Assert.Equal(2, range.EndIndex);
    }
}
