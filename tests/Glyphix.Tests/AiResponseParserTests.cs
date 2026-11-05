using Glyphix.Ai.PostProcess;
using Xunit;

namespace Glyphix.Tests;

/// <summary>
/// 响应解析（设计 §7.3）：结构非法整片放弃；条目缺引用键只跳过该条；未知字段忽略；
/// 围栏与前后杂讯要能剥离。解析失败由编排层 fail-open，这里只关心「能解析出什么」。
/// </summary>
public sealed class AiResponseParserTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("抱歉，我无法处理这段内容。")]
    [InlineData("""[{"page":1,"index":0,"text":"顶层是数组"}]""")]
    [InlineData("""{"notes":[]}""")]
    [InlineData("""{"blocks":{}}""")]
    [InlineData("""{"blocks":"not-an-array"}""")]
    public void TryParse_RejectsInvalidShape(string? content)
    {
        Assert.False(AiResponseParser.TryParse(content, out _));
    }

    [Fact]
    public void TryParse_ReadsFullEdit()
    {
        const string json = """
            {
              "blocks": [
                {
                  "page": 1,
                  "index": 2,
                  "text": "合并后的段落",
                  "level": 3,
                  "items": ["一", "二"],
                  "table": [["项目", "金额"], ["合计", "100"]],
                  "uncertain": true,
                  "unknownField": { "nested": 1 }
                }
              ],
              "extra": "ignored"
            }
            """;

        Assert.True(AiResponseParser.TryParse(json, out var parsed));

        var edit = Assert.Single(parsed.Edits);
        Assert.Equal(1, edit.PageNumber);
        Assert.Equal(2, edit.BlockIndex);
        Assert.Equal("合并后的段落", edit.Text);
        Assert.Equal(3, edit.Level);
        Assert.Equal(new[] { "一", "二" }, edit.Items);
        Assert.Equal(2, edit.Table!.Count);
        Assert.Equal(new[] { "项目", "金额" }, edit.Table[0]);
        Assert.True(edit.Uncertain);
        Assert.Empty(parsed.Notes);
    }

    [Fact]
    public void TryParse_SkipsEntriesWithoutReferenceKey()
    {
        const string json = """
            {"blocks":[
              {"page":1,"index":0,"text":"保留"},
              {"page":1,"text":"缺 index"},
              {"index":2,"text":"缺 page"},
              {"page":2,"index":3},
              {"page":"x","index":0,"text":"非数字"}
            ]}
            """;

        Assert.True(AiResponseParser.TryParse(json, out var parsed));

        var edit = Assert.Single(parsed.Edits);
        Assert.Equal((1, 0), (edit.PageNumber, edit.BlockIndex));
    }

    [Fact]
    public void TryParse_AcceptsNumericStrings()
    {
        const string json = """{"blocks":[{"page":"1","index":"4","level":"2"}]}""";

        Assert.True(AiResponseParser.TryParse(json, out var parsed));

        var edit = Assert.Single(parsed.Edits);
        Assert.Equal((1, 4), (edit.PageNumber, edit.BlockIndex));
        Assert.Equal(2, edit.Level);
    }

    [Fact]
    public void TryParse_IgnoresMalformedItemsInsteadOfFailingTheChunk()
    {
        const string json = """{"blocks":[{"page":1,"index":0,"text":"正文","items":["一",1]}]}""";

        Assert.True(AiResponseParser.TryParse(json, out var parsed));

        var edit = Assert.Single(parsed.Edits);
        Assert.Equal("正文", edit.Text);
        Assert.Null(edit.Items);
    }

    [Fact]
    public void TryParse_DefaultNoteIsUncertain()
    {
        const string json = """
            {"blocks":[],"notes":[
              {"page":1,"index":0,"reason":"handwriting"},
              {"page":1,"index":1,"uncertain":false},
              {"page":2,"uncertain":true}
            ]}
            """;

        Assert.True(AiResponseParser.TryParse(json, out var parsed));

        Assert.Equal(2, parsed.Notes.Count);
        Assert.Equal((1, 0), (parsed.Notes[0].PageNumber, parsed.Notes[0].BlockIndex));
        Assert.True(parsed.Notes[0].Uncertain);
        Assert.Equal("handwriting", parsed.Notes[0].Reason);
        Assert.False(parsed.Notes[1].Uncertain);
    }

    [Theory]
    [InlineData("```json\n{\"blocks\":[{\"page\":1,\"index\":0,\"text\":\"围栏\"}]}\n```")]
    [InlineData("说明文字在前\n```json\n{\"blocks\":[{\"page\":1,\"index\":0,\"text\":\"围栏\"}]}\n```\n尾巴")]
    [InlineData("这是一段解释：{\"blocks\":[{\"page\":1,\"index\":0,\"text\":\"围栏\"}]} 结束")]
    public void TryParse_ExtractsJsonFromNoise(string content)
    {
        Assert.True(AiResponseParser.TryParse(content, out var parsed));

        var edit = Assert.Single(parsed.Edits);
        Assert.Equal("围栏", edit.Text);
    }

    [Fact]
    public void StripFence_ReturnsEmptyWhenFenceHasNoBody()
    {
        Assert.Equal(string.Empty, AiResponseParser.StripFence("```json"));
        Assert.Equal("{}", AiResponseParser.StripFence("{}"));
        Assert.Equal("{}", AiResponseParser.StripFence("```json\n{}\n```"));
    }
}
