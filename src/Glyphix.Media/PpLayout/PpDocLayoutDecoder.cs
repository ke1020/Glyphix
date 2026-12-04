using Glyphix.Core.Domain;
using Glyphix.Core.Services;

namespace Glyphix.Media.PpLayout;

/// <summary>
/// 版面检测结果：标签、IR 类型、页面像素框、置信度与阅读顺序。
/// <para><see cref="Order"/> 由解码阶段按几何位置（XY-cut）算出并归一化为 1..n，模型自身的行序不参与。</para>
/// </summary>
internal sealed record PpDocLayoutBox(
    string Label,
    OcrBlockKind Kind,
    int? Level,
    double X,
    double Y,
    double Width,
    double Height,
    float Score,
    int Order);

/// <summary>
/// PP-DocLayout（V3 / V4）的后处理：导出的 <c>inference.onnx</c> 已内置 NMS，
/// 输出为 <c>[N, C]</c> 检测表，每行 <c>[class_id, score, x1, y1, x2, y2, ...]</c>，
/// 坐标为相对 800×800 输入的归一化值（xyxy）。这里按阈值过滤、映射到页面像素，
/// 再按几何位置重排成阅读顺序（模型行序不代表阅读顺序）。
/// </summary>
internal static class PpDocLayoutDecoder
{
    /// <summary>检测表最小列数：类别 + 分数 + 4 个坐标。</summary>
    public const int MinimumColumns = 6;

    /// <summary>类别列、分数列与坐标起始列在检测表中的位置。</summary>
    private const int ClassIndex = 0;
    private const int ScoreIndex = 1;
    private const int BoxIndex = 2;

    /// <param name="coordinateScale">
    /// 检测表坐标到输入归一化值的换算系数：模型输出为相对输入边长的像素时传 <c>1 / 输入边长</c>。
    /// </param>
    public static IReadOnlyList<PpDocLayoutBox> Decode(
        ReadOnlySpan<float> detections,
        int columns,
        int rows,
        int pageWidth,
        int pageHeight,
        float threshold = 0.5f,
        float coordinateScale = 1f)
    {
        if (columns < MinimumColumns || rows <= 0 || pageWidth <= 0 || pageHeight <= 0)
        {
            return [];
        }

        if (detections.Length < (long)rows * columns)
        {
            return [];
        }

        var accepted = new List<PpDocLayoutBox>();
        for (var row = 0; row < rows; row++)
        {
            var offset = row * columns;
            var score = detections[offset + ScoreIndex];

            // 写成 !(score >= threshold) 以便同时滤掉 NaN。
            if (!(score >= threshold))
            {
                continue;
            }

            var x1 = Math.Clamp(detections[offset + BoxIndex] * coordinateScale * pageWidth, 0, pageWidth);
            var y1 = Math.Clamp(detections[offset + BoxIndex + 1] * coordinateScale * pageHeight, 0, pageHeight);
            var x2 = Math.Clamp(detections[offset + BoxIndex + 2] * coordinateScale * pageWidth, 0, pageWidth);
            var y2 = Math.Clamp(detections[offset + BoxIndex + 3] * coordinateScale * pageHeight, 0, pageHeight);

            if (x2 - x1 < 1 || y2 - y1 < 1)
            {
                continue;
            }

            var label = PpDocLayoutLabels.NameOf((int)MathF.Round(detections[offset + ClassIndex]));
            var (kind, level) = PpDocLayoutLabels.Map(label);
            accepted.Add(new PpDocLayoutBox(label, kind, level, x1, y1, x2 - x1, y2 - y1, score, 0));
        }

        if (accepted.Count == 0)
        {
            return [];
        }

        // PP-DocLayout 的检测行顺序**不是**阅读顺序：检测头按置信度/NMS 出框，直接沿用会让页眉夹在
        // 正文中间、双栏交错。这里用 XY-cut 按几何位置重排（先切栏、再切段，通栏元素天然成为段边界）。
        var sequence = LayoutReadingOrder.Order(
            [.. accepted.Select(box => new LayoutReadingOrder.Box(box.X, box.Y, box.Width, box.Height))]);

        // 页眉/页脚/脚注再显式固定到首尾，与预览侧「辅助块不参与排序」的约束保持一致：
        // 页脚紧贴末段、中间没有空白带时，XY-cut 会把它留在正文里。
        var ordered = sequence.Select(index => accepted[index]).ToArray();
        var boxes = new List<PpDocLayoutBox>(ordered.Length);
        boxes.AddRange(ordered.Where(box => box.Kind == OcrBlockKind.Header));
        boxes.AddRange(ordered.Where(box => box.Kind
            is not (OcrBlockKind.Header or OcrBlockKind.Footer or OcrBlockKind.Footnote)));
        boxes.AddRange(ordered.Where(box => box.Kind is OcrBlockKind.Footer or OcrBlockKind.Footnote));

        for (var index = 0; index < boxes.Count; index++)
        {
            boxes[index] = boxes[index] with { Order = index + 1 };
        }

        return boxes;
    }
}
