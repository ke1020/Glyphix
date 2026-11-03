using Avalonia.Controls;

namespace Glyphix.Desktop.Services;

/// <summary>主窗口访问器：对话框与剪贴板需要 TopLevel，ViewModel 不直接持有 Window。</summary>
public interface IAppWindowAccessor
{
    Window? Window { get; }

    void SetWindow(Window window);
}

public sealed class AppWindowAccessor : IAppWindowAccessor
{
    public Window? Window { get; private set; }

    public void SetWindow(Window window) => Window = window;
}
