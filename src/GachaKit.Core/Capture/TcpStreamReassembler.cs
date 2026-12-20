using GachaKit.Model;

namespace GachaKit.Capture;

/// <summary>
/// Joins the inbound segments of TCP connections by sequence number, for a protocol whose messages span
/// several packets. Memory is capped per connection and in the number of connections.
/// </summary>
public sealed class TcpStreamReassembler(string localIp, int maxBytesPerFlow = 32 * 1024 * 1024, int maxFlows = 64)
{
    private sealed class Flow
    {
        public SortedDictionary<uint, byte[]> Segments { get; } = [];
        public int Bytes { get; set; }
    }

    private readonly Dictionary<(string, int, string, int), Flow> _flows = [];

    /// <summary>Adds an inbound segment. Returns the connection's key, or null when it was not kept.</summary>
    public (string, int, string, int)? Add(IpPacket packet)
    {
        if (!packet.IsTcp || packet.Payload.Length == 0 || packet.DstIp != localIp)
        {
            return null;
        }
        var key = (packet.SrcIp, packet.SrcPort, packet.DstIp, packet.DstPort);
        if (!_flows.TryGetValue(key, out var flow))
        {
            if (_flows.Count >= maxFlows)
            {
                return null;
            }
            flow = new Flow();
            _flows[key] = flow;
        }
        if (flow.Bytes + packet.Payload.Length > maxBytesPerFlow || !flow.Segments.TryAdd(packet.Sequence, packet.Payload))
        {
            return null;
        }
        flow.Bytes += packet.Payload.Length;
        return key;
    }

    /// <summary>The bytes received so far on a connection, up to the first gap.</summary>
    public byte[] Stream((string, int, string, int) key) => _flows.TryGetValue(key, out var flow) ? Reassemble(flow.Segments) : [];

    public void Forget((string, int, string, int) key) => _flows.Remove(key);

    public void Clear() => _flows.Clear();

    internal static byte[] Reassemble(SortedDictionary<uint, byte[]> segments)
    {
        if (segments.Count == 0)
        {
            return [];
        }
        var start = segments.Keys.First();
        using var output = new MemoryStream();
        foreach (var (sequence, payload) in segments)
        {
            var offset = sequence - start;
            if (offset > output.Length)
            {
                break;
            }
            var skip = (int)Math.Min(output.Length - offset, payload.Length);
            output.Write(payload, skip, payload.Length - skip);
        }
        return output.ToArray();
    }
}
