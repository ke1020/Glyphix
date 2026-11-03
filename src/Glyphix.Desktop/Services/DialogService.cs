using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;

namespace Glyphix.Desktop.Services;

/// <summary>文件对话框（设计文档 §17.8）：只返回本地路径，取消返回空集合。</summary>
public interface IDialogService
{
    Task<IReadOnlyList<string>> PickFilesAsync(CancellationToken token);

    /// <summary>按扩展名挑选单个文件（导入模型包等），取消返回 null。</summary>
    Task<string?> PickFileAsync(string extension, string typeName, CancellationToken token);

    Task<string?> PickSaveFileAsync(string suggestedName, string extension, string typeName, CancellationToken token);

    Task<string?> PickFolderAsync(string? startDirectory, CancellationToken token);
}

public sealed class DialogService : IDialogService
{
    private static readonly FilePickerFileType Documents = new("Documents")
    {
        Patterns = ["*.pdf", "*.png", "*.jpg", "*.jpeg", "*.webp", "*.tif", "*.tiff", "*.txt", "*.md"],
        MimeTypes = ["application/pdf", "image/*", "text/plain"]
    };

    private readonly IAppWindowAccessor _accessor;

    public DialogService(IAppWindowAccessor accessor) => _accessor = accessor;

    public async Task<IReadOnlyList<string>> PickFilesAsync(CancellationToken token)
    {
        if (_accessor.Window?.StorageProvider is not { } provider)
        {
            return [];
        }

        var files = await provider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Glyphix · 选择文件",
            AllowMultiple = true,
            FileTypeFilter = [Documents, FilePickerFileTypes.All]
        }).ConfigureAwait(true);

        token.ThrowIfCancellationRequested();
        return files
            .Select(file => file.TryGetLocalPath())
            .Where(path => !string.IsNullOrEmpty(path))
            .Select(path => path!)
            .ToArray();
    }

    public async Task<string?> PickFileAsync(string extension, string typeName, CancellationToken token)
    {
        if (_accessor.Window?.StorageProvider is not { } provider)
        {
            return null;
        }

        var files = await provider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Glyphix · 导入",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(typeName) { Patterns = ["*" + extension] },
                FilePickerFileTypes.All
            ]
        }).ConfigureAwait(true);

        token.ThrowIfCancellationRequested();
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public async Task<string?> PickSaveFileAsync(
        string suggestedName,
        string extension,
        string typeName,
        CancellationToken token)
    {
        if (_accessor.Window?.StorageProvider is not { } provider)
        {
            return null;
        }

        var file = await provider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Glyphix · 导出",
            SuggestedFileName = suggestedName,
            DefaultExtension = extension.TrimStart('.'),
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType(typeName) { Patterns = ["*" + extension] }]
        }).ConfigureAwait(true);

        token.ThrowIfCancellationRequested();
        return file?.TryGetLocalPath();
    }

    public async Task<string?> PickFolderAsync(string? startDirectory, CancellationToken token)
    {
        if (_accessor.Window?.StorageProvider is not { } provider)
        {
            return null;
        }

        IStorageFolder? start = null;
        if (!string.IsNullOrWhiteSpace(startDirectory) && Directory.Exists(startDirectory))
        {
            start = await provider.TryGetFolderFromPathAsync(startDirectory).ConfigureAwait(true);
        }

        var folder = await provider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Glyphix · 选择目录",
            AllowMultiple = false,
            SuggestedStartLocation = start
        }).ConfigureAwait(true);

        token.ThrowIfCancellationRequested();
        return folder.Count > 0 ? folder[0].TryGetLocalPath() : null;
    }
}

/// <summary>剪贴板（日志复制等）；失败返回 false，不抛异常。</summary>
public interface IClipboardService
{
    Task<bool> CopyAsync(string text);
}

public sealed class ClipboardService : IClipboardService
{
    private readonly IAppWindowAccessor _accessor;

    public ClipboardService(IAppWindowAccessor accessor) => _accessor = accessor;

    public async Task<bool> CopyAsync(string text)
    {
        if (_accessor.Window?.Clipboard is not { } clipboard)
        {
            return false;
        }

        try
        {
            await clipboard.SetTextAsync(text).ConfigureAwait(true);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            return false;
        }
    }
}
