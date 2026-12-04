using System.Diagnostics;
using System.Globalization;
using System.Text;
using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
using Glyphix.Media.Orientation;
using Glyphix.Media.PaddleOcrVl;
using Glyphix.Media.PpLayout;
using SkiaSharp;
using Microsoft.Extensions.Logging;

namespace Glyphix.Media.LlamaCpp;

/// <summary>
/// GGUF 多模态 OCR 引擎的通用实现：本机 llama-server + 多模态 chat completions。
/// 图像预处理、输出解析、服务托管复用 <see cref="Glyphix.Media.PaddleOcrVl"/> 下的通用件；
/// 各模型只在别名、提示词、启动参数与 meta 文件名上不同（由派生类传入）。
/// 模型目录按 <c>{ModelDirectory}/{engineId}/{modelId}/{version}/</c> 定位，主模型取最大的
/// 非 mmproj GGUF，视觉投影取文件名含 <c>mmproj</c> 的 GGUF。
/// </summary>
public class LlamaCppOcrEngine : IOcrEngine, IDisposable
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".webp", ".tif", ".tiff"
    };

    private readonly MediaOptions _mediaOptions;
    private readonly ILogger _logger;
    private readonly LlamaServerOptions _defaults;
    private readonly string _metaFileName;
    private readonly string _displayName;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private LlamaServerHost? _host;
    private PaddleOcrVlModelFiles? _files;
    private LlamaServerOptions _options;
    private bool _layoutUnsupported;
    private bool _layoutUnavailableLogged;
    private bool _layoutDetectorResolved;
    private PpDocLayoutDetector? _layoutDetector;
    private bool _orientationResolved;
    private DocOrientationClassifier? _orientationClassifier;
    private bool _disposed;

    protected LlamaCppOcrEngine(
        EngineDescriptor descriptor,
        MediaOptions mediaOptions,
        ILogger logger,
        LlamaServerOptions defaults,
        string metaFileName,
        string displayName)
    {
        Descriptor = descriptor;
        _mediaOptions = mediaOptions;
        _logger = logger;
        _defaults = defaults;
        _metaFileName = metaFileName;
        _displayName = displayName;
        _options = defaults;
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

        var stopwatch = Stopwatch.StartNew();

        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await EnsureServerAsync(parameters, token).ConfigureAwait(false);
            progress?.Report(new OcrProgress(1, 1, 0.2, OcrStage.Preparing));

            var maxPixels = ReadIntOption(parameters, "maxPixels") ?? _options.MaxImagePixels;
            var minPixels = ReadIntOption(parameters, "minPixels") ?? _options.MinImagePixels;
            var autoRotate = EngineOptionReader.ReadBool(parameters.EngineOptions, "autoRotate")
                             ?? _options.AutoRotate;
            var image = await Task.Run(
                () => PaddleOcrVlImage.Prepare(input.SourcePath, minPixels, maxPixels, autoRotate),
                token).ConfigureAwait(false);

            // 方向分类（PaddleOCR）恒开启：在版面检测与逐区域识别之前把倒置/侧置的页面转正。
            progress?.Report(new OcrProgress(1, 1, 0.25, OcrStage.Orientation));
            image = await Task.Run(() => Straighten(image), token).ConfigureAwait(false);

            progress?.Report(new OcrProgress(1, 1, 0.3, OcrStage.Layout));

            var prompt = ResolveEngineOption(parameters, "prompt") ?? _options.Prompt;
            var request = PaddleOcrVlRequest
                .FromOptions(_options, prompt)
                .ApplyOverrides(parameters.EngineOptions);

            IReadOnlyList<OcrBlock> blocks;
            string text;
            string source;

            var layoutSource = ResolveLayoutSource(parameters);
            var regionResult = layoutSource == LayoutSource.None
                ? null
                : await TryRecognizeByRegionsAsync(image, request, parameters, layoutSource, progress, token)
                    .ConfigureAwait(false);

            if (regionResult is { } pipeline)
            {
                blocks = pipeline.Blocks;
                text = pipeline.RawOutput;
                source = layoutSource == LayoutSource.PpDocLayout
                    ? "版面(ONNX)+逐区域识别"
                    : "版面(提示词)+逐区域识别";
            }
            else
            {
                progress?.Report(new OcrProgress(1, 1, 0.4, OcrStage.Recognition));
                text = await RequestAsync(
                        image.Png,
                        request,
                        token,
                        CharProgress(progress, 0.4, 0.45))
                    .ConfigureAwait(false);
                blocks = PaddleOcrVlOutputParser.ParseResult(text, image.Width, image.Height, out var structured);
                source = structured ? "结构化 JSON" : "Markdown";
            }

            progress?.Report(new OcrProgress(1, 1, 0.9, OcrStage.Postprocess));

            _logger.LogInformation(
                "识别解析完成：来源 {Source}，{Count} 个块，页面 {Width}×{Height}，原始输出 {RawLength} 字符",
                source,
                blocks.Count,
                image.Width,
                image.Height,
                text.Length);

            var page = new OcrPage(1, image.Width, image.Height, blocks);
            progress?.Report(new OcrProgress(1, 1, 1, OcrStage.Finalizing));

            stopwatch.Stop();
            return new OcrResult(
                Path.GetFileNameWithoutExtension(input.SourcePath),
                Descriptor.Id,
                Descriptor.Version,
                parameters.Language,
                [page],
                stopwatch.Elapsed,
                null,
                [])
            {
                RawOutput = text
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task EnsureServerAsync(EffectiveOcrParameters parameters, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var preferredModel = ResolveEngineOption(parameters, "model");
        var files = PaddleOcrVlModelLocator.Resolve(_mediaOptions.ModelDirectory, Descriptor, preferredModel)
                    ?? throw new OcrEngineException("Engine.Error.ModelNotInstalled", detail: Descriptor.Id);

        if (_host is not null && _files is not null
            && string.Equals(_files.Directory, files.Directory, StringComparison.Ordinal))
        {
            return;
        }

        await StopServerAsync().ConfigureAwait(false);

        _options = LlamaServerOptions.Load(files.Directory, _metaFileName, _defaults);

        _logger.LogInformation(
            "运行时参数：别名 {Alias}，提示词 {Prompt}，上下文 {ContextSize}，max_tokens {MaxTokens}，temperature {Temperature}，response_format {ResponseFormat}，请求超时 {Timeout}s，模型目录 {Directory}",
            _options.Alias,
            _options.Prompt,
            _options.ContextSize,
            _options.MaxTokens,
            _options.Temperature,
            _options.ResponseFormat ?? "(未设置)",
            _options.RequestTimeoutSeconds,
            files.Directory);
        var explicitServer = ResolveEngineOption(parameters, "llamaServer");
        var serverPath = LlamaServerLocator.Resolve(
                             explicitServer,
                             _options.LlamaServerPath,
                             files.Directory,
                             _mediaOptions.RuntimeDirectory)
                         ?? throw new OcrEngineException("Engine.Error.LlamaServerMissing", detail: files.Directory);

        _logger.LogInformation(
            "启动 {Engine} 运行时：{Server}（模型 {Model}，mmproj {Projector}）",
            _displayName,
            serverPath,
            files.ModelPath,
            files.ProjectorPath);

        var options = _options;

        // GPU 优先、CPU 兜底：运行时目录里有 GPU 后端库且系统驱动就绪才卸载层；
        // 清单/模型 meta 显式写了 gpuLayers 时以它为准（AutoGpuLayers 为 false）。
        var gpu = RuntimeGpuProbe.Detect(Path.GetDirectoryName(serverPath));
        var gpuLayers = options.AutoGpuLayers
            ? (gpu.Usable ? RuntimeGpuCapability.AllLayers : RuntimeGpuCapability.CpuLayers)
            : options.GpuLayers;

        _logger.LogInformation(
            "运行时 GPU 探测：后端 {Backend}，后端库 {Libraries}，驱动 {Driver} → -ngl {Layers}",
            gpu.Backend,
            gpu.Libraries.Count == 0 ? "无（CPU 版运行时）" : string.Join(", ", gpu.Libraries),
            gpu.DriverAvailable ? "就绪" : "缺失",
            gpuLayers);

        try
        {
            _host = await StartServerAsync(serverPath, files, options, gpuLayers, token).ConfigureAwait(false);
        }
        catch (OcrEngineException ex) when (gpuLayers > RuntimeGpuCapability.CpuLayers && IsStartupFailure(ex))
        {
            // GPU 版运行时的常见失败：驱动版本不匹配、显存不足、后端库缺依赖。
            // 这些情况下同一个二进制仍能纯 CPU 跑，所以原地回落，而不是让用户去换包。
            _logger.LogWarning(ex, "GPU 卸载启动失败，回落 CPU 重试（-ngl 0）");
            _host = await StartServerAsync(serverPath, files, options, RuntimeGpuCapability.CpuLayers, token)
                .ConfigureAwait(false);
        }

        _files = files;
    }

    /// <summary>
    /// 以指定卸载层数启动 llama-server。<see cref="LlamaServerOptions"/> 是 record，
    /// 用 <c>with</c> 派生一份只改层数的参数，不污染引擎持有的设置。
    /// </summary>
    private Task<LlamaServerHost> StartServerAsync(
        string serverPath,
        PaddleOcrVlModelFiles files,
        LlamaServerOptions options,
        int gpuLayers,
        CancellationToken token)
    {
        var launch = options with { GpuLayers = gpuLayers, AutoGpuLayers = false };
        return LlamaServerHost.StartAsync(
            serverPath,
            port => LlamaServerArguments.Build(files.ModelPath, files.ProjectorPath, port, launch),
            TimeSpan.FromSeconds(options.StartupTimeoutSeconds),
            _logger,
            token);
    }

    /// <summary>进程起不来或迟迟不 ready，都可能是 GPU 后端引起的问题，值得用 CPU 再试一次。</summary>
    private static bool IsStartupFailure(OcrEngineException exception) =>
        exception.MessageKey is "Engine.Error.LlamaServerStart" or "Engine.Error.LlamaServerTimeout";

    private async Task<string> RequestAsync(
        byte[] png,
        PaddleOcrVlRequest request,
        CancellationToken token,
        Action<int>? charsReceived = null)
    {
        var host = _host ?? throw new OcrEngineException("Engine.Error.ModelNotInstalled", detail: Descriptor.Id);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(_options.RequestTimeoutSeconds));

        try
        {
            return await PaddleOcrVlClient
                .RecognizeAsync(
                    host.BaseAddress,
                    png,
                    request,
                    timeoutCts.Token,
                    _logger,
                    charsReceived)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new OcrEngineException(
                "Engine.Error.LlamaServerTimeout",
                detail: $"识别超时（{_options.RequestTimeoutSeconds}s）");
        }
        catch (HttpRequestException ex)
        {
            throw new OcrEngineException("Engine.Error.Inference", detail: ex.Message);
        }
    }

    /// <summary>
    /// 把流式返回的「已接收字符数」折算成进度区间内的位置：<paramref name="start"/> 起、
    /// 最多推进 <paramref name="span"/> 的 95%（余下的等请求真正结束），并按 1% 粒度节流，
    /// 避免逐 token 刷 UI。<paramref name="progress"/> 为空时返回 null，走原来的整包读取。
    /// </summary>
    private static Action<int>? CharProgress(
        IProgress<OcrProgress>? progress,
        double start,
        double span,
        int expectedChars = 512)
    {
        if (progress is null)
        {
            return null;
        }

        var reported = -1;
        return chars =>
        {
            var local = Math.Min((double)chars / Math.Max(expectedChars, 1), 0.95);
            var percent = (int)((start + (span * local)) * 100);
            if (percent <= reported)
            {
                return;
            }

            reported = percent;
            progress.Report(new OcrProgress(1, 1, percent / 100d, OcrStage.Recognition));
        };
    }

    /// <summary>版面检测提示词：只要求类型与框，不要求正文（两阶段流水线第一步）。</summary>
    protected virtual string LayoutPrompt => """
        Detect the layout regions of the page and output them as a JSON array.
        Example of the expected output (replace the numbers with real values):
        [
          {"type": "title_1", "bbox": [120, 180, 640, 240]},
          {"type": "text", "bbox": [120, 260, 640, 520]},
          {"type": "table", "bbox": [120, 560, 640, 900]}
        ]
        Use exactly one of these labels: title_1, title_2, text, table, formula, list, header, footer, chart, image, seal.
        bbox must be pixel coordinates of the input image. Do not output the recognized text.
        """;

    /// <summary>模型参数（子类据此选择官方任务提示词）。</summary>
    protected LlamaServerOptions Options => _options;

    /// <summary>
    /// 是否具备「让 VLM 按提示词输出区域框」的能力。默认关闭：
    /// 当前接入的区域级识别模型（PaddleOCR-VL / MiniCPM-OCR）不输出坐标，
    /// 只有具备出框能力的模型才由子类打开；没有版面模型时保持整页识别。
    /// </summary>
    protected virtual bool SupportsPromptLayout => false;

    /// <summary>
    /// 区域识别提示词：按原始标签与开关取模型参数里的官方任务提示词；
    /// 返回空串表示跳过该区域（例如关闭了印章识别）。
    /// </summary>
    protected virtual string PromptForRegion(PaddleOcrVlRegion region, bool recognizeSeals, bool recognizeCharts)
    {
        var type = region.Type?.ToLowerInvariant() ?? string.Empty;

        if (type.Contains("chart", StringComparison.Ordinal))
        {
            return recognizeCharts ? _options.ChartPrompt : _options.TextPrompt;
        }

        if (type.Contains("seal", StringComparison.Ordinal) || type.Contains("stamp", StringComparison.Ordinal))
        {
            return recognizeSeals ? _options.SealPrompt : string.Empty;
        }

        return region.Kind switch
        {
            OcrBlockKind.Table or OcrBlockKind.KeyValue => _options.TablePrompt,
            OcrBlockKind.Formula => _options.FormulaPrompt,
            // 图片区域与区域开关解耦：固定用 ImagePrompt，留空表示按普通文本处理
            OcrBlockKind.Image => string.IsNullOrWhiteSpace(_options.ImagePrompt)
                ? _options.TextPrompt
                : _options.ImagePrompt,
            _ => _options.TextPrompt
        };
    }

    /// <summary>
    /// 版面来源：「保留版面结构」开启后，优先用真实版面模型（PP-DocLayoutV3）出框；
    /// 没有版面模型时，仅对具备提示词出框能力的模型让 VLM 出框，否则整页识别。
    /// </summary>
    private LayoutSource ResolveLayoutSource(EffectiveOcrParameters parameters)
    {
        if (!parameters.PreserveLayout)
        {
            return LayoutSource.None;
        }

        if (EnsureLayoutDetector() is not null)
        {
            return LayoutSource.PpDocLayout;
        }

        if (SupportsPromptLayout && !_layoutUnsupported)
        {
            return LayoutSource.Model;
        }

        if (!_layoutUnavailableLogged)
        {
            _layoutUnavailableLogged = true;
            _logger.LogWarning(
                "「保留版面结构」已开启，但未找到 PP-DocLayoutV3 版面模型且模型不支持提示词出框，本任务按整页识别");
        }

        return LayoutSource.None;
    }

    /// <summary>懒加载 PP-DocLayout（V3 / V4）；未下载或加载失败时返回 null 并记住结果。</summary>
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
            _logger.LogDebug(
                "未找到版面模型（约定目录 {Roots}）",
                string.Join(
                    " / ",
                    Path.Combine(_mediaOptions.ModelDirectory ?? string.Empty, PpDocLayoutModelLocator.V4EngineFolderName),
                    Path.Combine(_mediaOptions.ModelDirectory ?? string.Empty, PpDocLayoutModelLocator.EngineFolderName),
                    Path.Combine(_mediaOptions.ModelDirectory ?? string.Empty, PpDocLayoutModelLocator.FolderName)));
            return null;
        }

        try
        {
            _layoutDetector = new PpDocLayoutDetector(path, _logger);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "版面模型加载失败，将不使用 ONNX 版面：{Path}", path);
            _layoutDetector = null;
        }

        return _layoutDetector;
    }

    /// <summary>
    /// 识别前把页面摆正（恒开启，在版面检测与逐区域识别之前）：优先用 PaddleOCR 文档方向分类模型，
    /// 模型缺失时回落到文字行投影启发式。
    /// </summary>
    private PaddleOcrVlImageData Straighten(PaddleOcrVlImageData image)
    {
        using var bitmap = SKBitmap.Decode(image.Png);
        if (bitmap is null)
        {
            return image;
        }

        var degrees = 0;
        var classifierUsed = false;
        var classifier = EnsureOrientationClassifier();

        if (classifier is not null)
        {
            try
            {
                degrees = classifier.DetectCorrection(bitmap);
                classifierUsed = true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "方向分类失败，回落到文字行投影启发式");
            }
        }

        if (!classifierUsed)
        {
            degrees = PageOrientationDetector.DetectClockwiseDegrees(bitmap);
        }

        if (degrees == 0)
        {
            return image;
        }

        using var rotated = ImageRotation.Rotate(bitmap, degrees);
        _logger.LogInformation("方向分类：页面顺时针旋转 {Degrees}° 后识别", degrees);
        return new PaddleOcrVlImageData(
            ImageRotation.EncodePng(rotated),
            rotated.Width,
            rotated.Height);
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
    /// 两阶段流水线：先拿版面区域（ONNX 版面模型或 VLM 出框），再逐区域裁剪并按类型识别，
    /// 从而同时得到真实坐标与文本。任一步失败都返回 null，由整页识别兜底。
    /// </summary>
    private async Task<(IReadOnlyList<OcrBlock> Blocks, string RawOutput)?> TryRecognizeByRegionsAsync(
        PaddleOcrVlImageData image,
        PaddleOcrVlRequest request,
        EffectiveOcrParameters parameters,
        LayoutSource layoutSource,
        IProgress<OcrProgress>? progress,
        CancellationToken token)
    {
        IReadOnlyList<PaddleOcrVlRegion> regions;
        var raw = new StringBuilder();

        if (layoutSource == LayoutSource.PpDocLayout)
        {
            var detector = EnsureLayoutDetector();
            if (detector is null)
            {
                return null;
            }

            var layoutWatch = Stopwatch.StartNew();
            IReadOnlyList<PpDocLayoutBox> layoutBoxes;
            try
            {
                var threshold = ReadDoubleOption(parameters, "layoutThreshold")
                                ?? _options.LayoutScoreThreshold;
                layoutBoxes = detector.Detect(image.Png, image.Width, image.Height, (float)threshold);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // 模型结构不匹配或推理失败：停用版面模型，本页回落到整页识别。
                try
                {
                    _layoutDetector?.Dispose();
                }
                catch (Exception disposeError)
                {
                    _logger.LogDebug(disposeError, "释放版面模型失败");
                }

                _layoutDetector = null;
                _logger.LogWarning(ex, "版面检测失败，回落到整页识别");
                return null;
            }

            layoutWatch.Stop();

            if (layoutBoxes.Count == 0)
            {
                _logger.LogInformation(
                    "版面模型未检出区域（耗时 {Elapsed} ms），回落到整页识别",
                    layoutWatch.ElapsedMilliseconds);
                return null;
            }

            regions =
            [
                .. layoutBoxes.Select(box => new PaddleOcrVlRegion(
                    box.Kind, box.Level, box.X, box.Y, box.Width, box.Height, box.Order)
                {
                    Type = box.Label
                })
            ];

            raw.AppendLine($"--- 版面（PP-DocLayoutV3）：{regions.Count} 个区域，{layoutWatch.ElapsedMilliseconds} ms ---");

            _logger.LogInformation(
                "版面模型检出 {Count} 个区域，耗时 {Elapsed} ms",
                regions.Count,
                layoutWatch.ElapsedMilliseconds);
        }
        else
        {
            var layoutRequest = request with
            {
                Prompt = LayoutPrompt,
                Temperature = 0,
                TopP = 1,
                TopK = 0,
                RepeatPenalty = 1,
                MaxTokens = Math.Max(request.MaxTokens, _options.LayoutMaxTokens)
            };

            string layout;
            try
            {
                layout = await RequestAsync(image.Png, layoutRequest, token).ConfigureAwait(false);
            }
            catch (OcrEngineException ex) when (!token.IsCancellationRequested)
            {
                _logger.LogWarning("版面阶段失败，回落到整页识别：{Detail}", ex.Message);
                return null;
            }

            if (!PaddleOcrVlStructuredParser.TryParseRegions(layout, image.Width, image.Height, out regions))
            {
                _logger.LogInformation("版面阶段未解析出区域（{Length} 字符），回落到整页识别", layout.Length);
                return null;
            }

            if (!PaddleOcrVlLayoutGuard.IsPlausible(regions, image.Width, image.Height, out var reason))
            {
                _logger.LogWarning(
                    "版面阶段结果不可用（{Reason}），本页回落到整页识别，并在本次会话内跳过提示词版面",
                    reason);
                _layoutUnsupported = true;
                return null;
            }

            raw.AppendLine(layout).AppendLine("--- 逐区域识别 ---");
        }

        var minRegion = _options.LayoutMinRegionPixels;
        var usable = regions
            .Where(region => region.Width >= minRegion && region.Height >= minRegion)
            .Take(_options.MaxRegionRequests)
            .ToList();

        if (usable.Count == 0)
        {
            _logger.LogInformation("版面阶段的区域全部过小，回落到整页识别");
            return null;
        }

        var recognizeSeals = EngineOptionReader.ReadBool(parameters.EngineOptions, "recognizeSeals")
                             ?? _options.RecognizeSeals;
        var recognizeCharts = EngineOptionReader.ReadBool(parameters.EngineOptions, "recognizeCharts")
                              ?? _options.RecognizeCharts;

        var crops = PaddleOcrVlImage.CropAll(
            image.Png,
            [.. usable.Select(region => (region.X, region.Y, region.Width, region.Height))],
            _options.RegionCropMargin);

        _logger.LogInformation(
            "版面阶段得到 {Used} 个可用区域（共 {Total} 个），印章 {Seals}，图表 {Charts}，开始逐区域识别",
            usable.Count,
            regions.Count,
            recognizeSeals ? "开" : "关",
            recognizeCharts ? "开" : "关");

        var blocks = new List<OcrBlock>(usable.Count);

        for (var index = 0; index < usable.Count; index++)
        {
            token.ThrowIfCancellationRequested();

            var region = usable[index];
            var crop = crops[index];
            if (crop.Png.Length == 0)
            {
                continue;
            }

            var regionStart = 0.3 + (0.6 * index / usable.Count);
            progress?.Report(new OcrProgress(1, 1, regionStart, OcrStage.Recognition));

            var regionPrompt = PromptForRegion(region, recognizeSeals, recognizeCharts);
            if (regionPrompt.Length == 0)
            {
                _logger.LogDebug("区域 {Index}（{Type}）按开关跳过", index + 1, region.Type);
                continue;
            }

            _logger.LogDebug(
                "区域 {Index}/{Count}：类型 {Type} → {Kind}，框 [{X},{Y},{Width}×{Height}]，提示词 {Prompt}",
                index + 1,
                usable.Count,
                region.Type ?? "(无)",
                region.Kind,
                (int)region.X,
                (int)region.Y,
                (int)region.Width,
                (int)region.Height,
                regionPrompt);

            var regionRequest = request with { Prompt = regionPrompt };

            string text;
            try
            {
                text = await RequestAsync(
                        crop.Png,
                        regionRequest,
                        token,
                        CharProgress(progress, regionStart, 0.6 / usable.Count, expectedChars: 256))
                    .ConfigureAwait(false);
            }
            catch (OcrEngineException ex) when (!token.IsCancellationRequested)
            {
                _logger.LogWarning(
                    "区域 {Index}/{Count}（{Kind}）识别失败：{Detail}",
                    index + 1,
                    usable.Count,
                    region.Kind,
                    ex.Message);
                continue;
            }

            raw.Append('[').Append(region.Kind).Append("] ").AppendLine(text);

            var content = NormalizeRegionText(region.Kind, text);
            if (content.Length == 0)
            {
                continue;
            }

            blocks.Add(new OcrBlock(content, region.X, region.Y, region.Width, region.Height, null, region.Kind)
            {
                Level = region.Level,
                ReadingOrder = region.ReadingOrder
            });
        }

        if (blocks.Count == 0)
        {
            _logger.LogInformation("逐区域识别没有拿到文本，回落到整页识别");
            return null;
        }

        return (blocks, raw.ToString());
    }

    /// <summary>区域识别结果归一：去掉包裹的代码围栏，表格把 OTSL / HTML 转成 Markdown 管道表格。</summary>
    private static string NormalizeRegionText(OcrBlockKind kind, string text)
    {
        var value = StripCodeFence(text.Trim());
        if (value.Length == 0)
        {
            return string.Empty;
        }

        return kind is OcrBlockKind.Table or OcrBlockKind.KeyValue or OcrBlockKind.Image
            ? PaddleOcrVlOutputParser.ConvertTables(value)
            : value;
    }

    private static string StripCodeFence(string text)
    {
        if (!text.StartsWith("```", StringComparison.Ordinal))
        {
            return text;
        }

        var firstBreak = text.IndexOf('\n');
        if (firstBreak < 0)
        {
            return text;
        }

        var body = text[(firstBreak + 1)..];
        var closing = body.LastIndexOf("```", StringComparison.Ordinal);
        return (closing >= 0 ? body[..closing] : body).Trim();
    }

    private async Task StopServerAsync()
    {
        var host = _host;
        _host = null;
        _files = null;

        if (host is not null)
        {
            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static string? ResolveEngineOption(EffectiveOcrParameters parameters, string key) =>
        parameters.EngineOptions.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : null;

    /// <summary>读取整数型引擎选项；缺失或非法时返回 null（沿用模型默认）。</summary>
    private static int? ReadIntOption(EffectiveOcrParameters parameters, string key) =>
        int.TryParse(ResolveEngineOption(parameters, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    /// <summary>读取浮点型引擎选项；缺失或非法时返回 null（沿用模型默认）。</summary>
    private static double? ReadDoubleOption(EffectiveOcrParameters parameters, string key) =>
        double.TryParse(
            ResolveEngineOption(parameters, key),
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out var value)
        && double.IsFinite(value)
            ? value
            : null;

    /// <summary>版面来源：不保留版面（整页识别）/ PP-DocLayout ONNX / VLM 提示词出框。</summary>
    private enum LayoutSource
    {
        None,
        PpDocLayout,
        Model
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        _layoutDetector?.Dispose();
        _layoutDetector = null;

        _orientationClassifier?.Dispose();
        _orientationClassifier = null;

        try
        {
            if (_gate.Wait(TimeSpan.FromSeconds(5)))
            {
                try
                {
                    StopServerAsync().ConfigureAwait(false).GetAwaiter().GetResult();
                }
                finally
                {
                    _gate.Release();
                }
            }
        }
        catch (ObjectDisposedException)
        {
            // 已释放，忽略
        }
    }
}
