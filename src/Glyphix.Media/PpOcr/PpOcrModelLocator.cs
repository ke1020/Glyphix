using Glyphix.Core.Domain;
using Glyphix.Core.Services;

namespace Glyphix.Media.PpOcr;

/// <summary>一套可用的 PP-OCR 模型文件（det + rec + 字典）。</summary>
public sealed record PpOcrModelFiles(string Directory, string DetPath, string RecPath, string CharsetPath);

/// <summary>
/// 在模型安装目录中定位可用的 PP-OCR 组合。
/// 目录布局：<c>{ModelDirectory}/{engineId}/{modelId}/{version}/</c>（也兼容不带版本层的扁平布局）。
/// </summary>
public static class PpOcrModelLocator
{
    public const string DetFileName = "det.onnx";
    public const string RecFileName = "rec.onnx";

    private static readonly string[] CharsetCandidates =
    [
        "keys.txt",
        "dict.txt",
        "ppocr_keys_v1.txt",
        "ppocrv5_dict.txt",
        "ppocrv6_dict.txt"
    ];

    /// <summary>
    /// 在引擎的模型集合中定位可用组合。
    /// 优先使用 <paramref name="preferredModelId"/>（批参数 <c>model</c> 覆盖），
    /// 否则按清单顺序取**最后一个已安装档位**（清单从低到高排列，装多档时用最高精度那档）。
    /// </summary>
    public static PpOcrModelFiles? Resolve(
        string? modelDirectory,
        EngineDescriptor engine,
        string? preferredModelId = null)
    {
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

        PpOcrModelFiles? selected = null;
        foreach (var model in engine.Models)
        {
            selected = TryResolveModel(modelDirectory, engine, model.ModelId) ?? selected;
        }

        return selected;
    }

    private static PpOcrModelFiles? TryResolveModel(string modelDirectory, EngineDescriptor engine, string modelId)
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

    private static PpOcrModelFiles? TryCreate(string directory)
    {
        var det = Path.Combine(directory, DetFileName);
        var rec = Path.Combine(directory, RecFileName);
        if (!File.Exists(det) || !File.Exists(rec))
        {
            return null;
        }

        foreach (var candidate in CharsetCandidates)
        {
            var charset = Path.Combine(directory, candidate);
            if (File.Exists(charset))
            {
                return new PpOcrModelFiles(directory, det, rec, charset);
            }
        }

        return null;
    }
}
