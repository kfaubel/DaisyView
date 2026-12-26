using DaisyView.ViewModels;
using Xunit;

namespace DaisyView.Tests;

public class NavigationRequestCoordinatorTests
{
    [Fact]
    public void BeginRequest_MakesOlderRequestStale()
    {
        var coordinator = new NavigationRequestCoordinator();

        var first = coordinator.BeginRequest();
        var second = coordinator.BeginRequest();

        Assert.False(coordinator.IsCurrent(first));
        Assert.True(coordinator.IsCurrent(second));
    }

    [Fact]
    public void CancelCurrent_MakesActiveRequestStale()
    {
        var coordinator = new NavigationRequestCoordinator();
        var request = coordinator.BeginRequest();

        coordinator.CancelCurrent();

        Assert.True(request.CancellationToken.IsCancellationRequested);
        Assert.False(coordinator.IsCurrent(request));
    }

    [Fact]
    public void IsCurrent_ReturnsFalseAfterCoordinatorIsDisposed()
    {
        var coordinator = new NavigationRequestCoordinator();
        var request = coordinator.BeginRequest();

        coordinator.Dispose();

        Assert.True(request.CancellationToken.IsCancellationRequested);
        Assert.False(coordinator.IsCurrent(request));
    }
}
