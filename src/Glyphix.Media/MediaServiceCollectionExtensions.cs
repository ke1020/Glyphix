using Glyphix.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Glyphix.Media;

/// <summary>Media 层组装入口（引擎适配、运行时封装）。</summary>
public static class MediaServiceCollectionExtensions
{
    public static IServiceCollection AddGlyphixMedia(this IServiceCollection services, MediaOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);

        services.AddSingleton(options);
        services.AddSingleton<EngineRegistry>();
        services.AddSingleton<IEngineRegistry>(sp => sp.GetRequiredService<EngineRegistry>());
        services.AddSingleton<IEngineRegistryUpdater>(sp => sp.GetRequiredService<EngineRegistry>());

        return services;
    }
}
