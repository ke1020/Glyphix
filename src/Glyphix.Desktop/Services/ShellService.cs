using System.Diagnostics;
using Glyphix.Platform;
using Serilog;

namespace Glyphix.Desktop.Services;

/// <summary>打开目录 / URL / 在文件管理器中显示（设计文档 §17.8）；失败返回 false，不抛异常。</summary>
public interface IShellService
{
    Task<bool> OpenFolderAsync(string path);

    Task<bool> OpenUrlAsync(string url);

    Task<bool> RevealInFileManagerAsync(string path);
}

public abstract class ShellServiceBase : IShellService
{
    public Task<bool> OpenFolderAsync(string path) => RunAsync(OpenFolderCommand(path));

    public Task<bool> OpenUrlAsync(string url) => RunAsync(OpenUrlCommand(url));

    public Task<bool> RevealInFileManagerAsync(string path) => RunAsync(RevealCommand(path));

    protected abstract (string File, string[] Args) OpenFolderCommand(string path);

    protected abstract (string File, string[] Args) RevealCommand(string path);

    protected virtual (string File, string[] Args) OpenUrlCommand(string url) => ("__default__", [url]);

    private static async Task<bool> RunAsync((string File, string[] Args) command)
    {
        try
        {
            var info = new ProcessStartInfo
            {
                UseShellExecute = command.File == "__default__",
                CreateNoWindow = command.File != "__default__"
            };

            if (command.File == "__default__")
            {
                info.FileName = command.Args[0];
            }
            else
            {
                info.FileName = command.File;
                foreach (var arg in command.Args)
                {
                    info.ArgumentList.Add(arg);
                }
            }

            using var process = Process.Start(info);
            await Task.CompletedTask.ConfigureAwait(false);
            return process is not null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Log.Warning(ex, "Shell 操作失败：{File}", command.File);
            return false;
        }
    }
}

/// <summary>Windows：explorer / URL 走系统默认程序。</summary>
public sealed class WindowsShellService : ShellServiceBase
{
    protected override (string File, string[] Args) OpenFolderCommand(string path) => ("explorer.exe", [path]);

    protected override (string File, string[] Args) RevealCommand(string path) => ("explorer.exe", ["/select,", path]);
}

/// <summary>macOS：open -R 对应“在访达中显示”。</summary>
public sealed class MacShellService : ShellServiceBase
{
    protected override (string File, string[] Args) OpenFolderCommand(string path) => ("open", [path]);

    protected override (string File, string[] Args) RevealCommand(string path) => ("open", ["-R", path]);
}

/// <summary>Linux：xdg-open 没有统一“选中”语义，退化为打开所在目录。</summary>
public sealed class LinuxShellService : ShellServiceBase
{
    protected override (string File, string[] Args) OpenFolderCommand(string path) => ("xdg-open", [path]);

    protected override (string File, string[] Args) RevealCommand(string path) => ("xdg-open", [path]);
}
