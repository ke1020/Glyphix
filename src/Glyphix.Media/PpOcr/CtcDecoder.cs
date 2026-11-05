namespace Glyphix.Media.PpOcr;

/// <summary>CTC 解码结果。</summary>
public readonly record struct CtcResult(string Text, double Confidence);

/// <summary>
/// PP-OCR 识别头是 CTC：时间步 argmax → 去 blank（索引 0）→ 合并重复 → 查字典。
/// 纯函数实现，便于单测。
/// </summary>
public static class CtcDecoder
{
    /// <summary>
    /// 贪心解码。
    /// </summary>
    /// <param name="logits">形状 [T, C]，按行优先展开。</param>
    /// <param name="timeSteps">时间步 T。</param>
    /// <param name="classCount">类别数 C（含 blank）。</param>
    /// <param name="charset">字典，索引 0 对应类别 1。</param>
    public static CtcResult Decode(
        ReadOnlySpan<float> logits,
        int timeSteps,
        int classCount,
        IReadOnlyList<string> charset)
    {
        ArgumentNullException.ThrowIfNull(charset);

        if (timeSteps <= 0 || classCount <= 1 || logits.Length < timeSteps * classCount)
        {
            return new CtcResult(string.Empty, 0);
        }

        var builder = new System.Text.StringBuilder();
        var previous = -1;
        var probabilitySum = 0d;
        var characterCount = 0;

        for (var t = 0; t < timeSteps; t++)
        {
            var offset = t * classCount;
            var best = 0;
            var bestValue = logits[offset];

            // 顺路统计整行的和与最小值：用来判断这一行是概率分布还是 logits。
            var rowSum = (double)bestValue;
            var rowMin = bestValue;
            for (var c = 1; c < classCount; c++)
            {
                var value = logits[offset + c];
                rowSum += value;
                if (value < rowMin)
                {
                    rowMin = value;
                }

                if (value > bestValue)
                {
                    bestValue = value;
                    best = c;
                }
            }

            if (best == previous)
            {
                continue;
            }

            previous = best;
            if (best == 0)
            {
                continue;
            }

            var index = best - 1;
            if (index >= charset.Count)
            {
                continue;
            }

            var token = charset[index];
            if (string.IsNullOrEmpty(token))
            {
                continue;
            }

            builder.Append(token);

            // PP-OCR 导出的 inference 模型已内置 softmax：一行输出本就是概率分布（非负、求和≈1），
            // 直接取该类的概率即可。旧实现无条件再 softmax 一次，会把置信度压到万分之一，
            // 最终界面上所有块的置信度都显示成 0%。
            probabilitySum += IsProbabilityRow(rowSum, rowMin)
                ? bestValue
                : SoftmaxProbability(logits, offset, classCount, bestValue);
            characterCount++;
        }

        var text = builder.ToString();
        return new CtcResult(text, characterCount == 0 ? 0 : probabilitySum / characterCount);
    }

    /// <summary>概率分布行的判定容差：float32 累加误差远小于此值。</summary>
    private const double ProbabilitySumTolerance = 0.01;

    /// <summary>
    /// 一行输出是否已经是概率分布：全为非负且求和≈1（softmax 已内置在模型里）。
    /// logits 的求和没有这种约束，会走到 <see cref="SoftmaxProbability"/>。
    /// </summary>
    private static bool IsProbabilityRow(double sum, float min) =>
        min >= 0 && Math.Abs(sum - 1d) <= ProbabilitySumTolerance;

    /// <summary>按 logits 计算所选类别的 softmax 概率。</summary>
    private static double SoftmaxProbability(
        ReadOnlySpan<float> logits,
        int offset,
        int classCount,
        float bestValue)
    {
        var sum = 0d;
        for (var c = 0; c < classCount; c++)
        {
            sum += Math.Exp(logits[offset + c] - bestValue);
        }

        return sum > 0 ? 1d / sum : 0d;
    }

    /// <summary>
    /// 读取字典文件（每行一个 token），按 PaddleOCR 习惯补一个空格字符。
    /// <para>
    /// 空行必须保留为占位：PP-OCRv6 的字典在中间就有一行空行（如 <c>keys.txt</c> 第 1748 行），
    /// 跳过它会使其后所有类别索引整体前移，表现为“英文正常、中文全乱”。
    /// 占位 token 为空串时解码阶段只跳过输出，不影响后续索引。
    /// </para>
    /// </summary>
    public static IReadOnlyList<string> LoadCharset(string path)
    {
        var tokens = new List<string>();
        using var reader = new StreamReader(path, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

        while (reader.ReadLine() is { } line)
        {
            tokens.Add(line);
        }

        if (tokens.Count == 0 || tokens[^1] != " ")
        {
            tokens.Add(" ");
        }

        return tokens;
    }
}
