using System.Collections.ObjectModel;
using Avalonia.Threading;
using Glyphix.Desktop.Services.Localization;

namespace Glyphix.Desktop.Services.Feedback;

public enum ToastLevel
{
    Info,
    Success,
    Warning,
    Error
}

/// <summary>一条待显示的提示；级别只用于选择配色（成功绿 / 错误红 / 警告黄 / 提示蓝）。</summary>
public sealed record ToastMessage(Guid Id, string Text, ToastLevel Level)
{
    public bool IsInfo => Level == ToastLevel.Info;

    public bool IsSuccess => Level == ToastLevel.Success;

    public bool IsWarning => Level == ToastLevel.Warning;

    public bool IsError => Level == ToastLevel.Error;
}

/// <summary>
/// 一条瞬时反馈通道。<see cref="IToastService"/> 自身是主窗口通道，
/// 子窗口用 <see cref="IToastService.CreateChannel"/> 取独立通道，提示只出现在自己的窗口里。
/// </summary>
public interface IToastChannel
{
    ObservableCollection<ToastMessage> Messages { get; }

    void Show(string messageKey, ToastLevel level = ToastLevel.Info, params object?[] args);

    void Dismiss(Guid id);

    /// <summary>清空通道内尚未消失的提示（子窗口关闭时调用，避免下次打开残留）。</summary>
    void Clear();
}

public interface IToastService : IToastChannel
{
    /// <summary>创建独立通道：提示只显示在绑定该通道的窗口。</summary>
    IToastChannel CreateChannel();
}

public sealed class ToastService : IToastService
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(4.5);

    private readonly ILocalizer _localizer;
    private readonly IUiDispatcher _dispatcher;
    private readonly ToastChannel _main;

    public ToastService(ILocalizer localizer, IUiDispatcher dispatcher)
    {
        _localizer = localizer;
        _dispatcher = dispatcher;
        _main = new ToastChannel(localizer, dispatcher, Lifetime);
    }

    public ObservableCollection<ToastMessage> Messages => _main.Messages;

    public void Show(string messageKey, ToastLevel level = ToastLevel.Info, params object?[] args) =>
        _main.Show(messageKey, level, args);

    public void Dismiss(Guid id) => _main.Dismiss(id);

    public void Clear() => _main.Clear();

    public IToastChannel CreateChannel() => new ToastChannel(_localizer, _dispatcher, Lifetime);
}

/// <summary>通道实现：本地化文案 + 定时消失，容错上界 3 条。</summary>
internal sealed class ToastChannel : IToastChannel
{
    private readonly ILocalizer _localizer;
    private readonly IUiDispatcher _dispatcher;
    private readonly TimeSpan _lifetime;

    public ToastChannel(ILocalizer localizer, IUiDispatcher dispatcher, TimeSpan lifetime)
    {
        _localizer = localizer;
        _dispatcher = dispatcher;
        _lifetime = lifetime;
    }

    public ObservableCollection<ToastMessage> Messages { get; } = [];

    public void Show(string messageKey, ToastLevel level = ToastLevel.Info, params object?[] args)
    {
        var text = _localizer.Format(messageKey, args);
        var message = new ToastMessage(Guid.NewGuid(), text, level);

        _dispatcher.Post(() =>
        {
            Messages.Add(message);
            while (Messages.Count > 3)
            {
                Messages.RemoveAt(0);
            }
        });

        var timer = new DispatcherTimer { Interval = _lifetime };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Dismiss(message.Id);
        };
        timer.Start();
    }

    public void Dismiss(Guid id) => _dispatcher.Post(() =>
    {
        var existing = Messages.FirstOrDefault(item => item.Id == id);
        if (existing is not null)
        {
            Messages.Remove(existing);
        }
    });

    public void Clear() => _dispatcher.Post(() => Messages.Clear());
}
