using Glyphix.Core.Update;
using Xunit;

namespace Glyphix.Tests;

/// <summary>update.json 解析：版本号必填、下载地址按外部链接规则收敛、体积上限。</summary>
public sealed class UpdateManifestTests
{
    [Fact]
    public void Parse_FullManifest_KeepsFields()
    {
        var manifest = UpdateManifestParser.Parse(
            """
            {
              "version": "0.2.0",
              "downloadUrl": "https://www.xkpro.top/apps/glyphix/downloads/Glyphix-0.2.0-win-x64.zip",
              "notes": "修复若干问题",
              "publishedAt": "2026-12-01"
            }
            """);

        Assert.NotNull(manifest);
        Assert.Equal("0.2.0", manifest!.Version);
        Assert.Equal(
            "https://www.xkpro.top/apps/glyphix/downloads/Glyphix-0.2.0-win-x64.zip",
            manifest.DownloadUrl);
        Assert.Equal("2026-12-01", manifest.PublishedAt);
    }

    [Fact]
    public void Parse_VersionOnly_IsEnough()
    {
        var manifest = UpdateManifestParser.Parse("""{ "version": "v0.2.0" }""");

        Assert.NotNull(manifest);
        Assert.Equal("v0.2.0", manifest!.Version);
        Assert.Null(manifest.DownloadUrl);
    }

    [Fact]
    public void Parse_AllowsCommentsAndTrailingCommas()
    {
        // 手写清单常见：注释 + 尾逗号，不应该因此判失败。
        var manifest = UpdateManifestParser.Parse(
            """
            {
              // 最新版本
              "version": "0.2.0",
              "downloadUrl": "https://example.com/app.zip",
            }
            """);

        Assert.NotNull(manifest);
        Assert.Equal("0.2.0", manifest!.Version);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("<html><body>404</body></html>")]
    [InlineData("""{ "downloadUrl": "https://example.com/app.zip" }""")]
    [InlineData("""{ "version": "abc" }""")]
    [InlineData("""{ "version": "" }""")]
    public void Parse_MissingOrInvalidVersion_ReturnsNull(string? json)
    {
        Assert.Null(UpdateManifestParser.Parse(json));
    }

    [Fact]
    public void Parse_InvalidDownloadUrl_DropsUrlButKeepsVersion()
    {
        var manifest = UpdateManifestParser.Parse(
            """{ "version": "0.2.0", "downloadUrl": "file:///etc/passwd" }""");

        Assert.NotNull(manifest);
        Assert.Equal("0.2.0", manifest!.Version);
        Assert.Null(manifest.DownloadUrl);
    }

    [Fact]
    public void Parse_BareHostDownloadUrl_GetsHttps()
    {
        var manifest = UpdateManifestParser.Parse(
            """{ "version": "0.2.0", "downloadUrl": "www.xkpro.top/apps/glyphix/downloads/app.zip" }""");

        Assert.Equal(
            "https://www.xkpro.top/apps/glyphix/downloads/app.zip",
            manifest!.DownloadUrl);
    }

    [Fact]
    public void Parse_OversizedBody_ReturnsNull()
    {
        // 错误页/超大响应不该被当成合法清单。
        var json = $$"""{ "version": "0.2.0", "notes": "{{new string('x', UpdateManifestParser.MaxLength)}}" }""";

        Assert.Null(UpdateManifestParser.Parse(json));
    }
}