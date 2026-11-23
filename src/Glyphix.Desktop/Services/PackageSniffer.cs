using System.IO.Compression;

namespace Glyphix.Desktop.Services;

/// <summary>拖入的 .zip 是什么包。</summary>
internal enum PackageKind
{
    /// <summary>不是 zip，或包内没有可识别的清单。</summary>
    Unknown,

    /// <summary>模型包（<c>glyphix-model.json</c>）。</summary>
    Model,

    /// <summary>共享运行时包（<c>glyphix-runtime.json</c>）。</summary>
    Runtime
}

/// <summary>
/// 按包内清单文件名区分模型包与运行时包（只读 zip 目录，不解压）。
/// 拖入与「导入」按钮共用同一判定，避免把运行时包当模型包解析。
/// </summary>
internal static class PackageSniffer
{
    public static PackageKind Detect(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return PackageKind.Unknown;
        }

        try
        {
            using var archive = ZipFile.OpenRead(path);
            if (archive.GetEntry(RuntimeInstallService.PackageManifestFileName) is not null)
            {
                return PackageKind.Runtime;
            }

            if (archive.GetEntry(ModelPackageService.ManifestFileName) is not null)
            {
                return PackageKind.Model;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            // 不是 zip 或读不了：交给导入流程给出统一错误提示。
        }

        return PackageKind.Unknown;
    }
}
