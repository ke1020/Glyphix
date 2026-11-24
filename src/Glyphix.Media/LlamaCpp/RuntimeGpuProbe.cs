using System.Runtime.InteropServices;

namespace Glyphix.Media.LlamaCpp;

/// <summary>llama.cpp 运行时里编进去的 GPU 后端。</summary>
public enum RuntimeGpuBackend
{
    None,
    Cuda,
    Vulkan,
    Metal,
    Hip
}

/// <summary>
/// llama.cpp 运行时的 GPU 能力：发行包是 CPU 版还是 GPU 版，以及系统驱动是否就绪。
/// <para>
/// CPU 版只有 <c>libggml-cpu-*.so</c>；GPU 版在旁边多出 <c>libggml-cuda.so</c> /
/// <c>ggml-vulkan.dll</c> 这类后端库。后者由用户自行导入，应用只探测、不下载。
/// </para>
/// </summary>
public sealed record RuntimeGpuCapability(
    RuntimeGpuBackend Backend,
    IReadOnlyList<string> Libraries,
    bool DriverAvailable)
{
    /// <summary>不卸载任何层：纯 CPU。</summary>
    public const int CpuLayers = 0;

    /// <summary>全量卸载；llama.cpp 里「层数 ≥ 实际层数」即表示全部。</summary>
    public const int AllLayers = 999;

    /// <summary>既要有后端库、又要有驱动，才值得把层交给 GPU。</summary>
    public bool Usable => Backend != RuntimeGpuBackend.None && DriverAvailable;

    public static RuntimeGpuCapability None { get; } = new(RuntimeGpuBackend.None, [], false);
}

/// <summary>
/// 探测 llama.cpp 运行时目录里的 GPU 后端库，并检查系统驱动是否可用。
/// 只做判断，不加载后端库、不改动目录；结果只影响 <c>-ngl</c> 的取值。
/// </summary>
public static class RuntimeGpuProbe
{
    /// <summary>后端库文件名模式；<c>*</c> 结尾表示前缀匹配（<c>libggml-cuda.so.0</c> 之类）。</summary>
    private static readonly (RuntimeGpuBackend Backend, string[] Patterns)[] BackendLibraries =
    [
        (RuntimeGpuBackend.Cuda, ["ggml-cuda.dll", "libggml-cuda.so*"]),
        (RuntimeGpuBackend.Vulkan, ["ggml-vulkan.dll", "libggml-vulkan.so*"]),
        (RuntimeGpuBackend.Metal, ["libggml-metal.dylib", "ggml-metal.metal"]),
        (RuntimeGpuBackend.Hip, ["ggml-hip.dll", "libggml-hip.so*"])
    ];

    /// <summary>
    /// 探测运行时目录（<c>llama-server</c> 所在目录）。
    /// 目录不存在或只有 CPU 后端时返回 <see cref="RuntimeGpuCapability.None"/>。
    /// </summary>
    public static RuntimeGpuCapability Detect(string? runtimeDirectory)
    {
        if (string.IsNullOrWhiteSpace(runtimeDirectory) || !Directory.Exists(runtimeDirectory))
        {
            return RuntimeGpuCapability.None;
        }

        List<string> files;
        try
        {
            // 发行包把后端库放在可执行文件旁或 lib/ 子目录，两种都要看。
            files = Directory
                .EnumerateFiles(runtimeDirectory, "*", SearchOption.AllDirectories)
                .Select(Path.GetFileName)
                .OfType<string>()
                .Take(4096)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return RuntimeGpuCapability.None;
        }

        foreach (var (backend, patterns) in BackendLibraries)
        {
            var matched = files
                .Where(name => patterns.Any(pattern => Matches(name, pattern)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (matched.Count > 0)
            {
                return new RuntimeGpuCapability(backend, matched, IsDriverAvailable(backend));
            }
        }

        return RuntimeGpuCapability.None;
    }

    /// <summary>
    /// 不看运行时目录，只按系统驱动判断这台机器能跑哪种后端。
    /// 用于「驱动就绪但运行时是 CPU 版」这种只差一个包的场景。
    /// </summary>
    public static RuntimeGpuBackend DetectSystemBackend() =>
        BackendLibraries
            .Select(item => item.Backend)
            .FirstOrDefault(IsDriverAvailable, RuntimeGpuBackend.None);

    /// <summary>
    /// 系统驱动探测：返回本机可用的**全部**后端（可能同时有 NVIDIA 与 Vulkan）。
    /// <see cref="DetectSystemBackend"/> 只给一个「最优」，这里用于「只列出本机能装的运行时变体」。
    /// </summary>
    public static IReadOnlySet<RuntimeGpuBackend> DetectAvailableDrivers() =>
        new HashSet<RuntimeGpuBackend>(BackendLibraries.Select(item => item.Backend).Where(IsDriverAvailable));

    /// <summary>后端库文件名匹配：<c>*</c> 结尾走前缀，其余全等（忽略大小写）。</summary>
    private static bool Matches(string fileName, string pattern) =>
        pattern.EndsWith('*')
            ? fileName.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase)
            : string.Equals(fileName, pattern, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 系统是否装了该后端的运行时/驱动。只尝试加载，不下载、不安装。
    /// Metal 由系统提供，Apple 平台上恒为可用。
    /// </summary>
    private static bool IsDriverAvailable(RuntimeGpuBackend backend)
    {
        string[] candidates = backend switch
        {
            RuntimeGpuBackend.Cuda => OperatingSystem.IsWindows()
                ? ["nvcuda.dll"]
                : OperatingSystem.IsLinux() ? ["libcuda.so.1", "libcuda.so"] : [],
            RuntimeGpuBackend.Vulkan => OperatingSystem.IsWindows()
                ? ["vulkan-1.dll"]
                : OperatingSystem.IsLinux() ? ["libvulkan.so.1", "libvulkan.so"] : [],
            RuntimeGpuBackend.Metal => OperatingSystem.IsMacOS() ? ["/usr/lib/libMetal.dylib"] : [],
            RuntimeGpuBackend.Hip => OperatingSystem.IsWindows()
                ? ["amdhip64.dll"]
                : OperatingSystem.IsLinux() ? ["libamdhip64.so.6", "libamdhip64.so"] : [],
            _ => []
        };

        // TryLoad 失败只返回 false，不抛异常；加载后的句柄不释放，省得反复探测再解析一次。
        return candidates.Any(candidate => NativeLibrary.TryLoad(candidate, out _));
    }
}
