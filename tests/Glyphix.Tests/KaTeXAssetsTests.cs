using Glyphix.Core.Services;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// 本地 KaTeX 资源探测与内联脚本拼装（决定 HTML 预览能否渲染公式）。
/// 资源随程序集打包后（<see cref="KaTeXAssets.IsEmbeddedAvailable"/>）内嵌优先于磁盘目录，
/// 磁盘相关的断言会自动跳过。
/// </summary>
public sealed class KaTeXAssetsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"glyphix-katex-{Guid.NewGuid():N}");

    public KaTeXAssetsTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        KaTeXAssets.AssetDirectory = null;
        KaTeXAssets.Reset();

        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void Script_IsNull_WhenAssetsMissingEverywhere()
    {
        if (KaTeXAssets.IsEmbeddedAvailable)
        {
            return;
        }

        KaTeXAssets.AssetDirectory = Path.Combine(_root, "missing");
        KaTeXAssets.Reset();

        Assert.Null(KaTeXAssets.Script);
        Assert.Equal(0, KaTeXAssets.ScriptLength);
    }

    [Fact]
    public void Script_ContainsMathmlRenderPipeline()
    {
        WriteKatex("window.katex={};");

        var script = KaTeXAssets.Script;

        Assert.NotNull(script);
        Assert.Contains("pre.block.formula", script, StringComparison.Ordinal);
        // 用 MathML 输出，避免依赖 KaTeX 的 woff2 字体（NavigateToString 没有基址）
        Assert.Contains("output: 'mathml'", script, StringComparison.Ordinal);
        Assert.True(KaTeXAssets.ScriptLength > 0);
    }

    [Fact]
    public void Script_InlinesKatexAndAutoRenderFromDirectory()
    {
        if (KaTeXAssets.IsEmbeddedAvailable)
        {
            return;
        }

        WriteKatex("window.katex={};");
        Directory.CreateDirectory(Path.Combine(_root, "contrib"));
        File.WriteAllText(
            Path.Combine(_root, "contrib", "auto-render.min.js"),
            "window.renderMathInElement=function(){};");

        var script = KaTeXAssets.Script;

        Assert.NotNull(script);
        Assert.Contains("window.katex={};", script, StringComparison.Ordinal);
        Assert.Contains("renderMathInElement", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Script_WorksWithoutAutoRender()
    {
        if (KaTeXAssets.IsEmbeddedAvailable)
        {
            return;
        }

        WriteKatex("window.katex={};");

        Assert.NotNull(KaTeXAssets.Script);
    }

    private void WriteKatex(string content)
    {
        File.WriteAllText(Path.Combine(_root, "katex.min.js"), content);
        KaTeXAssets.AssetDirectory = _root;
        KaTeXAssets.Reset();
    }
}
