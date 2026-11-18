#:property ManagePackageVersionsCentrally=false
#:package Svg.Skia@3.0.0
#:package SkiaSharp.NativeAssets.Win32@3.116.1

// 由 .res/logo.靛蓝 · 粉紫.svg（带底色）生成 src/Glyphix.Desktop/Assets/logo.ico —— 发布 exe 的图标。
// Windows 的 PE 资源只认 .ico，所以这一步必须在构建前完成。exe 的 ico 同时决定桌面/资源管理器
// 与任务栏按钮的图标（Windows 11 的任务栏按钮取 exe 的 PE 图标，窗口图标 WM_SETICON 不生效）。
// 应用内图标（侧边栏 / 窗口 / 托盘）走 AppIcon，构建期嵌入的是另一份无底色的矢量。
// 用法（仓库根目录）：dotnet run build/IconGen.cs

using SkiaSharp;
using Svg.Skia;

int[] sizes = [16, 24, 32, 48, 64, 128, 256];

// exe / 桌面 / 任务栏用带底色版：图标区域多为浅色，透明底会让图形显得发虚。
var sourceSvg = Path.Combine(".res", "logo.靛蓝 · 粉紫.svg");
var root = FindRepoRoot(sourceSvg);
var svgPath = Path.Combine(root, sourceSvg);
var icoPath = Path.Combine(root, "src", "Glyphix.Desktop", "Assets", "logo.ico");

Directory.CreateDirectory(Path.GetDirectoryName(icoPath)!);

using var svg = new SKSvg();
svg.Load(svgPath);

var picture = svg.Picture ?? throw new InvalidOperationException($"无法解析 {svgPath}");
var bounds = picture.CullRect;

var frames = sizes.Select(size => Render(picture, bounds, size)).ToArray();
WriteIco(icoPath, sizes, frames);

// MSIX 清单引用的磁贴/商店图标：与 exe 图标同源（带底色），打包脚本会把它们拷进包内 Assets。
// 只生成 100% 档：清单用的是无 scale 限定的文件名，DPI 缩放由系统拉伸。
var msixAssets = new (string Name, int Edge)[]
{
    ("StoreLogo.png", 50),
    ("Square44x44Logo.png", 44),
    ("Square150x150Logo.png", 150)
};

var assetsDirectory = Path.Combine(root, "build", "msix", "Assets");
Directory.CreateDirectory(assetsDirectory);
foreach (var (name, edge) in msixAssets)
{
    File.WriteAllBytes(Path.Combine(assetsDirectory, name), Render(picture, bounds, edge));
}

Console.WriteLine($"已生成 {icoPath}（{string.Join("/", sizes)}，{new FileInfo(icoPath).Length} 字节）");
Console.WriteLine($"已生成 MSIX 图标：{assetsDirectory}（{string.Join("、", msixAssets.Select(asset => asset.Name))}）");

static byte[] Render(SKPicture picture, SKRect bounds, int edge)
{
    using var bitmap = new SKBitmap(edge, edge);
    using (var canvas = new SKCanvas(bitmap))
    {
        canvas.Clear(SKColors.Transparent);
        canvas.Scale(edge / bounds.Width, edge / bounds.Height);
        canvas.Translate(-bounds.Left, -bounds.Top);
        canvas.DrawPicture(picture);
        canvas.Flush();
    }

    using var image = SKImage.FromBitmap(bitmap);
    using var data = image.Encode(SKEncodedImageFormat.Png, 100);
    return data.ToArray();
}

static void WriteIco(string path, int[] sizes, byte[][] frames)
{
    using var file = File.Create(path);
    using var writer = new BinaryWriter(file);

    writer.Write((ushort)0);                       // reserved
    writer.Write((ushort)1);                       // type: icon
    writer.Write((ushort)sizes.Length);

    var offset = 6 + 16 * sizes.Length;
    for (var i = 0; i < sizes.Length; i++)
    {
        // 256 在目录项里用 0 表示
        writer.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
        writer.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
        writer.Write((byte)0);                     // 调色板颜色数
        writer.Write((byte)0);                     // reserved
        writer.Write((ushort)1);                   // color planes
        writer.Write((ushort)32);                  // bits per pixel
        writer.Write(frames[i].Length);
        writer.Write(offset);
        offset += frames[i].Length;
    }

    foreach (var frame in frames) writer.Write(frame);
}

static string FindRepoRoot(string sourceSvg)
{
    for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir is not null; dir = dir.Parent)
    {
        if (File.Exists(Path.Combine(dir.FullName, sourceSvg))) return dir.FullName;
    }

    throw new InvalidOperationException($"没找到 {sourceSvg}，请在仓库内运行。");
}
