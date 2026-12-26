using DaisyView.Services;
using Xunit;

namespace DaisyView.Tests;

public class RandomOrderReloadTests
{
    [Fact]
    public void GetNormalReloadPath_PrefersCurrentFolderView()
    {
        var result = RandomOrderService.GetNormalReloadPath(
            @"C:\Virtual",
            @"C:\Target");

        Assert.Equal(@"C:\Virtual", result);
    }

    [Fact]
    public void GetNormalReloadPath_FallsBackToActiveFolder()
    {
        var result = RandomOrderService.GetNormalReloadPath(
            null,
            @"C:\Target");

        Assert.Equal(@"C:\Target", result);
    }
}
