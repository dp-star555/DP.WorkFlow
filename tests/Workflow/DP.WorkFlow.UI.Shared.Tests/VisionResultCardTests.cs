using System.ComponentModel;
using DP.Vision;
using DP.Vision.Algorithms;
using DP.WorkFlow.Vision.UI;

namespace DP.WorkFlow.Tests;

/// <summary>画布结果卡片：判定、状态和关键数值由结果对象反射生成。</summary>
public sealed class VisionResultCardTests
{
    private sealed record Item([property: DisplayName("面积")] long Area, [property: DisplayName("合格")] bool Passed, [property: DisplayName("轮廓")] Geometry Outline);

    private sealed class JudgedFact
    {
        [DisplayName("帧")] public string FrameId => "f1";
        [DisplayName("合格")] public bool Passed { get; init; }
        [DisplayName("项目")] public IReadOnlyList<Item> Items { get; init; } = Array.Empty<Item>();
        [DisplayName("最大面积")] public double MaximumArea { get; init; }
        [DisplayName("原因")] public string Reason { get; init; } = "";
        [Browsable(false), DisplayName("内部")] public int Hidden => 7;
        [DisplayName("摘要")] public string Summary => "s";
    }

    private sealed class StatusFact
    {
        [DisplayName("状态")] public EAlgorithmStatus Status { get; init; }
        [DisplayName("分数")] public double Score { get; init; }
    }

    [Fact]
    public void Verdict_InstanceCount_AndScalarValues()
    {
        var fact = new JudgedFact
        {
            Passed = false, MaximumArea = 12.34567,
            Items = new[] { new Item(4, true, new RectangleGeometry(new PointD(1, 1), 2, 2)), new Item(9, false, new RectangleGeometry(new PointD(9, 9), 3, 3)) }
        };
        var card = VisionResultCard.From(fact, VisionResultTable.From(fact))!;
        Assert.False(card.Passed);
        Assert.Equal("NG", card.Headline);
        Assert.Equal(new[] { "项目", "最大面积" }, card.Lines.Select(l => l.Name));
        Assert.Equal("2（OK 1 / NG 1）", card.Lines[0].Value);
        Assert.Equal("12.346", card.Lines[1].Value);
    }

    [Fact]
    public void Status_NotCompleted_IsShownAsIncomplete()
    {
        var card = VisionResultCard.From(new StatusFact { Status = EAlgorithmStatus.InsufficientEvidence, Score = 0.5 })!;
        Assert.Null(card.Passed);
        Assert.True(card.Incomplete);
        Assert.Equal("未完成", card.Headline);
        Assert.Equal(new VisionResultCardLine("状态", "证据不足"), card.Lines[0]);
        Assert.Equal(new VisionResultCardLine("分数", "0.5"), card.Lines[1]);

        var done = VisionResultCard.From(new StatusFact { Status = EAlgorithmStatus.Completed, Score = 1 })!;
        Assert.Equal("完成", done.Headline);
        Assert.False(done.Incomplete);
        Assert.DoesNotContain(done.Lines, l => l.Name == "状态");
    }

    [Fact]
    public void NoFacts_NoCard_AndLongValuesAreCut()
    {
        Assert.Null(VisionResultCard.From(null));
        var card = VisionResultCard.From(new JudgedFact { Passed = true, Reason = new string('x', 100) })!;
        Assert.Equal("OK", card.Headline);
        var reason = card.Lines.Single(l => l.Name == "原因").Value;
        Assert.Equal(VisionResultCard.MaximumValueLength, reason.Length);
        Assert.EndsWith("…", reason);
    }

    [Fact]
    public void CardToggle_IsPartOfDisplaySwitches()
    {
        var toggles = new VisionDisplayToggles();
        Assert.True(toggles.ShowCard);
        Assert.Contains(toggles.Items, t => t.Id == VisionDisplayToggles.CardId);
        Assert.True(toggles.Set(VisionDisplayToggles.CardId, false));
        Assert.False(toggles.ShowCard);
    }
}
