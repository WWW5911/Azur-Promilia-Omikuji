using System.Text.Json.Nodes;
using GachaKit.Model;
using GachaKit.Session;

namespace DemoGame;

/// <summary>
/// Makes believable demo traffic: pulls drawn under each pool's rules, then the requests and responses a
/// player paging through the history would cause. Tests and the replay demo use it in place of a game.
/// </summary>
public static class DemoTraffic
{
    public const string LocalIp = "192.168.1.50";
    public const string ServerIp = "203.0.113.10";
    public const string Uid = "800123456";

    private sealed record Pull(long Seconds, string RewardId, string Rank, string? EventId);

    /// <summary>The packets of one capture: every page of every pool, newest pulls on page 1.</summary>
    public static IReadOnlyList<IpPacket> Generate(int seed = 7, int pullsPerPool = 400)
    {
        var random = new Random(seed);
        var start = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var packets = new List<IpPacket>();
        var port = 50000;
        foreach (var pool in DemoGameDefinition.Instance.Pools)
        {
            var pulls = Simulate(pool.Id, random, start, pullsPerPool);
            pulls.Reverse();
            var pages = (pulls.Count + DemoProtocol.PageSize - 1) / DemoProtocol.PageSize;
            port++;
            for (var page = 1; page <= pages; page++)
            {
                var request = new JsonObject { ["op"] = "history", ["pool"] = pool.Id, ["page"] = page };
                packets.Add(new IpPacket(LocalIp, ServerIp, port, 7000, DemoProtocol.Encode(request), false));
                var rows = new JsonArray(pulls.Skip((page - 1) * DemoProtocol.PageSize).Take(DemoProtocol.PageSize).Select(pull =>
                {
                    var row = new JsonObject { ["t"] = pull.Seconds, ["id"] = pull.RewardId, ["r"] = pull.Rank };
                    if (pull.EventId is not null)
                    {
                        row["e"] = pull.EventId;
                    }
                    return (JsonNode?)row;
                }).ToArray());
                var response = new JsonObject { ["op"] = "history", ["pool"] = pool.Id, ["page"] = page, ["uid"] = Uid, ["server"] = "asia", ["rows"] = rows };
                packets.Add(new IpPacket(ServerIp, LocalIp, 7000, port, DemoProtocol.Encode(response), false));
            }
        }
        return packets;
    }

    /// <summary>Writes the packets as a packet log, which the app can replay from its developer tools.</summary>
    public static void WriteLog(Stream output, IReadOnlyList<IpPacket> packets)
    {
        using var log = new PacketLog(output, DemoGameDefinition.Instance.Id, "simulator", PacketLogMode.AllTraffic);
        foreach (var packet in packets)
        {
            if (packet.SrcIp == LocalIp)
            {
                log.Outbound(packet);
            }
            else
            {
                log.Inbound(packet, []);
            }
        }
    }

    private static List<Pull> Simulate(string poolId, Random random, long start, int count)
    {
        var pool = DemoGameDefinition.Instance.Pool(poolId);
        var rule = pool.Pity!;
        var pulls = new List<Pull>();
        var sinceTop = 0;
        var sinceSecond = 0;
        var lostFeatured = false;
        var seconds = start;
        while (pulls.Count < count)
        {
            // Mostly ten-pulls, which share one timestamp.
            var batch = random.NextDouble() < 0.8 ? 10 : 1;
            seconds += random.Next(600, 3 * 86400);
            for (var i = 0; i < batch && pulls.Count < count; i++)
            {
                sinceTop++;
                sinceSecond++;
                var rate = sinceTop >= rule.TopRankAt ? 1 : rule.RaisedRate is { } raised && sinceTop > rule.RisesFrom ? raised : rule.BaseRate;
                var eventId = pool.HasEvents ? (pulls.Count < count / 2 ? "limited_cyra" : "limited_dune") : null;
                string rewardId, rank;
                if (random.NextDouble() < rate)
                {
                    (rewardId, rank) = (TopReward(poolId, eventId, random, ref lostFeatured), "S");
                    sinceTop = 0;
                    sinceSecond = 0;
                }
                else if (sinceSecond >= 10 || random.NextDouble() < 0.05)
                {
                    (rewardId, rank) = (Pick(random, "char_eon", "char_fay", "wpn_ember"), "A");
                    sinceSecond = 0;
                }
                else
                {
                    // One item is missing from the demo's rewards.csv, to show how an unmapped reward looks.
                    (rewardId, rank) = (Pick(random, "item_crystal", "item_scroll", "item_unknown_herb"), "B");
                }
                pulls.Add(new Pull(seconds, rewardId, rank, eventId));
            }
        }
        return pulls;
    }

    private static string TopReward(string poolId, string? eventId, Random random, ref bool lostFeatured)
    {
        switch (poolId)
        {
            case "weapon":
                return "wpn_starfall";
            case "limited":
                if (lostFeatured || random.NextDouble() < 0.5)
                {
                    lostFeatured = false;
                    return eventId == "limited_cyra" ? "char_cyra" : "char_dune";
                }
                lostFeatured = true;
                return Pick(random, "char_aria", "char_bram");
            default:
                // A new character nobody has added to rewards.csv yet still counts, from its rank.
                return Pick(random, "char_aria", "char_bram", "char_gale");
        }
    }

    private static string Pick(Random random, params string[] options) => options[random.Next(options.Length)];
}
