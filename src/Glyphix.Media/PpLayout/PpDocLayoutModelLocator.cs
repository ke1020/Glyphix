namespace Glyphix.Media.PpLayout;

/// <summary>
/// 版面模型定位：按约定目录查找 PP-DocLayout（V3 / V4）的 ONNX 文件。
/// 优先使用引擎安装目录 <c>{模型根}/ppdoclayout-v4/{模型}/{版本}/*.onnx</c>；
/// 旧版 <c>{模型根}/ppdoclayout-v3/**</c>（V3 已从清单下线）仅用于兼容老安装，两个目录都有时取 V4；
/// 兼容手动放置的 <c>{模型根}/layout/**/*.onnx</c>。
/// </summary>
internal static class PpDocLayoutModelLocator
{
    /// <summary>约定的子目录名（模型根目录下，手动放置时使用）。</summary>
    public const string FolderName = "layout";

    /// <summary>旧版 V3 引擎目录名：V3 已从清单下线，保留该目录仅为兼容老安装。</summary>
    public const string EngineFolderName = "ppdoclayout-v3";

    /// <summary>V4 引擎目录名；与 V3 并列，同时安装时优先使用。</summary>
    public const string V4EngineFolderName = "ppdoclayout-v4";

    /// <summary>推荐的落盘文件名（下载后改名为该名称即可被自动发现）。</summary>
    public const string PreferredFileName = "layout.onnx";

    private static readonly string[] Candidates =
    [
        PreferredFileName,
        "inference.onnx",
        "PP-DocLayoutV4.onnx",
        "PP-DocLayoutV3.onnx",
        "model.onnx"
    ];

    private static readonly string[] Roots = [V4EngineFolderName, EngineFolderName, FolderName];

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
