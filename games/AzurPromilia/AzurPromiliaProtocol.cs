using GachaKit.Model;

namespace AzurPromilia;

/// <summary>
/// The game's history traffic. Not decoded yet: history pages travel as KCP over UDP port 2001, as message
/// 0x25e9 (request) and 0x25ea (page), but their contents are encrypted, with a key that cannot be recovered
/// from captured traffic. Nothing is recognized, so the history is read from the screen instead
/// (<see cref="AzurPromiliaScreen"/>); the developer log can still record the traffic.
/// </summary>
public sealed class AzurPromiliaProtocol : IGameProtocol
{
    /// <summary>The UDP port of the game server's KCP channel.</summary>
    public const int GamePort = 2001;

    /// <summary>The history screen shows five rows a page.</summary>
    public int RowsPerPage => 5;

    public bool RecognizesHistory => false;

    public PageRequest? ParseRequest(IpPacket packet) => null;

    public DecodedResponse? DecodeResponse(IpPacket packet, IReadOnlyList<PageRequest> awaiting) => null;
}
