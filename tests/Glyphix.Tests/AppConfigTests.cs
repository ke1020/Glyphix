using System.Text;
using Glyphix.Core.Configuration;
using Glyphix.Desktop.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// 全局配置 appconfig.json：随应用分发、由部署方手改，
/// 因此缺失/损坏/非法链接都必须回退而不抛异常（设计文档 §17）。
/// </summary>
public sealed class AppConfigTests
{
    [Fact]
    public void MissingFile_FallsBackToEmptyConfig()
    {
        using var directory = new TempDirectory();
        var store = CreateStore(Path.Combine(directory.Path, "appconfig.json"));

        Assert.Null(store.Current.Links.ModelPackages);
        Assert.Null(AppLinks.ParseUrl(store.Current.Links.ModelPackages));

        // 资源链接缺省为空：界面据此不显示对应入口。
        Assert.Null(store.Current.Links.UsageDocs);
        Assert.Null(store.Current.Links.VideoTutorial);
        Assert.Null(store.Current.Links.Donation);
        Assert.Null(store.Current.Links.DevTutorial);
    }

    [Fact]
    public void FileWithLink_IsReadAndParsed()
    {
        using var directory = new TempDirectory();
        var path = directory.Write(
            "appconfig.json",
            """
            {
              "links": {
                // 部署方指定的页面地址
                "modelPackages": "https://example.com/models",
              }
            }
            """);

        var store = CreateStore(path);

        Assert.Equal("https://example.com/models", store.Current.Links.ModelPackages);
        Assert.Equal(new Uri("https://example.com/models"), AppLinks.ParseUrl(store.Current.Links.ModelPackages));
    }

    [Fact]
    public void ResourceLinks_AreReadAndValidated()
    {
        using var directory = new TempDirectory();
        var path = directory.Write(
            "appconfig.json",
            """
            {
              "links": {
                "usageDocs": "https://example.com/docs",
                "videoTutorial": "https://example.com/video",
                "donation": "https://example.com/donate",
                "kofi": "https://ko-fi.com/example",
                "buyMeACoffee": "https://www.buymeacoffee.com/example",
                "officialWebsite": "https://www.example.com",
                "github": "github.com/example/glyphix",
                // 非法协议：界面按未配置处理
                "devTutorial": "file:///etc/passwd",
              }
            }
            """);

        var store = CreateStore(path);

        Assert.Equal(new Uri("https://example.com/docs"), AppLinks.ParseUrl(store.Current.Links.UsageDocs));
        Assert.Equal(new Uri("https://example.com/video"), AppLinks.ParseUrl(store.Current.Links.VideoTutorial));
        Assert.Equal(new Uri("https://example.com/donate"), AppLinks.ParseUrl(store.Current.Links.Donation));
        Assert.Equal(new Uri("https://ko-fi.com/example"), AppLinks.ParseUrl(store.Current.Links.Kofi));
        Assert.Equal(
            new Uri("https://www.buymeacoffee.com/example"),
            AppLinks.ParseUrl(store.Current.Links.BuyMeACoffee));
        Assert.Equal(
            new Uri("https://www.example.com"),
            AppLinks.ParseUrl(store.Current.Links.OfficialWebsite));
        // 省略协议的仓库地址同样规范化
        Assert.Equal(
            new Uri("https://github.com/example/glyphix"),
            AppLinks.ParseUrl(store.Current.Links.Github));
        Assert.Null(AppLinks.ParseUrl(store.Current.Links.DevTutorial));
    }

    [Fact]
    public void MissingFile_KeepsInstallVisible()
    {
        using var directory = new TempDirectory();
        var store = CreateStore(Path.Combine(directory.Path, "appconfig.json"));

        Assert.NotNull(store.Current.Features);
        Assert.True(store.Current.Features.EnableInstall);
    }

    [Fact]
    public void FileWithoutFeatures_KeepsInstallVisible()
    {
        using var directory = new TempDirectory();
        var path = directory.Write(
            "appconfig.json",
            """
            {
              "links": { "modelPackages": "https://example.com/models" }
            }
            """);

        var store = CreateStore(path);

        Assert.True(store.Current.Features.EnableInstall);
    }

    [Fact]
    public void EnableInstall_IsReadFromFile()
    {
        using var directory = new TempDirectory();
        var path = directory.Write(
            "appconfig.json",
            """
            {
              "features": {
                // 部署方锁定模型来源：只允许导入离线包
                "enableInstall": false,
              }
            }
            """);

        var store = CreateStore(path);

        Assert.False(store.Current.Features.EnableInstall);
    }

    [Fact]
    public void MissingFile_DisablesAiByDefault()
    {
        using var directory = new TempDirectory();
        var store = CreateStore(Path.Combine(directory.Path, "appconfig.json"));

        Assert.False(store.Current.Features.EnableAi);
    }

    [Fact]
    public void FileWithoutFeatures_DisablesAi()
    {
        using var directory = new TempDirectory();
        var path = directory.Write(
            "appconfig.json",
            """
            {
              "links": { "modelPackages": "https://example.com/models" }
            }
            """);

        var store = CreateStore(path);

        Assert.False(store.Current.Features.EnableAi);
    }

    [Fact]
    public void EnableAi_IsReadFromFile()
    {
        using var directory = new TempDirectory();
        var path = directory.Write(
            "appconfig.json",
            """
            {
              "features": {
                // 部署方开放在线模型接入与 AI 校对
                "enableAi": true,
              }
            }
            """);

        var store = CreateStore(path);

        Assert.True(store.Current.Features.EnableAi);
    }

    [Fact]
    public void MissingFile_DisablesGithubProxyByDefault()
    {
        using var directory = new TempDirectory();
        var store = CreateStore(Path.Combine(directory.Path, "appconfig.json"));

        Assert.NotNull(store.Current.Downloads);
        Assert.False(store.Current.Downloads.EnableGithubProxy);
        Assert.Null(store.Current.Downloads.ResolveGithubProxyPrefix());
    }

    [Fact]
    public void Downloads_GithubProxy_IsReadFromFile()
    {
        using var directory = new TempDirectory();
        var path = directory.Write(
            "appconfig.json",
            """
            {
              "downloads": {
                // 国内网络：GitHub 资源走加速前缀
                "enableGithubProxy": true,
                "githubProxy": "gh-proxy.org",
              }
            }
            """);

        var store = CreateStore(path);

        Assert.True(store.Current.Downloads.EnableGithubProxy);
        Assert.Equal("https://gh-proxy.org/", store.Current.Downloads.ResolveGithubProxyPrefix());
    }

    [Fact]
    public void BrokenFile_FallsBackToEmptyConfig()
    {
        using var directory = new TempDirectory();
        var path = directory.Write("appconfig.json", "{ not json ");

        var store = CreateStore(path);

        Assert.Null(store.Current.Links.ModelPackages);
    }

    [Theory]
    [InlineData("https://example.com/list", true)]
    [InlineData("http://example.com/list", true)]
    [InlineData("  https://example.com/list  ", true)]
    // 允许省略协议：配置里直接写域名即可
    [InlineData("example.com/list", true)]
    [InlineData("ko-fi.com/xkpro", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("/docs/page", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("javascript:alert(1)", false)]
    public void ParseUrl_AcceptsHttpAndBareHosts(string? value, bool expected)
    {
        Assert.Equal(expected, AppLinks.ParseUrl(value) is not null);
    }

    [Fact]
    public void ParseUrl_BareHost_GetsHttpsScheme()
    {
        Assert.Equal(new Uri("https://ko-fi.com/xkpro"), AppLinks.ParseUrl("ko-fi.com/xkpro"));
    }

    [Fact]
    public void EmbeddedConfig_IsAvailableAndParses()
    {
        var assembly = typeof(JsonAppConfigStore).Assembly;

        Assert.NotNull(assembly.GetManifestResourceStream(JsonAppConfigStore.ResourceName));

        var store = JsonAppConfigStore.FromEmbeddedResource(NullLogger<JsonAppConfigStore>.Instance);

        Assert.Equal(JsonAppConfigStore.ResourceName, store.ConfigPath);
        Assert.NotNull(store.Current.Links);
        Assert.NotNull(store.Current.Features);
    }

    private static JsonAppConfigStore CreateStore(string path) =>
        new(path, NullLogger<JsonAppConfigStore>.Instance);

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "glyphix-appconfig-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public string Write(string name, string content)
        {
            var path = System.IO.Path.Combine(Path, name);
            File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return path;
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
                // 临时目录清理失败不影响断言。
            }
        }
    }
}