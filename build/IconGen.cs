#:property ManagePackageVersionsCentrally=false
#:package Svg.Skia@3.0.0
#:package SkiaSharp.NativeAssets.Win32@3.116.1

// 由 .res/logo.svg 生成 src/Glyphix.Desktop/Assets/logo.ico —— 发布 exe 的图标。
// Windows 的 PE 资源只认 .ico，所以这一步必须在构建前完成；运行时图标（窗口 / 标题栏 / 托盘）
// 走 AppIcon，直接从同一份 SVG 现渲染。
// 用法（仓库根目录）：dotnet run build/IconGen.cs

using SkiaSharp;
using Svg.Skia;

int[] sizes = [16, 24, 32, 48, 64, 128, 256];

var root = FindRepoRoot();
var svgPath = Path.Combine(root, ".res", "logo.svg");
var icoPath = Path.Combine(root, "src", "Glyphix.Desktop", "Assets", "logo.ico");

Directory.CreateDirectory(Path.GetDirectoryName(icoPath)!);

using var svg = new SKSvg();
svg.Load(svgPath);

var picture = svg.Picture ?? throw new InvalidOperationException($"无法解析 {svgPath}");
var bounds = picture.CullRect;

var frames = sizes.Select(size => Render(picture, bounds, size)).ToArray();
WriteIco(icoPath, sizes, frames);

Console.WriteLine($"已生成 {icoPath}（{string.Join("/", sizes)}，{new FileInfo(icoPath).Length} 字节）");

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

static string FindRepoRoot()
{
    for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir is not null; dir = dir.Parent)
    {
        if (File.Exists(Path.Combine(dir.FullName, ".res", "logo.svg"))) return dir.FullName;
    }

    throw new InvalidOperationException("没找到 .res/logo.svg，请在仓库内运行。");
}
