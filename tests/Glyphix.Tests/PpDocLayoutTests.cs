using Glyphix.Core.Domain;
using Glyphix.Media.LlamaCpp;
using Glyphix.Media.PpLayout;
using Xunit;

namespace Glyphix.Tests;

/// <summary>PP-DocLayoutV3（ONNX 版面）解码、标签映射与模型定位。</summary>
public sealed class PpDocLayoutTests
{
    [Fact]
    public void Decode_ReadsDetectionRows()
    {
        // 每行 [class_id, score, x1, y1, x2, y2, mask_index]，坐标相对 800×800 归一化。
        float[] detections =
        [
            17f, 0.9f, 0.25f, 0.1f, 0.35f, 0.2f, 3f,   // paragraph_title
            1f, 0.8f, 0.5f, 0.6f, 0.9f, 0.8f, 7f       // algorithm
        ];

        var decoded = PpDocLayoutDecoder.Decode(detections, columns: 7, rows: 2, pageWidth: 1000, pageHeight: 1000);

        Assert.Equal(2, decoded.Count);

        var title = decoded[0];
        Assert.Equal("paragraph_title", title.Label);
        Assert.Equal(OcrBlockKind.Title, title.Kind);
        Assert.Equal(2, title.Level);
        Assert.Equal(250, title.X, 3);
        Assert.Equal(100, title.Y, 3);
        Assert.Equal(100, title.Width, 3);
        Assert.Equal(100, title.Height, 3);
        Assert.Equal(0.9f, title.Score, 3);

        var code = decoded[1];
        Assert.Equal("algorithm", code.Label);
        Assert.Equal(OcrBlockKind.Code, code.Kind);
        Assert.Equal(500, code.X, 3);
        Assert.Equal(600, code.Y, 3);
        Assert.Equal(400, code.Width, 3);
        Assert.Equal(200, code.Height, 3);
        Assert.Equal([1, 2], decoded.Select(box => box.Order));
    }

    [Fact]
    public void Decode_FiltersLowScoreAndInvalidBoxes()
    {
        float[] detections =
        [
            0f, 0.2f, 0.4f, 0.4f, 0.6f, 0.6f, 0f,   // 分数低于阈值
            0f, 0.9f, 0.5f, 0.5f, 0.5f, 0.5f, 0f,   // 宽高为 0
            2f, 0.9f, 0.4f, 0.4f, 0.6f, 0.6f, 0f    // 正常
        ];

        var decoded = PpDocLayoutDecoder.Decode(detections, columns: 7, rows: 3, pageWidth: 800, pageHeight: 600);

        var only = Assert.Single(decoded);
        Assert.Equal("aside_text", only.Label);
        Assert.Equal(OcrBlockKind.Text, only.Kind);
        Assert.Equal(160, only.Width, 3);
        Assert.Equal(120, only.Height, 3);
    }

    [Fact]
    public void Decode_SortsByPagePosition()
    {
        float[] detections =
        [
            22f, 0.9f, 0.1f, 0.8f, 0.3f, 0.9f, 0f,   // 页面下方
            22f, 0.5f, 0.1f, 0.1f, 0.3f, 0.2f, 0f    // 页面上方
        ];

        var decoded = PpDocLayoutDecoder.Decode(detections, columns: 7, rows: 2, pageWidth: 1000, pageHeight: 1000);

        Assert.Equal(2, decoded.Count);
        Assert.True(decoded[0].Y < decoded[1].Y);
        Assert.Equal([1, 2], decoded.Select(box => box.Order));
    }

    [Fact]
    public void Decode_RejectsNarrowTables()
    {
        float[] detections = [22f, 0.9f, 0.1f, 0.1f, 0.9f, 0.9f, 0f];

        Assert.Empty(PpDocLayoutDecoder.Decode(detections, columns: 5, rows: 1, pageWidth: 1000, pageHeight: 1000));
    }

    [Theory]
    [InlineData("doc_title", OcrBlockKind.Title, 1)]
    [InlineData("paragraph_title", OcrBlockKind.Title, 2)]
    [InlineData("chart", OcrBlockKind.Table, null)]
    [InlineData("table", OcrBlockKind.Table, null)]
    [InlineData("formula", OcrBlockKind.Formula, null)]
    [InlineData("seal", OcrBlockKind.Image, null)]
    [InlineData("header", OcrBlockKind.Header, null)]
    [InlineData("vision_footnote", OcrBlockKind.Footnote, null)]
    [InlineData("unknown_label", OcrBlockKind.Other, null)]
    public void Labels_MapToBlockKinds(string label, OcrBlockKind expected, int? level)
    {
        var (kind, actualLevel) = PpDocLayoutLabels.Map(label);

        Assert.Equal(expected, kind);
        Assert.Equal(level, actualLevel);
    }

    [Fact]
    public void Locator_FindsOnnxInConventionFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "glyphix-layout-" + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(root, PpDocLayoutModelLocator.FolderName, "PP-DocLayoutV3", "1.0.0");
        Directory.CreateDirectory(folder);
        try
        {
            Assert.Null(PpDocLayoutModelLocator.Resolve(root));

            var modelPath = Path.Combine(folder, "inference.onnx");
            File.WriteAllBytes(modelPath, [0]);

            Assert.Equal(modelPath, PpDocLayoutModelLocator.Resolve(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Locator_PrefersEngineInstallFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "glyphix-layout-" + Guid.NewGuid().ToString("N"));
        var installed = Path.Combine(root, PpDocLayoutModelLocator.EngineFolderName, "ppdoclayout-v3-onnx", "1.0.0");
        var manual = Path.Combine(root, PpDocLayoutModelLocator.FolderName);
        Directory.CreateDirectory(installed);
        Directory.CreateDirectory(manual);
        try
        {
            var manualPath = Path.Combine(manual, PpDocLayoutModelLocator.PreferredFileName);
            File.WriteAllBytes(manualPath, [0]);
            Assert.Equal(manualPath, PpDocLayoutModelLocator.Resolve(root));

            // 引擎目录优先于手动放置目录，且候选名 layout.onnx 优先于 model.onnx。
            File.WriteAllBytes(Path.Combine(installed, "model.onnx"), [0]);
            var installedPath = Path.Combine(installed, PpDocLayoutModelLocator.PreferredFileName);
            File.WriteAllBytes(installedPath, [0]);

            Assert.Equal(installedPath, PpDocLayoutModelLocator.Resolve(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Options_LoadReadsLayoutScoreThreshold()
    {
        var root = Path.Combine(Path.GetTempPath(), "glyphix-layoutopt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "minicpm-ocr.meta.json");
            File.WriteAllText(path, """{"layoutScoreThreshold": 0.35, "maxRegionRequests": 12}""");

            var options = LlamaServerOptions.Load(root, "minicpm-ocr.meta.json", new LlamaServerOptions());

            Assert.Equal(0.35, options.LayoutScoreThreshold, 6);
            Assert.Equal(12, options.MaxRegionRequests);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
