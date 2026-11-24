using Glyphix.Core.Configuration;
using Glyphix.Desktop.Services;
using Glyphix.Desktop.Services.Localization;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// 界面默认语言跟随构建版本：国内版 zh-CN、国际版 en-US；
/// 设置里没选过语言（null）时不得被写死成 zh-CN。
/// </summary>
public sealed class EditionLanguageTests
{
    [Fact]
    public void LanguageSetting_DefaultsToNull()
    {
        // null = 跟随构建默认，落盘后不会被固定成某个值。
        Assert.Null(new AppSettings().Language);
    }

    [Fact]
    public void DefaultLanguage_FollowsEdition()
    {
        Assert.Equal(AppEdition.DefaultLanguage, LanguageRegistry.DefaultLanguage);
        Assert.Equal(AppEdition.StripMirrorSources ? "en-US" : "zh-CN", LanguageRegistry.DefaultLanguage);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("xx-XX")]
    public void UnsupportedLanguage_FallsBackToEditionDefault(string? code)
    {
        Assert.Equal(LanguageRegistry.DefaultLanguage, LanguageRegistry.Normalize(code));
    }

    [Fact]
    public void ProxyNoticeHead_MatchesEdition()
    {
        var localizer = new JsonLocalizer();
        var key = AppEdition.StripMirrorSources
            ? "Engine.Notice.ProxyHead.Intl"
            : "Engine.Notice.ProxyHead";
        var text = localizer[key];

        Assert.NotEqual(key, text);   // 语言包里有这个键，不是回退成键名

        // 国内版必须点出镜像域名；国际版不得再提镜像。
        // 用 Assert.Equal 而不是 if 分支：StripMirrorSources 是 const，if 会被折叠成不可达代码（CS0162）。
        Assert.Equal(
            !AppEdition.StripMirrorSources,
            text.Contains("hf-mirror.com", StringComparison.Ordinal));
    }

    [Fact]
    public void Localizer_StartsAtEditionDefault()
    {
        var localizer = new JsonLocalizer();

        Assert.Equal(LanguageRegistry.DefaultLanguage, localizer.CurrentLanguage);
        var appName = localizer["App.Name"];
        Assert.False(string.IsNullOrWhiteSpace(appName));
        Assert.NotEqual("App.Name", appName);   // 命中目录而不是回退成键名
    }
}
