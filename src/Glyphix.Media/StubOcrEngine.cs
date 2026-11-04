using System.Diagnostics;
using System.Text;
using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
using Microsoft.Extensions.Logging;

namespace Glyphix.Media;

/// <summary>
/// 引擎适配桩（Q-05：各引擎本地运行时接口未定义，未接入真实推理）。
/// 文本类文件真实读取；其它格式返回可行动失败；Debug 构建可返回演示结果以便验证 UI 全链路。
/// 运行时接入后替换本类即可，VM 与接口不受影响。
/// </summary>
public sealed class StubOcrEngine : IOcrEngine
{
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".log", ".csv", ".json", ".xml", ".yaml", ".yml"
    };

    private readonly MediaOptions _options;
    private readonly ILogger<StubOcrEngine> _logger;

    public StubOcrEngine(EngineDescriptor descriptor, MediaOptions options, ILogger<StubOcrEngine> logger)
    {
        Descriptor = descriptor;
        _options = options;
        _logger = logger;
    }

    public EngineDescriptor Descriptor { get; }

    public async Task<OcrResult> RecognizeAsync(
        OcrTaskInput input,
        EffectiveOcrParameters parameters,
        IProgress<OcrProgress>? progress,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(parameters);

        ValidateLanguage(parameters.Language);

        if (!File.Exists(input.SourcePath))
        {
            throw new OcrEngineException("Engine.Error.SourceMissing", detail: input.SourcePath);
        }

        var extension = Path.GetExtension(input.SourcePath);
        if (TextExtensions.Contains(extension))
        {
            return await RecognizeTextFileAsync(input, parameters, progress, token).ConfigureAwait(false);
        }

        if (_options.EnableDemoEngine)
        {
            return await RecognizeDemoAsync(input, parameters, progress, token).ConfigureAwait(false);
        }

        throw new OcrEngineException("Engine.Error.RuntimeUnavailable");
    }

    private void ValidateLanguage(string language)
    {
        if (string.IsNullOrWhiteSpace(language) || string.Equals(language, "auto", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var multiLanguage = Descriptor.Capabilities.HasFlag(EngineCapability.MultiLanguage);
        var supportsChinese = language.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        if (!multiLanguage && !supportsChinese)
        {
            throw new OcrEngineException("Engine.Error.LanguageUnsupported", "OCR_4102", language);
        }
    }

    private async Task<OcrResult> RecognizeTextFileAsync(
        OcrTaskInput input,
        EffectiveOcrParameters parameters,
        IProgress<OcrProgress>? progress,
        CancellationToken token)
    {
        var stopwatch = Stopwatch.StartNew();
        var lines = await File.ReadAllLinesAsync(input.SourcePath, Encoding.UTF8, token).ConfigureAwait(false);

        var blocks = new List<OcrBlock>(lines.Length);
        for (var i = 0; i < lines.Length; i++)
        {
            var text = lines[i];
            blocks.Add(new OcrBlock(
                text,
                0,
                i * 22,
                800,
                22,
                string.IsNullOrWhiteSpace(text) ? null : 1.0,
                OcrBlockKind.Text));
        }

        stopwatch.Stop();

        var page = new OcrPage(1, 800, Math.Max(22, lines.Length * 22), blocks);
        progress?.Report(new OcrProgress(1, 1, 1, OcrStage.Finalizing));

        return new OcrResult(
            Path.GetFileNameWithoutExtension(input.SourcePath),
            Descriptor.Id,
            Descriptor.Version,
            parameters.Language,
            [page],
            stopwatch.Elapsed,
            blocks.Count == 0 ? null : 1.0,
            []);
    }

    private async Task<OcrResult> RecognizeDemoAsync(
        OcrTaskInput input,
        EffectiveOcrParameters parameters,
        IProgress<OcrProgress>? progress,
        CancellationToken token)
    {
        var stopwatch = Stopwatch.StartNew();
        var pageCount = Math.Clamp((int)Math.Ceiling(new FileInfo(input.SourcePath).Length / 4096d), 1, 3);
        var pages = new List<OcrPage>(pageCount);

        for (var pageNumber = 1; pageNumber <= pageCount; pageNumber++)
        {
            token.ThrowIfCancellationRequested();
            await Task.Delay(90, token).ConfigureAwait(false);

            var blocks = pageNumber == 1 ? DemoBlocks() : DemoBlocksTail(pageNumber);
            pages.Add(new OcrPage(pageNumber, 1240, 1754, blocks));
            progress?.Report(new OcrProgress(pageNumber, pageCount, (double)pageNumber / pageCount, OcrStage.Recognition));
        }

        stopwatch.Stop();
        _logger.LogInformation("演示引擎输出：{Path} 共 {Pages} 页（未接入真实推理运行时）", input.SourcePath, pageCount);

        var warnings = new List<OcrWarning>
        {
            new(OcrWarningLevel.Warning, "DEMO_0001", "Result.Warning.DemoEngine", null)
        };

        if (pageCount >= 2)
        {
            warnings.Add(new OcrWarning(OcrWarningLevel.Warning, "DEMO_0002", "Result.Warning.LowConfidence", 2));
        }

        return new OcrResult(
            Path.GetFileNameWithoutExtension(input.SourcePath),
            Descriptor.Id,
            Descriptor.Version,
            parameters.Language,
            pages,
            stopwatch.Elapsed,
            0.987,
            warnings);
    }

    private static List<OcrBlock> DemoBlocks()
    {
        var lines = new[]
        {
            "甲方（以下简称“委托方”）：文眸科技有限公司",
            "乙方（以下简称“受托方”）：示例数据服务有限公司",
            "鉴于委托方拟委托受托方提供文档数字化与 OCR 识别服务，",
            "双方本着平等自愿、诚实信用的原则，经友好协商，达成如下协议：",
            "第一条 服务内容",
            "1.1 受托方应按照本协议约定，为委托方提供纸质文档扫描、",
            "图像预处理、文字识别（OCR）及结构化导出服务。",
            "1.2 服务范围包括但不限于合同、财务报表、会议纪要、发票等",
            "各类文档，具体以双方确认的《服务清单》为准。",
            "1.3 受托方应保证识别结果的平均准确率不低于 98.5%，",
            "并对低置信度片段进行人工复核标记。"
        };

        var blocks = new List<OcrBlock>(lines.Length);
        for (var i = 0; i < lines.Length; i++)
        {
            var isTitle = lines[i].StartsWith("第", StringComparison.Ordinal) && lines[i].Contains('条');
            blocks.Add(new OcrBlock(
                lines[i],
                96,
                120 + i * 34,
                1040,
                30,
                isTitle ? 0.995 : 0.94 + (i % 5) * 0.01,
                isTitle ? OcrBlockKind.Title : OcrBlockKind.Text));
        }

        return blocks;
    }

    private static List<OcrBlock> DemoBlocksTail(int pageNumber)
    {
        var blocks = new List<OcrBlock>
        {
            new($"第 {pageNumber} 页 · 示例内容（演示引擎生成）", 96, 120, 1040, 30, 0.99, OcrBlockKind.Title),
            new("本页内容由演示引擎生成，用于验证预览与导出链路；", 96, 160, 1040, 30, 0.72, OcrBlockKind.Text),
            new("接入真实推理运行时后此处为模型识别结果。", 96, 194, 1040, 30, 0.68, OcrBlockKind.Text)
        };

        return blocks;
    }
}
