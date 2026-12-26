using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using DaisyView.ViewModels;

namespace DaisyView.Services;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddDaisyViewServices(
        this IServiceCollection services)
    {
        services.TryAddSingleton<SettingsService>();
        services.TryAddSingleton<LoggingService>();
        services.TryAddSingleton<FileSystemService>();
        services.TryAddSingleton<ThumbnailService>();
        services.TryAddSingleton<FitsImageService>();
        services.TryAddSingleton<MainWindowViewModel>();
        return services;
    }
}
