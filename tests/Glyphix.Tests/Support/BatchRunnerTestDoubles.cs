using Glyphix.Core.Contracts;
using Glyphix.Media.Pdf;
using Glyphix.Platform;

namespace Glyphix.Tests.Support;

/// <summary>PDF 渲染替身：只按页码产出路径，不碰真实 PDFium（真实渲染另有 PdfPageRendererTests）。</summary>
internal sealed class FakePdfPageRenderer : IPdfPageRenderer
{
    /// <summary>源路径 → 页数；未登记的文件按「打不开」处理。</summary>
    public Dictionary<string, int> PageCounts { get; } = new(StringComparer.Ordinal);

    public bool IsPdf(string path) =>
        string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);

    public int GetPageCount(string path) =>
        PageCounts.TryGetValue(path, out var count)
            ? count
            : throw new OcrEngineException("Pdf.Error.OpenFailed", "PDF_OPEN_FAILED");

    public IReadOnlyList<PdfPageImage> Render(
        string path,
        IReadOnlyList<int> pages,
        string outputDirectory,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return pages
            .Select(page => new PdfPageImage(page, Path.Combine(outputDirectory, $"page-{page:D4}.png"), 200, 300))
            .ToList();
    }
}

/// <summary>应用目录替身：全部落在临时目录，测试结束由调用方清理。</summary>
internal sealed class FakeAppPaths : IAppPaths
{
    public string Root { get; } = Path.Combine(
        Path.GetTempPath(), "glyphix-tests-paths", Guid.NewGuid().ToString("N"));

    public string ConfigDirectory => Path.Combine(Root, "config");

    public string DataDirectory => Path.Combine(Root, "data");

    public string CacheDirectory => Path.Combine(Root, "cache");

    public string LogDirectory => Path.Combine(Root, "logs");

    public string ModelDirectory => Path.Combine(DataDirectory, "models");

    public string BundledModelDirectory => Path.Combine(Root, "bundled-models");

    public string BundledRuntimeDirectory => Path.Combine(Root, "bundled-runtimes");

    public string DownloadDirectory => Path.Combine(DataDirectory, "downloads");

    public string StagingDirectory => Path.Combine(DataDirectory, "staging");
}
