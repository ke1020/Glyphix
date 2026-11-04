using System.Text;

namespace Glyphix.Core.Services;

/// <summary>
/// 本地 KaTeX 资源加载：把 <c>katex.min.js</c>（及可选的 <c>contrib/auto-render.min.js</c>）
/// 内联成可注入到 <c>&lt;/body&gt;</c> 前的脚本片段。
/// <para>
/// WebView 是用 <c>NavigateToString</c> 送进去的字符串，没有基址，外部 <c>&lt;script src&gt;</c>
/// 会被拒绝，因此只能内联；同时不使用 KaTeX 的 HTML 版式（需要 woff2 字体），
/// 改用 <c>output: 'mathml'</c>，由 Chromium 的 MathML Core 原生排版，无需字体资源。
/// </para>
/// <para>
/// 资源来源按顺序探测：程序集内嵌资源（随包发布）→ <see cref="AssetDirectory"/> →
/// 程序目录 <c>Assets/katex</c> → <c>%APPDATA%/Glyphix/assets/katex</c>；
/// 都没有时返回 null，公式退回 LaTeX 源码显示。
/// </para>
/// </summary>
public static class KaTeXAssets
{
    /// <summary>单个脚本上限：避免误放进去的巨大文件把预览 HTML 推到 WebView 的 2 MB 硬上限。</summary>
    private const int MaxScriptChars = 900_000;

    /// <summary>随程序集打包的嵌入资源名（见 Glyphix.Core.csproj）。</summary>
    private const string KatexResource = "Glyphix.Core.Assets.katex.katex.min.js";
    private const string AutoRenderResource = "Glyphix.Core.Assets.katex.contrib.auto-render.min.js";

    private static readonly object Gate = new();

    private static string? _script;
    private static bool _loaded;

    /// <summary>显式指定的资源目录（优先于自动探测）；测试或自定义部署时设置。</summary>
    public static string? AssetDirectory { get; set; }

    /// <summary>可注入到 <c>&lt;/body&gt;</c> 前的内联脚本；本地缺少 KaTeX 资源时为 null。</summary>
    public static string? Script
    {
        get
        {
            lock (Gate)
            {
                if (!_loaded)
                {
                    _script = Build();
                    _loaded = true;
                }

                return _script;
            }
        }
    }

    /// <summary>脚本长度（字符），用于从 HTML 大小预算里扣除。</summary>
    public static int ScriptLength => Script?.Length ?? 0;

    /// <summary>是否随程序集打包了 KaTeX（决定「开箱即用」还是依赖外部资源目录）。</summary>
    public static bool IsEmbeddedAvailable =>
        typeof(KaTeXAssets).Assembly.GetManifestResourceInfo(KatexResource) is not null;

    /// <summary>清空缓存（测试或替换资源后重新加载）。</summary>
    public static void Reset()
    {
        lock (Gate)
        {
            _script = null;
            _loaded = false;
        }
    }

    /// <summary>命中的资源目录；未找到时为 null。</summary>
    public static string? LocatedDirectory => Locate();

    private static string? Build()
    {
        // 优先用随程序集打包的嵌入资源（开箱即用），其次才是磁盘上的资源目录（便于替换/调试）。
        var katex = ReadResource(KatexResource) ?? ReadFromDirectory("katex.min.js");
        if (katex is null)
        {
            return null;
        }

        var builder = new StringBuilder(katex.Length + 4096);
        builder.AppendLine("<script>").Append(katex).AppendLine("</script>");

        // auto-render 负责正文里的 $…$ / \(…\) 行内公式；缺失时只渲染公式块。
        var autoRender = ReadResource(AutoRenderResource)
                         ?? ReadFromDirectory(Path.Combine("contrib", "auto-render.min.js"));
        if (autoRender is not null)
        {
            builder.AppendLine("<script>").Append(autoRender).AppendLine("</script>");
        }

        builder.AppendLine("<script>").AppendLine(RenderScript).AppendLine("</script>");
        return builder.Length > MaxScriptChars ? null : builder.ToString();
    }

    private static string? ReadResource(string name)
    {
        try
        {
            using var stream = typeof(KaTeXAssets).Assembly.GetManifestResourceStream(name);
            if (stream is null || stream.Length is <= 0 or > MaxScriptChars)
            {
                return null;
            }

            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static string? ReadFromDirectory(string relativePath)
    {
        var directory = Locate();
        return directory is null ? null : ReadScript(Path.Combine(directory, relativePath));
    }

    private static string? ReadScript(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var info = new FileInfo(path);
            if (info.Length is <= 0 or > MaxScriptChars)
            {
                return null;
            }

            return File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException)
        {
            return null;
        }
    }

    private static string? Locate()
    {
        foreach (var candidate in Candidates())
        {
            if (candidate.Length > 0 && File.Exists(Path.Combine(candidate, "katex.min.js")))
            {
                return candidate;
            }
        }

        return null;
    }

    private static IEnumerable<string> Candidates()
    {
        if (AssetDirectory is { Length: > 0 } configured)
        {
            yield return configured;
        }

        yield return Path.Combine(AppContext.BaseDirectory, "Assets", "katex");

        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (appData.Length > 0)
        {
            yield return Path.Combine(appData, "Glyphix", "assets", "katex");
        }
    }

    /// <summary>
    /// 页面内的渲染脚本：公式块整块替换成 MathML，正文里的行内公式交给 auto-render。
    /// 渲染失败时保留原始 LaTeX 文本，不抛异常、不留空白。
    /// </summary>
    private const string RenderScript = """
        (function () {
          if (typeof katex === 'undefined') { return; }
          var root = document.querySelector('main.document') || document.body;
          var blocks = root.querySelectorAll('pre.block.formula');
          for (var i = 0; i < blocks.length; i++) {
            var pre = blocks[i];
            var tex = (pre.textContent || '').trim();
            if (!tex) { continue; }
            var host = document.createElement('div');
            host.className = 'block formula math';
            try {
              katex.render(tex, host, { displayMode: true, throwOnError: false, output: 'mathml' });
            } catch (e) {
              continue;
            }
            pre.parentNode.replaceChild(host, pre);
          }
          if (typeof renderMathInElement === 'function') {
            renderMathInElement(root, {
              delimiters: [
                { left: '$$', right: '$$', display: true },
                { left: '\\[', right: '\\]', display: true },
                { left: '\\(', right: '\\)', display: false },
                { left: '$', right: '$', display: false }
              ],
              throwOnError: false,
              output: 'mathml',
              ignoredTags: ['script', 'noscript', 'style', 'textarea', 'pre', 'code', 'option']
            });
          }
        })();
        """;
}
