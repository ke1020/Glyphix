using System.Diagnostics;
using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
using Glyphix.Media.Interop;
using Glyphix.Media.Orientation;
using Glyphix.Media.PaddleOcrVl;
using Glyphix.Media.PpLayout;
using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace Glyphix.Media.PpOcr;

/// <summary>
/// PP-OCR（PaddleOCR det + rec，ONNX Runtime）推理实现。
/// 模型目录必须包含 <c>det.onnx</c>、<c>rec.onnx</c> 与字典文件（<c>keys.txt</c> 等）。
/// 当前版本按轴对齐矩形处理文本框，不做过透视矫正（倾斜/弯曲文本会有精度损失）。
/// </summary>
public sealed class PpOcrEngine : IOcrEngine, IDisposable
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".webp", ".tif", ".tiff"
    };

    private readonly MediaOptions _mediaOptions;
    private readonly ILogger<PpOcrEngine> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private InferenceSession? _detSession;
    private InferenceSession? _recSession;
    private string _detInputName = "x";
    private string _recInputName = "x";
    private IReadOnlyList<string> _charset = [];
    private string? _loadedDirectory;
    private PpOcrOptions _options = new();
    private PpDocLayoutDetector? _layoutDetector;
    private bool _layoutDetectorResolved;
    private DocOrientationClassifier? _orientationClassifier;
    private bool _orientationResolved;
    private bool _disposed;

    public PpOcrEngine(EngineDescriptor descriptor, MediaOptions mediaOptions, ILogger<PpOcrEngine> logger)
    {
        Descriptor = descriptor;
        _mediaOptions = mediaOptions;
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

        if (!File.Exists(input.SourcePath))
        {
            throw new OcrEngineException("Engine.Error.SourceMissing", detail: input.SourcePath);
        }

        var extension = Path.GetExtension(input.SourcePath);
        if (!ImageExtensions.Contains(extension))
        {
            throw new OcrEngineException("Engine.Error.UnsupportedFormat", detail: extension);
        }

        // 引擎合并为“系列 + 档位”后，允许批次参数指定使用哪一档模型
        var preferredModel = parameters.EngineOptions.TryGetValue("model", out var requested) && !string.IsNullOrWhiteSpace(requested)
            ? requested
            : null;

        // 推理期间必须持有门控：档位切换会重建会话，若并发释放会打断正在执行的 Run
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            EnsureLoaded(preferredModel);

            return await Task.Run(
                () => RecognizeCore(input, parameters, progress, token),
                token).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void EnsureLoaded(string? preferredModelId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var files = PpOcrModelLocator.Resolve(_mediaOptions.ModelDirectory, Descriptor, preferredModelId)
                    ?? throw new OcrEngineException("Engine.Error.ModelNotInstalled", detail: Descriptor.Id);

        if (_detSession is not null && string.Equals(_loadedDirectory, files.Directory, StringComparison.Ordinal))
        {
            return;
        }

        DisposeSessions();

        try
        {
            // Linux/macOS 上把 ORT 的原生库按真实文件名加载（否则 DllNotFoundException 会把进程带走）。
            OnnxNativeLibrary.EnsureInstalled();

            using var options = new SessionOptions
            {
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 8)
            };

            _detSession = new InferenceSession(files.DetPath, options);
            _recSession = new InferenceSession(files.RecPath, options);
        }
        catch (OnnxRuntimeException ex)
        {
            DisposeSessions();
            _logger.LogError(ex, "加载 PP-OCR 模型失败：{Directory}", files.Directory);
            throw new OcrEngineException("Engine.Error.Inference", detail: ex.Message);
        }

        _detInputName = _detSession.InputNames.FirstOrDefault() ?? "x";
        _recInputName = _recSession!.InputNames.FirstOrDefault() ?? "x";
        _charset = CtcDecoder.LoadCharset(files.CharsetPath);
        _options = PpOcrOptions.Load(files.Directory);
        _loadedDirectory = files.Directory;

        _logger.LogInformation(
            "PP-OCR 模型已加载：{Engine} → {Directory}（字典 {Count} 项）",
            Descriptor.Id,
            files.Directory,
            _charset.Count);
    }

    private OcrResult RecognizeCore(
        OcrTaskInput input,
        EffectiveOcrParameters parameters,
        IProgress<OcrProgress>? progress,
        CancellationToken token)
    {
        var stopwatch = Stopwatch.StartNew();
        progress?.Report(new OcrProgress(1, 1, 0.02, OcrStage.Preparing));
        using var loaded = PpOcrImage.Load(input.SourcePath);

        // 方向分类（PaddleOCR）恒开启：在文本框检测、版面分组与识别之前把倒置/侧置的页面转正
        progress?.Report(new OcrProgress(1, 1, 0.05, OcrStage.Orientation));
        using var straightened = Straighten(loaded);
        var source = straightened ?? loaded;

        // 批次/任务级覆盖只影响本次识别，不污染模型级 ppocr.meta.json
        var options = _options.ApplyOverrides(parameters.EngineOptions);

        progress?.Report(new OcrProgress(1, 1, 0.1, OcrStage.Layout));
        token.ThrowIfCancellationRequested();

        var boxes = Detect(source, options, token, progress);
        var lines = new List<OcrBlock>(boxes.Count);

        for (var i = 0; i < boxes.Count; i++)
        {
            token.ThrowIfCancellationRequested();

            var (text, confidence) = RecognizeBox(source, boxes[i], options);
            if (!string.IsNullOrWhiteSpace(text))
            {
                lines.Add(new OcrBlock(
                    text,
                    boxes[i].X,
                    boxes[i].Y,
                    boxes[i].Width,
                    boxes[i].Height,
                    confidence,
                    OcrBlockKind.Text));
            }

            var fraction = 0.3 + (0.65 * (i + 1) / boxes.Count);
            progress?.Report(new OcrProgress(1, 1, fraction, OcrStage.Recognition));
        }

        // 「保留版面结构」开启时用 PP-DocLayoutV3 把文本行聚合成版面块（标题/表格/公式…）；
        // 未安装版面模型、检测失败或没有区域时，保持逐行文本块。
        progress?.Report(new OcrProgress(1, 1, 0.97, OcrStage.Postprocess));
        IReadOnlyList<OcrBlock> blocks = parameters.PreserveLayout
            ? TryGroupByLayout(source, lines, options) ?? lines
            : lines;

        stopwatch.Stop();
        progress?.Report(new OcrProgress(1, 1, 1, OcrStage.Finalizing));

        var page = new OcrPage(1, source.Width, source.Height, blocks);
        var average = Average(blocks);

        _logger.LogInformation(
            "PP-OCR 完成：{File}，{Boxes} 个文本框，{Chars} 条文本，{Layout}，平均置信度 {Confidence}，耗时 {Elapsed}ms",
            Path.GetFileName(input.SourcePath),
            boxes.Count,
            blocks.Count,
            parameters.PreserveLayout ? "版面分组" : "逐行输出",
            average is { } averageConfidence
                ? averageConfidence.ToString("P1", System.Globalization.CultureInfo.CurrentCulture)
                : "—",
            stopwatch.ElapsedMilliseconds);

        return new OcrResult(
            Path.GetFileNameWithoutExtension(input.SourcePath),
            Descriptor.Id,
            Descriptor.Version,
            parameters.Language,
            [page],
            stopwatch.Elapsed,
            average,
            []);
    }

    /// <summary>
    /// 方向分类（PaddleOCR）：恒开启，把倒置/侧置页面转正后再检测与识别。
    /// 判定为正向或模型不可用时返回 null，调用方保持原图。
    /// </summary>
    private SKBitmap? Straighten(SKBitmap source)
    {
        var degrees = 0;
        var classifierUsed = false;
        var classifier = EnsureOrientationClassifier();

        if (classifier is not null)
        {
            try
            {
                degrees = classifier.DetectCorrection(source);
                classifierUsed = true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "方向分类失败，回落到文字行投影启发式");
            }
        }

        if (!classifierUsed)
        {
            degrees = PageOrientationDetector.DetectClockwiseDegrees(source);
        }

        if (degrees == 0)
        {
            return null;
        }

        _logger.LogInformation("方向分类：页面顺时针旋转 {Degrees}° 后识别", degrees);
        return ImageRotation.Rotate(source, degrees);
    }

    /// <summary>懒加载文档方向分类模型；未安装或加载失败时返回 null 并记住结果。</summary>
    private DocOrientationClassifier? EnsureOrientationClassifier()
    {
        if (_orientationResolved)
        {
            return _orientationClassifier;
        }

        _orientationResolved = true;

        var path = OrientationModelLocator.Resolve(_mediaOptions.ModelDirectory);
        if (path is null)
        {
            _logger.LogDebug("未找到方向分类模型（models/orientation/*.onnx），回落到文字行投影启发式");
            return null;
        }

        try
        {
            _orientationClassifier = new DocOrientationClassifier(path, _logger);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "方向分类模型加载失败，回落到文字行投影启发式：{Path}", path);
            _orientationClassifier = null;
        }

        return _orientationClassifier;
    }

    /// <summary>
    /// 版面分组：整页文本行已识别完成后，用 PP-DocLayoutV3 的区域把文本行聚合成版面块。
    /// 返回 null 表示本次无法用版面（未安装模型 / 检测失败 / 无可用区域），调用方保持逐行输出。
    /// </summary>
    private IReadOnlyList<OcrBlock>? TryGroupByLayout(
        SKBitmap source,
        IReadOnlyList<OcrBlock> lines,
        PpOcrOptions options)
    {
        if (lines.Count == 0)
        {
            return null;
        }

        var detector = EnsureLayoutDetector();
        if (detector is null)
        {
            return null;
        }

        IReadOnlyList<PpDocLayoutBox> regions;
        try
        {
            regions = detector.Detect(
                PpOcrImage.EncodePng(source),
                source.Width,
                source.Height,
                options.LayoutScoreThreshold);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            DisposeLayoutDetector();
            _logger.LogWarning(ex, "版面检测失败，回落到逐行文本输出");
            return null;
        }

        var blocks = PpOcrLayoutGrouper.Group(
            regions,
            lines,
            options.LayoutMaxRegions,
            options.LayoutMinRegionPixels);

        if (blocks is null)
        {
            _logger.LogDebug("版面检测未得到可用区域，回落到逐行文本输出");
            return null;
        }

        _logger.LogInformation(
            "版面分组完成：{Regions} 个区域 → {Blocks} 个版面块（阈值 {Threshold}）",
            regions.Count,
            blocks.Count,
            options.LayoutScoreThreshold);

        return blocks;
    }

    /// <summary>懒加载 PP-DocLayoutV3；未安装或加载失败时返回 null 并记住结果。</summary>
    private PpDocLayoutDetector? EnsureLayoutDetector()
    {
        if (_layoutDetectorResolved)
        {
            return _layoutDetector;
        }

        _layoutDetectorResolved = true;

        var path = PpDocLayoutModelLocator.Resolve(_mediaOptions.ModelDirectory);
        if (path is null)
        {
            _logger.LogDebug("未找到 PP-DocLayoutV3 版面模型；保留版面结构时仍按逐行文本输出");
            return null;
        }

        try
        {
            _layoutDetector = new PpDocLayoutDetector(path, _logger);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "版面模型加载失败；保留版面结构时仍按逐行文本输出：{Path}", path);
            _layoutDetector = null;
        }

        return _layoutDetector;
    }

    private void DisposeLayoutDetector()
    {
        _layoutDetector?.Dispose();
        _layoutDetector = null;
        _layoutDetectorResolved = true;
    }

    private static double? Average(IReadOnlyList<OcrBlock> blocks)
    {
        var values = blocks
            .Where(block => block.Confidence is not null)
            .Select(block => block.Confidence!.Value)
            .ToArray();

        return values.Length == 0 ? null : values.Average();
    }

    private List<PpOcrBox> Detect(
        SKBitmap source,
        PpOcrOptions options,
        CancellationToken token,
        IProgress<OcrProgress>? progress)
    {
        using var resized = PpOcrImage.ResizeForDetection(source, options.DetLimitSideLen);
        var tensor = PpOcrImage.ToDetectionTensor(resized);
        var dense = new DenseTensor<float>(tensor, [1, 3, resized.Height, resized.Width]);

        using var results = _detSession!.Run([NamedOnnxValue.CreateFromTensor(_detInputName, dense)]);
        var output = results.First().AsTensor<float>();
        var dimensions = output.Dimensions;
        var mapHeight = dimensions[^2];
        var mapWidth = dimensions[^1];

        progress?.Report(new OcrProgress(1, 1, 0.25, OcrStage.Recognition));
        token.ThrowIfCancellationRequested();

        var scaleX = (float)source.Width / mapWidth;
        var scaleY = (float)source.Height / mapHeight;

        var boxes = DbPostProcessor.Decode(output.ToArray(), mapWidth, mapHeight, options, scaleX, scaleY);
        if (boxes.Count > options.MaxBoxes)
        {
            _logger.LogWarning("检测到 {Count} 个文本框，已截断到 {Max}", boxes.Count, options.MaxBoxes);
            return [.. boxes.Take(options.MaxBoxes)];
        }

        return [.. boxes];
    }

    private (string Text, double Confidence) RecognizeBox(SKBitmap source, PpOcrBox box, PpOcrOptions options)
    {
        using var crop = PpOcrImage.CropForRecognition(source, box, options.RecImageHeight, options.RecMaxWidth);
        var tensor = PpOcrImage.ToRecognitionTensor(crop, crop.Width);
        var dense = new DenseTensor<float>(tensor, [1, 3, crop.Height, crop.Width]);

        using var results = _recSession!.Run([NamedOnnxValue.CreateFromTensor(_recInputName, dense)]);
        var output = results.First().AsTensor<float>();
        var dimensions = output.Dimensions;

        int timeSteps;
        int classCount;
        if (dimensions.Length == 3)
        {
            timeSteps = dimensions[1];
            classCount = dimensions[2];
        }
        else if (dimensions.Length == 2)
        {
            timeSteps = dimensions[0];
            classCount = dimensions[1];
        }
        else
        {
            throw new OcrEngineException("Engine.Error.Inference", detail: $"unexpected rec output rank {dimensions.Length}");
        }

        var decoded = CtcDecoder.Decode(output.ToArray(), timeSteps, classCount, _charset);
        return (decoded.Text, decoded.Confidence);
    }

    private void DisposeSessions()
    {
        _detSession?.Dispose();
        _recSession?.Dispose();
        _detSession = null;
        _recSession = null;
        _loadedDirectory = null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DisposeSessions();
        DisposeLayoutDetector();
        _orientationClassifier?.Dispose();
        _orientationClassifier = null;
        _gate.Dispose();
    }
}
