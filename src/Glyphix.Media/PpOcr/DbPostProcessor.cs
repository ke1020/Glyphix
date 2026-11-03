namespace Glyphix.Media.PpOcr;

/// <summary>
/// DB（Differentiable Binarization）检测后处理：概率图 → 文本框。
/// 纯函数实现，便于单测；不做透视变换，输出轴对齐矩形（v1 限制，见 README/文档说明）。
/// </summary>
public static class DbPostProcessor
{
    /// <summary>
    /// 解码概率图。
    /// </summary>
    /// <param name="probability">长度必须为 <paramref name="mapWidth"/> * <paramref name="mapHeight"/> 的概率图。</param>
    /// <param name="scaleX">概率图 → 原图的横向缩放比。</param>
    /// <param name="scaleY">概率图 → 原图的纵向缩放比。</param>
    public static IReadOnlyList<PpOcrBox> Decode(
        ReadOnlySpan<float> probability,
        int mapWidth,
        int mapHeight,
        PpOcrOptions options,
        float scaleX,
        float scaleY)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (mapWidth <= 0 || mapHeight <= 0 || probability.Length < mapWidth * mapHeight)
        {
            return [];
        }

        var total = mapWidth * mapHeight;
        var visited = new bool[total];
        var stack = new int[total];
        var boxes = new List<PpOcrBox>();

        for (var start = 0; start < total; start++)
        {
            if (visited[start] || probability[start] <= options.DetBinaryThreshold)
            {
                continue;
            }

            var count = 0;
            var sum = 0f;
            var minX = mapWidth;
            var minY = mapHeight;
            var maxX = -1;
            var maxY = -1;

            var top = 0;
            stack[top++] = start;
            visited[start] = true;

            while (top > 0)
            {
                var index = stack[--top];
                var y = index / mapWidth;
                var x = index - (y * mapWidth);

                count++;
                sum += probability[index];
                if (x < minX) { minX = x; }
                if (x > maxX) { maxX = x; }
                if (y < minY) { minY = y; }
                if (y > maxY) { maxY = y; }

                for (var dy = -1; dy <= 1; dy++)
                {
                    var ny = y + dy;
                    if (ny < 0 || ny >= mapHeight)
                    {
                        continue;
                    }

                    for (var dx = -1; dx <= 1; dx++)
                    {
                        var nx = x + dx;
                        if (nx < 0 || nx >= mapWidth)
                        {
                            continue;
                        }

                        var next = (ny * mapWidth) + nx;
                        if (visited[next] || probability[next] <= options.DetBinaryThreshold)
                        {
                            continue;
                        }

                        visited[next] = true;
                        stack[top++] = next;
                    }
                }
            }

            if (count <= 0)
            {
                continue;
            }

            var score = sum / count;
            if (score < options.DetBoxThreshold)
            {
                continue;
            }

            var width = (maxX - minX) + 1;
            var height = (maxY - minY) + 1;
            if (width < options.DetMinSide || height < options.DetMinSide)
            {
                continue;
            }

            // unclip：按面积/周长估算外扩距离，等价于 PaddleOCR 的 unclip 近似
            var distance = (width * (float)height) * options.DetUnclipRatio / (2f * (width + height));
            var x0 = Math.Max(0f, (minX - distance) * scaleX);
            var y0 = Math.Max(0f, (minY - distance) * scaleY);
            var x1 = (maxX + 1 + distance) * scaleX;
            var y1 = (maxY + 1 + distance) * scaleY;

            var boxWidth = x1 - x0;
            var boxHeight = y1 - y0;
            if (boxWidth < options.DetMinSide || boxHeight < options.DetMinSide)
            {
                continue;
            }

            boxes.Add(new PpOcrBox(x0, y0, boxWidth, boxHeight, score));
        }

        // 先按行（8px 带内视为同一行）再按列，保证阅读顺序稳定且比较可传递
        boxes.Sort(static (a, b) =>
        {
            var rowA = (int)(a.CenterY / 8f);
            var rowB = (int)(b.CenterY / 8f);
            return rowA != rowB ? rowA.CompareTo(rowB) : a.CenterX.CompareTo(b.CenterX);
        });

        return boxes;
    }
}
