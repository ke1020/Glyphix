// PDFium 的托管封装在 Win/Linux/macOS 都有原生库，但项目目标框架不带平台后缀，
// 平台分析器无法推断，逐个调用点抑制比给整个 Media 层标注平台更准确。
#pragma warning disable CA1416

using Glyphix.Core.Contracts;
using Microsoft.Extensions.Logging;
using PDFtoImage;
using SkiaSharp;

namespace Glyphix.Media.Pdf;

/// <summary>PDF 的一页渲染结果：页码从 1 起，路径指向落盘的 PNG。</summary>
public sealed record PdfPageImage(int PageNumber, string ImagePath, int Width, int Height);

/// <summary>
/// PDF → 页位图。识别管线本身只吃位图，PDF 输入先在这里栅格化，
/// 之后每页都走与图片完全相同的引擎链路（见设计文档 PDF 一节）。
/// </summary>
public interface IPdfPageRenderer
{
    /// <summary>按扩展名判断是否为 PDF 输入（大小写不敏感）。</summary>
    bool IsPdf(string path);

    /// <summary>读取页数；文件损坏或无权限时抛 <see cref="OcrEngineException"/>。</summary>
    int GetPageCount(string path);

    /// <summary>
    /// 把指定页码（1 起，升序）渲染成 PNG 落到 <paramref name="outputDirectory"/>。
    /// 页码为空表示没有有效页，直接抛可行动错误，避免静默渲染整份文档。
    /// </summary>
    IReadOnlyList<PdfPageImage> Render(
        string path,
        IReadOnlyList<int> pages,
        string outputDirectory,
        CancellationToken token);
}

/// <summary>基于 PDFium（PDFtoImage）的页渲染实现。</summary>
public sealed class PdfPageRenderer : IPdfPageRenderer
{
    private const int DefaultDpi = 200;
    private const int MinDpi = 72;
    private const int MaxDpi = 400;

    private static readonly string[] PdfExtensions = [".pdf"];

    private readonly int _dpi;
    private readonly ILogger<PdfPageRenderer> _logger;

    public PdfPageRenderer(MediaOptions options, ILogger<PdfPageRenderer> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _logger = logger;

        // DPI 决定渲染像素：太低小字识别不出来，太高既慢又占内存，默认 200 是识别与耗时的平衡点。
        _dpi = Math.Clamp(options.PdfRenderDpi ?? DefaultDpi, MinDpi, MaxDpi);
    }

    public bool IsPdf(string path) =>
        PdfExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    public int GetPageCount(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        try
        {
            using var stream = File.OpenRead(path);
            return Conversion.GetPageCount(stream);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "PDF 打开失败：{Path}", path);
            throw new OcrEngineException("Pdf.Error.OpenFailed", "PDF_OPEN_FAILED", ex.Message);
        }
    }

    public IReadOnlyList<PdfPageImage> Render(
        string path,
        IReadOnlyList<int> pages,
        string outputDirectory,
        CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);

        if (pages.Count == 0)
        {
            throw new OcrEngineException("Pdf.Error.NoPages", "PDF_NO_PAGES");
        }

        Directory.CreateDirectory(outputDirectory);
        var options = new RenderOptions(Dpi: _dpi);
        var images = new List<PdfPageImage>(pages.Count);

        foreach (var pageNumber in pages.Order())
        {
            token.ThrowIfCancellationRequested();

            // 每页单独开流：PDFium 会按页推进读取位置，复用同一个流在后续页上容易读错。
            using var stream = File.OpenRead(path);
            try
            {
                using var bitmap = Conversion.ToImage(stream, pageNumber - 1, options: options);
                var target = Path.Combine(outputDirectory, $"page-{pageNumber:D4}.png");
                using (var data = bitmap.Encode(SKEncodedImageFormat.Png, 100))
                using (var file = File.Create(target))
                {
                    data.SaveTo(file);
                }

                images.Add(new PdfPageImage(pageNumber, target, bitmap.Width, bitmap.Height));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "PDF 第 {Page} 页渲染失败：{Path}", pageNumber, path);
                throw new OcrEngineException("Pdf.Error.RenderFailed", "PDF_RENDER_FAILED", ex.Message);
            }
        }

        _logger.LogInformation("PDF 渲染完成：{Path}，{Count} 页，DPI {Dpi}", path, images.Count, _dpi);
        return images;
    }
}
