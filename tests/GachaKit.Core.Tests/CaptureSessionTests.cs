using System.Text.Json.Nodes;
using DemoGame;
using GachaKit.Model;
using GachaKit.Session;
using Xunit;

namespace GachaKit.Core.Tests;

public sealed class CaptureSessionTests
{
    private static readonly DemoGameDefinition Game = DemoGameDefinition.Instance;

    private static CaptureSession Replay(IEnumerable<IpPacket> packets)
    {
        var session = new CaptureSession(DemoTraffic.LocalIp, Game);
        foreach (var packet in packets)
        {
            session.Process(packet);
        }
        return session;
    }

    [Fact]
    public void EveryPageOfEveryPoolIsCaptured()
    {
        var session = Replay(DemoTraffic.Generate(pullsPerPool: 120));

        var histories = session.BuildHistories();
        Assert.Equal(3, histories.Count);
        Assert.All(histories, history =>
        {
            Assert.Equal(120, history.Rows.Count);
            Assert.Empty(history.Warnings);
            Assert.Equal(24, session.PageCount(history.Pool.Id));
        });
        Assert.Equal(DemoTraffic.Uid, session.UserUid);
        Assert.Equal("asia", session.ServerId);
    }

    [Fact]
    public void UidsAreUniqueAndStableAcrossCaptures()
    {
        var packets = DemoTraffic.Generate(pullsPerPool: 60);
        var first = Replay(packets).BuildHistories().SelectMany(history => history.Rows).Select(row => row.Uid).ToList();
        var second = Replay(packets).BuildHistories().SelectMany(history => history.Rows).Select(row => row.Uid).ToList();

        Assert.Equal(first.Count, first.Distinct().Count());
        Assert.Equal(first, second);
    }

    [Fact]
    public void RowsSharingATimestampAreNumberedInOrder()
    {
        var rows = Replay(DemoTraffic.Generate(pullsPerPool: 60)).BuildHistories().SelectMany(history => history.Rows);

        var tenPull = rows.GroupBy(row => (row.PoolId, row.TimestampKey)).First(group => group.Count() == 10);
        Assert.Equal(Enumerable.Range(0, 10), tenPull.Select(row => row.Ordinal));
    }

    [Fact]
    public void AMissingPageKeepsOnlyTheUnbrokenStart()
    {
        // Drop the response to standard page 3.
        var packets = DemoTraffic.Generate(pullsPerPool: 40).ToList();
        var request = packets.FindIndex(packet => Text(packet).Contains("\"pool\":\"standard\",\"page\":3}"));
        packets.RemoveAt(request + 1);

        var standard = Replay(packets).BuildHistories().Single(history => history.Pool.Id == "standard");

        Assert.Equal(10, standard.Rows.Count);
        Assert.Contains(standard.Warnings, warning => warning.Code == HistoryAssembler.PageGapCode);
    }

    [Fact]
    public void PipelinedRequestsAreAnsweredInOrder()
    {
        // Two requests go out before either reply arrives.
        var packets = DemoTraffic.Generate(pullsPerPool: 10).Where(packet => Text(packet).Contains("\"standard\"")).ToList();
        var reordered = new[] { packets[0], packets[2], packets[1], packets[3] };

        var standard = Replay(reordered).BuildHistories().Single();

        Assert.Equal(10, standard.Rows.Count);
        Assert.Equal([1, 2], standard.PagesSeen);
    }

    [Fact]
    public void ANewPullMovesThePagesSeenBefore()
    {
        var session = new CaptureSession(DemoTraffic.LocalIp, Game);
        session.Process(Request("weapon", 1));
        session.Process(Response("weapon", 1, [(100, "wpn_ember")]));
        session.Process(Request("weapon", 1));
        session.Process(Response("weapon", 1, [(200, "wpn_starfall"), (100, "wpn_ember")]));

        var earlier = Assert.Single(session.TakeSuperseded());
        Assert.Single(earlier.Rows);
        Assert.Equal(2, session.BuildHistories().Single().Rows.Count);
    }

    [Fact]
    public void ResponsesWithoutARequestAreIgnored()
    {
        var session = new CaptureSession(DemoTraffic.LocalIp, Game);
        Assert.Empty(session.Process(Response("weapon", 1, [(100, "wpn_ember")])));
        Assert.Empty(session.BuildHistories());
    }

    [Fact]
    public void ARequestTellsWhichHistoryIsOpen()
    {
        var session = new CaptureSession(DemoTraffic.LocalIp, Game);
        Assert.Null(session.LastRequested);

        session.Process(Request("limited", 1));

        Assert.Equal("limited", session.LastRequested);
        Assert.Equal(0, session.RepliesSeen("limited"));
    }

    internal static IpPacket Request(string pool, int page) =>
        new(DemoTraffic.LocalIp, DemoTraffic.ServerIp, 50001, 7000,
            DemoProtocol.Encode(new JsonObject { ["op"] = "history", ["pool"] = pool, ["page"] = page }), false);

    internal static IpPacket Response(string pool, int page, (long Seconds, string Id)[] rows) =>
        new(DemoTraffic.ServerIp, DemoTraffic.LocalIp, 7000, 50001,
            DemoProtocol.Encode(new JsonObject
            {
                ["op"] = "history",
                ["pool"] = pool,
                ["page"] = page,
                ["rows"] = new JsonArray(rows.Select(row => (JsonNode?)new JsonObject { ["t"] = row.Seconds, ["id"] = row.Id }).ToArray()),
            }), false);

    private static string Text(IpPacket packet) => System.Text.Encoding.UTF8.GetString(packet.Payload);
}
