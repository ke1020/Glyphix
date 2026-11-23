using Glyphix.Desktop.Services.Platform;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// Linux 托盘宿主判定：拿不到 DBus 探测结果时按桌面环境兜底，
/// 只有明确支持 SNI 的桌面才允许「关闭收进托盘」。
/// </summary>
public sealed class TrayHostProbeTests
{
    [Theory]
    [InlineData("KDE", true)]
    [InlineData("kde-plasma", true)]
    [InlineData("XFCE", true)]
    [InlineData("X-Cinnamon", true)]
    [InlineData("MATE", true)]
    [InlineData("LXQt", true)]
    [InlineData("GNOME", false)]
    [InlineData("ubuntu:GNOME", false)]
    [InlineData("pop:GNOME", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void GuessFromDesktop_OnlyTrustsKnownTrayHosts(string? desktop, bool expected)
    {
        Assert.Equal(expected, TrayHostProbe.GuessFromDesktop(desktop));
    }
}
