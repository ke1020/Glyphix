using Glyphix.Ai;
using Glyphix.Core.Domain;
using Xunit;

namespace Glyphix.Tests;

/// <summary>国际版构建：清单里的 hf-mirror.com 地址要全部剔除，官方地址与顺序保持不变。</summary>
public sealed class MirrorSourcesTests
{
    [Theory]
    [InlineData("https://hf-mirror.com/openbmb/x.gguf", true)]
    [InlineData("https://HF-MIRROR.com/openbmb/x.gguf", true)]
    [InlineData("https://cdn.hf-mirror.com/x.gguf", true)]
    [InlineData("https://huggingface.co/openbmb/x.gguf", false)]
    [InlineData("https://not-hf-mirror.com/x.gguf", false)]
    [InlineData("not a url", false)]
    public void IsMirror_MatchesMirrorHostOnly(string url, bool expected)
    {
        Assert.Equal(expected, MirrorSources.IsMirror(url));
    }

    [Fact]
    public void Strip_RemovesMirrorsAndKeepsOrder()
    {
        string[] urls =
        [
            "https://hf-mirror.com/a.gguf",
            "https://huggingface.co/a.gguf",
            "https://example.com/mirror-of-a.gguf"
        ];

        Assert.Equal(
            ["https://huggingface.co/a.gguf", "https://example.com/mirror-of-a.gguf"],
            MirrorSources.Strip(urls));
    }

    [Fact]
    public void Strip_KeepsOriginalWhenEveryUrlIsMirror()
    {
        string[] urls = ["https://hf-mirror.com/a.gguf"];

        Assert.Same(urls, MirrorSources.Strip(urls));
    }

    [Fact]
    public void Strip_EngineDropsMirrorsFromFilesAndPackages()
    {
        var engine = new EngineDescriptor(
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
                    ["https://hf-mirror.com/p.zip", "https://example.com/p.zip"],
                    ["zh-CN"],
                    new ModelRequirements(0, false, null, null),
                    ["win-x64"])
                {
                    Files =
                    [
                        new ModelFile(
                            "w.gguf",
                            ["https://hf-mirror.com/w.gguf", "https://huggingface.co/w.gguf"],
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
                    new EngineRuntimePackage(
                        "win-x64",
                        ["https://hf-mirror.com/r.zip", "https://github.com/r.zip"],
                        1,
                        string.Empty,
                        "zip")
                ])
        };

        var stripped = MirrorSources.Strip(engine);

        Assert.Equal(["https://example.com/p.zip"], stripped.Models[0].DownloadUrls);
        Assert.Equal(["https://huggingface.co/w.gguf"], stripped.Models[0].Files[0].Urls);
        Assert.Equal(["https://github.com/r.zip"], stripped.Runtime!.Packages[0].Urls);
    }
}
