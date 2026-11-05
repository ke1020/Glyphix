using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Microsoft.Extensions.Logging;

namespace Glyphix.Desktop.Services;

/// <summary>
/// 导出落盘（设计文档 §10.5）：文本格式为 UTF-8 无 BOM、LF 换行；docx / xlsx 为二进制包；失败返回可行动提示。
/// </summary>
public sealed class ExportService : IExportService
{
    private readonly ILogger<ExportService> _logger;

    public ExportService(ILogger<ExportService> logger) => _logger = logger;

    public async Task<ExportResult> ExportAsync(OcrResult result, ExportRequest request, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(request);

        var path = request.DestinationPath;

        try
        {
            // 统一走 FormatBytes：文本格式在此按 UTF-8 编码，docx / xlsx 直接得到包字节。
            var content = ExportFormatter.FormatBytes(
                result,
                request.Options,
                request.Format,
                Path.GetFileNameWithoutExtension(path));

            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await File.WriteAllBytesAsync(path, content, token).ConfigureAwait(false);

            return new ExportResult(true, path, null, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger.LogError(ex, "导出失败：{Path}", path);
            return new ExportResult(false, null, null, "Result.Export.Error.WriteFailed");
        }
    }
}
