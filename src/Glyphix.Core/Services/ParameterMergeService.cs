using Glyphix.Core.Domain;

namespace Glyphix.Core.Services;

/// <summary>参数合并唯一入口（设计文档 §9.2、§14.2）。</summary>
public interface IParameterMergeService
{
    EffectiveOcrParameters Merge(
        OcrParameterOverride applicationDefaults,
        OcrParameterOverride engineDefaults,
        OcrParameterOverride? batch,
        OcrParameterOverride? itemOverride,
        IReadOnlyDictionary<string, string>? applicationEngineOptions = null,
        IReadOnlyDictionary<string, string>? batchEngineOptions = null);
}

/// <summary>
/// 合并优先级固定为：应用默认 &lt; 引擎默认 &lt; 批次参数 &lt; 单任务覆盖。
/// null（或空白字符串）表示“未覆盖”，逐层不回退覆盖已生效值。
/// </summary>
public sealed class ParameterMergeService : IParameterMergeService
{
    public const string FallbackEngineId = "ppocr-v5-mobile";
    public const string FallbackLanguage = "auto";

    public EffectiveOcrParameters Merge(
        OcrParameterOverride applicationDefaults,
        OcrParameterOverride engineDefaults,
        OcrParameterOverride? batch,
        OcrParameterOverride? itemOverride,
        IReadOnlyDictionary<string, string>? applicationEngineOptions = null,
        IReadOnlyDictionary<string, string>? batchEngineOptions = null)
    {
        ArgumentNullException.ThrowIfNull(applicationDefaults);
        ArgumentNullException.ThrowIfNull(engineDefaults);

        var layers = new[] { applicationDefaults, engineDefaults, batch, itemOverride };

        var engineId = PickString(layers, static layer => layer?.EngineId) ?? FallbackEngineId;
        var language = PickString(layers, static layer => layer?.Language) ?? FallbackLanguage;
        var pageRange = PickString(layers, static layer => layer?.PageRange);
        var preserveLayout = PickBool(layers, static layer => layer?.PreserveLayout) ?? true;

        // 引擎私有选项按同一优先级合并：应用默认 < 批次参数。
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        MergeOptions(options, applicationEngineOptions);
        MergeOptions(options, batchEngineOptions);

        return new EffectiveOcrParameters(engineId, language, preserveLayout, pageRange, options);
    }

    /// <summary>把引擎清单默认参数转成合并层。</summary>
    public static OcrParameterOverride FromEngineDefaults(EngineParameterDefaults defaults) =>
        new(Language: defaults.Language, PreserveLayout: defaults.PreserveLayout);

    private static string? PickString(
        IReadOnlyList<OcrParameterOverride?> layers,
        Func<OcrParameterOverride?, string?> selector)
    {
        string? value = null;
        foreach (var layer in layers)
        {
            var candidate = selector(layer);
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                value = candidate.Trim();
            }
        }

        return value;
    }

    private static bool? PickBool(
        IReadOnlyList<OcrParameterOverride?> layers,
        Func<OcrParameterOverride?, bool?> selector)
    {
        bool? value = null;
        foreach (var layer in layers)
        {
            if (selector(layer) is { } candidate)
            {
                value = candidate;
            }
        }

        return value;
    }

    private static void MergeOptions(
        Dictionary<string, string> target,
        IReadOnlyDictionary<string, string>? source)
    {
        if (source is null)
        {
            return;
        }

        foreach (var (key, value) in source)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            target[key] = value;
        }
    }
}
