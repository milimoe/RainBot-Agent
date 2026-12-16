using RainBot.Services.Workflow;
using Xunit;

namespace RainBot.Tests;

/// <summary>
/// 「不说话」元说明识别：模型应输出 (empty) / （空），但也会写成「（本轮结束）」「（本条无需回复，保持安静。）」，
/// 这些必须按沉默处理或从分段末尾剥掉，不能让它们作为消息发到群里；同时不能误伤「（笑）」这类正常语气。
/// </summary>
public class SilenceMarkerTests
{
    [Theory]
    [InlineData("(empty)")]
    [InlineData("  (empty)\n")]
    [InlineData("(empty)。")]
    [InlineData("（空）")]
    [InlineData("```\n（空）\n```")]
    [InlineData("**（本条无需回复，保持安静。）**")]
    [InlineData("（本条无需回复，保持安静。）")]
    [InlineData("(本条无需回复，保持安静)")]
    [InlineData("（本轮结束）")]
    [InlineData("【本轮结束】")]
    [InlineData("（无需回复）")]
    [InlineData("（不用回复了）")]
    [InlineData("（保持安静）")]
    [InlineData("（跳过本轮）")]
    [InlineData("（无话可说）")]
    [InlineData("（空）。（本条无需回复，保持安静。）")]
    [InlineData("```text\n(本轮结束)\n```")]
    public void 哨兵与括号元说明识别为沉默(string text) => Assert.True(SilenceMarker.IsSilent(text));

    [Theory]
    [InlineData("")]
    [InlineData("你好呀")]
    [InlineData("（笑）")]
    [InlineData("（思考中）")]
    [InlineData("（安静地坐下）")]
    [InlineData("晚安（好梦）")]
    [InlineData("这个结束了吗")]
    [InlineData("（这一轮结束了，明天见）")]
    [InlineData("保持安静")]
    [InlineData("空")]
    [InlineData("（本条无需回复，保持安静）晚安")]
    public void 正常回复与语气括号不算沉默(string text) => Assert.False(SilenceMarker.IsSilent(text));

    [Theory]
    [InlineData("好耶，来啦～（本轮结束）", "好耶，来啦～")]
    [InlineData("（本轮结束）", "")]
    [InlineData("（本条无需回复，保持安静。）", "")]
    [InlineData("第一段\n（无需回复）", "第一段")]
    [InlineData("A（笑）（本轮结束）", "A（笑）")]
    [InlineData("A（本轮结束）（保持安静）", "A")]
    [InlineData("正常回复", "正常回复")]
    [InlineData("晚安（好梦）", "晚安（好梦）")]
    public void 只剥掉末尾的括号元说明(string input, string expected)
        => Assert.Equal(expected, SilenceMarker.StripTrailing(input));

    [Fact]
    public void 系统能力段写明清空约定()
    {
        Assert.Contains("(empty)", ReplySegment.CapabilitySection);
        Assert.Contains("（空）", ReplySegment.CapabilitySection);
        Assert.Contains("（本轮结束）", ReplySegment.CapabilitySection);
    }
}
