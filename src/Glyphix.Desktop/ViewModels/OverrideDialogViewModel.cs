using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using Glyphix.Core.Domain;
using Glyphix.Core.Services;
using Glyphix.Desktop.Services.Localization;

namespace Glyphix.Desktop.ViewModels;

public sealed record LayoutOption(string Key, string DisplayName, bool? Value);

/// <summary>
/// 单任务参数覆盖（设计文档 §9.2、原型弹层）：
/// 未填写/选择“继承批次”的项不写入覆盖，最终生效参数实时展示。
/// </summary>
public sealed class OverrideDialogViewModel : ViewModelBase
{
    private readonly IParameterMergeService _merge;
    private readonly Action<OcrParameterOverride?> _onApply;
    private readonly IReadOnlyList<EngineOption> _engineOptions;
    private readonly IReadOnlyList<LanguageOption> _languageOptions;

    private BatchTaskItemViewModel? _task;
    private BatchOptions _batchOptions =
        new(ParameterMergeService.FallbackEngineId, "auto", true, 1, new Dictionary<string, string>());
    private EngineOption? _selectedEngine;
    private LanguageOption? _selectedLanguage;
    private LayoutOption? _selectedLayout;
    private string _pageRange = string.Empty;
    private string _effectiveText = string.Empty;
    private string? _validationMessage;
    private bool _isOpen;

    public OverrideDialogViewModel(
        IParameterMergeService merge,
        IReadOnlyList<EngineOption> engineOptions,
        IReadOnlyList<LanguageOption> languageOptions,
        Action<OcrParameterOverride?> onApply,
        ILocalizer localizer)
        : base(localizer)
    {
        _merge = merge;
        _onApply = onApply;
        _engineOptions = engineOptions;
        _languageOptions = languageOptions;

        ApplyCommand = new RelayCommand(Apply);
        CancelCommand = new RelayCommand(Close);
        RebuildLayoutOptions();
    }

    public IRelayCommand ApplyCommand { get; }

    public IRelayCommand CancelCommand { get; }

    /// <summary>
    /// 覆盖弹层的引擎项按引擎去重：批次下拉按「引擎 + 量化档位」展开，
    /// 但单任务覆盖只到引擎粒度，档位由批次参数决定，这里不能出现同名多档。
    /// </summary>
    public ObservableCollection<EngineOption> EngineOptions { get; } = [];

    public IReadOnlyList<LanguageOption> LanguageOptions => _languageOptions;

    public List<LayoutOption> LayoutOptions { get; } = [];

    public bool IsOpen
    {
        get => _isOpen;
        private set => SetProperty(ref _isOpen, value);
    }

    public string FileName => _task is null ? string.Empty : Path.GetFileName(_task.SourcePath);

    public EngineOption? SelectedEngine
    {
        get => _selectedEngine;
        set
        {
            if (SetProperty(ref _selectedEngine, value))
            {
                UpdateEffective();
            }
        }
    }

    public LanguageOption? SelectedLanguage
    {
        get => _selectedLanguage;
        set
        {
            if (SetProperty(ref _selectedLanguage, value))
            {
                UpdateEffective();
            }
        }
    }

    public LayoutOption? SelectedLayout
    {
        get => _selectedLayout;
        set
        {
            if (SetProperty(ref _selectedLayout, value))
            {
                UpdateEffective();
            }
        }
    }

    public string PageRange
    {
        get => _pageRange;
        set
        {
            if (SetProperty(ref _pageRange, value))
            {
                ValidatePageRange();
                UpdateEffective();
            }
        }
    }

    public string EffectiveText
    {
        get => _effectiveText;
        private set => SetProperty(ref _effectiveText, value);
    }

    public string? ValidationMessage
    {
        get => _validationMessage;
        private set
        {
            if (SetProperty(ref _validationMessage, value))
            {
                OnPropertyChanged(nameof(HasValidationError));
                OnPropertyChanged(nameof(CanApply));
            }
        }
    }

    public bool HasValidationError => !string.IsNullOrWhiteSpace(ValidationMessage);

    public bool CanApply => !HasValidationError;

    public string Title => L("Batch.Override.Title");

    public string Description => L("Batch.Override.Description");

    public string EngineLabel => L("Batch.Params.Engine");

    public string LanguageLabel => L("Batch.Params.Language");

    public string PageRangeLabel => L("Batch.Override.PageRange");

    public string PageRangePlaceholder => L("Batch.Override.PageRangePlaceholder");

    public string LayoutLabel => L("Batch.Params.Layout");

    public string EffectiveLabel => L("Batch.Override.Effective");

    public string ApplyLabel => L("Batch.Override.Apply");

    public string CancelLabel => L("Common.Cancel");

    public string FileLabel => L("Batch.Override.File");

    public void Open(BatchTaskItemViewModel task, BatchOptions batchOptions)
    {
        _task = task;
        _batchOptions = batchOptions;

        RefreshEngineOptions();

        _selectedEngine = EngineOptions.FirstOrDefault(
                              option => option.EngineId == task.ParameterOverride?.EngineId)
                          ?? EngineOptions[0];
        _selectedLanguage = _languageOptions.FirstOrDefault(
                                option => option.Code == task.ParameterOverride?.Language)
                            ?? _languageOptions[0];

        _selectedLayout = task.ParameterOverride?.PreserveLayout is { } preserve
            ? LayoutOptions.First(option => option.Value == preserve)
            : LayoutOptions[0];

        _pageRange = task.ParameterOverride?.PageRange ?? string.Empty;
        ValidationMessage = null;

        OnPropertyChanged(nameof(FileName));
        OnPropertyChanged(nameof(SelectedEngine));
        OnPropertyChanged(nameof(SelectedLanguage));
        OnPropertyChanged(nameof(SelectedLayout));
        OnPropertyChanged(nameof(PageRange));
        UpdateEffective();
        IsOpen = true;
    }

    /// <summary>按引擎去重重建覆盖项：只保留引擎粒度，档位由批次参数决定。</summary>
    private void RefreshEngineOptions()
    {
        EngineOptions.Clear();
        foreach (var group in _engineOptions.GroupBy(option => option.EngineId ?? string.Empty, StringComparer.Ordinal))
        {
            var first = group.First();
            EngineOptions.Add(first with { DisplayName = first.EngineDisplayName, ModelId = null });
        }
    }

    public void Close() => IsOpen = false;

    private void Apply()
    {
        if (_task is null || !CanApply)
        {
            return;
        }

        var layoutOverride = _selectedLayout?.Value;
        var overrideValue = new OcrParameterOverride(
            Language: _selectedLanguage?.Code,
            EngineId: _selectedEngine?.EngineId,
            PreserveLayout: layoutOverride,
            PageRange: string.IsNullOrWhiteSpace(_pageRange) ? null : _pageRange.Trim());

        var isEmpty = overrideValue.Language is null &&
                      overrideValue.EngineId is null &&
                      overrideValue.PreserveLayout is null &&
                      overrideValue.PageRange is null;

        _onApply(isEmpty ? null : overrideValue);
        IsOpen = false;
    }

    private void ValidatePageRange()
    {
        if (string.IsNullOrWhiteSpace(_pageRange))
        {
            ValidationMessage = null;
            return;
        }

        var text = _pageRange.Replace(" ", string.Empty, StringComparison.Ordinal);
        var valid = text.Split(',', StringSplitOptions.RemoveEmptyEntries).All(part =>
        {
            var bounds = part.Split('-', StringSplitOptions.TrimEntries);
            return bounds.Length switch
            {
                1 => int.TryParse(bounds[0], out var single) && single > 0,
                2 => int.TryParse(bounds[0], out var start) &&
                     int.TryParse(bounds[1], out var end) &&
                     start > 0 && end >= start,
                _ => false
            };
        });

        ValidationMessage = valid ? null : L("Batch.Override.PageRangeInvalid");
    }

    private void UpdateEffective()
    {
        if (_task is null)
        {
            return;
        }

        var batchLayer = new OcrParameterOverride(
            Language: null,
            EngineId: null);

        var engineId = _selectedEngine?.EngineId ?? _batchOptions.DefaultEngineId;
        var language = _selectedLanguage?.Code ?? _batchOptions.DefaultLanguage;
        var preserve = _selectedLayout?.Value ?? _batchOptions.PreserveLayout;

        var effective = _merge.Merge(
            new OcrParameterOverride(
                Language: _batchOptions.DefaultLanguage,
                EngineId: _batchOptions.DefaultEngineId,
                PreserveLayout: _batchOptions.PreserveLayout),
            new OcrParameterOverride(),
            batchLayer,
            new OcrParameterOverride(null, _selectedEngine?.EngineId, _selectedLayout?.Value),
            _batchOptions.EngineOptions,
            null);

        var engineName = _selectedEngine?.DisplayName ?? engineId;
        var languageName = LanguageNames.Display(language, Localizer);
        var layoutText = preserve ? L("Batch.Layout.Preserve") : L("Batch.Layout.TextOnly");

        EffectiveText = F(
            "Batch.Override.EffectiveFormat",
            engineName,
            languageName,
            layoutText,
            string.IsNullOrWhiteSpace(_pageRange) ? L("Batch.Override.AllPages") : _pageRange.Trim());

        _ = effective;
    }

    private void RebuildLayoutOptions()
    {
        LayoutOptions.Clear();
        LayoutOptions.Add(new LayoutOption("inherit", L("Batch.Layout.Inherit"), null));
        LayoutOptions.Add(new LayoutOption("preserve", L("Batch.Layout.Preserve"), true));
        LayoutOptions.Add(new LayoutOption("text", L("Batch.Layout.TextOnly"), false));
        _selectedLayout ??= LayoutOptions[0];
        OnPropertyChanged(nameof(LayoutOptions));
    }

    protected override void OnLanguageChanged()
    {
        var current = _selectedLayout?.Key;
        RebuildLayoutOptions();
        _selectedLayout = LayoutOptions.FirstOrDefault(option => option.Key == current) ?? LayoutOptions[0];
        OnPropertyChanged(nameof(SelectedLayout));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(EngineLabel));
        OnPropertyChanged(nameof(LanguageLabel));
        OnPropertyChanged(nameof(PageRangeLabel));
        OnPropertyChanged(nameof(PageRangePlaceholder));
        OnPropertyChanged(nameof(LayoutLabel));
        OnPropertyChanged(nameof(EffectiveLabel));
        OnPropertyChanged(nameof(ApplyLabel));
        OnPropertyChanged(nameof(CancelLabel));
        OnPropertyChanged(nameof(FileLabel));
        UpdateEffective();
    }
}
