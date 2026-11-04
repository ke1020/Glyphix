namespace Glyphix.Media.Orientation;

/// <summary>
/// 文档方向分类模型定位：{模型根}/orientation/**/*.onnx（扁平或 {模型}/{版本} 嵌套均可）。
/// 推荐文件名 <c>doc_ori.onnx</c>，也兼容 HF 仓库原始的 <c>inference.onnx</c> / <c>model.onnx</c>。
/// </summary>
internal static class OrientationModelLocator
{
    /// <summary>约定的子目录名（模型根目录下）。</summary>
    public const string FolderName = "orientation";

    /// <summary>推荐的落盘文件名。</summary>
    public const string PreferredFileName = "doc_ori.onnx";

    private static readonly string[] Candidates =
    [
        PreferredFileName,
        "PP-LCNet_x1_0_doc_ori.onnx",
        "inference.onnx",
        "model.onnx"
    ];

    public static string? Resolve(string? modelDirectory)
    {
        if (string.IsNullOrWhiteSpace(modelDirectory))
        {
            return null;
        }

        var root = Path.Combine(modelDirectory, FolderName);
        if (!Directory.Exists(root))
        {
            return null;
        }

        var files = Directory
            .EnumerateFiles(root, "*.onnx", SearchOption.AllDirectories)
            .ToList();

        foreach (var candidate in Candidates)
        {
            var match = files.FirstOrDefault(
                path => string.Equals(Path.GetFileName(path), candidate, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }
}
