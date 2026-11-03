using System.Diagnostics;
using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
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
        using var source = PpOcrImage.Load(input.SourcePath);

        progress?.Report(new OcrProgress(1, 1, 0.05));
        token.ThrowIfCancellationRequested();

        var boxes = Detect(source, token, progress);
        var blocks = new List<OcrBlock>(boxes.Count);
        double confidenceSum = 0;

        for (var i = 0; i < boxes.Count; i++)
        {
            token.ThrowIfCancellationRequested();

            var (text, confidence) = RecognizeBox(source, boxes[i]);
            if (!string.IsNullOrWhiteSpace(text))
            {
                blocks.Add(new OcrBlock(
                    text,
                    boxes[i].X,
                    boxes[i].Y,
                    boxes[i].Width,
                    boxes[i].Height,
                    confidence,
                    OcrBlockKind.Text));

                confidenceSum += confidence;
            }

            var fraction = 0.3 + (0.65 * (i + 1) / boxes.Count);
            progress?.Report(new OcrProgress(1, 1, fraction));
        }

        stopwatch.Stop();
        progress?.Report(new OcrProgress(1, 1, 1));

        var page = new OcrPage(1, source.Width, source.Height, blocks);
        var average = blocks.Count == 0 ? null : (double?)(confidenceSum / blocks.Count);

        _logger.LogInformation(
            "PP-OCR 完成：{File}，{Boxes} 个文本框，{Chars} 条文本，耗时 {Elapsed}ms",
            Path.GetFileName(input.SourcePath),
            boxes.Count,
            blocks.Count,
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

    private List<PpOcrBox> Detect(SKBitmap source, CancellationToken token, IProgress<OcrProgress>? progress)
    {
        using var resized = PpOcrImage.ResizeForDetection(source, _options.DetLimitSideLen);
        var tensor = PpOcrImage.ToDetectionTensor(resized);
        var dense = new DenseTensor<float>(tensor, [1, 3, resized.Height, resized.Width]);

        using var results = _detSession!.Run([NamedOnnxValue.CreateFromTensor(_detInputName, dense)]);
        var output = results.First().AsTensor<float>();
        var dimensions = output.Dimensions;
        var mapHeight = dimensions[^2];
        var mapWidth = dimensions[^1];

        progress?.Report(new OcrProgress(1, 1, 0.25));
        token.ThrowIfCancellationRequested();

        var scaleX = (float)source.Width / mapWidth;
        var scaleY = (float)source.Height / mapHeight;

        var boxes = DbPostProcessor.Decode(output.ToArray(), mapWidth, mapHeight, _options, scaleX, scaleY);
        if (boxes.Count > _options.MaxBoxes)
        {
            _logger.LogWarning("检测到 {Count} 个文本框，已截断到 {Max}", boxes.Count, _options.MaxBoxes);
            return [.. boxes.Take(_options.MaxBoxes)];
        }

        return [.. boxes];
    }

    private (string Text, double Confidence) RecognizeBox(SKBitmap source, PpOcrBox box)
    {
        using var crop = PpOcrImage.CropForRecognition(source, box, _options.RecImageHeight, _options.RecMaxWidth);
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
        _gate.Dispose();
    }
}
