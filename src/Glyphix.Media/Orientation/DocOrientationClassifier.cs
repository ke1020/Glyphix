using Glyphix.Core.Contracts;
using Glyphix.Media.Interop;
using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace Glyphix.Media.Orientation;

/// <summary>
/// PaddleOCR 文档方向分类（PP-LCNet_x1_0_doc_ori，4 类 0/90/180/270）。
/// 输入 224×224、ImageNet 归一化；输出类别表示页面当前姿态。
/// 不同导出对「标签方向」的约定可能相反，这里不猜约定：先预测一次，
/// 再把两个相反的纠偏方向各转一次，取转正后 P(0) 更高者。
/// </summary>
internal sealed class DocOrientationClassifier : IDisposable
{
    /// <summary>PaddleX 预处理：短边缩到 256，再中心裁 224。</summary>
    private const int ResizeSide = 256;
    private const int CropSize = 224;

    /// <summary>转正后 P(0) 至少要有这个置信度，否则宁可不转。</summary>
    private const double MinUprightProbability = 0.5;

    private static readonly float[] Mean = [0.485f, 0.456f, 0.406f];
    private static readonly float[] Std = [0.229f, 0.224f, 0.225f];
    private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear, SKMipmapMode.None);

    private readonly InferenceSession _session;
    private readonly string _inputName;
    private readonly string _outputName;
    private readonly ILogger _logger;
    private bool _bgr;
    private bool _channelResolved;
    private bool _disposed;

    public DocOrientationClassifier(string modelPath, ILogger logger)
    {
        _logger = logger;
        OnnxNativeLibrary.EnsureInstalled();

        var options = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 4, 1, 4)
        };

        _session = new InferenceSession(modelPath, options);
        _inputName = _session.InputMetadata.Keys.First();
        _outputName = _session.OutputMetadata.Keys.First();

        _logger.LogInformation("方向分类模型已加载：{Path}（输入 {Input}，输出 {Output}）", modelPath, _inputName, _outputName);
    }

    /// <summary>
    /// 判断页面需要顺时针旋转多少度才能转正（0/90/180/270）；判不准时返回 0，不做旋转。
    /// </summary>
    public int DetectCorrection(SKBitmap source)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (source.Width < 32 || source.Height < 32)
        {
            return 0;
        }

        // 通道顺序取决于导出配置（RGB / BGR）：只在首次判定，取更自信的一种，之后沿用
        float[] probabilities;
        if (_channelResolved)
        {
            probabilities = Predict(source, _bgr);
        }
        else
        {
            var rgb = Predict(source, bgr: false);
            var bgr = Predict(source, bgr: true);
            _bgr = Max(bgr) > Max(rgb);
            _channelResolved = true;
            probabilities = _bgr ? bgr : rgb;
        }

        var index = ArgMax(probabilities);
        if (index <= 0)
        {
            return 0;
        }

        var angle = index * 90;

        // 90 / 270 的纠偏方向有两种相反的可能；180 只有一种
        var candidates = angle == 180
            ? new[] { 180 }
            : new[] { angle, (360 - angle) % 360 };

        var bestDegrees = 0;
        var bestScore = MinUprightProbability;

        foreach (var candidate in candidates)
        {
            using var rotated = ImageRotation.Rotate(source, candidate);
            var upright = Predict(rotated, _bgr)[0];
            if (upright > bestScore)
            {
                bestScore = upright;
                bestDegrees = candidate;
            }
        }

        if (bestDegrees == 0)
        {
            _logger.LogDebug(
                "方向分类：预测 {Angle}°，但转正后置信度不足（最高 {Score:0.00}），保持原方向",
                angle,
                bestScore);
            return 0;
        }

        _logger.LogInformation(
            "方向分类：预测 {Angle}°，纠偏 {Correct}°（转正后 P(0)={Score:0.00}）",
            angle,
            bestDegrees,
            bestScore);
        return bestDegrees;
    }

    private float[] Predict(SKBitmap source, bool bgr)
    {
        using var sample = ResizeAndCrop(source);
        var tensor = new DenseTensor<float>([1, 3, CropSize, CropSize]);
        var pixels = sample.Pixels;

        for (var y = 0; y < CropSize; y++)
        {
            for (var x = 0; x < CropSize; x++)
            {
                var color = pixels[(y * CropSize) + x];
                var first = bgr ? color.Blue / 255f : color.Red / 255f;
                var last = bgr ? color.Red / 255f : color.Blue / 255f;
                var green = color.Green / 255f;

                tensor[0, 0, y, x] = (first - Mean[0]) / Std[0];
                tensor[0, 1, y, x] = (green - Mean[1]) / Std[1];
                tensor[0, 2, y, x] = (last - Mean[2]) / Std[2];
            }
        }

        var inputs = new[] { NamedOnnxValue.CreateFromTensor(_inputName, tensor) };
        using var results = _session.Run(inputs, [_outputName]);
        var logits = results[0].AsTensor<float>().ToArray();

        if (logits.Length < 4)
        {
            throw new OcrEngineException(
                "Engine.Error.Inference",
                detail: $"方向分类输出维度异常：{logits.Length}");
        }

        return ToProbabilities(logits.AsSpan(0, 4));
    }

    /// <summary>
    /// 输出转概率：部分导出已在图内做 softmax（输出即概率），再套一次 softmax 会把 0.92 压到 0.45，
    /// 使「转正后 P(0) ≥ 0.5」恒不成立、方向分类形同关闭；只有未归一化的 logits 才做 softmax。
    /// </summary>
    internal static float[] ToProbabilities(ReadOnlySpan<float> raw)
    {
        var sum = 0f;
        foreach (var value in raw)
        {
            if (value < -1e-6f || value > 1f + 1e-6f)
            {
                return Softmax(raw);
            }

            sum += value;
        }

        return Math.Abs(sum - 1f) <= 0.05f ? raw.ToArray() : Softmax(raw);
    }

    /// <summary>短边缩到 256 后中心裁 224（PaddleX 文档方向分类的标准预处理）。</summary>
    private static SKBitmap ResizeAndCrop(SKBitmap source)
    {
        var scale = Math.Max((float)ResizeSide / source.Width, (float)ResizeSide / source.Height);
        var width = Math.Max(ResizeSide, (int)Math.Round(source.Width * scale));
        var height = Math.Max(ResizeSide, (int)Math.Round(source.Height * scale));

        using var scaled = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(scaled))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawBitmap(
                source,
                new SKRect(0, 0, source.Width, source.Height),
                new SKRect(0, 0, width, height),
                Sampling);
        }

        var left = (width - CropSize) / 2;
        var top = (height - CropSize) / 2;

        var cropped = new SKBitmap(new SKImageInfo(CropSize, CropSize, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(cropped))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawBitmap(
                scaled,
                new SKRect(left, top, left + CropSize, top + CropSize),
                new SKRect(0, 0, CropSize, CropSize),
                Sampling);
        }

        return cropped;
    }

    private static float[] Softmax(ReadOnlySpan<float> logits)
    {
        var max = float.MinValue;
        foreach (var value in logits)
        {
            max = Math.Max(max, value);
        }

        var probabilities = new float[logits.Length];
        double sum = 0;
        for (var index = 0; index < logits.Length; index++)
        {
            var value = Math.Exp(logits[index] - max);
            probabilities[index] = (float)value;
            sum += value;
        }

        for (var index = 0; index < probabilities.Length; index++)
        {
            probabilities[index] = (float)(probabilities[index] / sum);
        }

        return probabilities;
    }

    private static int ArgMax(ReadOnlySpan<float> values)
    {
        var best = 0;
        for (var index = 1; index < values.Length; index++)
        {
            if (values[index] > values[best])
            {
                best = index;
            }
        }

        return best;
    }

    private static float Max(ReadOnlySpan<float> values)
    {
        var max = float.MinValue;
        foreach (var value in values)
        {
            max = Math.Max(max, value);
        }

        return max;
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
}
