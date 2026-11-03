using System.Runtime.InteropServices;

namespace Glyphix.Media.PaddleOcrVl;

/// <summary>
/// llama-server 可执行文件定位，按以下优先级取第一个存在项：
/// 批参数 <c>llamaServer</c> → 环境变量 <see cref="EnvironmentVariable"/> → 模型目录 meta 配置
/// → 模型目录 → 程序目录 <c>tools/llama.cpp/{rid}/</c> → <c>tools/llama.cpp/</c> → <c>PATH</c>。
/// </summary>
public static class LlamaServerLocator
{
    public const string EnvironmentVariable = "GLYPHIX_LLAMA_SERVER";

    /// <summary>平台可执行文件名。</summary>
    public static string ExecutableName => OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server";

    public static string? Resolve(
        string? explicitPath,
        string? metaPath,
        string? modelDirectory,
        string? runtimeDirectory = null)
    {
        foreach (var candidate in Candidates(explicitPath, metaPath, modelDirectory))
        {
            var resolved = Normalize(candidate, modelDirectory);
            if (resolved is not null)
            {
                return resolved;
            }
        }

        foreach (var root in RuntimeRoots(runtimeDirectory))
        {
            var found = FindInTree(root);
            if (found is not null)
            {
                return found;
            }
        }

        foreach (var directory in PathDirectories())
        {
            var resolved = Normalize(Path.Combine(directory, ExecutableName), baseDirectory: null);
            if (resolved is not null)
            {
                return resolved;
            }
        }

        return null;
    }

    private static IEnumerable<string?> Candidates(string? explicitPath, string? metaPath, string? modelDirectory)
    {
        yield return explicitPath;
        yield return Environment.GetEnvironmentVariable(EnvironmentVariable);
        yield return metaPath;

        if (!string.IsNullOrWhiteSpace(modelDirectory))
        {
            yield return Path.Combine(modelDirectory, ExecutableName);
        }

        var baseDirectory = AppContext.BaseDirectory;
        yield return Path.Combine(baseDirectory, "tools", "llama.cpp", RuntimeInformation.RuntimeIdentifier, ExecutableName);
        yield return Path.Combine(baseDirectory, "tools", "llama.cpp", ExecutableName);
    }

    /// <summary>
    /// 引擎中心安装运行时的落点：<c>{RuntimeDirectory}/llama.cpp/{rid}/</c>，
    /// 兼容不按 RID 分层的布局；解压可能保留压缩包内的顶层目录，因此向下探测两层。
    /// </summary>
    private static IEnumerable<string> RuntimeRoots(string? runtimeDirectory)
    {
        if (string.IsNullOrWhiteSpace(runtimeDirectory))
        {
            yield break;
        }

        yield return Path.Combine(runtimeDirectory, "llama.cpp", RuntimeInformation.RuntimeIdentifier);
        yield return Path.Combine(runtimeDirectory, "llama.cpp");
        yield return runtimeDirectory;
    }

    private static string? FindInTree(string root)
    {
        if (!Directory.Exists(root))
        {
            return null;
        }

        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                MaxRecursionDepth = 2,
                IgnoreInaccessible = true,
                MatchCasing = MatchCasing.CaseInsensitive
            };

            return Directory.EnumerateFiles(root, ExecutableName, options).FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? Normalize(string? path, string? baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var expanded = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        if (!Path.IsPathRooted(expanded) && !string.IsNullOrWhiteSpace(baseDirectory))
        {
            expanded = Path.Combine(baseDirectory, expanded);
        }

        try
        {
            return File.Exists(expanded) ? Path.GetFullPath(expanded) : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static IEnumerable<string> PathDirectories()
    {
        var value = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(value))
        {
            yield break;
        }

        foreach (var entry in value.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            yield return entry;
        }
    }
}
