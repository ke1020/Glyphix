using Glyphix.Desktop.ViewModels;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// 国内版赞赏码随 cn 构建内嵌（见 Glyphix.Desktop.csproj 的 EmbeddedResource + LogicalName），
/// 国际版（<c>-p:GlyphixEdition=intl</c>）产物里没有这两个资源，关于页据此隐藏赞赏码。
/// </summary>
public sealed class DonationAssetsTests
{
    [Theory]
    [InlineData("Glyphix.Desktop.Assets.Donate.wxpay.png")]
    [InlineData("Glyphix.Desktop.Assets.Donate.alipay.png")]
    public void ChinaBuild_EmbedsDonationQrCode(string resourceName)
    {
        var assembly = typeof(AboutViewModel).Assembly;

        using var stream = assembly.GetManifestResourceStream(resourceName);

        Assert.NotNull(stream);
        Assert.True(stream!.Length > 0);
    }

    [Theory]
    [InlineData("Glyphix.Desktop.Assets.Donate.kofi.png")]
    [InlineData("Glyphix.Desktop.Assets.Donate.bmc.png")]
    public void ChinaBuild_DoesNotEmbedIntlButtons(string resourceName)
    {
        var assembly = typeof(AboutViewModel).Assembly;

        Assert.Null(assembly.GetManifestResourceStream(resourceName));
    }
}
