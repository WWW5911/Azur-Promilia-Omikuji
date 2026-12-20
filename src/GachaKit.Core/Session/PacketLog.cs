using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GachaKit.Model;

namespace GachaKit.Session;

public enum PacketLogMode
{
    /// <summary>Recognized history requests, and inbound UDP on the same stream shortly after one.</summary>
    HistoryOnly,

    /// <summary>
    /// Every UDP packet to or from this computer, for a game whose requests the protocol does not recognize
    /// yet. Open the game's history while recording, then look for the pages in the log.
    /// </summary>
    AllUdp,
}

/// <summary>
/// A JSON Lines record of game traffic, for writing and testing a decoder against real bytes. TCP often
/// carries login traffic, so it is never written. A problem here only ends the log, because diagnostics
/// must not interrupt a capture. <see cref="Read"/> turns a log back into packets to replay.
/// </summary>
public sealed class PacketLog : IDisposable
{
    public const string FolderName = "debug_packets";
    public const string Format = "gachakit_packets";
    public const long DefaultMaxBytes = 64 * 1024 * 1024;

    /// <summary>Long enough for a reply split across datagrams, short enough to leave out unrelated traffic.</summary>
    public static readonly TimeSpan RequestWindow = TimeSpan.FromSeconds(5);

    private readonly Dictionary<(string RemoteIp, int RemotePort, int LocalPort), DateTimeOffset> _lastRequest = [];
    private readonly TimeProvider _time;
    private readonly long _maxBytes;
    private StreamWriter? _writer;
    private long _bytes;

    public PacketLog(Stream output, string gameId, string captureName, PacketLogMode mode = PacketLogMode.HistoryOnly, TimeProvider? time = null, long maxBytes = DefaultMaxBytes)
    {
        _time = time ?? TimeProvider.System;
        _maxBytes = maxBytes;
        Mode = mode;
        _writer = new StreamWriter(output, new UTF8Encoding(false)) { AutoFlush = true };
        WriteLine(new JsonObject
        {
            ["format"] = Format,
            ["format_version"] = 1,
            ["game"] = gameId,
            ["mode"] = mode.ToString(),
            ["capture"] = captureName,
            ["started_at"] = Now(),
        });
    }

    public PacketLogMode Mode { get; }
    public string? Path { get; private init; }
    public int EntryCount { get; private set; }
    public bool Truncated { get; private set; }
    public string? Failure { get; private set; }

    /// <summary>Starts a new file, named by the time so an earlier log is never overwritten.</summary>
    public static PacketLog Create(string folder, string gameId, string captureName, PacketLogMode mode = PacketLogMode.HistoryOnly)
    {
        Directory.CreateDirectory(folder);
        var path = System.IO.Path.Combine(folder, $"packets_{DateTime.Now:yyyyMMdd_HHmmss}.jsonl");
        return new PacketLog(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read), gameId, captureName, mode) { Path = path };
    }

    public void Request(IpPacket packet, PageRequest request)
    {
        _lastRequest[(packet.DstIp, packet.DstPort, packet.SrcPort)] = _time.GetUtcNow();
        var entry = Entry(packet, "out", "request");
        entry["pool"] = request.PoolId;
        entry["page"] = request.Page;
        entry["sub_pool"] = request.SubPool;
        Write(entry, packet);
    }

    /// <summary>Whether an inbound packet should be written.</summary>
    public bool FollowsRequest(IpPacket packet) =>
        !packet.IsTcp
        && (Mode == PacketLogMode.AllUdp
            || (_lastRequest.TryGetValue((packet.SrcIp, packet.SrcPort, packet.DstPort), out var at) && _time.GetUtcNow() - at <= RequestWindow));

    /// <summary>In <see cref="PacketLogMode.AllUdp"/>, an outbound packet the protocol did not recognize.</summary>
    public void Outbound(IpPacket packet)
    {
        if (Mode == PacketLogMode.AllUdp && !packet.IsTcp)
        {
            Write(Entry(packet, "out", "other"), packet);
        }
    }

    public void Inbound(IpPacket packet, IReadOnlyList<CapturedPage> pages)
    {
        var entry = Entry(packet, "in", pages.Count > 0 ? "response" : "other");
        if (pages.Count > 0)
        {
            entry["pages"] = new JsonArray(pages.Select(page => (JsonNode?)new JsonObject
            {
                ["pool"] = page.PoolId,
                ["page"] = page.Page,
                ["sub_pool"] = page.SubPool,
                ["rows"] = page.Rows.Count,
            }).ToArray());
        }
        Write(entry, packet);
    }

    /// <summary>The packets of a log, in order, for replaying through a <see cref="CaptureSession"/>.</summary>
    public static IReadOnlyList<IpPacket> Read(TextReader reader)
    {
        var packets = new List<IpPacket>();
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || JsonNode.Parse(line) is not JsonObject entry || entry["payload"] is null)
            {
                continue;
            }
            packets.Add(new IpPacket(
                (string)entry["src"]!,
                (string)entry["dst"]!,
                (int)entry["src_port"]!,
                (int)entry["dst_port"]!,
                Convert.FromHexString((string)entry["payload"]!),
                IsTcp: false));
        }
        return packets;
    }

    public static IReadOnlyList<IpPacket> Read(string path)
    {
        using var reader = new StreamReader(path);
        return Read(reader);
    }

    /// <summary>The local address a log was recorded from: the destination of its inbound packets.</summary>
    public static string? LocalIpOf(IReadOnlyList<IpPacket> packets, Func<IpPacket, bool>? isRequest = null) =>
        packets.FirstOrDefault(packet => isRequest?.Invoke(packet) ?? true)?.SrcIp;

    private JsonObject Entry(IpPacket packet, string direction, string kind) => new()
    {
        ["at"] = Now(),
        ["dir"] = direction,
        ["kind"] = kind,
        ["src"] = packet.SrcIp,
        ["src_port"] = packet.SrcPort,
        ["dst"] = packet.DstIp,
        ["dst_port"] = packet.DstPort,
        ["length"] = packet.Payload.Length,
    };

    private void Write(JsonObject entry, IpPacket packet)
    {
        entry["payload"] = Convert.ToHexStringLower(packet.Payload);
        WriteLine(entry);
        EntryCount++;
    }

    private void WriteLine(JsonObject node)
    {
        if (_writer is null)
        {
            return;
        }
        try
        {
            var line = node.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
            if (_bytes + line.Length > _maxBytes)
            {
                Truncated = true;
                _writer.WriteLine(new JsonObject { ["truncated_at"] = Now() }.ToJsonString());
                Close();
                return;
            }
            _writer.WriteLine(line);
            _bytes += line.Length + 1;
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or UnauthorizedAccessException)
        {
            Failure = exception.Message;
            Close();
        }
    }

    private string Now() => _time.GetLocalNow().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);

    private void Close()
    {
        try
        {
            _writer?.Dispose();
        }
        catch (IOException)
        {
            // Nothing more can be written either way.
        }
        _writer = null;
    }

    public void Dispose() => Close();
}
