using System.Text;
using System.Text.RegularExpressions;
using Markdig;

namespace Glyphix.Core.Services;

/// <summary>
/// Markdown → HTML 渲染（规范 §5.1.2）：结构化 HTML 只读视图的唯一来源，
/// 与 HTML 导出共用 <see cref="ResultHtmlRenderer.RenderShell"/> 的外壳与样式。
/// 解析与渲染交给 Markdig（AdvancedExtensions：管道表格、脚注、任务列表等）。
/// </summary>
public static class MarkdownHtmlRenderer
{
    /// <summary>Markdig 管线：启用常用扩展，保留内嵌 HTML（复杂表格）。</summary>
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .Build();

    private static readonly Regex ScriptRegex = new(
        "<script[^>]*>.*?</script>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline);

    private static readonly Regex EventAttributeRegex = new(
        @"\son\w+\s*=\s*(""[^""]*""|'[^']*')",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex ScriptUrlRegex = new(
        @"(href|src)\s*=\s*(""|')\s*(?:javascript|vbscript|data:text/html):[^""']*\2",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex ImageTagRegex = new(
        "<img[^>]*\\ssrc\\s*=\\s*(\"|')([^\"']+)\\1[^>]*>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>可内联的图片格式 → MIME。</summary>
    private static readonly Dictionary<string, string> ImageMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".bmp"] = "image/bmp"
    };

    /// <summary>单张图片内联上限，避免把大图塞进 HTML 字符串。</summary>
    private const long MaxInlineImageBytes = 512 * 1024;

    /// <summary>
    /// 内联图片总量上限：WebView2 的 <c>NavigateToString</c> 对 HTML 大小有硬限制（约 2 MB，
    /// 超出会抛 E_INVALIDARG 并终止应用），这里留出足量余量。
    /// 预览注入 KaTeX 脚本时按 <see cref="HtmlRenderOptions.InlineImageBudget"/> 下调。
    /// </summary>
    public const long DefaultInlineImageBudget = 1_200_000;

    /// <summary>
    /// 渲染为完整的只读 HTML 文档（供 WebView 承载）。
    /// </summary>
    /// <param name="assetRoot">
    /// 图片块的本地目录：Markdown 中的相对路径会按此解析并内联成 data URI，
    /// 因为 WebView 加载 HTML 字符串时没有可用的基址，直接引用本地文件会被拒绝。
    /// </param>
    public static string RenderDocument(string? markdown, HtmlRenderOptions? options = null, string? assetRoot = null)
    {
        options ??= new HtmlRenderOptions();

        var body = RenderFragment(markdown);
        if (!string.IsNullOrWhiteSpace(assetRoot))
        {
            body = InlineLocalImages(body, assetRoot, options.InlineImageBudget);
        }

        return ResultHtmlRenderer.RenderShell(body, options);
    }

    /// <summary>渲染为正文 HTML 片段（导出 HTML 与预览共用）。</summary>
    public static string RenderFragment(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return "<p class=\"empty\">—</p>";
        }

        var html = Markdown.ToHtml(PreprocessMath(markdown), Pipeline);
        html = Sanitize(html);
        return PromoteMathBlocks(html);
    }

    /// <summary>
    /// 块级公式 <c>$$…$$</c> 预处理成 <c>```math</c> 围栏，交给 Markdig 统一按代码块渲染
    /// （项目不做 KaTeX 渲染，公式以 LaTeX 源码呈现，见设计文档已知偏差）。
    /// </summary>
    private static string PreprocessMath(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var builder = new StringBuilder(markdown.Length + 64);

        var index = 0;
        while (index < lines.Length)
        {
            if (lines[index].Trim() == "$$")
            {
                var end = index + 1;
                while (end < lines.Length && lines[end].Trim() != "$$")
                {
                    end++;
                }

                if (end < lines.Length)
                {
                    builder.AppendLine("```math");
                    for (var line = index + 1; line < end; line++)
                    {
                        builder.AppendLine(lines[line]);
                    }

                    builder.AppendLine("```");
                    index = end + 1;
                    continue;
                }
            }

            builder.AppendLine(lines[index]);
            index++;
        }

        return builder.ToString();
    }

    /// <summary>把公式代码块标记成版面公式块的样式类。</summary>
    private static string PromoteMathBlocks(string html) =>
        html.Replace(
            "<pre><code class=\"language-math\">",
            "<pre class=\"block formula\"><code>",
            StringComparison.Ordinal);

    /// <summary>去掉脚本与脚本型 URL（规范 §9 禁止执行脚本）。</summary>
    private static string Sanitize(string html)
    {
        var value = ScriptRegex.Replace(html, string.Empty);
        value = EventAttributeRegex.Replace(value, string.Empty);
        return ScriptUrlRegex.Replace(value, "$1=\"#\"");
    }

    /// <summary>把 <c>&lt;img src="相对路径"&gt;</c> 内联成 data URI（只在文档渲染时生效，Markdown 源保持可读）。</summary>
    private static string InlineLocalImages(string html, string assetRoot, long budget)
    {
        var total = 0L;
        return ImageTagRegex.Replace(html, match =>
        {
            var quote = match.Groups[1].Value;
            var source = match.Groups[2].Value;
            if (source.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                || source.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                || source.StartsWith("avares://", StringComparison.OrdinalIgnoreCase))
            {
                return match.Value;
            }

            var data = EncodeImageDataUri(assetRoot, source);
            if (data is null || total + data.Length > budget)
            {
                return match.Value;
            }

            total += data.Length;
            return match.Value.Replace($"src={quote}{source}{quote}", $"src=\"{data}\"", StringComparison.Ordinal);
        });
    }

    private static string? EncodeImageDataUri(string assetRoot, string source)
    {
        try
        {
            var name = Uri.UnescapeDataString(source).Replace('\\', Path.DirectorySeparatorChar);
            var path = Path.IsPathRooted(name) ? name : Path.Combine(assetRoot, name);
            if (!File.Exists(path))
            {
                return null;
            }

            var info = new FileInfo(path);
            if (info.Length <= 0 || info.Length > MaxInlineImageBytes
                || !ImageMimeTypes.TryGetValue(info.Extension, out var mime))
            {
                return null;
            }

            return $"data:{mime};base64,{Convert.ToBase64String(File.ReadAllBytes(path))}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException)
        {
            return null;
        }
    }
}
