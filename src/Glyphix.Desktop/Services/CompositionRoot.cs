using System.Diagnostics;
using Glyphix.Ai;
using Glyphix.Ai.PostProcess;
using Glyphix.Core;
using Glyphix.Core.Contracts;
using Glyphix.Desktop.Services.Feedback;
using Glyphix.Desktop.Services.Localization;
using Glyphix.Desktop.Services.Logging;
using Glyphix.Desktop.Services.Platform;
using Glyphix.Desktop.ViewModels;
using Glyphix.Media;
using Glyphix.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;

namespace Glyphix.Desktop.Services;

/// <summary>
/// 组合根（设计文档 §17.10）：唯一构造对象图与平台分支的地方，ViewModel 通过构造函数注入依赖。
/// </summary>
public static class CompositionRoot
{
    public static ServiceProvider Build()
    {
        var paths = AppPaths.Create();
        var loggerFactory = AppLogger.CreateLoggerFactory();

        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(loggerFactory);
        services.AddLogging();

        services.AddSingleton<IAppPaths>(paths);
        services.AddGlyphixCore();
        services.AddGlyphixPlatform();

        // 全局配置在构建时按版本嵌入程序集（cn → appconfig.cn.json，intl → appconfig.intl.json）：
        // 部署方指定外部链接等只读设置，与用户级 settings.json 分离，运行期不可改。
        var appConfigStore = JsonAppConfigStore.FromEmbeddedResource(
            loggerFactory.CreateLogger<JsonAppConfigStore>());
        services.AddSingleton<IAppConfigStore>(appConfigStore);

        var settingsStore = new JsonSettingsStore(paths, loggerFactory.CreateLogger<JsonSettingsStore>());
        services.AddSingleton<ISettingsStore>(settingsStore);

        // 设置里的调试模式在启动早期生效：此后所有 Debug 日志才不会被级别开关丢掉。
        AppLogger.SetDebugMode(settingsStore.Current.DebugMode);

        services.AddSingleton<IProxyEndpointProvider, PlatformProxyEndpointProvider>();
        // AI 后处理的密钥来源：Key 走 ISecretStore，不落配置文件（设计 §10.2）。
        services.AddSingleton<IAiApiKeyProvider, SecretStoreAiApiKeyProvider>();
        // GitHub 加速前缀：来自 appconfig（国内版默认开启，国际版关闭）；开关关闭或地址非法时为 null。
        var githubProxyPrefix = appConfigStore.Current.Downloads.ResolveGithubProxyPrefix();
        services.AddGlyphixAi(new AiOptions
        {
            CacheDirectory = Path.Combine(paths.CacheDirectory, "catalog"),
            RuntimeIdentifier = PlatformRuntime.RuntimeIdentifier,
            CatalogSourceOverride = settingsStore.Current.CatalogSource,
            // 国际版：清单里的 hf-mirror.com 地址在解析后统一剔除。
            StripMirrorSources = AppEdition.StripMirrorSources,
            GithubProxyPrefix = githubProxyPrefix
        });

        if (githubProxyPrefix is { Length: > 0 } prefix)
        {
            Log.Information("GitHub 资源下载走加速前缀：{Prefix}", prefix);
        }

        // 部署方关闭校对（appconfig features.enableAi）：换成空实现，全链路零网络。
        // 后注册覆盖 AddGlyphixAi 的默认实现（单服务解析取最后一次注册）。
        if (!appConfigStore.Current.Features.EnableAi)
        {
            services.AddSingleton<IAiPostProcessor, NullAiPostProcessor>();
        }

        services.AddGlyphixMedia(new MediaOptions
        {
            // Q-05 未闭环：仅 Debug 构建允许演示结果，Release 对非文本文件返回可行动失败。
            EnableDemoEngine = DemoEngineEnabled,
            // PP-OCR 等本地运行时从这里解析已安装的模型（{engineId}/{modelId}/{version}/）。
            ModelDirectory = paths.ModelDirectory,
            // llama.cpp 等后端子进程从引擎中心安装到这里（{tools}/llama.cpp/{rid}/）。
            RuntimeDirectory = Path.Combine(paths.DataDirectory, "tools")
        });

        AddInfrastructure(services);
        AddViewModels(services);

        Log.Information("组合根初始化完成：{Rid}，数据目录 {Data}", PlatformRuntime.RuntimeIdentifier, paths.DataDirectory);
        return services.BuildServiceProvider();
    }

    private static bool DemoEngineEnabled
    {
        get
        {
#if DEBUG
            return true;
#else
            return false;
#endif
        }
    }

    private static void AddInfrastructure(IServiceCollection services)
    {
        services.AddSingleton<ILocalizer, JsonLocalizer>();
        services.AddSingleton<IUiDispatcher, AvaloniaUiDispatcher>();
        services.AddSingleton<IAppWindowAccessor, AppWindowAccessor>();
        services.AddSingleton<IDialogService, DialogService>();
        services.AddSingleton<IClipboardService, ClipboardService>();
        services.AddSingleton<IToastService, ToastService>();
        services.AddSingleton<ITaskLogService, TaskLogService>();
        // 更新检查：读构建期配置的 update.json，请求复用设置里的手动代理。
        services.AddSingleton<IUpdateService, HttpUpdateService>();
        services.AddSingleton<IResultStore, ResultStore>();
        services.AddSingleton<IBatchRunner, BatchRunner>();
        services.AddSingleton<IModelInstallService, ModelInstallService>();
        services.AddSingleton<IRuntimeInstallService, RuntimeInstallService>();
        services.AddSingleton<IModelPackageService, ModelPackageService>();
        services.AddSingleton<IExportService, ExportService>();
        services.AddSingleton<NavigationService>();
        services.AddSingleton<INavigationService>(sp => sp.GetRequiredService<NavigationService>());
        services.AddSingleton<IResultWindowService, ResultWindowService>();
        services.AddSingleton<ThemeManager>();
        services.AddSingleton<ITrayService, TrayService>();
        services.AddSingleton<AppBootstrap>();
    }

    private static void AddViewModels(IServiceCollection services)
    {
        services.AddSingleton<EngineCenterViewModel>();
        services.AddSingleton<BatchViewModel>();
        services.AddSingleton<ResultPreviewViewModel>();
        services.AddSingleton<AiModelsViewModel>();
        services.AddSingleton<TaskLogViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<AboutViewModel>();
        services.AddSingleton<MainViewModel>();
    }
}
