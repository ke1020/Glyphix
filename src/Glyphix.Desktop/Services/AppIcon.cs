using System.Reflection;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using SkiaSharp;
using Svg.Skia;

namespace Glyphix.Desktop.Services;

/// <summary>
/// 品牌资源单一来源（规范 §8.5）：构建期把 .res/logo.靛蓝 · 粉紫.no-bg.svg（无底色版）打包为 EmbeddedResource，
/// 运行期用 Svg.Skia 渲染为位图；exe 的 .ico 由 build/IconGen.cs 从同一份无底色矢量生成
/// （Windows 11 任务栏按钮取 exe 的 PE 图标，故桌面与任务栏统一为透明底）。
/// </summary>
public static class AppIcon
{
    private const string ResourceName = "Glyphix.Desktop.Assets.logo.svg";
    private const int LogoSize = 256;

    private static Bitmap? _logo;
    private static WindowIcon? _windowIcon;

    /// <summary>侧边栏/标题栏品牌图标。</summary>
    public static Bitmap Logo => _logo ??= Render(LogoSize);

    public static WindowIcon CreateWindowIcon()
    {
        if (_windowIcon is not null)
        {
            return _windowIcon;
        }

        var image = RenderToPng(64);
        using var stream = new MemoryStream(image);
        _windowIcon = new WindowIcon(stream);
        return _windowIcon;
    }

    public static Bitmap Render(int size)
    {
        var png = RenderToPng(size);
        return new Bitmap(new MemoryStream(png));
    }

    private static byte[] RenderToPng(int size)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"缺少品牌资源：{ResourceName}");

        using var svg = new SKSvg();
        if (svg.Load(stream) is null || svg.Picture is null)
        {
            throw new InvalidOperationException("品牌资源解析失败");
        }

        var bounds = svg.Picture.CullRect;
        var scale = size / Math.Max(bounds.Width, bounds.Height);

        using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.Transparent);
        surface.Canvas.Scale(scale);
        surface.Canvas.Translate(-bounds.Left, -bounds.Top);
        surface.Canvas.DrawPicture(svg.Picture);

        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
