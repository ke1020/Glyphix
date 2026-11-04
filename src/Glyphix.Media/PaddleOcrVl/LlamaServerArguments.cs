using System.Globalization;
using Glyphix.Media.LlamaCpp;

namespace Glyphix.Media.PaddleOcrVl;

/// <summary>llama-server 命令行构造（纯函数，便于单测与排查启动参数）。</summary>
public static class LlamaServerArguments
{
    public const string LoopbackHost = "127.0.0.1";

    public static IReadOnlyList<string> Build(
        string modelPath,
        string projectorPath,
        int port,
        LlamaServerOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectorPath);
        ArgumentNullException.ThrowIfNull(options);

        var args = new List<string>
        {
            "-m", modelPath,
            // 多模态 GGUF 必须同时加载视觉投影，否则模型无法读图
            "--mmproj", projectorPath,
            "--host", LoopbackHost,
            "--port", port.ToString(CultureInfo.InvariantCulture),
            // 对外模型名必须与请求里的 model 字段一致
            "--alias", options.Alias,
            // 默认贪心解码，保证同一张图输出可复现；与请求体 temperature 保持同源
            "--temp", options.Temperature.ToString(CultureInfo.InvariantCulture),
            "-np", "1",
            "-c", options.ContextSize.ToString(CultureInfo.InvariantCulture),
            "-ngl", options.GpuLayers.ToString(CultureInfo.InvariantCulture)
        };

        if (options.EnableJinja)
        {
            args.Add("--jinja");
        }

        if (options.DisableReasoning)
        {
            args.Add("--reasoning");
            args.Add("off");
        }

        if (options.Threads > 0)
        {
            args.Add("-t");
            args.Add(options.Threads.ToString(CultureInfo.InvariantCulture));
        }

        foreach (var extra in options.ExtraArgs)
        {
            args.Add(extra);
        }

        return args;
    }
}
