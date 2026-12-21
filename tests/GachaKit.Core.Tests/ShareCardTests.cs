using DemoGame;
using GachaKit.Analysis;
using GachaKit.Model;
using GachaKit.Session;
using Xunit;

namespace GachaKit.Core.Tests;

public class ShareCardTests
{
    private static PoolHistory History(PoolDefinition pool, int pulls)
    {
        var rows = Enumerable.Range(0, pulls).Select(i => new PullRow
        {
            PoolId = pool.Id,
            TimestampKey = $"2026-12-{(i % 28) + 1:00} 10:00:{i % 60:00}",
            Timestamp = $"2026-12-{(i % 28) + 1:00} 10:00:{i % 60:00}",
            RewardId = i % 40 == 0 ? "char_aria" : "item_crystal",
            Rank = i % 40 == 0 ? "S" : "B",
            CategoryId = i % 40 == 0 ? "character" : "none",
        }).Reverse().ToList();
        HistoryAssembler.AssignUids(DemoGameDefinition.Instance, pool, rows);
        return new PoolHistory(pool, rows, [], [1]);
    }

    [Fact]
    public void OnlyPoolsWithRecordsAreShown()
    {
        var card = ShareCardBuilder.Build(DemoGameDefinition.Instance, [History(DemoGameDefinition.Standard, 100)], "footer");

        Assert.Equal(["standard"], card.Pools.Select(pool => pool.Id));
        Assert.Equal(100, card.TotalPulls);
        Assert.Equal("standard", card.Selected.Id);
        Assert.Equal("footer", card.Footer);
    }

    [Fact]
    public void ACappedPoolStaysOffTheWholeAccountImages()
    {
        var beginner = new PoolDefinition("beginner", "Beginner", new PityRule(30), PullLimit: 30);
        var game = new CappedGame(beginner);
        var card = ShareCardBuilder.Build(game, [History(DemoGameDefinition.Standard, 50), History(beginner, 30)], "footer");

        Assert.Equal(["standard"], card.Pools.Select(pool => pool.Id));
        Assert.Equal(50, card.TotalPulls);
    }

    [Theory]
    [InlineData("1234567890123", "123********23")]
    [InlineData("12345", null)]
    [InlineData(null, null)]
    public void AccountsAreMasked(string? uid, string? masked) => Assert.Equal(masked, ShareCardBuilder.MaskUid(uid));

    private sealed class CappedGame(PoolDefinition capped) : GameDefinition
    {
        public override string Id => "capped";
        public override string Name => "Capped";
        public override IReadOnlyList<PoolDefinition> Pools { get; } = [DemoGameDefinition.Standard, capped];
        public override IReadOnlyList<RewardCategory> Categories => DemoGameDefinition.Instance.Categories;
        public override IGameProtocol Protocol => DemoGameDefinition.Instance.Protocol;
    }
}
