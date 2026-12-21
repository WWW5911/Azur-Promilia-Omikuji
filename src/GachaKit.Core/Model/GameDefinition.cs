using System.Reflection;

namespace GachaKit.Model;

/// <summary>A history page the game asked its server for.</summary>
/// <param name="SubPool">For pools with sub-pools, which one, when the request names it.</param>
public sealed record PageRequest(string PoolId, int Page, string? SubPool = null);

/// <summary>Rows found in an inbound packet, and which pools they may belong to.</summary>
/// <param name="PoolIds">
/// The pools these rows can answer. When a response does not say which pool it is for, list every pool
/// that shares its format; the session picks the request waiting on the same connection.
/// </param>
/// <param name="SubPool">The sub-pool the response names, when it names one.</param>
/// <param name="Page">
/// The page the response names, when it names one. Without it, responses are matched to waiting requests in
/// the order they were sent, so a lost response shifts the pages after it until the next scan from page 1.
/// </param>
public sealed record DecodedResponse(IReadOnlyList<PullRow> Rows, IReadOnlyCollection<string> PoolIds, string? SubPool = null, int? Page = null);

/// <summary>
/// Where the game's next-page button is, for auto paging. Positions are measured on a window of the design
/// size; the game is assumed to keep its dialogs centred at that shape when the window is larger.
/// </summary>
public sealed record GameWindowProfile(
    string ProcessName,
    double DesignWidth,
    double DesignHeight,
    IReadOnlyDictionary<string, (double X, double Y)> NextPageButtons);

/// <summary>
/// Reads one game's traffic. Everything here works on bytes alone, so it can be tested with recorded packets
/// and needs no reward table: names, ranks and categories are filled in later from the mapping files.
/// </summary>
public interface IGameProtocol
{
    /// <summary>
    /// False while the decoder is still being written and recognizes no requests. A packet log then keeps all
    /// traffic it may, since a log of recognized requests alone would be empty.
    /// </summary>
    bool RecognizesHistory => true;

    /// <summary>How many rows one history page shows. One response may hold several pages.</summary>
    int RowsPerPage { get; }

    /// <summary>Recognizes an outbound history request. Return null for anything else.</summary>
    PageRequest? ParseRequest(IpPacket packet);

    /// <summary>
    /// Decodes an inbound packet that may answer one of <paramref name="awaiting"/>, all of which were sent on
    /// this packet's connection. Return null when it is not a history response.
    /// </summary>
    DecodedResponse? DecodeResponse(IpPacket packet, IReadOnlyList<PageRequest> awaiting);

    /// <summary>Account IDs this packet may carry. The one seen most often wins.</summary>
    IEnumerable<string> UserIdCandidates(IpPacket packet) => [];

    /// <summary>The server or region, if this packet names it.</summary>
    string? ServerId(IpPacket packet) => null;

    /// <summary>
    /// Fixes rows once the pages are joined, before UIDs are assigned: for example, giving every row of a
    /// ten-pull that a page boundary split the same <see cref="PullRow.TimestampKey"/>.
    /// </summary>
    void Reconcile(PoolDefinition pool, List<PullRow> rows)
    {
    }
}

/// <summary>Everything the framework needs to know about one game. Subclass it once per game.</summary>
public abstract class GameDefinition
{
    /// <summary>A short stable ID, mixed into every UID and written to saved files. Never change it after release.</summary>
    public abstract string Id { get; }

    public abstract string Name { get; }

    /// <summary>The order here is the order of the navigation.</summary>
    public abstract IReadOnlyList<PoolDefinition> Pools { get; }

    /// <summary>The categories players sort rewards into. <see cref="RewardCategory.None"/> is always added.</summary>
    public abstract IReadOnlyList<RewardCategory> Categories { get; }

    /// <summary>Reward ranks, highest first, such as S, A, B.</summary>
    public virtual IReadOnlyList<string> Ranks => ["S", "A", "B"];

    public abstract IGameProtocol Protocol { get; }

    /// <summary>
    /// Where the game's embedded files are: <c>locales.&lt;code&gt;.json</c> for its interface text and
    /// <c>mappings.&lt;file&gt;.csv</c> for the seeds of the editable reward and event tables.
    /// </summary>
    public virtual Assembly ResourceAssembly => GetType().Assembly;

    /// <summary>
    /// Server ports whose TCP traffic a packet log may keep. TCP is otherwise never written, because it often
    /// carries logins, so list only a game server port that carries no account credentials, never a web port.
    /// </summary>
    public virtual IReadOnlyCollection<int> LoggedTcpPorts => [];

    /// <summary>
    /// Reads the history from the game's screen, for a game whose traffic cannot be decoded. Null when the game
    /// is read from packets only.
    /// </summary>
    public virtual GachaKit.Screen.IHistoryScreen? Screen => null;

    /// <summary>Null when auto paging is not supported.</summary>
    public virtual GameWindowProfile? Window => null;

    /// <summary>The kind of reward an unmapped ID is, from its shape, such as character or item.</summary>
    public virtual string InferRewardType(string rewardId) => "";

    /// <summary>The category an unmapped reward falls in, so new rewards count before anyone names them.</summary>
    public virtual string InferCategory(string rewardId, string? rank, string type) => RewardCategory.NoneId;

    public PoolDefinition Pool(string id) =>
        Pools.FirstOrDefault(pool => pool.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
        ?? throw new KeyNotFoundException($"unknown pool {id}");

    public PoolDefinition? FindPool(string id) => Pools.FirstOrDefault(pool => pool.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    public RewardCategory Category(string? id) =>
        id is null ? RewardCategory.None
        : Categories.FirstOrDefault(category => category.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ?? RewardCategory.None;

    public IReadOnlyList<RewardCategory> AllCategories => [RewardCategory.None, .. Categories.Where(category => category.Id != RewardCategory.NoneId)];

    /// <summary>The rank one below the top, whose guarantee <see cref="PityRule.SecondRankAt"/> counts toward.</summary>
    public string? SecondRank => Ranks.Count > 1 ? Ranks[1] : null;

    public string? TopRank => Ranks.Count > 0 ? Ranks[0] : null;

    /// <summary>0 for the top rank, larger for lower ones, and int.MaxValue when unranked.</summary>
    public int RankOrder(string? rank)
    {
        if (rank is null)
        {
            return int.MaxValue;
        }
        for (var i = 0; i < Ranks.Count; i++)
        {
            if (Ranks[i].Equals(rank, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return int.MaxValue;
    }
}
