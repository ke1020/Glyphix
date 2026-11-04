using Glyphix.Core.Domain;

namespace Glyphix.Media.PaddleOcrVl;

/// <summary>
/// 版面区域：模型给出的类型与框（像素坐标，已换算到页面空间）。
/// 供「先版面、后逐区域识别」的两阶段流水线使用。
/// </summary>
public sealed record PaddleOcrVlRegion(
    OcrBlockKind Kind,
    int? Level,
    double X,
    double Y,
    double Width,
    double Height,
    int ReadingOrder)
{
    /// <summary>模型给出的原始标签（如 <c>chart</c>、<c>seal</c>）；无法区分图表/表格时用它选提示词。</summary>
    public string? Type { get; init; }

    public double Area => Width * Height;
}
