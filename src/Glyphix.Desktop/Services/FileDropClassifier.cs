namespace Glyphix.Desktop.Services;

/// <summary>拖入路径的去向：进识别队列、进引擎中心导入，或忽略。</summary>
public enum DroppedFileKind
{
    /// <summary>可识别的文档或图片。</summary>
    Document,

    /// <summary>模型包 / 运行时包（.zip），交给引擎中心按包内清单分流导入。</summary>
    Package,

    /// <summary>不支持的类型。</summary>
    Unsupported
}

/// <summary>拖入路径按类型分流后的结果。</summary>
/// <param name="Documents">可加入识别队列的本地路径。</param>
/// <param name="Packages">可导入的模型包 / 运行时包本地路径。</param>
/// <param name="UnsupportedCount">被忽略的条目数（类型不支持，或目录读取失败）。</param>
public sealed record DropResult(
    IReadOnlyList<string> Documents,
    IReadOnlyList<string> Packages,
    int UnsupportedCount);

/// <summary>
/// 拖放与「添加文件」共用的分类规则。
/// 扩展名白名单与文件选择器保持一致，避免出现「选得到却拖不进」或反过来。
/// </summary>
public static class FileDropClassifier
{
    /// <summary>离线包扩展名（模型包 / 运行时包，由引擎中心按包内清单分流）。</summary>
    public const string PackageExtension = ".zip";

    /// <summary>单个文件夹最多收多少个文件，防止误拖超大目录把队列塞爆。</summary>
    private const int DirectoryFileLimit = 500;

    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".png", ".jpg", ".jpeg", ".webp", ".tif", ".tiff"
    };

    /// <summary>按扩展名判断单个路径的去向（不检查文件是否存在）。</summary>
    public static DroppedFileKind Classify(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return DroppedFileKind.Unsupported;
        }

        var extension = Path.GetExtension(path);
        if (string.Equals(extension, PackageExtension, StringComparison.OrdinalIgnoreCase))
        {
            return DroppedFileKind.Package;
        }

        return DocumentExtensions.Contains(extension) ? DroppedFileKind.Document : DroppedFileKind.Unsupported;
    }

    /// <summary>
    /// 把拖入的路径展开成本地文件列表：文件夹只取第一层（不递归子文件夹），
    /// 重复路径只保留一次，不存在的路径静默忽略。
    /// </summary>
    public static DropResult Expand(IEnumerable<string> paths)
    {
        var documents = new List<string>();
        var packages = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unsupported = 0;

        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            if (Directory.Exists(path))
            {
                unsupported += AddDirectory(path, seen, documents, packages);
                continue;
            }

            if (Accept(path, seen, documents, packages) == DroppedFileKind.Unsupported)
            {
                unsupported++;
            }
        }

        return new DropResult(documents, packages, unsupported);
    }

    private static int AddDirectory(
        string directory,
        HashSet<string> seen,
        List<string> documents,
        List<string> packages)
    {
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 1;
        }

        var skipped = 0;
        var taken = 0;

        foreach (var file in files)
        {
            if (taken >= DirectoryFileLimit)
            {
                skipped++;
                break;
            }

            var kind = Accept(file, seen, documents, packages);
            if (kind is null)
            {
                // 重复或读取失败：静默跳过，不计入「不支持」。
                continue;
            }

            if (kind == DroppedFileKind.Unsupported)
            {
                skipped++;
                continue;
            }

            taken++;
        }

        return skipped;
    }

    /// <summary>
    /// 收下一个文件并按类型分流。返回 null 表示跳过（不存在、重复或读取失败），
    /// 返回 <see cref="DroppedFileKind.Unsupported"/> 表示类型不支持。
    /// </summary>
    private static DroppedFileKind? Accept(
        string path,
        HashSet<string> seen,
        List<string> documents,
        List<string> packages)
    {
        if (!File.Exists(path) || !seen.Add(path))
        {
            return null;
        }

        var kind = Classify(path);
        switch (kind)
        {
            case DroppedFileKind.Document:
                documents.Add(path);
                break;

            case DroppedFileKind.Package:
                packages.Add(path);
                break;
        }

        return kind;
    }
}
