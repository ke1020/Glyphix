using System.ComponentModel;
using System.Diagnostics;

namespace Glyphix.Desktop.Services.Platform;

/// <summary>
/// Linux 托盘（StatusNotifierItem）可用性探测。
/// GNOME 默认没有 SNI host（需 AppIndicator 扩展）：<c>TrayIcon</c> 能建出来、注册也不报错，
/// 但图标不可见——此时若还按「关闭收进托盘」处理，用户既看不到图标也退不出进程。
/// 判据只有一条：DBus 会话总线上有没有 <c>org.kde.StatusNotifierWatcher</c> 宿主。
/// </summary>
internal static class TrayHostProbe
{
    private const string Watcher = "org.kde.StatusNotifierWatcher";

    /// <summary>支持的桌面（没有 DBus 探测工具时的兜底判断）。</summary>
    private static readonly string[] KnownDesktops = ["KDE", "XFCE", "CINNAMON", "MATE", "LXQT", "LXDE", "BUDGIE", "UNITY"];

    /// <summary>Windows / macOS 的托盘由系统宿主保证，只有 Linux 需要探测。</summary>
    public static bool IsAvailable()
    {
        if (!OperatingSystem.IsLinux())
        {
            return true;
        }

        return HasWatcher() ?? GuessFromDesktop();
    }

    /// <summary>
    /// 按 <c>XDG_CURRENT_DESKTOP</c> 猜：识别得出且不在已知支持列表里（典型是 GNOME）就当没有托盘。
    /// 宁可「关闭即退出」，也不要把用户关在看不见图标的进程里。
    /// </summary>
    /// <param name="desktop">桌面环境名；为空时读环境变量（便于单测注入）。</param>
    internal static bool GuessFromDesktop(string? desktop = null)
    {
        desktop ??= Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP")
            ?? Environment.GetEnvironmentVariable("XDG_SESSION_DESKTOP");
        if (string.IsNullOrWhiteSpace(desktop))
        {
            return false;
        }

        var upper = desktop.ToUpperInvariant();
        return KnownDesktops.Any(name => upper.Contains(name, StringComparison.Ordinal));
    }

    /// <summary>true / false 为确定结论；null 表示探测工具缺失，交给兜底判断。</summary>
    private static bool? HasWatcher()
    {
        // busctl 随 systemd 提供，gdbus 随 glib2 提供，两者几乎必有其一。
        if (Probe("busctl", $"--user --no-pager status {Watcher}", out var busctlCode))
        {
            return busctlCode == 0;
        }

        if (Probe("gdbus", $"call --session --dest {Watcher} --object-path /StatusNotifierWatcher "
                + $"--method org.freedesktop.DBus.Properties.Get {Watcher} IsStatusNotifierHostRegistered",
                out var gdbusCode, out var stdout))
        {
            if (gdbusCode != 0)
            {
                return false;
            }

            return stdout.Contains("true", StringComparison.OrdinalIgnoreCase);
        }

        return null;
    }

    private static bool Probe(string file, string arguments, out int exitCode) =>
        Probe(file, arguments, out exitCode, out _);

    /// <summary>工具存在并正常跑完返回 true；工具缺失返回 false（区别于「服务不存在」）。</summary>
    private static bool Probe(string file, string arguments, out int exitCode, out string stdout)
    {
        exitCode = -1;
        stdout = string.Empty;

        var info = new ProcessStartInfo(file, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        try
        {
            using var process = Process.Start(info);
            if (process is null)
            {
                return false;
            }

            if (!process.WaitForExit(2000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
                {
                    // 进程已退出或无权终止：结论等同探测失败。
                }

                return false;
            }

            stdout = process.StandardOutput.ReadToEnd();
            exitCode = process.ExitCode;
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }
}
