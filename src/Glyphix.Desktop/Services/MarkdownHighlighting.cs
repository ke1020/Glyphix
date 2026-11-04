using System.Xml;
using Avalonia.Styling;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Highlighting.Xshd;

namespace Glyphix.Desktop.Services;

/// <summary>
/// Markdown 编辑区的语法配色：标题、代码块、行内代码、链接、列表标记、引用与表格各有颜色，
/// 深/浅主题各一套（与 <c>Styles/Tokens.axaml</c> 的语义色系保持一致）。
/// </summary>
public static class MarkdownHighlighting
{
    private const string Head = "__HEADING__";
    private const string InlineCode = "__INLINE_CODE__";
    private const string BlockCode = "__BLOCK_CODE__";
    private const string Link = "__LINK__";
    private const string ListMarker = "__LIST__";
    private const string Quote = "__QUOTE__";
    private const string Table = "__TABLE__";
    private const string Comment = "__COMMENT__";

    private const string Template = """
        <?xml version="1.0"?>
        <SyntaxDefinition name="Markdown" extensions=".md" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
          <Color name="Heading" foreground="__HEADING__" fontWeight="bold" />
          <Color name="InlineCode" foreground="__INLINE_CODE__" />
          <Color name="BlockCode" foreground="__BLOCK_CODE__" />
          <Color name="Link" foreground="__LINK__" />
          <Color name="ListMarker" foreground="__LIST__" fontWeight="bold" />
          <Color name="Quote" foreground="__QUOTE__" fontStyle="italic" />
          <Color name="Table" foreground="__TABLE__" />
          <Color name="Comment" foreground="__COMMENT__" fontStyle="italic" />
          <Color name="Strong" fontWeight="bold" />
          <Color name="Emphasis" fontStyle="italic" />

          <RuleSet>
            <!-- 围栏代码块：整体一色，内部不再做行内着色 -->
            <Span color="BlockCode" multiline="true" begin="^[ \t]*```.*$" end="^[ \t]*```[ \t]*$" />
            <Span color="InlineCode" begin="`" end="`" />
            <Span color="Strong" begin="\*\*" end="\*\*" />
            <Span color="Strong" begin="__" end="__" />
            <Span color="Emphasis" begin="\*" end="\*" />
            <Span color="Emphasis" begin="_" end="_" />
            <!-- 注意：AvaloniaEdit 以 IgnorePatternWhitespace 编译规则，未转义的 # 会被当成注释，
                 正则退化成 ^[ \t]{0,3} 从而匹配空串并抛「matched 0 characters」。 -->
            <Rule color="Heading">^[ \t]{0,3}\#{1,6}[ \t].*$</Rule>
            <Rule color="Quote">^[ \t]{0,3}&gt;.*$</Rule>
            <Rule color="ListMarker">^[ \t]*([-*+]|[0-9]+[.)])[ \t]</Rule>
            <Rule color="Table">^[ \t]*\|.*$</Rule>
            <Rule color="Link">!?\[[^\]\r\n]*\]\([^)\r\n]*\)</Rule>
            <Rule color="Comment">&lt;[^&gt;\r\n]+&gt;</Rule>
            <Rule color="Comment">^[ \t]*([-*_])([ \t]*[-*_]){2,}[ \t]*$</Rule>
          </RuleSet>
        </SyntaxDefinition>
        """;

    /// <summary>按当前主题生成高亮定义；同一主题内可复用同一个定义实例。</summary>
    public static IHighlightingDefinition Create(ThemeVariant variant)
    {
        var dark = variant == ThemeVariant.Dark;
        var xshd = Template
            .Replace(Head, dark ? "#6BA0FF" : "#2F6FED", StringComparison.Ordinal)
            .Replace(InlineCode, dark ? "#F472B6" : "#C2185B", StringComparison.Ordinal)
            .Replace(BlockCode, dark ? "#F0ABFC" : "#9D174D", StringComparison.Ordinal)
            .Replace(Link, dark ? "#38BDF8" : "#0E7FB8", StringComparison.Ordinal)
            .Replace(ListMarker, dark ? "#A78BFA" : "#6D28D9", StringComparison.Ordinal)
            .Replace(Quote, dark ? "#9AA3AF" : "#5B6472", StringComparison.Ordinal)
            .Replace(Table, dark ? "#34D399" : "#0E9F6E", StringComparison.Ordinal)
            .Replace(Comment, dark ? "#7B8492" : "#8A93A3", StringComparison.Ordinal);

        using var reader = XmlReader.Create(new StringReader(xshd));
        return HighlightingLoader.Load(reader, HighlightingManager.Instance);
    }
}
