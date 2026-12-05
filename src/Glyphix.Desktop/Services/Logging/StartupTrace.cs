using System.Diagnostics;
using Serilog;

namespace Glyphix.Desktop.Services.Logging;

/// <summary>
/// 启动各阶段耗时（从进程创建起算）。只记一行汇总，用于定位启动回退，
/// 不逐阶段刷日志。
/// </summary>
internal static class StartupTrace
{
    private static readonly DateTime ProcessStart = Process.GetCurrentProcess().StartTime;
    private static readonly List<(string Stage, double ElapsedMs)> Marks = [];
    private static readonly object Gate = new();

    public static void Mark(string stage)
    {
        lock (Gate)
        {
            Marks.Add((stage, (DateTime.Now - ProcessStart).TotalMilliseconds));
        }
    }

    /// <summary>启动就绪后调用：输出各阶段累计耗时，便于对比优化前后。</summary>
    public static void Report()
    {
        string stages;
        double total;

        lock (Gate)
        {
            stages = string.Join(" → ", Marks.Select(mark => $"{mark.Stage} {mark.ElapsedMs:F0}"));
            total = Marks.Count == 0 ? 0 : Marks[^1].ElapsedMs;
        }

        Log.Information("启动耗时 {Total:F0} ms（进程启动后累计）：{Stages}", total, stages);
    }
}
