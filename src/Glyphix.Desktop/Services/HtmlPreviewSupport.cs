using Avalonia.Platform;

namespace Glyphix.Desktop.Services;

/// <summary>
/// 结果预览所用原生 WebView 的可用性探测：
/// Windows → WebView2、macOS/iOS → WKWebView、Linux → WebKitGTK（缺 WPE 时）、Android → Android WebView。
/// 组件缺失时预览回退为文本模式，而不是抛出未处理异常。
/// </summary>
public static class HtmlPreviewSupport
{
    private static string? _disabledReason;

    /// <summary>原生宿主创建失败（如透明分层窗口无法承载子窗口）时通知界面，参数为原因。</summary>
    public static event EventHandler<string>? HostFailed;

    /// <summary>当前平台首选的 WebView 适配器。</summary>
    public static WebViewAdapterType PreferredAdapter =>
        OperatingSystem.IsWindows() ? WebViewAdapterType.WebView2
        : OperatingSystem.IsAndroid() ? WebViewAdapterType.AndroidWebView
        : OperatingSystem.IsLinux() ? WebViewAdapterType.WebKitGtk
        : WebViewAdapterType.WkWebView;

    /// <summary>运行期已确认无法创建原生宿主：本进程内不再尝试嵌入式预览。</summary>
    public static bool IsDisabled => _disabledReason is not null;

    /// <summary>记录原生宿主创建失败，并通知已打开的预览页回退文本模式。</summary>
    public static void ReportHostFailure(string reason)
    {
        _disabledReason = string.IsNullOrWhiteSpace(reason) ? "NativeControlHost" : reason;
        HostFailed?.Invoke(null, _disabledReason);
    }

    /// <summary>
    /// 判断原生 WebView 是否可用；不可用时给出原因（系统提示文案用）。
    /// Linux 上 WPE WebKit 与 WebKitGTK 任一转可用即可。
    /// </summary>
    public static bool TryGetUnavailableReason(out string reason)
    {
        if (_disabledReason is { } disabled)
        {
            reason = disabled;
            return true;
        }

        reason = string.Empty;

        foreach (var adapter in Candidates())
        {
            TryProbe(adapter, out var installed, out var detail);
            if (installed)
            {
                reason = string.Empty;
                return false;
            }

            if (string.IsNullOrWhiteSpace(reason))
            {
                reason = detail;
            }
        }

        return true;
    }

    private static IEnumerable<WebViewAdapterType> Candidates()
    {
        yield return PreferredAdapter;
        if (OperatingSystem.IsLinux())
        {
            yield return WebViewAdapterType.WpeWebKit;
        }
    }

    private static bool TryProbe(WebViewAdapterType adapter, out bool installed, out string detail)
    {
        installed = false;
        detail = string.Empty;

        try
        {
            var info = WebViewAdapterInfo.GetAdapterInfo(adapter);
            installed = info.IsSupported && info.IsInstalled;
            detail = installed
                ? string.Empty
                : string.IsNullOrWhiteSpace(info.UnavailableReason)
                    ? adapter.ToString()
                    : info.UnavailableReason!;
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException
                                       or PlatformNotSupportedException or TypeInitializationException)
        {
            detail = ex.Message;
            return false;
        }
    }
}
