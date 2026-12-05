using System.Reflection;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using SkiaSharp;
using Svg.Skia;

namespace Glyphix.Desktop.Services;

/// <summary>
/// 应用内图标（侧边栏 / 窗口 / 托盘）：构建期把 .res/logos/logo.靛蓝 · 粉紫.no-bg.svg（无底色版）
/// 打包为 EmbeddedResource，运行期用 Svg.Skia 渲染为位图。
/// exe 的 .ico 则由 build/IconGen.cs 从带底色的 .res/logos/logo.靛蓝 · 粉紫.svg 生成
/// （桌面 / 资源管理器 / 任务栏取 PE 图标，与应用内图标有意区分）。
/// <para>
/// Svg.Skia 首次解析 + 栅格化约 100ms，放在启动路径上会直接拖慢首帧：这里改成后台渲染，
/// 由启动流程在窗口显示后 <see cref="WarmAsync"/>，界面取用时才等待（通常已渲染完成）。
/// </para>
/// </summary>
public static class AppIcon
{
    private const string ResourceName = "Glyphix.Desktop.Assets.logo.svg";
    private const int LogoSize = 256;

    private static readonly Lazy<Task<byte[]>> RenderedPng = new(() => Task.Run(() => RenderToPng(LogoSize)));

    private static Bitmap? _logo;
    private static WindowIcon? _windowIcon;

    /// <summary>侧边栏/标题栏品牌图标（首次访问会等到后台渲染完成）。</summary>
    public static Bitmap Logo => _logo ??= new Bitmap(new MemoryStream(RenderedPng.Value.GetAwaiter().GetResult()));

    /// <summary>开始后台渲染；窗口已显示后再调用，避免占用首帧时间。</summary>
    public static Task WarmAsync() => RenderedPng.Value;

    public static WindowIcon CreateWindowIcon()
    {
        if (_windowIcon is not null)
        {
            return _windowIcon;
        }

        using var stream = new MemoryStream(RenderedPng.Value.GetAwaiter().GetResult());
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
