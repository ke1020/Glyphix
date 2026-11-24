using System.Runtime.InteropServices;

namespace Glyphix.Platform;

public enum PlatformKind
{
    Windows,
    MacOS,
    Linux,
    Unknown
}

/// <summary>
/// 平台能力（设计文档 §6.2）：ViewModel 只读能力，不判断具体平台。
/// 不含系统代理——代理只支持手动配置，不再读取 WinINET / 环境变量。
/// </summary>
[Flags]
public enum PlatformCapabilities
{
    None = 0,
    Tray = 1,
    SecretStore = 4,
    FileAssociation = 8,
    NativeTitleBar = 16,
    Wayland = 32,
    GpuAcceleration = 64
}

public interface IPlatformService
{
    PlatformKind Kind { get; }

    Architecture Architecture { get; }

    /// <summary>win-x64 / osx-arm64 / linux-x64 等。</summary>
    string RuntimeIdentifier { get; }

    PlatformCapabilities Capabilities { get; }
}

/// <summary>
/// 平台运行时事实（纯 BCL 推断）：供组合根注册与单测复用，VM 不得直接调用。
/// </summary>
public static class PlatformRuntime
{
    public static PlatformKind Kind
    {
        get
        {
            if (OperatingSystem.IsWindows())
            {
                return PlatformKind.Windows;
            }

            if (OperatingSystem.IsMacOS())
            {
                return PlatformKind.MacOS;
            }

            if (OperatingSystem.IsLinux())
            {
                return PlatformKind.Linux;
            }

            return PlatformKind.Unknown;
        }
    }

    public static Architecture Architecture => RuntimeInformation.ProcessArchitecture;

    public static string RuntimeIdentifier => BuildRid(Kind, Architecture);

    /// <summary>Wayland 会话检测；Wayland 下优先系统装饰（设计文档 §11.1）。</summary>
    public static bool IsWaylandSession
    {
        get
        {
            if (Kind != PlatformKind.Linux)
            {
                return false;
            }

            var session = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE");
            if (string.Equals(session, "wayland", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        }
    }

    public static string BuildRid(PlatformKind kind, Architecture architecture)
    {
        var os = kind switch
        {
            PlatformKind.Windows => "win",
            PlatformKind.MacOS => "osx",
            PlatformKind.Linux => "linux",
            _ => "unknown"
        };

        var arch = architecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            Architecture.X86 => "x86",
            Architecture.Arm => "arm",
            _ => "unknown"
        };

        return $"{os}-{arch}";
    }
}
