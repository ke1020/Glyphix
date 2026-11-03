using System.Reflection;

namespace Glyphix.Ai;

/// <summary>
/// 内置离线清单（仓库根 catalog/ 通过 EmbeddedResource 链接打包）。
/// 用于首次启动、断网与企业内网离线部署；文件名唯一，按文件名定位资源。
/// </summary>
internal static class EmbeddedCatalog
{
    private const string ResourcePrefix = "Glyphix.Ai.Catalog.";

    public static bool Exists => Find("catalog.json") is not null;

    public static string? TryRead(string fileName)
    {
        var resourceName = Find(fileName);
        if (resourceName is null)
        {
            return null;
        }

        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
        if (stream is null)
        {
            return null;
        }

        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static string? Find(string relativePath)
    {
        // 资源名形如 Glyphix.Ai.Catalog.engines.json（相对路径的分隔符替换为点）。
        var normalized = relativePath.Replace('\\', '/').TrimStart('/');
        var suffix = ResourcePrefix + normalized.Replace('/', '.');
        return Assembly.GetExecutingAssembly()
            .GetManifestResourceNames()
            .FirstOrDefault(name => string.Equals(name, suffix, StringComparison.Ordinal));
    }
}
