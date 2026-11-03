using Avalonia.Controls;
using Glyphix.Desktop.Views;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// 架构约束：规范 §16.1 要求项目内窗口一律自绘标题栏，
/// 因此所有 <see cref="Window"/> 子类必须继承 <see cref="ChromeWindow"/>，
/// 不得各自复制三件套/拖动/边缘 resize，也不得恢复系统标题栏。
/// </summary>
public sealed class ArchitectureTests
{
    [Fact]
    public void AllWindowsDeriveFromChromeWindow()
    {
        var offenders = typeof(ChromeWindow).Assembly
            .GetTypes()
            .Where(type => type.IsClass && !type.IsAbstract && typeof(Window).IsAssignableFrom(type))
            .Where(type => !typeof(ChromeWindow).IsAssignableFrom(type))
            .Select(type => type.FullName)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            offenders.Length == 0,
            "以下窗口未继承 ChromeWindow（规范 §16.1）：" + string.Join(", ", offenders));
    }
}
