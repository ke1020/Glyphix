using Glyphix.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Glyphix.Core;

/// <summary>Core 层组装入口（规范 §3：每个非 App 程序集提供 AddXxx）。</summary>
public static class CoreServiceCollectionExtensions
{
    public static IServiceCollection AddGlyphixCore(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<IParameterMergeService, ParameterMergeService>();
        return services;
    }
}
