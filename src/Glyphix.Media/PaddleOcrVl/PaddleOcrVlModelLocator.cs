using Glyphix.Core.Domain;
using Glyphix.Core.Services;

namespace Glyphix.Media.PaddleOcrVl;

/// <summary>一套可用的 PaddleOCR-VL 权重（主模型 GGUF + 视觉投影 mmproj）。</summary>
public sealed record PaddleOcrVlModelFiles(string Directory, string ModelPath, string ProjectorPath);

/// <summary>
/// 在模型安装目录中定位 PaddleOCR-VL 权重。
/// 目录布局：<c>{ModelDirectory}/{engineId}/{modelId}/{version}/</c>（兼容不带版本层的扁平布局）。
/// 主模型取体积最大的非 mmproj GGUF；视觉投影取文件名含 <c>mmproj</c> 的 GGUF。
/// </summary>
public static class PaddleOcrVlModelLocator
{
    public const string ProjectorMarker = "mmproj";

    /// <summary>
    /// 在引擎的模型集合中定位可用权重。
    /// 优先使用 <paramref name="preferredModelId"/>（批参数 <c>model</c> 覆盖），
    /// 否则按清单顺序取第一个可用的模型包（同一引擎有多个量化时，清单越靠前越优先）。
    /// </summary>
    public static PaddleOcrVlModelFiles? Resolve(
        string? modelDirectory,
        EngineDescriptor engine,
        string? preferredModelId = null)
    {
        ArgumentNullException.ThrowIfNull(engine);

        if (string.IsNullOrWhiteSpace(modelDirectory) || !Directory.Exists(modelDirectory))
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(preferredModelId))
        {
            var preferred = TryResolveModel(modelDirectory, engine, preferredModelId);
            if (preferred is not null)
            {
                return preferred;
            }
        }

        foreach (var model in engine.Models)
        {
            var found = TryResolveModel(modelDirectory, engine, model.ModelId);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static PaddleOcrVlModelFiles? TryResolveModel(string modelDirectory, EngineDescriptor engine, string modelId)
    {
        var modelRoot = Path.Combine(modelDirectory, engine.Id, modelId);
        if (!Directory.Exists(modelRoot))
        {
            return null;
        }

        var found = TryCreate(modelRoot);
        if (found is not null)
        {
            return found;
        }

        foreach (var versionDirectory in EnumerateVersions(modelRoot))
        {
            found = TryCreate(versionDirectory);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static IEnumerable<string> EnumerateVersions(string modelRoot) =>
        Directory.EnumerateDirectories(modelRoot)
            .OrderByDescending(Path.GetFileName, Comparer<string?>.Create(VersionComparer.Compare));

    private static PaddleOcrVlModelFiles? TryCreate(string directory)
    {
        var candidates = Directory.EnumerateFiles(directory, "*.gguf")
            .Select(path => (Path: path, Size: TryGetLength(path)))
            .OrderByDescending(item => item.Size)
            .ToList();

        if (candidates.Count == 0)
        {
            return null;
        }

        var projector = candidates.FirstOrDefault(item => IsProjector(item.Path)).Path;
        var model = candidates.FirstOrDefault(item => !IsProjector(item.Path)).Path;
        if (string.IsNullOrEmpty(projector) || string.IsNullOrEmpty(model))
        {
            return null;
        }

        return new PaddleOcrVlModelFiles(directory, model, projector);
    }

    private static bool IsProjector(string path) =>
        Path.GetFileName(path).Contains(ProjectorMarker, StringComparison.OrdinalIgnoreCase);

    private static long TryGetLength(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}
