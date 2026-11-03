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
public sealed record EngineOption(string? EngineId, string DisplayName)
{
    public bool IsInherit => EngineId is null;
}

/// <summary>语言下拉项。</summary>
public sealed record LanguageOption(string Code, string DisplayName);

/// <summary>主题选项（避免 XAML 使用开放泛型）。</summary>
public sealed record ThemeOption(string Value, string DisplayName);

/// <summary>代理模式选项。</summary>
public sealed record ProxyModeOption(Glyphix.Core.Configuration.ProxyMode Value, string DisplayName);

/// <summary>结果列表项。</summary>
public sealed class ResultItemViewModel : ViewModelBase
{
    private readonly ResultRecord _record;

    public ResultItemViewModel(ResultRecord record, ILocalizer localizer) : base(localizer) => _record = record;

    public ResultRecord Record => _record;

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
