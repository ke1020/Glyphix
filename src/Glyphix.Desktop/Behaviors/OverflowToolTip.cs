using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace Glyphix.Desktop.Behaviors;

/// <summary>
/// 只在文本被 <see cref="TextTrimming"/> 省略时才挂 ToolTip，未溢出时不打扰。
/// 判断依据是「无约束排版宽度 vs 控件可用宽度」：
/// 不能用 <c>TextBlock.TextLayout.Width</c> 比较，那已是约束后的宽度，永远等于可用宽度。
/// </summary>
public static class OverflowToolTip
{
    public static readonly AttachedProperty<bool> IsEnabledProperty =
        AvaloniaProperty.RegisterAttached<TextBlock, bool>("IsEnabled", typeof(OverflowToolTip));

    static OverflowToolTip()
    {
        IsEnabledProperty.Changed.AddClassHandler<TextBlock>(OnIsEnabledChanged);
    }

    public static bool GetIsEnabled(TextBlock element) => element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(TextBlock element, bool value) => element.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(TextBlock block, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.NewValue is true)
        {
            block.PropertyChanged += OnBlockPropertyChanged;
            // 悬停时按最终布局重算一次，避免绑定刚赋值时 Bounds 还没稳定
            block.PointerEntered += OnPointerEntered;
            Update(block);
            return;
        }

        block.PropertyChanged -= OnBlockPropertyChanged;
        block.PointerEntered -= OnPointerEntered;
        ToolTip.SetTip(block, null);
    }

    private static void OnPointerEntered(object? sender, PointerEventArgs args)
    {
        if (sender is TextBlock block)
        {
            Update(block);
        }
    }

    private static void OnBlockPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (sender is not TextBlock block)
        {
            return;
        }

        if (args.Property == TextBlock.TextProperty
            || args.Property == Visual.BoundsProperty
            || args.Property == TextBlock.FontSizeProperty
            || args.Property == TextBlock.FontFamilyProperty
            || args.Property == TextBlock.FontWeightProperty)
        {
            Update(block);
        }
    }

    private static void Update(TextBlock block)
    {
        var text = block.Text;
        var available = block.Bounds.Width - block.Padding.Left - block.Padding.Right;

        if (string.IsNullOrEmpty(text) || available <= 1)
        {
            ToolTip.SetTip(block, null);
            return;
        }

        double needed;
        try
        {
            needed = MeasureNaturalWidth(block, text);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            // 测量失败时退化为总是提示，至少保证能看到完整内容
            ToolTip.SetTip(block, text);
            return;
        }

        // 留 0.5px 容差：自然宽度与可用宽度几乎相等时也算溢出（字体回退可能带来细微差异）
        ToolTip.SetTip(block, needed >= available - 0.5 ? text : null);
    }

    /// <summary>按控件字体计算不换行、不裁剪时的文本自然宽度。</summary>
    private static double MeasureNaturalWidth(TextBlock block, string text)
    {
        var typeface = new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch);
        using var layout = new TextLayout(
            text,
            typeface,
            block.FontSize,
            block.Foreground,
            TextAlignment.Left,
            TextWrapping.NoWrap,
            TextTrimming.None,
            null,
            block.FlowDirection,
            double.PositiveInfinity,
            double.PositiveInfinity);

        return layout.Width;
    }
}
