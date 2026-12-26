using DaisyView.Services;
using DaisyView.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DaisyView.Tests;

public class DependencyInjectionTests
{
    [Fact]
    public void AddDaisyViewServices_RegistersCoreServicesAsSingletons()
    {
        var services = new ServiceCollection();
        services.AddDaisyViewServices();
        using var provider = services.BuildServiceProvider();

        var firstSettings = provider.GetRequiredService<SettingsService>();
        var secondSettings = provider.GetRequiredService<SettingsService>();

        Assert.Same(firstSettings, secondSettings);
        Assert.NotNull(provider.GetRequiredService<LoggingService>());
        Assert.NotNull(provider.GetRequiredService<FileSystemService>());
        Assert.NotNull(provider.GetRequiredService<ThumbnailService>());
        Assert.NotNull(provider.GetRequiredService<FitsImageService>());
    }

    [Fact]
    public void AddDaisyViewServices_RegistersMainWindowViewModel()
    {
        var services = new ServiceCollection();
        services.AddDaisyViewServices();
        using var provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<MainWindowViewModel>());
    }
}
