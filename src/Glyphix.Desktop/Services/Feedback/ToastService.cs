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

public sealed record ToastMessage(Guid Id, string Text, ToastLevel Level);

public interface IToastService
{
    ObservableCollection<ToastMessage> Messages { get; }

    /// <summary>展示一条瞬时提示（操作结果不静默，规范 §18）。</summary>
    void Show(string messageKey, ToastLevel level = ToastLevel.Info, params object?[] args);

    void Dismiss(Guid id);
}

public sealed class ToastService : IToastService
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(4.5);

    private readonly ILocalizer _localizer;
    private readonly IUiDispatcher _dispatcher;

    public ToastService(ILocalizer localizer, IUiDispatcher dispatcher)
    {
        _localizer = localizer;
        _dispatcher = dispatcher;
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

        var timer = new DispatcherTimer { Interval = Lifetime };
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
}
