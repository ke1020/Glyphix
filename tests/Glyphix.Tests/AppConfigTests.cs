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
    public void MissingFile_KeepsInstallVisible()
    {
        using var directory = new TempDirectory();
        var store = CreateStore(Path.Combine(directory.Path, "appconfig.json"));

        Assert.NotNull(store.Current.Features);
        Assert.False(store.Current.Features.HideInstall);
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

        Assert.False(store.Current.Features.HideInstall);
    }

    [Fact]
    public void HideInstall_IsReadFromFile()
    {
        using var directory = new TempDirectory();
        var path = directory.Write(
            "appconfig.json",
            """
            {
              "features": {
                // 部署方锁定模型来源
                "hideInstall": true,
              }
            }
            """);

        var store = CreateStore(path);

        Assert.True(store.Current.Features.HideInstall);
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
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("example.com/list", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("javascript:alert(1)", false)]
    public void ParseUrl_OnlyAcceptsAbsoluteHttpUrls(string? value, bool expected)
    {
        Assert.Equal(expected, AppLinks.ParseUrl(value) is not null);
    }

    [Fact]
    public void DefaultPath_PointsToApplicationDirectory()
    {
        Assert.Equal(
            Path.Combine(AppContext.BaseDirectory, "appconfig.json"),
            JsonAppConfigStore.DefaultPath);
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