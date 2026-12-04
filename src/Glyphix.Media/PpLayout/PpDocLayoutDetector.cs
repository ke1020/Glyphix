using Glyphix.Core.Contracts;
using Glyphix.Media.Interop;
using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace Glyphix.Media.PpLayout;

/// <summary>
/// PP-DocLayout（V3 / V4，ONNX）版面检测：固定 800×800 输入。
/// 模型为 PaddleDetection 导出（内置 NMS），输入为 <c>image</c> + <c>im_shape</c> + <c>scale_factor</c>，
/// 主输出是 <c>[N, 7]</c> 检测表（类别、分数、归一化 xyxy），后处理见 <see cref="PpDocLayoutDecoder"/>。
/// </summary>
internal sealed class PpDocLayoutDetector : IDisposable
{
    private const int InputSize = 800;
    private const float DefaultThreshold = 0.5f;

    private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear, SKMipmapMode.None);

    private readonly InferenceSession _session;
    private readonly string _imageInput;
    private readonly (string Name, float Value)[] _auxiliaryInputs;
    private readonly string? _detectionOutput;
    private readonly ILogger _logger;
    private bool _disposed;

    public PpDocLayoutDetector(string modelPath, ILogger logger)
    {
        _logger = logger;
        OnnxNativeLibrary.EnsureInstalled();

        var options = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 8)
        };

        _session = new InferenceSession(modelPath, options);

        _imageInput = ResolveImageInput(out var auxiliary);
        _auxiliaryInputs = auxiliary;
        _detectionOutput = ResolveDetectionOutput();

        _logger.LogInformation(
            "版面模型已加载：{Path}，输入 {Input}，辅助输入 {Auxiliary}，检测输出 {Output}",
            modelPath,
            _imageInput,
            string.Join(", ", _auxiliaryInputs.Select(item => item.Name)),
            _detectionOutput ?? "—");

        if (_detectionOutput is null)
        {
            _logger.LogWarning(
                "版面模型没有 [N, C] 检测输出，实际输出：{Outputs}",
                string.Join(", ", _session.OutputMetadata.Select(item => item.Key)));
        }
    }

    /// <summary>对页面图做版面检测，坐标直接落在页面像素空间（与送入模型的页面图一致）。</summary>
    public IReadOnlyList<PpDocLayoutBox> Detect(
        byte[] imageBytes,
        int pageWidth,
        int pageHeight,
        float threshold = DefaultThreshold)
    {
        if (_detectionOutput is null)
        {
            return [];
        }

        using var source = SKBitmap.Decode(imageBytes)
                           ?? throw new OcrEngineException("Engine.Error.UnsupportedFormat", detail: "版面输入解码失败");

        var image = new DenseTensor<float>(Preprocess(source), [1, 3, InputSize, InputSize]);
        var inputs = new List<NamedOnnxValue>(1 + _auxiliaryInputs.Length)
        {
            NamedOnnxValue.CreateFromTensor(_imageInput, image)
        };

        // im_shape = 输入高宽，scale_factor = 相对原图的缩放比（这里已直接缩放到 800×800）。
        foreach (var (name, value) in _auxiliaryInputs)
        {
            inputs.Add(NamedOnnxValue.CreateFromTensor(
                name,
                new DenseTensor<float>(new[] { value, value }, [1, 2])));
        }

        using var results = _session.Run(inputs, [_detectionOutput]);
        var table = results[0].AsTensor<float>();
        var rows = table.Dimensions[0];
        var columns = table.Dimensions[^1];

        // scale_factor 固定为 1：输出坐标落在 800×800 输入空间，换算成归一化后再映射到页面。
        var decoded = PpDocLayoutDecoder.Decode(
            table.ToArray(),
            columns,
            rows,
            pageWidth,
            pageHeight,
            threshold,
            coordinateScale: 1f / InputSize);

        _logger.LogDebug(
            "版面检测：{Count} 个区域（阈值 {Threshold}，候选 {Rows}）",
            decoded.Count,
            threshold,
            rows);

        return decoded;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _session.Dispose();
    }

    /// <summary>取 <c>[N, 3, H, W]</c> 图像输入，其余 <c>[N, 2]</c> 元信息输入按名称取值。</summary>
    private string ResolveImageInput(out (string Name, float Value)[] auxiliary)
    {
        var metadata = _session.InputMetadata;
        var image = metadata.FirstOrDefault(
            item => item.Value.Dimensions.Length == 4
                    && item.Key.Contains("image", StringComparison.OrdinalIgnoreCase));

        var imageName = image.Key;
        if (imageName is null)
        {
            var fallback = metadata.FirstOrDefault(item => item.Value.Dimensions.Length == 4);
            imageName = fallback.Key
                        ?? throw new OcrEngineException(
                            "Engine.Error.Inference",
                            detail: "版面模型没有 4 维图像输入");
        }

        auxiliary = metadata
            .Where(item => item.Key != imageName && item.Value.Dimensions.Length == 2)
            .Select(item => (item.Key, AuxiliaryValue(item.Key)))
            .ToArray();

        return imageName;
    }

    private static float AuxiliaryValue(string name) =>
        name.Contains("scale", StringComparison.OrdinalIgnoreCase) ? 1f : InputSize;

    /// <summary>主检测输出：rank 2 且列数不含类别/分数/坐标以外的冗余通道，按列数从大到小取第一个。</summary>
    private string? ResolveDetectionOutput() =>
        _session.OutputMetadata
            .Where(item => item.Value.Dimensions.Length == 2)
            .Where(item => item.Value.Dimensions[^1] < 0
                           || item.Value.Dimensions[^1] >= PpDocLayoutDecoder.MinimumColumns)
            .Select(item => item.Key)
            .FirstOrDefault()
        ?? _session.OutputMetadata.FirstOrDefault(item => item.Value.Dimensions.Length == 2).Key;

    private static float[] Preprocess(SKBitmap source)
    {
        using var resized = new SKBitmap(new SKImageInfo(InputSize, InputSize, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(resized))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawBitmap(
                source,
                new SKRect(0, 0, source.Width, source.Height),
                new SKRect(0, 0, InputSize, InputSize),
                Sampling);
        }

        var pixels = resized.Pixels;
        var plane = InputSize * InputSize;
        var buffer = new float[plane * 3];
        for (var index = 0; index < pixels.Length && index < plane; index++)
        {
            var color = pixels[index];
            buffer[index] = color.Red / 255f;
            buffer[plane + index] = color.Green / 255f;
            buffer[(2 * plane) + index] = color.Blue / 255f;
        }

        return buffer;
    }
}
