using Glyphix.Desktop.Services;
using Glyphix.Platform;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// 换发行包（cn ↔ intl）后的语言处理：同一版本内保留用户选择，
/// 跨版本首次启动回到新版本的构建默认，避免国内版残留的 zh-CN 带进国际版。
/// </summary>
public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "glyphix-settings-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响断言。
        }
    }

    [Fact]
    public void SameEdition_KeepsSavedLanguage()
    {
        WriteSettings($$"""
                        {
                          "language": "ja-JP",
                          "buildEdition": "{{AppEdition.Name}}"
                        }
                        """);

        var store = CreateStore();

        Assert.Equal("ja-JP", store.Current.Language);
        Assert.Equal(AppEdition.Name, store.Current.BuildEdition);
    }

    [Fact]
    public void OtherEdition_ResetsLanguageToBuildDefault()
    {
        var other = AppEdition.Name == "cn" ? "intl" : "cn";
        WriteSettings($$"""
                        {
                          "language": "zh-CN",
                          "buildEdition": "{{other}}"
                        }
                        """);

        var store = CreateStore();

        Assert.Null(store.Current.Language);
        Assert.Equal(AppEdition.Name, store.Current.BuildEdition);
    }

    [Fact]
    public void LegacySettingsWithoutEdition_ResetsLanguageOnce()
    {
        WriteSettings("""
                      {
                        "language": "zh-CN"
                      }
                      """);

        var store = CreateStore();

        Assert.Null(store.Current.Language);
        Assert.Equal(AppEdition.Name, store.Current.BuildEdition);
    }

    private JsonSettingsStore CreateStore() =>
        new(new TestPaths(_root), NullLogger<JsonSettingsStore>.Instance);

    private void WriteSettings(string json)
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "settings.json"), json);
    }

    private sealed class TestPaths : IAppPaths
    {
        private readonly string _root;

        public TestPaths(string root) => _root = root;

        public string ConfigDirectory => _root;

        public string DataDirectory => _root;

        public string CacheDirectory => _root;

        public string LogDirectory => _root;

        public string ModelDirectory => _root;

        public string BundledModelDirectory => _root;

        public string BundledRuntimeDirectory => _root;

        public string DownloadDirectory => _root;

        public string StagingDirectory => _root;
    }
}
