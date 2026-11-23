#:property ManagePackageVersionsCentrally=false
#:package Svg.Skia@3.0.0
#:package SkiaSharp.NativeAssets.Win32@3.116.1

// 由 .res/logos/logo.靛蓝 · 粉紫.svg（带底色）生成 src/Glyphix.Desktop/Assets/logo.ico —— 发布 exe 的图标。
// Windows 的 PE 资源只认 .ico，所以这一步必须在构建前完成。exe 的 ico 同时决定桌面/资源管理器
// 与任务栏按钮的图标（Windows 11 的任务栏按钮取 exe 的 PE 图标，窗口图标 WM_SETICON 不生效）。
// 应用内图标（侧边栏 / 窗口 / 托盘）走 AppIcon，构建期嵌入的是另一份无底色的矢量。
// 同时生成 macOS 应用图标（build/macos/AppIcon.icns）。
// 用法（仓库根目录）：dotnet run build/IconGen.cs

using SkiaSharp;
using Svg.Skia;

int[] sizes = [16, 24, 32, 48, 64, 128, 256];

// exe / 桌面 / 任务栏用带底色版：图标区域多为浅色，透明底会让图形显得发虚。
var sourceSvg = Path.Combine(".res", "logos", "logo.靛蓝 · 粉紫.svg");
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

// macOS 的 .app 需要 .icns：同一份 SVG 生成 PNG 条目，PackMac.sh 直接拷进 Contents/Resources。
// IconGen 可以在 Windows/Linux 上跑（构建机生成一次入库，macOS 出包时不再依赖 SkiaSharp）。
var icnsSizes = new (string Type, int Edge)[]
{
    ("icp4", 16), ("icp5", 32), ("icp6", 64),
    ("ic07", 128), ("ic08", 256), ("ic09", 512), ("ic10", 1024)
};
var icnsPath = Path.Combine(root, "build", "macos", "AppIcon.icns");
Directory.CreateDirectory(Path.GetDirectoryName(icnsPath)!);
WriteIcns(icnsPath, [.. icnsSizes.Select(item => (item.Type, Render(picture, bounds, item.Edge)))]);

Console.WriteLine($"已生成 {icoPath}（{string.Join("/", sizes)}，{new FileInfo(icoPath).Length} 字节）");
Console.WriteLine($"已生成 macOS 图标：{icnsPath}（{string.Join("/", icnsSizes.Select(item => item.Edge))}）");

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

// ICNS 容器：magic + 总长度 + 若干 (OSType, 长度, PNG) 元素，所有整数为大端。
static void WriteIcns(string path, (string Type, byte[] Data)[] entries)
{
    using var file = File.Create(path);
    using var writer = new BinaryWriter(file);

    var total = 8 + entries.Sum(entry => 8 + entry.Data.Length);
    writer.Write("icns"u8);
    WriteUInt32BigEndian(writer, (uint)total);

    foreach (var (type, data) in entries)
    {
        writer.Write(System.Text.Encoding.ASCII.GetBytes(type));
        WriteUInt32BigEndian(writer, (uint)(8 + data.Length));
        writer.Write(data);
    }
}

static void WriteUInt32BigEndian(BinaryWriter writer, uint value)
{
    writer.Write((byte)(value >> 24));
    writer.Write((byte)(value >> 16));
    writer.Write((byte)(value >> 8));
    writer.Write((byte)value);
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
