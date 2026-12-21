using DemoGame;
using GachaKit.Analysis;
using GachaKit.Model;
using GachaKit.Rewards;
using GachaKit.Session;
using GachaKit.Storage;
using Xunit;

namespace GachaKit.Core.Tests;

public sealed class StorageAndMappingTests : IDisposable
{
    private static readonly DemoGameDefinition Game = DemoGameDefinition.Instance;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "gachakit-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private RewardCatalog Catalog()
    {
        var issues = new List<string>();
        var catalog = new MappingStore(Path.Combine(_folder, "mappings"), Game).Load(issues);
        Assert.Empty(issues);
        return catalog;
    }

    private static IReadOnlyList<PoolHistory> Captured(int pulls = 80, int seed = 7)
    {
        var session = new CaptureSession(DemoTraffic.LocalIp, Game);
        foreach (var packet in DemoTraffic.Generate(seed, pulls))
        {
            session.Process(packet);
        }
        return session.BuildHistories();
    }

    [Fact]
    public void SeedsAreCopiedAndRead()
    {
        var catalog = Catalog();

        Assert.True(File.Exists(Path.Combine(_folder, "mappings", RewardCatalog.RewardsFile)));
        Assert.Equal("艾莉亞", catalog.Find("char_aria")!.Localized("zh-hant"));
        Assert.Equal("limited_character", catalog.CategoryOf("char_cyra"));
    }

    [Fact]
    public void AFeaturedListDecidesWhatIsLimitedOnItsEvent()
    {
        var catalog = Catalog();

        Assert.Equal("limited_character", catalog.CategoryOf("char_cyra", "limited_cyra", null));
        // Cyra on Dune's banner is an ordinary S.
        Assert.Equal("character", catalog.CategoryOf("char_cyra", "limited_dune", null));
        // Aria is not featured on Cyra's banner, so she stays ordinary there.
        Assert.Equal("character", catalog.CategoryOf("char_aria", "limited_cyra", null));
    }

    [Fact]
    public void AnUnmappedRewardIsSortedByItsShapeAndRank()
    {
        var catalog = Catalog();
        var row = new PullRow { RewardId = "char_gale", Rank = "S" };

        catalog.Apply(row);

        Assert.False(row.IsMapped);
        Assert.Equal("character", row.RewardType);
        Assert.Equal("character", row.CategoryId);
    }

    [Fact]
    public void SavingARewardKeepsOtherRowsAndColumns()
    {
        var store = new MappingStore(Path.Combine(_folder, "mappings"), Game);
        store.EnsureSeeded();
        File.AppendAllText(store.RewardsPath, "");
        var text = File.ReadAllText(store.RewardsPath).Replace("name.en", "name.en,note") + "item_x,item,B,,,,hand note\r\n";
        File.WriteAllText(store.RewardsPath, text);

        store.SaveReward("char_gale", new Dictionary<string, string> { ["rank"] = "S", ["name.en"] = "Gale" });
        var catalog = store.Load([]);

        Assert.Equal("Gale", catalog.Find("char_gale")!.Localized("en"));
        Assert.Contains("hand note", File.ReadAllText(store.RewardsPath));
        Assert.NotNull(catalog.Find("char_aria"));
    }

    [Fact]
    public void HistorySavesAndLoadsBack()
    {
        var catalog = Catalog();
        var library = new HistoryLibrary(Path.Combine(_folder, "data"), Game);
        foreach (var history in Captured())
        {
            library.Merge(DemoTraffic.Uid, history.Pool.Id, history.Rows, "asia", null, catalog);
        }
        Assert.Equal(3, library.Save());

        var reloaded = new HistoryLibrary(Path.Combine(_folder, "data"), Game);
        Assert.Empty(reloaded.Load(catalog));

        var before = library.Histories(DemoTraffic.Uid);
        var after = reloaded.Histories(DemoTraffic.Uid);
        Assert.Equal(before.Select(history => history.Rows.Select(row => row.Uid)), after.Select(history => history.Rows.Select(row => row.Uid)));
        Assert.Equal("asia", reloaded.ServerOf(DemoTraffic.Uid));
    }

    [Fact]
    public void CapturingAgainAddsOnlyNewPulls()
    {
        var catalog = Catalog();
        var library = new HistoryLibrary(Path.Combine(_folder, "data"), Game);
        var older = Captured(pulls: 50).Single(history => history.Pool.Id == "weapon");
        library.Merge(DemoTraffic.Uid, "weapon", older.Rows, null, null, catalog);

        // The game shows only recent pulls: the same history seen later holds 50 more and has lost nothing saved.
        var newer = Captured(pulls: 100).Single(history => history.Pool.Id == "weapon");
        library.Merge(DemoTraffic.Uid, "weapon", newer.Rows.Take(60).ToList(), null, null, catalog);

        var saved = library.Histories(DemoTraffic.Uid).Single().Rows;
        Assert.Equal(saved.Count, saved.Select(row => row.Uid).Distinct().Count());
        Assert.True(saved.Count >= 60);
        Assert.Equal(0, library.TakeNotes().ChangedSeconds);
    }

    [Fact]
    public void AnUnreadableFileIsKeptAside()
    {
        var data = Path.Combine(_folder, "data");
        Directory.CreateDirectory(data);
        var weapon = Path.Combine(data, HistoryFile.FileName(DemoTraffic.Uid, DemoGameDefinition.Weapon));
        File.WriteAllText(weapon, "{ broken");
        var catalog = Catalog();
        var library = new HistoryLibrary(data, Game);

        Assert.Single(library.Load(catalog));
        library.Merge(DemoTraffic.Uid, "weapon", Captured().Single(history => history.Pool.Id == "weapon").Rows, null, null, catalog);
        library.Save();

        Assert.True(File.Exists(weapon + ".unreadable"));
    }

    [Fact]
    public void AnalysisCountsPityFromTheHistory()
    {
        var catalog = Catalog();
        var rows = new List<PullRow>();
        for (var i = 1; i <= 100; i++)
        {
            var row = new PullRow { PoolId = "weapon", Timestamp = $"2026-07-01 00:{i / 60:00}:{i % 60:00}", TimestampKey = i.ToString(), RewardId = i is 30 or 85 ? "wpn_starfall" : "item_crystal" };
            catalog.Apply(row);
            rows.Add(row);
        }
        rows.Reverse();

        var analysis = PoolAnalyzer.Analyze(Game, new PoolHistory(DemoGameDefinition.Weapon, rows, [], []));

        Assert.Equal(100, analysis.TotalPulls);
        Assert.Equal(2, analysis.TopRankCount);
        Assert.Equal(15, analysis.PullsSinceTopRank);
        Assert.Equal(55, analysis.ShortestInterval);
        Assert.True(analysis.TopRankPulls[^1].IsLowerBound);
        Assert.Equal(15, analysis.TopRankPity!.Current);
        // The oldest reward, known only as at least 30 pulls, counts at 30 in the spread, average and median,
        // but not as the shortest, which keeps to exact counts.
        Assert.Equal(analysis.TopRankCount, analysis.IntervalHistogram.Sum(bucket => bucket.Count));
        Assert.Equal(42.5, analysis.AverageInterval);
        Assert.Equal(42.5, analysis.MedianInterval);
        Assert.Equal(55, analysis.LongestInterval);

        // Unticked, the oldest reward is left out of the spread, average and median.
        var exact = PoolAnalyzer.Analyze(Game, new PoolHistory(DemoGameDefinition.Weapon, rows, [], []), countLowerBounds: false);
        Assert.Equal(1, exact.IntervalHistogram.Sum(bucket => bucket.Count));
        Assert.Equal(55, exact.AverageInterval);
        Assert.Equal(55, exact.MedianInterval);
        Assert.NotNull(analysis.Luck);
    }

    [Fact]
    public void APacketLogReplaysToTheSameHistory()
    {
        var packets = DemoTraffic.Generate(pullsPerPool: 30);
        using var buffer = new MemoryStream();
        DemoTraffic.WriteLog(buffer, packets);
        using var reader = new StreamReader(new MemoryStream(buffer.ToArray()));

        var replayed = PacketLog.Read(reader);

        Assert.Equal(packets.Count, replayed.Count);
        Assert.Equal(packets.Select(packet => Convert.ToHexString(packet.Payload)), replayed.Select(packet => Convert.ToHexString(packet.Payload)));
    }

    [Fact]
    public void APacketLogKeepsTcpOnlyOnTheDeclaredPorts()
    {
        using var buffer = new MemoryStream();
        using (var log = new PacketLog(buffer, "test", "test", PacketLogMode.AllTraffic, tcpPorts: [10012]))
        {
            log.Outbound(new IpPacket("10.0.0.2", "1.2.3.4", 50000, 10012, [1, 2], IsTcp: true, Sequence: 7));
            log.Outbound(new IpPacket("10.0.0.2", "1.2.3.4", 50001, 443, [3, 4], IsTcp: true, Sequence: 8));
            Assert.True(log.FollowsRequest(new IpPacket("1.2.3.4", "10.0.0.2", 10012, 50000, [5], IsTcp: true, Sequence: 9)));
            Assert.False(log.FollowsRequest(new IpPacket("1.2.3.4", "10.0.0.2", 443, 50001, [6], IsTcp: true)));
            log.Outbound(new IpPacket("10.0.0.2", "1.2.3.4", 50002, 9000, [7], IsTcp: false));
        }
        using var reader = new StreamReader(new MemoryStream(buffer.ToArray()));

        var replayed = PacketLog.Read(reader);

        Assert.Equal(2, replayed.Count);
        Assert.True(replayed[0].IsTcp);
        Assert.Equal(7u, replayed[0].Sequence);
        Assert.Equal(10012, replayed[0].DstPort);
        Assert.False(replayed[1].IsTcp);
    }

    [Fact]
    public void APacketLogWithoutDeclaredPortsKeepsNoTcp()
    {
        using var buffer = new MemoryStream();
        using (var log = new PacketLog(buffer, "test", "test", PacketLogMode.AllTraffic))
        {
            log.Outbound(new IpPacket("10.0.0.2", "1.2.3.4", 50000, 10012, [1, 2], IsTcp: true));
        }
        using var reader = new StreamReader(new MemoryStream(buffer.ToArray()));

        Assert.Empty(PacketLog.Read(reader));
    }
}
