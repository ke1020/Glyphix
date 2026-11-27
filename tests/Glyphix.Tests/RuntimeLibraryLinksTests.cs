using Glyphix.Desktop.Services;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// Linux 上 llama.cpp 运行时的库链接：发行包是「带完整版本号的 .so + SONAME 软链接」，
/// tar 解压曾跳过软链接、zip 不保存软链接，导致 libllama.so.0 缺失、llama-server 启动即退出。
/// 安装/导入/启动时会按文件名补齐 SONAME，这里锁住推导规则。
/// </summary>
public sealed class RuntimeLibraryLinksTests
{
    [Theory]
    [InlineData("libllama.so.0.8.0", "libllama.so.0")]
    [InlineData("libggml.so.0.28.0", "libggml.so.0")]
    [InlineData("libggml-base.so.0.28.0", "libggml-base.so.0")]
    [InlineData("libllama-common.so.0.8.0", "libllama-common.so.0")]
    [InlineData("libmtmd.so.0.8.0", "libmtmd.so.0")]
    public void VersionedLibrary_DerivesSoname(string fileName, string expected)
    {
        Assert.True(RuntimeInstallService.TryGetSoname(fileName, out var soname));
        Assert.Equal(expected, soname);
    }

    [Theory]
    [InlineData("libllama.so.0")]            // 已经是 SONAME，不需要再造一层
    [InlineData("libggml-cpu-x64.so")]       // 无版本号：插件按原名加载
    [InlineData("libllama-server-impl.so")]
    [InlineData("llama-server")]
    [InlineData("LICENSE")]
    [InlineData("libfoo.so.notaversion")]
    public void OtherFiles_ProduceNoSoname(string fileName)
    {
        Assert.False(RuntimeInstallService.TryGetSoname(fileName, out var soname));
        Assert.Equal(string.Empty, soname);
    }

    [Fact]
    public void ContentLength_FollowsSymlinkToTargetFile()
    {
        // 导出记大小必须跟链接到目标：符号链接自身的长度只有十几个字节，
        // 记进清单会让导入端的大小校验失败（旧包就是因此报「校验失败」）。
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var root = Path.Combine(Path.GetTempPath(), "glyphix-linklen-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var real = Path.Combine(root, "libllama.so.1.0.0");
            File.WriteAllBytes(real, new byte[4096]);
            var link = Path.Combine(root, "libllama.so");
            File.CreateSymbolicLink(link, "libllama.so.1.0.0");

            Assert.True(new FileInfo(link).Length < 64);
            Assert.Equal(4096, ModelPackageService.ContentLength(link));
            Assert.Equal(4096, ModelPackageService.ContentLength(real));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SonameLinks_AreFilledInForMissingAliases()
    {
        // Windows 上无法创建软链接，且 Windows 发行包不含链接：该路径无操作，只有 Unix 能验证。
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var root = Path.Combine(Path.GetTempPath(), "glyphix-soname-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllBytes(Path.Combine(root, "libllama.so.0.8.0"), []);
            File.WriteAllBytes(Path.Combine(root, "libggml-cpu-x64.so"), []);

            Assert.Equal(1, RuntimeInstallService.EnsureLibrarySonameLinks(root));

            var link = Path.Combine(root, "libllama.so.0");
            Assert.True(Path.Exists(link));
            Assert.Equal("libllama.so.0.8.0", new FileInfo(link).LinkTarget);

            // 再跑一次不应重复创建。
            Assert.Equal(0, RuntimeInstallService.EnsureLibrarySonameLinks(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
