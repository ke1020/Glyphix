using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.Input;
using Glyphix.Core.Configuration;
using Glyphix.Core.Contracts;
using Glyphix.Desktop.Services;
using Glyphix.Desktop.Services.Feedback;
using Glyphix.Desktop.Services.Localization;
using Microsoft.Extensions.Logging;

namespace Glyphix.Desktop.ViewModels;

/// <summary>
/// 关于页：应用许可、随包第三方组件、模型许可（设计文档 §17.6）。
/// 第三方清单在代码里维护（与 THIRD-PARTY-NOTICES.md 第 1 节对应），
/// 模型许可来自 catalog 的 <c>license</c> / <c>licenseUrl</c>。
/// </summary>
public sealed class AboutViewModel : ViewModelBase
{
    private readonly IEngineRegistry _registry;
    private readonly IAppConfigStore _appConfig;
    private readonly IShellService _shell;
    private readonly IToastService _toast;
    private readonly ILogger<AboutViewModel> _logger;

    public AboutViewModel(
        IEngineRegistry registry,
        IAppConfigStore appConfig,
        IShellService shell,
        IToastService toast,
        ILocalizer localizer,
        ILogger<AboutViewModel> logger)
        : base(localizer)
    {
        _registry = registry;
        _appConfig = appConfig;
        _shell = shell;
        _toast = toast;
        _logger = logger;

        OpenUrlCommand = new AsyncRelayCommand<string?>(OpenUrlAsync);
        OpenLicensesCommand = new AsyncRelayCommand(OpenLicensesAsync);

        Components = [];
        Models = [];
        ResourceLinks = [];
        DonateLinks = [];
        DonateImageLinks = [];
        RefreshRows();
    }

    public string Title => L("About.Title");

    public string Description => L("About.Description");

    public string AppName => L("App.Name");

    public string AppVersionLabel => L("About.VersionLabel");

    public string AppVersionText => AppInfo.Version;

    public string AppLicenseLabel => L("About.AppLicenseLabel");

    public string AppLicense => L("About.AppLicense");

    public string CopyrightLabel => L("About.CopyrightLabel");

    /// <summary>版权行带年份：避免文案里的年份过一年就过期。</summary>
    public string Copyright => F("About.Copyright", DateTimeOffset.Now.Year);

    public string ComponentsTitle => L("About.Components.Title");

    public string ComponentsHint => L("About.Components.Hint");

    public string ModelsTitle => L("About.Models.Title");

    public string ModelsHint => L("About.Models.Hint");

    public string ModelsEmpty => L("About.Models.Empty");

    public string OpenLicensesLabel => L("About.OpenLicenses");

    public string WebsiteLabel => L("About.Website");

    public string GithubLabel => L("About.Github");

    /// <summary>官方网站（国内版 / 国际版各写各的地址）；未配置时为 null，图标不显示。</summary>
    public string? WebsiteUrl => AppLinks.ParseUrl(_appConfig.Current.Links.OfficialWebsite)?.AbsoluteUri;

    public bool HasWebsite => WebsiteUrl is not null;

    /// <summary>源码仓库（GitHub 图标）；未配置时为 null，图标不显示。</summary>
    public string? GithubUrl => AppLinks.ParseUrl(_appConfig.Current.Links.Github)?.AbsoluteUri;

    public bool HasGithub => GithubUrl is not null;

    public string ResourceLinksTitle => L("About.Links.Title");

    public string DonateTitle => L("About.Donate.Title");

    public string DonateHint => L("About.Donate.Hint");

    /// <summary>赞赏渠道标注（品牌色在 XAML 里固定：微信 #07C160、支付宝 #1677FF）。</summary>
    public string WeChatDonateLabel => L("About.Donate.WeChat");

    public string AlipayDonateLabel => L("About.Donate.Alipay");

    public bool HasModels => Models.Count > 0;

    /// <summary>资源链接（使用文档 / 视频教程 / 开发教程）：来自 appconfig.json，未配置的项不显示。</summary>
    public ObservableCollection<ResourceLinkRow> ResourceLinks { get; }

    /// <summary>项全未配置时整块隐藏。</summary>
    public bool HasResourceLinks => ResourceLinks.Count > 0;

    /// <summary>赞赏文本链接（捐助项目；没有品牌按钮图时 Ko-fi / Buy Me a Coffee 也走这里）：配置了才入列。</summary>
    public ObservableCollection<ResourceLinkRow> DonateLinks { get; }

    public bool HasDonateLinks => DonateLinks.Count > 0;

    /// <summary>国际版品牌按钮图（Ko-fi / Buy Me a Coffee）：图片与地址都就绪才入列。</summary>
    public ObservableCollection<DonateImageLink> DonateImageLinks { get; }

    public bool HasDonateImageLinks => DonateImageLinks.Count > 0;

    /// <summary>国内版赞赏码：只在 cn 构建里嵌入，国际版为 null（加载不到即不显示）。</summary>
    public Bitmap? WxPayQr => LazyWxPayQr.Value;

    public Bitmap? AlipayQr => LazyAlipayQr.Value;

    public bool HasWxPayQr => LazyWxPayQr.Value is not null;

    public bool HasAlipayQr => LazyAlipayQr.Value is not null;

    public bool HasDonateQr => HasWxPayQr || HasAlipayQr;

    /// <summary>赞赏码、品牌按钮图与赞赏链接都为空的版本（如未配置赞助地址的国际版）整块隐藏。</summary>
    public bool HasDonateSection => HasDonateQr || HasDonateImageLinks || HasDonateLinks;

    /// <summary>随包托管组件：与 THIRD-PARTY-NOTICES.md 第 1 节一一对应。</summary>
    public ObservableCollection<ThirdPartyRow> Components { get; }

    /// <summary>清单中声明了许可的模型（按引擎顺序展开）。</summary>
    public ObservableCollection<ModelLicenseRow> Models { get; }

    public IAsyncRelayCommand<string?> OpenUrlCommand { get; }

    public IAsyncRelayCommand OpenLicensesCommand { get; }

    protected override void OnLanguageChanged() => RefreshRows();

    /// <summary>语言切换后重建两张表：行内的「查看」文案与模型显示名都随语言变化。</summary>
    private void RefreshRows()
    {
        var linkText = L("About.OpenLink");

        Components.Clear();
        foreach (var component in ComponentCatalog)
        {
            Components.Add(new ThirdPartyRow(
                component.Name,
                component.Version,
                component.License,
                component.Url,
                linkText,
                OpenUrlCommand));
        }

        var links = _appConfig.Current.Links;

        ResourceLinks.Clear();
        AddLink(ResourceLinks, links.UsageDocs, "About.Link.UsageDocs");
        AddLink(ResourceLinks, links.VideoTutorial, "About.Link.VideoTutorial");
        AddLink(ResourceLinks, links.DevTutorial, "About.Link.DevTutorial");

        // 赞赏：国际版走 Ko-fi / Buy Me a Coffee 品牌按钮图，国内版主打赞赏码；
        // 自定义捐助页、以及没有按钮图的构建退化为文本链接。
        DonateImageLinks.Clear();
        AddDonateImageLink(links.Kofi, LazyKofiButton, "About.Donate.Kofi");
        AddDonateImageLink(links.BuyMeACoffee, LazyBmcButton, "About.Donate.BuyMeACoffee");

        DonateLinks.Clear();
        if (LazyKofiButton.Value is null)
        {
            AddLink(DonateLinks, links.Kofi, "About.Donate.Kofi");
        }

        if (LazyBmcButton.Value is null)
        {
            AddLink(DonateLinks, links.BuyMeACoffee, "About.Donate.BuyMeACoffee");
        }

        AddLink(DonateLinks, links.Donation, "About.Link.Donation");

        Models.Clear();
        foreach (var engine in _registry.GetEngines())
        {
            foreach (var model in engine.Models)
            {
                if (string.IsNullOrWhiteSpace(model.License))
                {
                    continue;
                }

                Models.Add(new ModelLicenseRow(
                    ResolveText(model.DisplayNameKey, model.ModelId),
                    ResolveText(engine.DisplayNameKey, engine.Id),
                    model.License,
                    model.LicenseUrl,
                    linkText,
                    OpenUrlCommand));
            }
        }

        OnPropertyChanged(nameof(HasModels));
        OnPropertyChanged(nameof(HasResourceLinks));
        OnPropertyChanged(nameof(HasDonateLinks));
        OnPropertyChanged(nameof(HasDonateImageLinks));
        OnPropertyChanged(nameof(HasDonateSection));
    }

    /// <summary>图片与地址都就绪才生成可点的品牌按钮；任一缺失时界面不出现该入口。</summary>
    private void AddDonateImageLink(string? url, Lazy<Bitmap?> image, string labelKey)
    {
        if (AppLinks.ParseUrl(url) is not { } uri || image.Value is not { } bitmap)
        {
            return;
        }

        DonateImageLinks.Add(new DonateImageLink(bitmap, L(labelKey), uri.AbsoluteUri, OpenUrlCommand));
    }

    /// <summary>未配置或地址非法（非 http/https）时不入列，界面因此不出现该入口。</summary>
    private void AddLink(ObservableCollection<ResourceLinkRow> target, string? url, string labelKey)
    {
        if (AppLinks.ParseUrl(url) is not { } uri)
        {
            return;
        }

        target.Add(new ResourceLinkRow(L(labelKey), uri.AbsoluteUri, OpenUrlCommand));
    }

    /// <summary>清单只给文案键：能查到本地化文案就用它，缺文案时退回原始标识。</summary>
    private string ResolveText(string? nameKey, string fallback)
    {
        if (string.IsNullOrWhiteSpace(nameKey))
        {
            return fallback;
        }

        var text = L(nameKey);
        return string.Equals(text, nameKey, StringComparison.Ordinal) ? fallback : text;
    }

    private async Task OpenUrlAsync(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        if (!await _shell.OpenUrlAsync(url).ConfigureAwait(true))
        {
            _logger.LogWarning("打开链接失败：{Url}", url);
        }
    }

    /// <summary>打开随包许可目录；打包后目录在程序旁边（macOS 在 Contents/Resources 下）。</summary>
    private async Task OpenLicensesAsync()
    {
        var directory = ResolveLicenseDirectory();
        if (directory is null)
        {
            _logger.LogWarning("找不到许可目录：{Base}", AppContext.BaseDirectory);
            _toast.Show("About.LicenseMissing", ToastLevel.Warning);
            return;
        }

        if (!await _shell.OpenFolderAsync(directory).ConfigureAwait(true))
        {
            _logger.LogWarning("打开许可目录失败：{Directory}", directory);
        }
    }

    private static string? ResolveLicenseDirectory()
    {
        var baseDirectory = AppContext.BaseDirectory;
        string[] candidates =
        [
            Path.Combine(baseDirectory, "licenses"),
            Path.GetFullPath(Path.Combine(baseDirectory, "..", "Resources", "licenses"))
        ];

        return candidates.FirstOrDefault(Directory.Exists);
    }

    /// <summary>
    /// 国内版赞赏码：随 cn 构建以 EmbeddedResource 嵌入（见 Glyphix.Desktop.csproj）；
    /// 国际版没有这些资源，读取返回 null，界面据此不显示二维码。
    /// </summary>
    private static Bitmap? LoadDonationImage(string fileName)
    {
        using var stream = typeof(AboutViewModel).Assembly
            .GetManifestResourceStream($"Glyphix.Desktop.Assets.Donate.{fileName}");
        return stream is null ? null : new Bitmap(stream);
    }

    private static readonly Lazy<Bitmap?> LazyWxPayQr = new(() => LoadDonationImage("wxpay.png"));

    private static readonly Lazy<Bitmap?> LazyAlipayQr = new(() => LoadDonationImage("alipay.png"));

    private static readonly Lazy<Bitmap?> LazyKofiButton = new(() => LoadDonationImage("kofi.png"));

    private static readonly Lazy<Bitmap?> LazyBmcButton = new(() => LoadDonationImage("bmc.png"));

    private static readonly ComponentEntry[] ComponentCatalog =
    [
        new("Avalonia", "12.1.4", "MIT", "https://avaloniaui.net"),
        new("FluentIcons", "2.1.345", "MIT", "https://github.com/davidxuang/FluentIcons"),
        new("CommunityToolkit.Mvvm", "8.4.2", "MIT", "https://github.com/CommunityToolkit/dotnet"),
        new("Svg.Skia", "4.1.0", "MIT", "https://github.com/wieslawsoltes/Svg.Skia"),
        new("Markdig", "1.5.1", "BSD-2-Clause", "https://github.com/xoofx/markdig"),
        new("Markdown.Avalonia", "12.0.2", "MIT", "https://github.com/whistyun/Markdown.Avalonia"),
        new("Serilog", "4.3.0", "Apache-2.0", "https://serilog.net"),
        new("Downloader", "5.10.1", "MIT", "https://github.com/bezzad/Downloader"),
        new("ONNX Runtime", "1.24.1", "MIT", "https://github.com/microsoft/onnxruntime"),
        new("SkiaSharp", "4.154.0", "MIT", "https://github.com/mono/SkiaSharp"),
        new("PDFtoImage", "5.4.0", "MIT", "https://github.com/sungaila/PDFtoImage"),
        new("Inter", "—", "OFL-1.1", "https://github.com/rsms/inter"),
        new(".NET Runtime", "10.0", "MIT", "https://github.com/dotnet/runtime")
    ];

    private sealed record ComponentEntry(string Name, string Version, string License, string? Url);
}

/// <summary>第三方组件行：名称 / 版本 / 许可 / 项目主页。</summary>
public sealed record ThirdPartyRow(
    string Name,
    string Version,
    string License,
    string? Url,
    string LinkText,
    IAsyncRelayCommand<string?> Open)
{
    public bool HasUrl => !string.IsNullOrWhiteSpace(Url);

    public IAsyncRelayCommand<string?> OpenCommand => Open;
}

/// <summary>资源链接行：使用文档 / 视频教程 / 捐助 / 开发教程（地址来自 appconfig.json）。</summary>
public sealed record ResourceLinkRow(
    string Label,
    string Url,
    IAsyncRelayCommand<string?> Open)
{
    public IAsyncRelayCommand<string?> OpenCommand => Open;
}

/// <summary>品牌按钮图链接（Ko-fi / Buy Me a Coffee）：整张图片可点，打开外部赞助页。</summary>
public sealed record DonateImageLink(
    Bitmap Image,
    string Label,
    string Url,
    IAsyncRelayCommand<string?> Open)
{
    public IAsyncRelayCommand<string?> OpenCommand => Open;
}

/// <summary>模型许可行：模型名 / 所属引擎 / 许可 / 模型主页。</summary>
public sealed record ModelLicenseRow(
    string Name,
    string Engine,
    string License,
    string? Url,
    string LinkText,
    IAsyncRelayCommand<string?> Open)
{
    public bool HasUrl => !string.IsNullOrWhiteSpace(Url);

    public IAsyncRelayCommand<string?> OpenCommand => Open;
}
