using Avalonia.Styling;
using Glyphix.Desktop.Services;
using Xunit;

namespace Glyphix.Tests;

/// <summary>Markdown 编辑区配色定义必须能被 AvaloniaEdit 解析，否则编辑区会静默退回纯文本。</summary>
public sealed class MarkdownHighlightingTests
{
    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void Create_LoadsDefinitionWithExpectedColors(string variantName)
    {
        var variant = variantName == "Dark" ? ThemeVariant.Dark : ThemeVariant.Light;

        var definition = MarkdownHighlighting.Create(variant);

        Assert.Equal("Markdown", definition.Name);
        var names = definition.NamedHighlightingColors.Select(color => color.Name).ToList();
        Assert.Contains("Heading", names);
        Assert.Contains("BlockCode", names);
        Assert.Contains("Link", names);
        Assert.Contains("ListMarker", names);

        var heading = definition.GetNamedColor("Heading");
        Assert.NotNull(heading);
        Assert.NotNull(heading!.Foreground);
    }

    [Fact]
    public void Create_DarkAndLightDiffer()
    {
        var dark = MarkdownHighlighting.Create(ThemeVariant.Dark).GetNamedColor("Heading")?.Foreground?.ToString();
        var light = MarkdownHighlighting.Create(ThemeVariant.Light).GetNamedColor("Heading")?.Foreground?.ToString();

        Assert.NotEqual(dark, light);
    }
}
