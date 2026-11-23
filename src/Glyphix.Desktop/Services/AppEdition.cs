namespace Glyphix.Desktop.Services;

/// <summary>
/// 构建版本（编译期常量，由 <c>-p:GlyphixEdition=cn|intl</c> 决定）。
/// <list type="bullet">
/// <item><c>cn</c>：默认版本，清单里的国内镜像（hf-mirror.com）优先。</item>
/// <item><c>intl</c>：国际版，解析清单后移除镜像地址，只保留官方源。</item>
/// </list>
/// 运行期不可切换：镜像过滤只影响下载地址，不改变清单内容与缓存文件。
/// </summary>
internal static class AppEdition
{
#if GLYPHIX_INTL
    /// <summary>版本标识（写日志与诊断信息用）。</summary>
    public const string Name = "intl";

    /// <summary>是否移除清单里的国内镜像下载地址。</summary>
    public const bool StripMirrorSources = true;

    /// <summary>界面默认语言：国际版英文。</summary>
    public const string DefaultLanguage = "en-US";
#else
    /// <summary>版本标识（写日志与诊断信息用）。</summary>
    public const string Name = "cn";

    /// <summary>是否移除清单里的国内镜像下载地址。</summary>
    public const bool StripMirrorSources = false;

    /// <summary>界面默认语言：国内版中文。</summary>
    public const string DefaultLanguage = "zh-CN";
#endif
}
