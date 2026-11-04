using Glyphix.Core.Domain;

namespace Glyphix.Media.PpLayout;

/// <summary>
/// PP-DocLayoutV3 的 25 类标签 → IR 块类型映射。
/// 官方类别表（含重复项）来自模型导出：footer(8,9)、header(12,13)、formula(5,15)、text(22,23)。
/// </summary>
internal static class PpDocLayoutLabels
{
    public static readonly string[] Names =
    [
        "abstract", "algorithm", "aside_text", "chart", "content",
        "formula", "doc_title", "figure_title", "footer", "footer",
        "footnote", "formula_number", "header", "header", "image",
        "formula", "number", "paragraph_title", "reference", "reference_content",
        "seal", "table", "text", "text", "vision_footnote"
    ];

    public static string NameOf(int index) =>
        index >= 0 && index < Names.Length ? Names[index] : index.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static (OcrBlockKind Kind, int? Level) Map(string label)
    {
        var value = label.Trim().ToLowerInvariant();
        return value switch
        {
            "doc_title" => (OcrBlockKind.Title, 1),
            "paragraph_title" => (OcrBlockKind.Title, 2),
            "figure_title" => (OcrBlockKind.Title, 3),
            "table" or "chart" => (OcrBlockKind.Table, null),
            "formula" or "formula_number" => (OcrBlockKind.Formula, null),
            "image" or "seal" => (OcrBlockKind.Image, null),
            "header" => (OcrBlockKind.Header, null),
            "footer" => (OcrBlockKind.Footer, null),
            "footnote" or "vision_footnote" => (OcrBlockKind.Footnote, null),
            "algorithm" => (OcrBlockKind.Code, null),
            "number" => (OcrBlockKind.Text, null),
            "abstract" or "content" or "aside_text" or "reference" or "reference_content" or "text"
                => (OcrBlockKind.Text, null),
            _ => (OcrBlockKind.Other, null)
        };
    }
}
