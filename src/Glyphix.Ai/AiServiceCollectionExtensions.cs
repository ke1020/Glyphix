using Glyphix.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Glyphix.Ai;

/// <summary>Ai 层组装入口；由 Glyphix.Desktop 与 Glyphix.Cli 各自调用。</summary>
public static class AiServiceCollectionExtensions
{
    public static IServiceCollection AddGlyphixAi(this IServiceCollection services, AiOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);

        services.AddSingleton(options);
        services.AddSingleton<ICatalogSourceProvider, CatalogSourceProvider>();
        services.AddSingleton<ModelCatalogClient>();
        services.AddSingleton<IModelCatalogClient>(sp => sp.GetRequiredService<ModelCatalogClient>());
        services.AddSingleton<ICatalogStatus>(sp => sp.GetRequiredService<ModelCatalogClient>());
        services.AddSingleton<IDownloadService, DownloadService>();

        return services;
    }
}
