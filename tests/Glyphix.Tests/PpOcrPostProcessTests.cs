using Glyphix.Core.Contracts;
using Glyphix.Core.Domain;
using Glyphix.Media;
using Glyphix.Media.PpOcr;
using Xunit;

namespace Glyphix.Tests;

/// <summary>PP-OCR 后处理（不依赖模型权重）的单元测试。</summary>
public sealed class PpOcrPostProcessTests
{
    [Fact]
    public void CtcDecoder_CollapsesRepeatsAndSkipsBlank()
    {
        // 类别：0=blank, 1=A, 2=B, 3=C；序列 B, B, blank, A
        const int timeSteps = 4;
        const int classCount = 4;
        int[] sequence = [2, 2, 0, 1];
        var logits = new float[timeSteps * classCount];
        for (var t = 0; t < timeSteps; t++)
        {
            for (var c = 0; c < classCount; c++)
            {
                logits[(t * classCount) + c] = c == sequence[t] ? 10f : 0f;
            }
        }

        var result = CtcDecoder.Decode(logits, timeSteps, classCount, ["A", "B", "C"]);

        Assert.Equal("BA", result.Text);
        Assert.True(result.Confidence > 0.99, $"confidence={result.Confidence}");
    }

    [Fact]
    public void CtcDecoder_ProbabilityRows_TakeMaxProbabilityAsConfidence()
    {
        // PaddleOCR 导出的 inference 模型已内置 softmax：输出行本就是概率分布，
        // 直接取该类概率；再 softmax 一次会把 0.93 压成万分之一（界面全变 0%）。
        const int timeSteps = 1;
        const int classCount = 3;
        float[] probabilities = [0.05f, 0.93f, 0.02f];   // blank / A / B

        var result = CtcDecoder.Decode(probabilities, timeSteps, classCount, ["A", "B"]);

        Assert.Equal("A", result.Text);
        Assert.Equal(0.93, result.Confidence, 6);
    }

    [Fact]
    public void CtcDecoder_AllBlank_ReturnsEmpty()
    {
        const int timeSteps = 3;
        const int classCount = 3;
        var logits = new float[timeSteps * classCount];
        for (var i = 0; i < logits.Length; i++)
        {
            logits[i] = i % classCount == 0 ? 8f : 0f;
        }

        var result = CtcDecoder.Decode(logits, timeSteps, classCount, ["A", "B"]);

        Assert.Equal(string.Empty, result.Text);
        Assert.Equal(0, result.Confidence);
    }

    [Fact]
    public void CtcDecoder_LoadCharset_KeepsBlankLineAsPlaceholder()
    {
        var path = Path.Combine(Path.GetTempPath(), "glyphix-dict-" + Guid.NewGuid().ToString("N") + ".txt");

        try
        {
            // PP-OCRv6 的 keys.txt 在第 1748 行就有空行；空行必须占位，否则其后类别索引整体前移
            File.WriteAllText(path, "A\n\nB\n", new System.Text.UTF8Encoding(false));

            var charset = CtcDecoder.LoadCharset(path);

            Assert.Equal(["A", "", "B", " "], charset);

            // 类别 3 → 字典索引 2 → "B"；跳过空行会错位成语料尾部的空格
            const int timeSteps = 1;
            const int classCount = 5;
            var logits = new float[timeSteps * classCount];
            for (var c = 0; c < classCount; c++)
            {
                logits[c] = c == 3 ? 10f : 0f;
            }

            Assert.Equal("B", CtcDecoder.Decode(logits, timeSteps, classCount, charset).Text);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void DbPostProcessor_FindsSingleBlobAndScalesToSource()
    {
        const int mapWidth = 40;
        const int mapHeight = 20;
        var probability = new float[mapWidth * mapHeight];
        Array.Fill(probability, 0.01f);

        // 10..19 x 5..9 的实心块
        for (var y = 5; y <= 9; y++)
        {
            for (var x = 10; x <= 19; x++)
            {
                probability[(y * mapWidth) + x] = 0.9f;
            }
        }

        var options = new PpOcrOptions { DetUnclipRatio = 1.6f, DetBinaryThreshold = 0.3f, DetBoxThreshold = 0.5f };
        var boxes = DbPostProcessor.Decode(probability, mapWidth, mapHeight, options, scaleX: 2f, scaleY: 2f);

        var box = Assert.Single(boxes);
        Assert.InRange(box.Score, 0.85f, 0.91f);
        Assert.InRange(box.X, 10f, 20f);
        Assert.InRange(box.Y, 4f, 11f);
        Assert.True(box.Width > 20f && box.Width < 32f, $"width={box.Width}");
        Assert.True(box.Height > 10f && box.Height < 22f, $"height={box.Height}");
    }

    [Fact]
    public void DbPostProcessor_IgnoresNoiseBelowThreshold()
    {
        const int mapWidth = 16;
        const int mapHeight = 16;
        var probability = new float[mapWidth * mapHeight];
        Array.Fill(probability, 0.05f);
        probability[(8 * mapWidth) + 8] = 0.35f; // 单像素，面积不足

        var boxes = DbPostProcessor.Decode(probability, mapWidth, mapHeight, new PpOcrOptions(), 1f, 1f);

        Assert.Empty(boxes);
    }

    [Fact]
    public void Locator_PrefersHighestVersionDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "glyphix-ppocr-" + Guid.NewGuid().ToString("N"));
        var engine = new EngineDescriptor(
            "ppocr-v6-tiny",
            "Engine.PpOcrV6Tiny.Name",
            "6.0.0",
            EngineCapability.PrintedText,
            [new ModelDescriptor("ppocr-v6-tiny", "ppocr-v6-tiny", "6.0.0", 0, string.Empty, [], ["zh-CN"], new ModelRequirements(0, false, null, null), ["win-x64"])],
            EngineRuntimeKind.NativeCpu,
            ["win-x64"]);

        try
        {
            foreach (var version in new[] { "6.0.0", "6.0.10" })
            {
                var directory = Path.Combine(root, engine.Id, "ppocr-v6-tiny", version);
                Directory.CreateDirectory(directory);
                File.WriteAllText(Path.Combine(directory, "det.onnx"), "stub");
                File.WriteAllText(Path.Combine(directory, "rec.onnx"), "stub");
                File.WriteAllText(Path.Combine(directory, "keys.txt"), "A\nB\n");
            }

            var files = PpOcrModelLocator.Resolve(root, engine);

            Assert.NotNull(files);
            Assert.EndsWith(Path.Combine("ppocr-v6-tiny", "6.0.10"), files!.Directory, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void Locator_UsesRequestedModelAndFallsBackToLastInstalled()
    {
        var root = Path.Combine(Path.GetTempPath(), "glyphix-ppocr-" + Guid.NewGuid().ToString("N"));
        var engine = new EngineDescriptor(
            "ppocr-v6",
            "Engine.PpOcrV6.Name",
            "6.0.0",
            EngineCapability.PrintedText,
            [
                new ModelDescriptor("lite", "ppocr-v6", "6.0.0", 0, string.Empty, [], ["zh-CN"], new ModelRequirements(0, false, null, null), ["win-x64"]),
                new ModelDescriptor("server", "ppocr-v6", "6.0.0", 0, string.Empty, [], ["zh-CN"], new ModelRequirements(0, false, null, null), ["win-x64"])
            ],
            EngineRuntimeKind.NativeCpu,
            ["win-x64"]);

        try
        {
            foreach (var modelId in new[] { "lite", "server" })
            {
                var directory = Path.Combine(root, engine.Id, modelId);
                Directory.CreateDirectory(directory);
                File.WriteAllText(Path.Combine(directory, "det.onnx"), "stub");
                File.WriteAllText(Path.Combine(directory, "rec.onnx"), "stub");
                File.WriteAllText(Path.Combine(directory, "keys.txt"), "A\nB\n");
            }

            // 未指定档位：清单顺序从低到高，取最后一个已安装档位
            Assert.EndsWith(Path.Combine("ppocr-v6", "server"), PpOcrModelLocator.Resolve(root, engine)!.Directory, StringComparison.Ordinal);

            // 指定档位优先
            Assert.EndsWith(Path.Combine("ppocr-v6", "lite"), PpOcrModelLocator.Resolve(root, engine, "lite")!.Directory, StringComparison.Ordinal);

            // 指定未安装档位时回退到默认档位
            Assert.EndsWith(Path.Combine("ppocr-v6", "server"), PpOcrModelLocator.Resolve(root, engine, "missing")!.Directory, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Engine_WithoutInstalledModel_ReportsModelNotInstalled()
    {
        var descriptor = new EngineDescriptor(
            "ppocr-v6-tiny",
            "Engine.PpOcrV6Tiny.Name",
            "6.0.0",
            EngineCapability.PrintedText,
            [],
            EngineRuntimeKind.NativeCpu,
            ["win-x64"]);

        var imagePath = Path.Combine(Path.GetTempPath(), "glyphix-ocr-" + Guid.NewGuid().ToString("N") + ".png");
        await File.WriteAllBytesAsync(imagePath, []);

        try
        {
            using var engine = new PpOcrEngine(
                descriptor,
                new MediaOptions { ModelDirectory = Path.Combine(Path.GetTempPath(), "glyphix-missing-models") },
                Microsoft.Extensions.Logging.Abstractions.NullLogger<PpOcrEngine>.Instance);

            var exception = await Assert.ThrowsAsync<OcrEngineException>(() => engine.RecognizeAsync(
                new OcrTaskInput(imagePath, "auto", descriptor.Id, null),
                new EffectiveOcrParameters(descriptor.Id, "auto", true, null, new Dictionary<string, string>()),
                null,
                CancellationToken.None));

            Assert.Equal("Engine.Error.ModelNotInstalled", exception.MessageKey);
        }
        finally
        {
            File.Delete(imagePath);
        }
    }
}
