using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Glyphix.Core.Domain;
using Glyphix.Desktop.Services;
using Glyphix.Desktop.Services.Localization;

namespace Glyphix.Desktop.ViewModels;

/// <summary>导航项：图标 + 文案 + 计数徽标。</summary>
public sealed class NavItemViewModel : ObservableObject, IDisposable
{
    private readonly ILocalizer _localizer;
    private readonly Action _onSelect;
    private bool _isActive;
    private int? _count;

    public NavItemViewModel(
        string key,
        string titleKey,
        FluentIcons.Common.Symbol icon,
        ILocalizer localizer,
        Action onSelect)
    {
        Key = key;
        TitleKey = titleKey;
        Icon = icon;
        _localizer = localizer;
        _onSelect = onSelect;
        _localizer.LanguageChanged += HandleLanguageChanged;
        SelectCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(Select);
    }

    public string Key { get; }

    public string TitleKey { get; }

    public FluentIcons.Common.Symbol Icon { get; }

    public string Title => _localizer[TitleKey];

    public CommunityToolkit.Mvvm.Input.IRelayCommand SelectCommand { get; }

    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }

    public int? Count
    {
        get => _count;
        set
        {
            if (SetProperty(ref _count, value))
            {
                OnPropertyChanged(nameof(HasCount));
                OnPropertyChanged(nameof(CountText));
            }
        }
    }

    public bool HasCount => Count is > 0;

    public string CountText => Count?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;

    public void Select() => _onSelect();

    private void HandleLanguageChanged(object? sender, EventArgs e) => OnPropertyChanged(nameof(Title));

    public void Dispose() => _localizer.LanguageChanged -= HandleLanguageChanged;
}

/// <summary>引擎下拉项；“继承应用默认”用 EngineId=null 表示。</summary>
public sealed record EngineOption(string? EngineId, string DisplayName, string? Adapter = null)
{
    public bool IsInherit => EngineId is null;
}

/// <summary>引擎独有的推理参数项（批次级，写入 EngineOptions）。</summary>
public sealed class InferenceParameterOption : ObservableObject
{
    private string _value = string.Empty;

    public InferenceParameterOption(EngineOptionSpec spec, string label)
    {
        Key = spec.Key;
        Label = label;
        Placeholder = spec.Placeholder ?? string.Empty;
        Kind = spec.Kind;
        Width = spec.Wide ? 420 : 190;
    }

    /// <summary>引擎选项键，与 <c>{引擎}.meta.json</c> 字段同名。</summary>
    public string Key { get; }

    public string Label { get; }

    public string Placeholder { get; }

    /// <summary>文本 / 数值；数值项留空或非法时不写入引擎选项。</summary>
    public EngineOptionKind Kind { get; }

    /// <summary>输入框宽度：提示词等长文本占两列，数值项单列。</summary>
    public double Width { get; }

    /// <summary>输入文本；留空表示沿用引擎默认。</summary>
    public string Value
    {
        get => _value;
        set => SetProperty(ref _value, value);
    }
}

/// <summary>
/// 语言下拉项。文案随界面语言变化，所以是可变且可通知的对象：
/// 切语言时只原地改文案，集合与实例保持不变，ComboBox 才不会丢掉选中项。
/// </summary>
public sealed class LanguageOption : ObservableObject
{
    private string _displayName;

    public LanguageOption(string code, string displayName)
    {
        Code = code;
        _displayName = displayName;
    }

    public string Code { get; }

    public string DisplayName
    {
        get => _displayName;
        set => SetProperty(ref _displayName, value);
    }
}

/// <summary>
/// 语言下拉项集合的同步：语言代码序列不变时只更新文案、复用原有实例。
/// 切换界面语言时若清空重填集合，ComboBox 会在选中提交过程中把选中项置空，显示成空白。
/// </summary>
internal static class LanguageOptionList
{
    public static void Sync(
        ObservableCollection<LanguageOption> target,
        IReadOnlyList<(string Code, string DisplayName)> source)
    {
        if (target.Count == source.Count &&
            target.Select(item => item.Code).SequenceEqual(source.Select(item => item.Code)))
        {
            for (var index = 0; index < source.Count; index++)
            {
                target[index].DisplayName = source[index].DisplayName;
            }

            return;
        }

        target.Clear();
        foreach (var item in source)
        {
            target.Add(new LanguageOption(item.Code, item.DisplayName));
        }
    }
}

/// <summary>主题选项（避免 XAML 使用开放泛型）。</summary>
public sealed record ThemeOption(string Value, string DisplayName);

/// <summary>代理模式选项。</summary>
public sealed record ProxyModeOption(Glyphix.Core.Configuration.ProxyMode Value, string DisplayName);

/// <summary>结果列表项。</summary>
public sealed class ResultItemViewModel : ViewModelBase
{
    private ResultRecord _record;

    public ResultItemViewModel(ResultRecord record, ILocalizer localizer) : base(localizer) => _record = record;

    public ResultRecord Record => _record;

    /// <summary>人工编辑回写后替换记录（IR 变更），列表项同步刷新。</summary>
    public void UpdateRecord(ResultRecord record)
    {
        if (ReferenceEquals(_record, record))
        {
            return;
        }

        _record = record;
        OnPropertyChanged(nameof(Record));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(PageText));
    }

    public string FileName => _record.FileName;

    public string Subtitle => F(
        "Result.List.Subtitle",
        _record.EngineName,
        UiFormat.Duration(_record.Result.Duration),
        _record.CompletedAt.ToString("HH:mm", System.Globalization.CultureInfo.CurrentCulture));

    public string PageText => F("Result.List.Pages", _record.Result.Pages.Count);

    public override string ToString() => FileName;

    protected override void OnLanguageChanged() => OnPropertyChanged(nameof(Subtitle));
}
