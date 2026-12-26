using DaisyView.ViewModels;
using Xunit;

namespace DaisyView.Tests;

public class NavigationHistoryTests
{
    [Fact]
    public void Pop_ReturnsLatestEntry()
    {
        var history = new NavigationHistory(100);
        history.Add("C:\\One");
        history.Add("C:\\Two");

        Assert.True(history.TryPop(out var path));
        Assert.Equal("C:\\Two", path);
    }

    [Fact]
    public void Pop_ReturnsFalseWhenEmpty()
    {
        var history = new NavigationHistory(100);

        Assert.False(history.TryPop(out var path));
        Assert.Null(path);
    }

    [Fact]
    public void Add_DropsOldestEntryAtCapacity()
    {
        var history = new NavigationHistory(2);
        history.Add("C:\\One");
        history.Add("C:\\Two");
        history.Add("C:\\Three");

        Assert.True(history.TryPop(out var latest));
        Assert.Equal("C:\\Three", latest);
        Assert.True(history.TryPop(out var older));
        Assert.Equal("C:\\Two", older);
    }
}
