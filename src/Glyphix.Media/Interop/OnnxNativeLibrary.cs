using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;

namespace Glyphix.Media.Interop;

/// <summary>
/// ONNX Runtime 原生库定位。
/// <para>
/// ORT 的托管程序集用 <c>DllImport("onnxruntime.dll")</c> 声明原生入口，Windows 上文件名正好匹配；
/// Linux/macOS 上原生库叫 <c>libonnxruntime.so</c> / <c>libonnxruntime.dylib</c>，
/// 默认探测只会拼出 <c>onnxruntime.dll.so</c> 这类不存在的名字，于是 <c>DllNotFoundException</c>
/// （在 UI 线程上会直接把进程带走）。这里注册 DllImportResolver，按真实文件名加载。
/// </para>
/// </summary>
internal static class OnnxNativeLibrary
{
    private static readonly object Gate = new();
    private static bool _installed;

    /// <summary>
    /// 注册解析器。必须在任何 ORT 调用（`new SessionOptions`/`InferenceSession`）之前执行，
    /// 因此各推理组件在构造/加载模型前显式调用一次（幂等）。
    /// </summary>
    internal static void EnsureInstalled()
    {
        lock (Gate)
        {
            if (_installed)
            {
                return;
            }

            _installed = true;
            try
            {
                NativeLibrary.SetDllImportResolver(typeof(SessionOptions).Assembly, Resolve);
            }
            catch (InvalidOperationException)
            {
                // 已有解析器（宿主或其它初始化点）：保留现有行为，不覆盖。
            }
        }
    }

    private static IntPtr Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!libraryName.Contains("onnxruntime", StringComparison.OrdinalIgnoreCase))
        {
            return IntPtr.Zero;
        }

        foreach (var candidate in Candidates())
        {
            if (File.Exists(candidate))
            {
                return NativeLibrary.Load(candidate);
            }
        }

        // 同目录没有：交回默认探测，保留原始错误信息（含探测过的路径）。
        return IntPtr.Zero;
    }

    private static IEnumerable<string> Candidates()
    {
        var baseDirectory = AppContext.BaseDirectory;

        if (OperatingSystem.IsMacOS())
        {
            yield return Path.Combine(baseDirectory, "libonnxruntime.dylib");
            yield return Path.Combine(baseDirectory, "runtimes", CurrentRid(), "native", "libonnxruntime.dylib");
        }
        else if (OperatingSystem.IsLinux())
        {
            yield return Path.Combine(baseDirectory, "libonnxruntime.so");
            yield return Path.Combine(baseDirectory, "libonnxruntime.so.1");
            // 未展平的发布目录（runtimes/<rid>/native）。
            yield return Path.Combine(baseDirectory, "runtimes", CurrentRid(), "native", "libonnxruntime.so");
        }
        else
        {
            yield return Path.Combine(baseDirectory, "onnxruntime.dll");
        }
    }

    private static string CurrentRid()
    {
        var architecture = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            Architecture.X86 => "x86",
            _ => "x64"
        };

        return OperatingSystem.IsMacOS() ? $"osx-{architecture}" : $"linux-{architecture}";
    }
}
