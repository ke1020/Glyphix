namespace Glyphix.Core.Services;

/// <summary>目标平台；由调用方传入，Core 不判断 OperatingSystem（设计文档 §10.5）。</summary>
public enum FileNamePlatform
{
    Windows,
    MacOS,
    Linux
}

/// <summary>导出文件名清理：按平台处理非法字符与 Windows 保留名。</summary>
public static class FileNameSanitizer
{
    private static readonly char[] WindowsInvalid = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    private static readonly HashSet<string> WindowsReserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public const string FallbackName = "untitled";

    /// <summary>清理文件名（可含扩展名），返回可安全落盘的名字。</summary>
    public static string Sanitize(string fileName, FileNamePlatform platform, char replacement = '_')
    {
        var name = (fileName ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            return FallbackName;
        }

        var builder = new System.Text.StringBuilder(name.Length);
        foreach (var ch in name)
        {
            if (char.IsControl(ch))
            {
                builder.Append(replacement);
                continue;
            }

            if (platform == FileNamePlatform.Windows)
            {
                builder.Append(WindowsInvalid.Contains(ch) ? replacement : ch);
            }
            else
            {
                // macOS / Linux 只禁止 '/' 与 NUL
                builder.Append(ch is '/' or '\0' ? replacement : ch);
            }
        }

        var sanitized = builder.ToString().Trim();

        if (platform == FileNamePlatform.Windows)
        {
            sanitized = sanitized.TrimEnd('.', ' ');
        }

        if (sanitized.Length == 0)
        {
            return FallbackName;
        }

        if (platform == FileNamePlatform.Windows && IsWindowsReserved(sanitized))
        {
            sanitized = "_" + sanitized;
        }

        return sanitized;
    }

    public static bool IsValid(string fileName, FileNamePlatform platform) =>
        string.Equals(Sanitize(fileName, platform), fileName, StringComparison.Ordinal) &&
        !string.IsNullOrWhiteSpace(fileName);

    private static bool IsWindowsReserved(string name)
    {
        var stem = name;
        var dot = name.IndexOf('.', StringComparison.Ordinal);
        if (dot >= 0)
        {
            stem = name[..dot];
        }

        return WindowsReserved.Contains(stem);
    }
}
