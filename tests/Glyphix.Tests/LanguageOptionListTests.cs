using System.Collections.ObjectModel;
using Glyphix.Desktop.ViewModels;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// 界面语言切换时下拉项的同步：语言代码序列不变必须复用实例，
/// 否则 ComboBox 会在选中提交过程中被清空，出现「选中后不显示」。
/// </summary>
public sealed class LanguageOptionListTests
{
    [Fact]
    public void Sync_SameCodes_KeepsInstancesAndUpdatesText()
    {
        var target = new ObservableCollection<LanguageOption>
        {
            new("zh-CN", "简体中文"),
            new("en-US", "English")
        };
        var first = target[0];
        var second = target[1];

        LanguageOptionList.Sync(target, [("zh-CN", "Chinese"), ("en-US", "English (US)")]);

        Assert.Equal(2, target.Count);
        Assert.Same(first, target[0]);
        Assert.Same(second, target[1]);
        Assert.Equal("Chinese", target[0].DisplayName);
        Assert.Equal("English (US)", target[1].DisplayName);
    }

    [Fact]
    public void Sync_DifferentCodes_RebuildsCollection()
    {
        var target = new ObservableCollection<LanguageOption> { new("zh-CN", "简体中文") };
        var first = target[0];

        LanguageOptionList.Sync(target, [("auto", "自动"), ("zh-CN", "简体中文"), ("en-US", "English")]);

        Assert.Equal(3, target.Count);
        Assert.Equal(["auto", "zh-CN", "en-US"], target.Select(item => item.Code));
        Assert.NotSame(first, target[1]);
    }

    [Fact]
    public void DisplayName_RaisesPropertyChanged()
    {
        var option = new LanguageOption("zh-CN", "简体中文");
        var changed = new List<string?>();
        option.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        option.DisplayName = "Chinese";

        Assert.Equal([nameof(LanguageOption.DisplayName)], changed);
    }
}