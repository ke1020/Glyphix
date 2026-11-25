using Glyphix.Desktop.Services.Feedback;
using Xunit;

namespace Glyphix.Tests;

/// <summary>提示的配色靠级别标志驱动（成功绿 / 错误红 / 警告黄 / 提示蓝），这里守住一一对应关系。</summary>
public sealed class ToastMessageTests
{
    [Theory]
    [InlineData(ToastLevel.Info, true, false, false, false)]
    [InlineData(ToastLevel.Success, false, true, false, false)]
    [InlineData(ToastLevel.Warning, false, false, true, false)]
    [InlineData(ToastLevel.Error, false, false, false, true)]
    public void LevelFlags_MatchExactlyOneLevel(
        ToastLevel level,
        bool isInfo,
        bool isSuccess,
        bool isWarning,
        bool isError)
    {
        var message = new ToastMessage(Guid.NewGuid(), "text", level);

        Assert.Equal(isInfo, message.IsInfo);
        Assert.Equal(isSuccess, message.IsSuccess);
        Assert.Equal(isWarning, message.IsWarning);
        Assert.Equal(isError, message.IsError);
    }
}
