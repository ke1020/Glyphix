namespace Glyphix.Media.PpLayout;

/// <summary>
/// 版面模型定位：按约定目录查找 PP-DocLayoutV3 的 ONNX 文件。
/// 优先使用引擎安装目录 <c>{模型根}/ppdoclayout-v3/{模型}/{版本}/*.onnx</c>，
/// 兼容手动放置的 <c>{模型根}/layout/**/*.onnx</c>。
/// </summary>
internal static class PpDocLayoutModelLocator
{
    /// <summary>约定的子目录名（模型根目录下，手动放置时使用）。</summary>
    public const string FolderName = "layout";

    /// <summary>引擎目录名（应用内安装时按 {引擎}/{模型}/{版本} 落盘）。</summary>
    public const string EngineFolderName = "ppdoclayout-v3";

    /// <summary>推荐的落盘文件名（下载后改名为该名称即可被自动发现）。</summary>
    public const string PreferredFileName = "layout.onnx";

    private static readonly string[] Candidates =
    [
        PreferredFileName, "inference.onnx", "PP-DocLayoutV3.onnx", "model.onnx"
    ];

    private static readonly string[] Roots = [EngineFolderName, FolderName];

    public static string? Resolve(string? modelDirectory)
    {
        if (string.IsNullOrWhiteSpace(modelDirectory))
        {
            return null;
        }

        foreach (var name in Roots)
        {
            var root = Path.Combine(modelDirectory, name);
            if (!Directory.Exists(root))
            {
                continue;
            }

            // 一次枚举后按候选名优先级匹配，兼容扁平与 {模型}/{版本} 嵌套布局。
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
        }

        return null;
    }
}
