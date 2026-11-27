using Glyphix.Ai;
using Glyphix.Core.Configuration;
using Glyphix.Core.Domain;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// GitHub 加速前缀：国内版按 appconfig 的开关给 GitHub 下载地址加前缀，
/// 非 GitHub 地址（Hugging Face 等）与非法配置一律保持原样。
/// </summary>
public sealed class GithubProxyTests
{
    private const string Prefix = "https://gh-proxy.org/";

    private const string GithubZip =
        "https://github.com/ggml-org/llama.cpp/releases/download/b12675/llama-b12675-bin-win-cpu-x64.zip";

    [Theory]
    [InlineData(GithubZip, true)]
    [InlineData("https://raw.githubusercontent.com/a/b/main/x.json", true)]
    [InlineData("https://objects.githubusercontent.com/x.zip", true)]
    [InlineData("https://huggingface.co/openbmb/x.gguf", false)]
    [InlineData("https://hf-mirror.com/openbmb/x.gguf", false)]
    [InlineData("https://not-github.com/x.zip", false)]
    [InlineData("not a url", false)]
    public void IsGithub_MatchesGithubHostsOnly(string url, bool expected)
    {
        Assert.Equal(expected, GithubProxy.IsGithub(url));
    }

    [Fact]
    public void Apply_PrefixesGithubUrl()
    {
        Assert.Equal(Prefix + GithubZip, GithubProxy.Apply(GithubZip, Prefix));
    }

    [Fact]
    public void Apply_LeavesNonGithubUrlUntouched()
    {
        const string url = "https://huggingface.co/openbmb/x.gguf";

        Assert.Equal(url, GithubProxy.Apply(url, Prefix));
    }

    [Fact]
    public void Apply_DoesNotStackPrefix()
    {
        var once = GithubProxy.Apply(GithubZip, Prefix);

        Assert.Equal(once, GithubProxy.Apply(once, Prefix));
    }

    [Fact]
    public void Apply_EmptyPrefix_ReturnsOriginalList()
    {
        string[] urls = [GithubZip];

        Assert.Same(urls, GithubProxy.Apply(urls, prefix: null));
    }

    [Fact]
    public void Apply_MissingSlash_IsNormalized()
    {
        Assert.Equal(
            Prefix + GithubZip,
            GithubProxy.Apply(GithubZip, "https://gh-proxy.org"));
    }

    [Fact]
    public void Apply_EngineRewritesPackagesFilesAndLibraries()
    {
        var engine = CreateEngine();

        var proxied = GithubProxy.Apply(engine, Prefix);

        Assert.Equal([Prefix + GithubZip], proxied.Models[0].DownloadUrls);
        // 非 GitHub 文件地址保持原样，GitHub 附属文件加前缀。
        Assert.Equal(
            ["https://huggingface.co/w.gguf", Prefix + "https://github.com/x/w.gguf"],
            proxied.Models[0].Files[0].Urls);
        Assert.Equal([Prefix + "https://github.com/r.zip"], proxied.Runtime!.Packages[0].Urls);
        Assert.Equal([Prefix + "https://github.com/cudart.zip"], proxied.Runtime!.Packages[0].Libraries[0].Urls);

        // 原描述对象不被修改。
        Assert.Equal([GithubZip], engine.Models[0].DownloadUrls);
    }

    [Fact]
    public void ResolveGithubProxyPrefix_DisabledByDefault_ReturnsNull()
    {
        var downloads = new AppDownloads();

        Assert.Null(downloads.ResolveGithubProxyPrefix());
    }

    [Fact]
    public void ResolveGithubProxyPrefix_EmptyAddress_FallsBackToDefault()
    {
        var downloads = new AppDownloads { EnableGithubProxy = true, GithubProxy = "" };

        Assert.Equal(AppDownloads.DefaultGithubProxy, downloads.ResolveGithubProxyPrefix());
    }

    [Fact]
    public void ResolveGithubProxyPrefix_ConfiguredAddress_IsNormalized()
    {
        var downloads = new AppDownloads { EnableGithubProxy = true, GithubProxy = "proxy.example" };

        Assert.Equal("https://proxy.example/", downloads.ResolveGithubProxyPrefix());
    }

    [Theory]
    [InlineData("file:///etc/passwd")]
    [InlineData("javascript:alert(1)")]
    [InlineData("/docs/")]
    public void ResolveGithubProxyPrefix_InvalidAddress_FallsBackToDefault(string value)
    {
        var downloads = new AppDownloads { EnableGithubProxy = true, GithubProxy = value };

        Assert.Equal(AppDownloads.DefaultGithubProxy, downloads.ResolveGithubProxyPrefix());
    }

    private static EngineDescriptor CreateEngine() =>
        new(
            "xiaomi-ocr-0",
            "Engine.XiaomiOcr.Name",
            "1.0.0",
            EngineCapability.PrintedText,
            [
                new ModelDescriptor(
                    "xiaomi-ocr-0-gguf-q4km",
                    "xiaomi-ocr-0",
                    "1.0.0",
                    1,
                    string.Empty,
                    [GithubZip],
                    ["zh-CN"],
                    new ModelRequirements(0, false, null, null),
                    ["win-x64"])
                {
                    Files =
                    [
                        new ModelFile(
                            "w.gguf",
                            ["https://huggingface.co/w.gguf", "https://github.com/x/w.gguf"],
                            1,
                            null,
                            null)
                    ]
                }
            ],
            EngineRuntimeKind.QuantizedLlm,
            ["win-x64"])
        {
            RuntimeId = "llama-cpp",
            Runtime = new RuntimeComponentDescriptor(
                "llama-cpp",
                "llama.cpp",
                "1.0.0",
                null,
                [
                    new EngineRuntimePackage("win-x64", ["https://github.com/r.zip"], 1, string.Empty, "zip")
                    {
                        Libraries =
                        [
                            new EngineRuntimeLibrary(["https://github.com/cudart.zip"], 1, string.Empty, "zip")
                        ]
                    }
                ])
        };
}