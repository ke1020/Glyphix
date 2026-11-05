using Glyphix.Ai.PostProcess;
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

        // AI 后处理：默认关闭时由 AiPostProcessor 自己短路（Enabled=false，零网络）；
        // 需要回滚时把下面的实现换成 NullAiPostProcessor 即可。
        services.AddSingleton<IAiChatClient, OpenAiCompatibleClient>();
        services.AddSingleton<IAiPostProcessor, AiPostProcessor>();

        return services;
    }
}
