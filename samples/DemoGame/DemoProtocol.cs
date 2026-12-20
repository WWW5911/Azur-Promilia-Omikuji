using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GachaKit.Model;

namespace DemoGame;

/// <summary>
/// The demo game's wire format: a UDP datagram of a magic word and JSON. Real games are usually binary;
/// the shape of the code is the same. Recognize the request, decode the rows, and leave names to the
/// mapping files.
/// </summary>
/// <remarks>
/// Request:  <c>GKDEMO1 {"op":"history","pool":"limited","page":1}</c><br/>
/// Response: <c>GKDEMO1 {"op":"history","pool":"limited","page":1,"uid":"…","rows":[{"t":1733000000,"id":"char_aria","r":"S","e":"limited_cyra"}]}</c>
/// </remarks>
public sealed class DemoProtocol : IGameProtocol
{
    public const string Magic = "GKDEMO1 ";
    public const int PageSize = 5;

    public int RowsPerPage => PageSize;

    public PageRequest? ParseRequest(IpPacket packet)
    {
        if (packet.IsTcp || Read(packet.Payload) is not { } message || (string?)message["op"] != "history" || message.ContainsKey("rows"))
        {
            return null;
        }
        return (string?)message["pool"] is { } pool && (int?)message["page"] is { } page ? new PageRequest(pool, page) : null;
    }

    public DecodedResponse? DecodeResponse(IpPacket packet, IReadOnlyList<PageRequest> awaiting)
    {
        if (packet.IsTcp || Read(packet.Payload) is not { } message || message["rows"] is not JsonArray rows || (string?)message["pool"] is not { } pool)
        {
            return null;
        }
        var decoded = rows.OfType<JsonObject>().Select(row =>
        {
            var seconds = (long?)row["t"] ?? 0;
            return new PullRow
            {
                TimestampKey = seconds.ToString(CultureInfo.InvariantCulture),
                Timestamp = DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                RewardId = (string?)row["id"] ?? "",
                Rank = (string?)row["r"],
                EventId = (string?)row["e"],
                Quantity = (long?)row["n"],
            };
        }).ToList();
        return new DecodedResponse(decoded, [pool], Page: (int?)message["page"]);
    }

    /// <summary>Every response names its account, so the UID is simply read off it.</summary>
    public IEnumerable<string> UserIdCandidates(IpPacket packet) =>
        !packet.IsTcp && Read(packet.Payload) is { } message && (string?)message["uid"] is { Length: > 0 } uid ? [uid] : [];

    public string? ServerId(IpPacket packet) =>
        !packet.IsTcp && Read(packet.Payload) is { } message ? (string?)message["server"] : null;

    public static byte[] Encode(JsonObject message) => Encoding.UTF8.GetBytes(Magic + message.ToJsonString());

    private static JsonObject? Read(byte[] payload)
    {
        if (payload.Length <= Magic.Length || !payload.AsSpan(0, Magic.Length).SequenceEqual(Encoding.ASCII.GetBytes(Magic)))
        {
            return null;
        }
        try
        {
            return JsonNode.Parse(payload.AsSpan(Magic.Length)) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
