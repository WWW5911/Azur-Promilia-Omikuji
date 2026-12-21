using GachaKit.Model;
using GachaKit.Screen;
using Xunit;

namespace GachaKit.Core.Tests;

public class TimelineTests
{
    private static PullRow R(string time, string name, string rank = "3★") => new() { TimestampKey = time, RewardId = name, Rank = rank };

    private static string Names(Timeline timeline) => string.Join(",", timeline.Rows.Select(row => row.RewardId));

    private static readonly PullRow[] TenPull =
    [
        R("21:33", "a"), R("21:33", "b"), R("21:33", "水"), R("21:33", "c"), R("21:33", "水"),
        R("21:33", "d", "5★"), R("21:33", "e"), R("21:33", "水"), R("21:33", "f"), R("21:33", "g"),
    ];

    [Fact]
    public void PagesJoinIntoOneHistory()
    {
        var timeline = new Timeline();
        timeline.Add([R("21:40", "x"), R("21:40", "y"), .. TenPull[..3]], page: 1, isFirst: true, isLast: false);
        timeline.Add(TenPull[3..8], page: 2, isFirst: false, isLast: false);
        timeline.Add([.. TenPull[8..], R("20:00", "z")], page: 3, isFirst: false, isLast: true);

        Assert.Equal("x,y,a,b,水,c,水,d,e,水,f,g,z", Names(timeline));
        Assert.True(timeline.HasTop);
    }

    [Fact]
    public void ReadingAPageAgainAddsNothing()
    {
        var timeline = new Timeline();
        timeline.Add(TenPull[..5], page: 1, isFirst: true, isLast: false);
        timeline.Add(TenPull[5..], page: 2, isFirst: false, isLast: true);
        timeline.Add(TenPull[..5], page: 1, isFirst: true, isLast: false);
        timeline.Add(TenPull[5..], page: 2, isFirst: false, isLast: true);

        Assert.Equal(10, timeline.Rows.Count);
    }

    /// <summary>A page numbered wrong lands by its times anyway; only its number within one minute could matter.</summary>
    [Fact]
    public void AMisnumberedPageStillLandsByTime()
    {
        var timeline = new Timeline();
        timeline.Add([R("21:40", "x"), .. TenPull[..4]], page: 1, isFirst: true, isLast: false);
        timeline.Add([.. TenPull[4..], R("19:00", "old")], page: 7, isFirst: false, isLast: false);
        timeline.Add([R("21:40", "x"), .. TenPull[..4]], page: 3, isFirst: false, isLast: false);

        Assert.Equal("x,a,b,水,c,水,d,e,水,f,g,old", Names(timeline));
    }

    /// <summary>A repeated reward at a page boundary is two pulls, not one read twice.</summary>
    [Fact]
    public void ARepeatedRewardAcrossPagesIsKeptTwice()
    {
        var timeline = new Timeline();
        timeline.Add([R("21:40", "x"), R("21:33", "a"), R("21:33", "b"), R("21:33", "c"), R("21:33", "水")], page: 1, isFirst: true, isLast: false);
        timeline.Add([R("21:33", "水"), R("21:33", "e"), R("20:00", "z")], page: 2, isFirst: false, isLast: true);

        Assert.Equal("x,a,b,c,水,水,e,z", Names(timeline));
    }

    [Fact]
    public void WholePagesInsideOneMinuteGoByPageNumber()
    {
        var fifteen = Enumerable.Range(0, 15).Select(i => R("21:33", $"n{i}")).ToArray();
        var timeline = new Timeline();
        timeline.Add([R("21:40", "x"), .. fifteen[..4]], page: 1, isFirst: true, isLast: false);
        timeline.Add(fifteen[9..14], page: 3, isFirst: false, isLast: false);
        timeline.Add(fifteen[4..9], page: 2, isFirst: false, isLast: false);
        // Page 2 again, numbered 4 by mistake.
        timeline.Add(fifteen[4..9], page: 4, isFirst: false, isLast: false);
        timeline.Add([fifteen[14], R("20:00", "z")], page: 5, isFirst: false, isLast: true);

        Assert.Equal("x," + string.Join(",", fifteen.Select(row => row.RewardId)) + ",z", Names(timeline));
        Assert.Equal(17, timeline.Rows.Count);
    }

    [Fact]
    public void WithoutTheFirstPageTheTopIsUnknown()
    {
        var timeline = new Timeline();
        timeline.Add(TenPull[5..], page: 2, isFirst: false, isLast: true);

        Assert.False(timeline.HasTop);
    }
}

public class ContextIdentityTests
{
    private static readonly GameDefinition Game = DemoGame.DemoGameDefinition.Instance;
    private static readonly PoolDefinition Pool = new("standard", "Standard", Ordinals: OrdinalScope.Context);

    private static PullRow R(string time, string name) => new() { TimestampKey = time, RewardId = name, Rank = "B" };

    private static List<PullRow> History() =>
    [
        R("21:40", "x"),
        R("21:33", "a"), R("21:33", "水"), R("21:33", "b"), R("21:33", "水"), R("21:33", "c"),
        R("21:33", "水"), R("21:33", "b"), R("21:33", "水"), R("21:33", "d"), R("21:33", "e"),
        R("20:00", "z"),
    ];

    private static List<string> Uids(List<PullRow> rows)
    {
        var copy = rows.Select(row => row.Clone()).ToList();
        GachaKit.Session.HistoryAssembler.AssignUids(Game, Pool, copy);
        return copy.Select(row => row.Uid).ToList();
    }

    [Fact]
    public void RepeatedRewardsInAMinuteStayApart()
    {
        var uids = Uids(History());

        Assert.Equal(uids.Count, uids.Distinct().Count());
    }

    /// <summary>The same pulls read through different page splits are known by the same UIDs.</summary>
    [Fact]
    public void TheSamePullsGetTheSameUidsHoweverThePagesFell()
    {
        var history = History();
        var byFives = new Timeline();
        byFives.Add(history[..5], 1, isFirst: true, isLast: false);
        byFives.Add(history[5..10], 2, isFirst: false, isLast: false);
        byFives.Add(history[10..], 3, isFirst: false, isLast: true);
        var byFours = new Timeline(matchLength: 4);
        for (var start = 0; start < history.Count; start += 4)
        {
            byFours.Add(history.Skip(start).Take(4).ToList(), (start / 4) + 1, isFirst: start == 0, isLast: start + 4 > history.Count);
        }

        Assert.Equal(Uids(history), Uids([.. byFives.SettledRows]));
        // Twelve rows fill three pages of four, so nothing shows the last page is the last: its minute waits.
        Assert.Equal(Uids(history).Take(11), Uids([.. byFours.SettledRows]));
    }

    /// <summary>A new pull in another minute leaves every earlier row's UID alone.</summary>
    [Fact]
    public void NewPullsLeaveEarlierUidsAlone()
    {
        var before = Uids(History());
        var after = Uids([R("22:10", "new"), .. History()]);

        Assert.Equal(before, after.Skip(1));
    }

    [Fact]
    public void AMinuteNotReadToItsEndWaits()
    {
        var history = History();
        var timeline = new Timeline();
        timeline.Add(history[..5], 1, isFirst: true, isLast: false);
        timeline.Add(history[5..10], 2, isFirst: false, isLast: false);

        Assert.Equal(["x"], timeline.SettledRows.Select(row => row.RewardId));
        Assert.Equal(10, timeline.Rows.Count);
        Assert.Equal(9, timeline.PendingCount);
    }

    /// <summary>A short run that repeats within a minute is two sets of pulls, not one read twice.</summary>
    [Fact]
    public void AShortRepeatedRunIsKept()
    {
        var timeline = new Timeline(matchLength: 5);
        timeline.Add([R("21:40", "x"), R("21:33", "a"), R("21:33", "水"), R("21:33", "b"), R("21:33", "水")], 1, isFirst: true, isLast: false);
        timeline.Add([R("21:33", "c"), R("21:33", "水"), R("21:33", "b"), R("21:33", "水"), R("21:33", "d")], 2, isFirst: false, isLast: false);

        Assert.Equal(10, timeline.Rows.Count);
    }

    /// <summary>A page read again under a wrong number and a wrong place is recognised by its run of rewards.</summary>
    [Fact]
    public void ARunOfRewardsAlreadyReadIsNotAddedAgain()
    {
        var history = History();
        var timeline = new Timeline();
        timeline.Add(history[..5], 1, isFirst: true, isLast: false);
        timeline.Add(history[5..10], 2, isFirst: false, isLast: false);
        timeline.Add(history[10..], 3, isFirst: false, isLast: true);
        // Page 2 again, taken for the first page of the history.
        timeline.Add(history[5..10], 1, isFirst: true, isLast: false);

        Assert.Equal(history.Select(row => row.RewardId), timeline.Rows.Select(row => row.RewardId));
    }
}
