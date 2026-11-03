namespace Glyphix.Media.PpOcr;

/// <summary>轴对齐文本框（原图像素坐标）；<see cref="Score"/> 为检测阶段平均置信度。</summary>
public readonly record struct PpOcrBox(float X, float Y, float Width, float Height, float Score)
{
    public float Right => X + Width;

    public float Bottom => Y + Height;

    public float CenterY => Y + (Height / 2f);

    public float CenterX => X + (Width / 2f);
}
