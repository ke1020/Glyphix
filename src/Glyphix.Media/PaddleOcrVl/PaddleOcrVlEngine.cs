using System.Diagnostics;
using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
using Glyphix.Media.LlamaCpp;
using Microsoft.Extensions.Logging;

namespace Glyphix.Media.PaddleOcrVl;

/// <summary>
/// PaddleOCR-VL（GGUF）推理实现：本地 llama-server + 多模态 chat completions。
/// 模型目录需同时包含主模型 GGUF 与 <c>mmproj</c> 视觉投影 GGUF；
/// llama-server 可执行文件由 <see cref="LlamaServerLocator"/> 按优先级探测。
/// 首帧识别时拉起子进程并常驻，引擎释放或切换模型包时结束进程。
/// </summary>
public sealed class PaddleOcrVlEngine : IOcrEngine, IDisposable
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".webp", ".tif", ".tiff"
    };

    private const string MetaFileName = "paddleocr-vl.meta.json";

    /// <summary>官方 llama.cpp 用法：纯文本任务前缀 + mmproj，不需要 --jinja。</summary>
    private static readonly LlamaServerOptions Defaults = new()
    {
        Alias = "paddleocr-vl",
        Prompt = "OCR:"
    };

    private readonly MediaOptions _mediaOptions;
    private readonly ILogger<PaddleOcrVlEngine> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private LlamaServerHost? _host;
    private PaddleOcrVlModelFiles? _files;
    private LlamaServerOptions _options = Defaults;
    private bool _disposed;

    public PaddleOcrVlEngine(
        EngineDescriptor descriptor,
        MediaOptions mediaOptions,
        ILogger<PaddleOcrVlEngine> logger)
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

        var stopwatch = Stopwatch.StartNew();

        // 单进程单槽：llama-server 以 -np 1 启动，并发请求只会排队
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await EnsureServerAsync(parameters, token).ConfigureAwait(false);
            progress?.Report(new OcrProgress(1, 1, 0.2));

            var maxPixels = _options.MaxImagePixels;
            var image = await Task.Run(
                () => PaddleOcrVlImage.Prepare(input.SourcePath, maxPixels),
                token).ConfigureAwait(false);
            progress?.Report(new OcrProgress(1, 1, 0.3));

            var prompt = ResolveEngineOption(parameters, "prompt") ?? _options.Prompt;
            var text = await RequestAsync(image.Png, prompt, token).ConfigureAwait(false);
            progress?.Report(new OcrProgress(1, 1, 0.9));

            var blocks = PaddleOcrVlOutputParser.Parse(text, image.Width, image.Height);
            var page = new OcrPage(1, image.Width, image.Height, blocks);
            progress?.Report(new OcrProgress(1, 1, 1));

            stopwatch.Stop();
            return new OcrResult(
                Path.GetFileNameWithoutExtension(input.SourcePath),
                Descriptor.Id,
                Descriptor.Version,
                parameters.Language,
                [page],
                stopwatch.Elapsed,
                null,
                []);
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

        _options = LlamaServerOptions.Load(files.Directory, MetaFileName, Defaults);
        var explicitServer = ResolveEngineOption(parameters, "llamaServer");
        var serverPath = LlamaServerLocator.Resolve(
                             explicitServer,
                             _options.LlamaServerPath,
                             files.Directory,
                             _mediaOptions.RuntimeDirectory)
                         ?? throw new OcrEngineException("Engine.Error.LlamaServerMissing", detail: files.Directory);

        _logger.LogInformation(
            "启动 PaddleOCR-VL 运行时：{Server}（模型 {Model}，mmproj {Projector}）",
            serverPath,
            files.ModelPath,
            files.ProjectorPath);

        var options = _options;
        _host = await LlamaServerHost.StartAsync(
            serverPath,
            port => LlamaServerArguments.Build(files.ModelPath, files.ProjectorPath, port, options),
            TimeSpan.FromSeconds(options.StartupTimeoutSeconds),
            _logger,
            token).ConfigureAwait(false);
        _files = files;
    }

    private async Task<string> RequestAsync(byte[] png, string prompt, CancellationToken token)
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
                    prompt,
                    _options.Alias,
                    _options.MaxTokens,
                    timeoutCts.Token)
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

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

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
