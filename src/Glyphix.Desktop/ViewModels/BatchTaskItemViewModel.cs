using CommunityToolkit.Mvvm.Input;
using Glyphix.Core.Domain;
using Glyphix.Desktop.Services;
using Glyphix.Desktop.Services.Localization;

namespace Glyphix.Desktop.ViewModels;

/// <summary>批量任务行：状态机由 BatchRunner 的进度回调驱动（设计文档 §14.1）。</summary>
public sealed class BatchTaskItemViewModel : ViewModelBase
{
    private readonly Func<string?, string> _engineNameResolver;
    private readonly Action<BatchTaskItemViewModel> _onRemove;
    private readonly Action<BatchTaskItemViewModel> _onOverride;
    private readonly Action<BatchTaskItemViewModel> _onOpenResult;
    private readonly Action<BatchTaskItemViewModel> _onAiToggled;

    private BatchItemState _state = BatchItemState.Pending;
    private OcrStage? _stage;
    private double _progress;
    private int? _page;
    private int? _totalPages;
    private bool _isOverrideEnabled = true;
    private bool _aiEnabled;
    private bool _aiToggleEnabled = true;
    private bool _isAiAvailable = true;
    private OcrResult? _result;
    private ResultRecord? _record;
    private OcrParameterOverride? _parameterOverride;
    private string? _errorKey;

    public BatchTaskItemViewModel(
        string sourcePath,
        long sizeBytes,
        DateTimeOffset addedAt,
        Func<string?, string> engineNameResolver,
        Action<BatchTaskItemViewModel> onRemove,
        Action<BatchTaskItemViewModel> onOverride,
        Action<BatchTaskItemViewModel> onOpenResult,
        Action<BatchTaskItemViewModel> onAiToggled,
        ILocalizer localizer)
        : base(localizer)
    {
        SourcePath = sourcePath;
        SizeBytes = sizeBytes;
        AddedAt = addedAt;
        _engineNameResolver = engineNameResolver;
        _onRemove = onRemove;
        _onOverride = onOverride;
        _onOpenResult = onOpenResult;
        _onAiToggled = onAiToggled;

        RemoveCommand = new RelayCommand(() => _onRemove(this));
        OverrideCommand = new RelayCommand(() => _onOverride(this));
        OpenResultCommand = new RelayCommand(() => _onOpenResult(this));
    }

    public string SourcePath { get; }

    public long SizeBytes { get; }

    public DateTimeOffset AddedAt { get; }

    public string FileName => Path.GetFileName(SourcePath);

    public string SizeText => UiFormat.Bytes(SizeBytes);

    public string AddedAtText => F("Batch.Row.AddedAt", AddedAt.ToString("HH:mm", System.Globalization.CultureInfo.CurrentCulture));

    public IRelayCommand RemoveCommand { get; }

    public IRelayCommand OverrideCommand { get; }

    public IRelayCommand OpenResultCommand { get; }

    public OcrParameterOverride? ParameterOverride
    {
        get => _parameterOverride;
        set
        {
            if (SetProperty(ref _parameterOverride, value))
            {
                OnPropertyChanged(nameof(EngineText));
                OnPropertyChanged(nameof(LanguageText));
                OnPropertyChanged(nameof(HasOverride));
            }
        }
    }

    public bool HasOverride => _parameterOverride is not null;

    public BatchItemState State
    {
        get => _state;
        private set
        {
            if (SetProperty(ref _state, value))
            {
                NotifyStateDependents();
            }
        }
    }

    public double Progress
    {
        get => _progress;
        private set
        {
            if (SetProperty(ref _progress, value))
            {
                OnPropertyChanged(nameof(ProgressText));
            }
        }
    }

    /// <summary>未开始也显示 0%：进度列常显，避免加入队列后整列为空。</summary>
    public string ProgressText => State switch
    {
        BatchItemState.Succeeded => L("Batch.Progress.Done"),
        BatchItemState.Running => UiFormat.Percent(Progress),
        BatchItemState.Pending => UiFormat.Percent(0),
        _ => "—"
    };

    /// <summary>未开始也显示进度条（0%）：加入队列后进度列就有明确的「还没开始跑」的视觉反馈。</summary>
    public bool ShowProgress => State is BatchItemState.Pending or BatchItemState.Running;

    /// <summary>引擎上报的细化阶段；终态与非运行时为 null。</summary>
    public OcrStage? Stage
    {
        get => _stage;
        private set
        {
            if (SetProperty(ref _stage, value))
            {
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    public string StatusText => State switch
    {
        BatchItemState.Succeeded => L("Batch.Status.Succeeded"),
        BatchItemState.Running => RunningStatusText,
        BatchItemState.Failed => L("Batch.Status.Failed"),
        BatchItemState.Canceled => L("Batch.Status.Canceled"),
        BatchItemState.Skipped => L("Batch.Status.Skipped"),
        _ => L("Batch.Status.Pending")
    };

    /// <summary>多页输入（PDF）在阶段文案后补「第 x/y 页」；单页保持原样，不多占宽度。</summary>
    private string RunningStatusText
    {
        get
        {
            var stage = Stage switch
            {
                OcrStage.Preparing => L("Batch.Status.Optimizing"),
                OcrStage.Orientation => L("Batch.Status.Orientation"),
                OcrStage.Layout => L("Batch.Status.Layout"),
                OcrStage.Recognition => L("Batch.Status.Recognizing"),
                OcrStage.Postprocess => L("Batch.Status.Postprocess"),
                OcrStage.Finalizing => L("Batch.Status.Finalizing"),
                _ => L("Batch.Status.Running")
            };

            return _page is { } page && _totalPages is > 1
                ? F("Batch.Status.Page", stage, page, _totalPages.Value)
                : stage;
        }
    }

    public string StatusKind => State switch
    {
        BatchItemState.Succeeded => "success",
        BatchItemState.Failed => "danger",
        BatchItemState.Running => "accent",
        _ => "muted"
    };

    public string? ErrorMessage => string.IsNullOrWhiteSpace(_errorKey) ? null : L(_errorKey);

    public bool HasError => !string.IsNullOrWhiteSpace(_errorKey);

    public string EngineText => _engineNameResolver(_parameterOverride?.EngineId);

    public string LanguageText => _parameterOverride?.Language is { Length: > 0 } language
        ? LanguageNames.Display(language, Localizer)
        : L("Batch.FollowBatch");

    public OcrResult? Result => _result;

    public ResultRecord? Record => _record;

    public bool IsSucceeded => State == BatchItemState.Succeeded;

    public bool IsRunning => State == BatchItemState.Running;

    public bool IsFailedState => State == BatchItemState.Failed;

    public string OverrideLabel => L("Batch.Override.Applied");

    public bool CanRemove => State is BatchItemState.Pending or BatchItemState.Failed or BatchItemState.Canceled or BatchItemState.Succeeded;

    public bool CanOpenResult => _record is not null;

    public bool CanRetry => State is BatchItemState.Failed or BatchItemState.Canceled;

    /// <summary>批次运行中禁用，避免“应用成功但结果不变”。</summary>
    public bool IsOverrideEnabled
    {
        get => _isOverrideEnabled;
        set => SetProperty(ref _isOverrideEnabled, value);
    }

    /// <summary>
    /// 本任务是否调用在线模型校对（隐私优先，默认关闭）。
    /// 开关只影响下一次执行：批次参数在开始时快照，运行中改动不生效。
    /// </summary>
    public bool AiEnabled
    {
        get => _aiEnabled;
        set
        {
            if (!SetProperty(ref _aiEnabled, value))
            {
                return;
            }

            _onAiToggled(this);
        }
    }

    /// <summary>批次运行中禁用 AI 开关，避免“开了但本次没跑”的误解。</summary>
    public bool AiToggleEnabled
    {
        get => _aiToggleEnabled;
        set => SetProperty(ref _aiToggleEnabled, value);
    }

    /// <summary>全局配置关闭校对（<c>features.enableAi</c>）时整列隐藏，界面不可见。</summary>
    public bool IsAiAvailable
    {
        get => _isAiAvailable;
        set => SetProperty(ref _isAiAvailable, value);
    }

    public string AiTip => L("Batch.Ai.Toggle");

    public void ResetForRun()
    {
        _errorKey = null;
        _result = null;
        _record = null;
        _page = null;
        _totalPages = null;
        Stage = null;
        Progress = 0;
        State = BatchItemState.Pending;
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(CanOpenResult));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(CanRemove));
    }

    public void Apply(BatchProgress progress, ResultRecord? record)
    {
        // 引擎线程的进度经 Progress<T> 异步投递，可能晚于终态报告到达；
        // 进入终态后不再接受「识别中」，否则状态会从已完成回退成识别中。
        if (progress.State == BatchItemState.Running
            && State is not (BatchItemState.Pending or BatchItemState.Running))
        {
            return;
        }

        State = progress.State;
        Stage = progress.State == BatchItemState.Running ? progress.Stage : null;
        _page = progress.State == BatchItemState.Running ? progress.Page : null;
        _totalPages = progress.State == BatchItemState.Running ? progress.TotalPages : null;

        if (progress.State == BatchItemState.Running && double.IsFinite(progress.Progress))
        {
            // 识别与 AI 校验共用同一条进度条，Progress<T> 异步投递可能乱序：运行中只允许前进。
            Progress = Math.Clamp(Math.Max(Progress, progress.Progress), 0, 1);
        }
        else
        {
            Progress = progress.Progress;
        }

        switch (progress.State)
        {
            case BatchItemState.Succeeded:
                _result = progress.ItemResult?.Result;
                _record = record;
                _errorKey = null;
                break;
            case BatchItemState.Failed:
                _errorKey = progress.ErrorMessageKey;
                Progress = 0;
                break;
            case BatchItemState.Canceled:
            case BatchItemState.Pending:
                Progress = 0;
                break;
        }

        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasError));

        // State 先于 _record 赋值，CanOpenResult 必须在记录写入后再通知一次，
        // 否则“查看结果”按钮要等页面重新绑定（切页返回）才出现。
        NotifyStateDependents();
    }

    public void MarkCanceled()
    {
        if (State is BatchItemState.Pending or BatchItemState.Running)
        {
            State = BatchItemState.Canceled;
            Stage = null;
            _page = null;
            _totalPages = null;
            Progress = 0;
        }
    }

    private void NotifyStateDependents()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusKind));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(ShowProgress));
        OnPropertyChanged(nameof(CanRemove));
        OnPropertyChanged(nameof(CanOpenResult));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(IsSucceeded));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsFailedState));
    }

    protected override void OnLanguageChanged()
    {
        NotifyStateDependents();
        OnPropertyChanged(nameof(AddedAtText));
        OnPropertyChanged(nameof(EngineText));
        OnPropertyChanged(nameof(LanguageText));
        OnPropertyChanged(nameof(ErrorMessage));
    }
}
