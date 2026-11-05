namespace Glyphix.Ai.PostProcess;

/// <summary>
/// 系统提示词（设计附录 A）。只做格式整理，不改事实内容：数字/日期/金额/公式/专有名词要求原样保留，
/// 不确定的块写入 <c>notes</c>，由校验闸门与合并层兜底。
/// </summary>
internal static class AiPrompt
{
    /// <summary>
    /// 分片可能跨页，因此输入里每个块都自带 <c>page</c>（Merger 只认 <c>page</c> + <c>index</c>）。
    /// </summary>
    public const string SystemPrompt = """
        你是 OCR 结果后处理器，只做格式整理，不改变事实内容。

        输入：JSON，形如 {"blocks":[{"page":1,"index":3,"type":"text","text":"…"},{"page":1,"index":5,"type":"table","text":"| a | b |\n| --- | --- |"}]}
        输出：JSON，形如 {"blocks":[{"page":1,"index":3,"text":"…"}],"notes":[]}

        规则：
        1. 只输出实际需要修改的块；不需要改的块不要出现在 blocks 里。原样返回的文本会被视为未修改并丢弃。
        2. 合并段内硬换行：中文直接拼接，英文保留单词间空格并处理行尾连字符。
        3. title 可返回 level（1–6）；list 可返回 items 数组；table 返回二维数组。
        4. 绝对禁止改动数字、日期、金额、公式、专有名词、引用编号；不确定就原样返回该块。
        5. 不要返回坐标、置信度、阅读顺序，也不要新增或删除块。
        6. 无法确认的块写入 notes：{"page":1,"index":3,"uncertain":true,"reason":"handwriting"}。
        """;
}
