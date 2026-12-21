namespace GachaKit.Model;

/// <summary>
/// A pool's published guarantees. Everything is optional except the top-rank guarantee, so a game with
/// plain pity needs one number.
/// </summary>
/// <param name="TopRankAt">How many pulls guarantee a top-rank reward.</param>
/// <param name="LimitedAt">How many pulls guarantee the limited reward, when that is a separate guarantee.</param>
/// <param name="LimitedChance">How often a top-rank reward is the limited one, when that is not always so.</param>
/// <param name="RisesFrom">The pull from which a top-rank reward becomes more likely.</param>
/// <param name="SecondRankAt">How many pulls guarantee a second-rank reward.</param>
/// <param name="BaseRate">The published chance of a top-rank reward on each pull. Zero leaves luck unscored.</param>
/// <param name="RaisedRate">The published chance after <paramref name="RisesFrom"/> pulls without one.</param>
/// <param name="PullsPerDraw">How many pulls the game makes at once at the least.</param>
/// <param name="Ramp">
/// For a chance that climbs a little more with each pull instead of jumping to <paramref name="RaisedRate"/>:
/// from each step's pull on, every pull adds that step's amount to the one before, until the next step takes
/// over. Overrides <paramref name="RaisedRate"/>. Set <paramref name="RisesFrom"/> as well, to the pull before
/// the first step, for the pity meter.
/// </param>
public sealed record PityRule(
    int TopRankAt,
    int? LimitedAt = null,
    double? LimitedChance = null,
    int? RisesFrom = null,
    int? SecondRankAt = null,
    double BaseRate = 0,
    double? RaisedRate = null,
    int PullsPerDraw = 1,
    IReadOnlyList<RampStep>? Ramp = null)
{
    /// <summary>The published chance of a top-rank reward on this pull since the last one, counted from 1.</summary>
    public double RateAt(int pull)
    {
        if (pull >= TopRankAt)
        {
            return 1;
        }
        if (Ramp is { Count: > 0 } ramp)
        {
            var rate = BaseRate;
            var steps = ramp.OrderBy(step => step.From).ToList();
            for (var i = 0; i < steps.Count && pull >= steps[i].From; i++)
            {
                var last = i + 1 < steps.Count ? Math.Min(pull, steps[i + 1].From - 1) : pull;
                rate += steps[i].PerPull * (last - steps[i].From + 1);
            }
            return Math.Min(rate, 1);
        }
        return RaisedRate is { } raised && pull > RisesFrom ? raised : BaseRate;
    }
}

/// <summary>One stretch of a climbing chance: from pull <paramref name="From"/>, each pull adds <paramref name="PerPull"/>.</summary>
public readonly record struct RampStep(int From, double PerPull);

/// <summary>How UIDs number rows that share a timestamp.</summary>
public enum OrdinalScope
{
    /// <summary>Rows with the same timestamp anywhere in the pool count up together.</summary>
    WholePool,

    /// <summary>Only consecutive rows with the same timestamp count up together; a repeat later starts again from zero.</summary>
    AdjacentOnly,

    /// <summary>
    /// A row is known by its timestamp, its reward and the rewards around it among rows with that timestamp,
    /// not by its place. For histories read from the screen, where which page a row came from is a guess but
    /// what surrounds it is not.
    /// </summary>
    Context,
}

/// <summary>One history the game shows separately, such as a standard or limited banner.</summary>
/// <param name="Id">Stable ID, used in UIDs, file names and the text key <c>pool.&lt;Id&gt;</c>.</param>
/// <param name="FilePrefix">The part of the saved file name that names this pool.</param>
/// <param name="Pity">Null for a pool without guarantees, which is only counted.</param>
/// <param name="HasEvents">Rows carry an event ID, and the pool's pages group by event.</param>
/// <param name="SharedPity">Pity carries over between events of this pool.</param>
/// <param name="SubPools">Each sub-pool numbers its own pages from 1, as some games do for every box or wish.</param>
/// <param name="CanAutoPage">The app may turn this history's pages by clicking the game window.</param>
/// <param name="PullLimit">
/// For a pool the game closes after so many pulls, such as a beginner's banner. Such a pool is shown only as
/// pulls made of the limit and top-rank rewards won, without luck or pity.
/// </param>
public sealed record PoolDefinition(
    string Id,
    string FilePrefix,
    PityRule? Pity = null,
    bool HasEvents = false,
    bool SharedPity = true,
    bool SubPools = false,
    OrdinalScope Ordinals = OrdinalScope.WholePool,
    bool CanAutoPage = false,
    int? PullLimit = null)
{
    public string LabelKey => $"pool.{Id}";
}

/// <summary>
/// What a player tracks a reward as. The game declares its own set; the framework only reads the flags.
/// </summary>
/// <param name="Id">Written in rewards.csv and in saved files. Keep it stable.</param>
/// <param name="IsTopRank">Pull intervals and pity are measured between rewards of these categories.</param>
/// <param name="IsLimited">The reward counts toward the limited guarantee.</param>
/// <param name="IsCosmetic">Listed on its own rather than counted as a top-rank reward.</param>
/// <param name="LimitedVariant">The category this one becomes on an event that features the reward.</param>
/// <param name="BaseVariant">The category a limited reward falls back to on an event that does not feature it.</param>
public sealed record RewardCategory(
    string Id,
    bool IsTopRank = false,
    bool IsLimited = false,
    bool IsCosmetic = false,
    string? LimitedVariant = null,
    string? BaseVariant = null)
{
    public const string NoneId = "none";

    public static readonly RewardCategory None = new(NoneId);

    public string LabelKey => $"category.{Id}";
}

/// <summary>
/// One decoded pull. Reward fields hold whatever the game sent until the reward table names them.
/// </summary>
public sealed class PullRow
{
    public string PoolId { get; set; } = "";

    /// <summary>For pools with sub-pools, which one the row belongs to.</summary>
    public string? SubPool { get; set; }

    /// <summary>The event the row was pulled on. Null when the game does not say or it could not be read.</summary>
    public string? EventId { get; set; }

    public int Page { get; set; }

    /// <summary>
    /// The timestamp as the game sent it, in any form that is stable between captures. Rows that share it
    /// are numbered by <see cref="Ordinal"/>, and both make up the UID.
    /// </summary>
    public string TimestampKey { get; set; } = "";

    /// <summary>Local time as yyyy-MM-dd HH:mm:ss, which sorts by time as text.</summary>
    public string Timestamp { get; set; } = "";

    public string RewardId { get; set; } = "";
    public string RewardName { get; set; } = "";
    public string RewardType { get; set; } = "";
    public string? Rank { get; set; }
    public string CategoryId { get; set; } = RewardCategory.NoneId;
    public bool IsMapped { get; set; }
    public long? Quantity { get; set; }

    /// <summary>False for rows the history lists that were not bought with a pull, such as milestone gifts.</summary>
    public bool CountsAsPull { get; set; } = true;

    /// <summary>The decoder could not confirm the row. It never replaces a saved one.</summary>
    public bool Unverified { get; set; }

    public int Ordinal { get; set; }
    public string Uid { get; set; } = "";

    /// <summary>Game-specific fields, kept in saved files as text so the framework need not know them.</summary>
    public Dictionary<string, string> Extra { get; set; } = [];

    public PullRow Clone()
    {
        var copy = (PullRow)MemberwiseClone();
        copy.Extra = new Dictionary<string, string>(Extra);
        return copy;
    }
}

public sealed record CaptureWarning(string Code, string Reason, IReadOnlyList<int>? IgnoredPages = null);

/// <param name="Rows">The decoded rows of this page alone.</param>
/// <param name="Content">What the page's rows were, to tell a repeat of this page from a history that has moved.</param>
public sealed record CapturedPage(string PoolId, int Page, IReadOnlyList<PullRow> Rows, string? SubPool, string Content);

public sealed record PoolHistory(
    PoolDefinition Pool,
    IReadOnlyList<PullRow> Rows,
    IReadOnlyList<CaptureWarning> Warnings,
    IReadOnlyList<int> PagesSeen);

public sealed record IpPacket(string SrcIp, string DstIp, int SrcPort, int DstPort, byte[] Payload, bool IsTcp, uint Sequence = 0);
