using System.Globalization;
using GachaKit.Localization;
using GachaKit.Model;

namespace GachaKit.Analysis;

/// <param name="PullsSpent">Pulls since the previous top-rank reward, including this one.</param>
/// <param name="IsLowerBound">True for the oldest entry, whose earlier pulls may lie before the saved history.</param>
/// <param name="LimitedSpent">For a limited reward, pulls since the previous limited one, including this one.</param>
/// <param name="IsGuaranteed">True when the pool's limited guarantee forced this reward rather than chance.</param>
public sealed record TopRankPull(
    string RewardId,
    string Name,
    string Timestamp,
    int PullsSpent,
    bool IsLowerBound,
    string CategoryId,
    bool IsLimited,
    string? EventId = null,
    int? LimitedSpent = null,
    bool IsLimitedLowerBound = false,
    bool IsGuaranteed = false);

/// <param name="IsLowerBound">True when the last reset lies before the saved history, so the real count may be higher.</param>
/// <param name="RisesFrom">The pull from which the odds improve, when the pool has such a point.</param>
public sealed record PityStatus(int Current, int Threshold, bool IsLowerBound, int? RisesFrom = null)
{
    public int Remaining => Math.Max(0, Threshold - Current);
    public bool HasRisen => RisesFrom is { } start && Current >= start;
    public int? PullsUntilRise => RisesFrom is { } start && Current < start ? start - Current : null;
    public bool Exceeded => Current > Threshold;
    public double Progress => Threshold <= 0 ? 0 : Math.Min(1.0, (double)Current / Threshold);
}

/// <summary>One event's rows within a pool. Top-rank intervals still run across events, since pity carries over.</summary>
public sealed record EventGroup(string Id, string Name, string? FirstDate, string? LastDate, int Pulls, int TopRankCount);

public sealed record CountBucket(string Label, int Count);

public sealed record PoolAnalysis(
    int TotalPulls,
    int TopRankCount,
    double? TopRankRate,
    double? AverageInterval,
    double? MedianInterval,
    int? ShortestInterval,
    int? LongestInterval,
    int PullsSinceTopRank,
    int LimitedCount,
    string? FirstDate,
    string? LastDate,
    IReadOnlyList<TopRankPull> TopRankPulls,
    IReadOnlyList<CountBucket> RarityMix,
    IReadOnlyList<CountBucket> PullsOverTime,
    string TimeUnit,
    IReadOnlyList<CountBucket> TopRewards,
    IReadOnlyList<CountBucket> CategoryCounts,
    IReadOnlyList<CountBucket> IntervalHistogram,
    PityStatus? TopRankPity,
    PityStatus? LimitedPity,
    PityStatus? SecondRankPity,
    int GuaranteedLimitedCount,
    double? ObservedLimitedRate,
    LuckScore? Luck,
    int CarriedPulls,
    int EndedPulls);

/// <summary>Measures what is in the history against each pool's stated guarantees, and predicts nothing.</summary>
public static class PoolAnalyzer
{
    private const int MaxDailyBuckets = 62;
    private const int TopRewardCount = 10;
    private const int HistogramStep = 10;

    /// <param name="nameOf">How to show a reward. Defaults to its saved name, or its ID when unmapped.</param>
    /// <param name="eventId">Limits totals to one event. Intervals are still counted across every event in the pool.</param>
    /// <param name="unsetEvents">Events with no featured list, whose limited rewards cannot be judged, so luck is left unscored.</param>
    /// <param name="countLowerBounds">
    /// Counts the oldest reward, known only to have taken at least so many pulls, at that many in the spread, average
    /// and median. Off, those keep to exact counts. The shortest and longest always do.
    /// </param>
    public static PoolAnalysis Analyze(GameDefinition game, PoolHistory history, Func<PullRow, string>? nameOf = null, string? eventId = null, IReadOnlyCollection<string>? unsetEvents = null, bool countLowerBounds = true)
    {
        nameOf ??= DefaultName;
        RewardCategory CategoryOf(PullRow row) => game.Category(row.CategoryId);
        var secondRankOrder = game.SecondRank is { } second ? game.RankOrder(second) : -1;

        // Rows are newest first; intervals are counted forward in time.
        var all = history.Rows.Reverse().ToList();
        var chronological = eventId is null ? all : all.Where(row => row.EventId == eventId).ToList();
        var rule = history.Pool.Pity;
        var pulls = chronological.Where(row => row.CountsAsPull).ToList();
        var topRankPulls = new List<TopRankPull>();
        var sinceTopRank = 0;
        var sinceLimited = 0;
        var sawLimited = false;
        var sinceSecondRank = 0;
        var sawSecondRank = false;
        // An event inherits pity, so its luck starts from the pulls already made when it began.
        int? carried = null;
        int? ended = null;
        foreach (var row in all)
        {
            var category = CategoryOf(row);
            if (eventId is not null && carried is null && row.EventId == eventId)
            {
                carried = rule?.LimitedAt is null ? sinceTopRank : sinceLimited;
            }
            if (row.CountsAsPull)
            {
                sinceTopRank++;
                sinceLimited++;
                sinceSecondRank++;
            }
            if (secondRankOrder >= 0 && game.RankOrder(row.Rank) <= secondRankOrder)
            {
                sinceSecondRank = 0;
                sawSecondRank = true;
            }
            if (category.IsTopRank)
            {
                topRankPulls.Add(new TopRankPull(row.RewardId, nameOf(row), row.Timestamp, sinceTopRank, topRankPulls.Count == 0,
                    category.Id, category.IsLimited, row.EventId,
                    category.IsLimited ? sinceLimited : null, category.IsLimited && !sawLimited,
                    category.IsLimited && sinceLimited == rule?.LimitedAt));
                sinceTopRank = 0;
            }
            if (category.IsLimited)
            {
                sawLimited = true;
                sinceLimited = 0;
            }
            if (eventId is not null && row.EventId == eventId)
            {
                ended = rule?.LimitedAt is null ? sinceTopRank : sinceLimited;
            }
        }

        var overallTopCount = topRankPulls.Count;
        if (eventId is not null)
        {
            topRankPulls = topRankPulls.Where(pull => pull.EventId == eventId).ToList();
        }
        var exact = topRankPulls.Where(pull => !pull.IsLowerBound).Select(pull => pull.PullsSpent).ToList();
        // The oldest reward may count at the pulls it is known to have taken at least. The shortest and longest keep
        // to exact counts either way, since "at least" cannot say which end it is.
        var spent = countLowerBounds ? topRankPulls.Select(pull => pull.PullsSpent).ToList() : exact;
        var topCount = topRankPulls.Count;
        // Forced rewards say nothing about the odds, so the rate only looks at the rest.
        var guaranteed = topRankPulls.Count(pull => pull.IsGuaranteed);
        var byChance = topCount - guaranteed;
        double? observedLimitedRate = rule?.LimitedChance is not null && byChance > 0
            ? (double)topRankPulls.Count(pull => pull.IsLimited && !pull.IsGuaranteed) / byChance
            : null;
        topRankPulls.Reverse();
        var limitedCount = chronological.Count(row => CategoryOf(row).IsLimited);
        // Limited status needs every row's event, so rows without one leave a limited-judged pool unscored.
        var isJudgeable = (rule?.LimitedAt is null || !history.Pool.HasEvents || all.All(row => row.EventId is not null))
            && (unsetEvents is not { Count: > 0 } || !all.Any(row => row.EventId is { } id && unsetEvents.Contains(id, StringComparer.OrdinalIgnoreCase)));
        var luck = isJudgeable && rule is not null
            ? LuckModel.Score(rule, rule.LimitedAt is null ? topCount : limitedCount, pulls.Count, carried ?? 0, ended ?? (rule.LimitedAt is null ? sinceTopRank : sinceLimited))
            : null;
        var (overTime, unit) = BucketByTime(pulls);
        return new PoolAnalysis(
            pulls.Count,
            topCount,
            pulls.Count == 0 ? null : (double)topCount / pulls.Count,
            spent.Count == 0 ? null : spent.Average(),
            Median(spent),
            exact.Count == 0 ? null : exact.Min(),
            exact.Count == 0 ? null : exact.Max(),
            sinceTopRank,
            limitedCount,
            chronological.FirstOrDefault()?.Timestamp,
            chronological.LastOrDefault()?.Timestamp,
            topRankPulls,
            RarityMix(game, pulls),
            overTime,
            unit,
            chronological.GroupBy(nameOf)
                .Select(group => new CountBucket(group.Key, group.Count()))
                .OrderByDescending(bucket => bucket.Count).ThenBy(bucket => bucket.Label, StringComparer.Ordinal)
                .Take(TopRewardCount).ToList(),
            game.Categories.Where(category => category.Id != RewardCategory.NoneId)
                .Select(category => new CountBucket(UiText.Current[category.LabelKey], chronological.Count(row => row.CategoryId.Equals(category.Id, StringComparison.OrdinalIgnoreCase))))
                .Where(bucket => bucket.Count > 0).ToList(),
            // Every reward is in the spread, the oldest at the pulls it is known to have taken at least.
            Histogram(spent, rule?.TopRankAt),
            eventId is null && rule is not null ? new PityStatus(sinceTopRank, rule.TopRankAt, overallTopCount == 0, rule.RisesFrom) : null,
            eventId is null && rule?.LimitedAt is { } limitedAt ? new PityStatus(sinceLimited, limitedAt, !sawLimited) : null,
            eventId is null && rule?.SecondRankAt is { } secondRankAt ? new PityStatus(sinceSecondRank, secondRankAt, !sawSecondRank) : null,
            guaranteed,
            observedLimitedRate,
            luck,
            carried ?? 0,
            ended ?? (rule?.LimitedAt is null ? sinceTopRank : sinceLimited));
    }

    /// <summary>Events in a pool, newest first.</summary>
    /// <param name="eventName">An event's name from the event table. Without one, its most frequent top-rank reward names it.</param>
    public static IReadOnlyList<EventGroup> Events(GameDefinition game, PoolHistory history, Func<PullRow, string>? nameOf = null, Func<string, string?>? eventName = null)
    {
        nameOf ??= DefaultName;
        return history.Rows.Where(row => !string.IsNullOrEmpty(row.EventId))
            .GroupBy(row => row.EventId!)
            .Select(group =>
            {
                var top = group.Where(row => game.Category(row.CategoryId).IsTopRank).ToList();
                var name = eventName?.Invoke(group.Key)
                    ?? top.GroupBy(nameOf).OrderByDescending(names => names.Count()).ThenBy(names => names.Key, StringComparer.Ordinal).FirstOrDefault()?.Key
                    ?? group.Key;
                var dates = group.Select(row => row.Timestamp).Where(date => date.Length > 0).Order(StringComparer.Ordinal).ToList();
                return new EventGroup(group.Key, name, dates.FirstOrDefault(), dates.LastOrDefault(), group.Count(row => row.CountsAsPull), top.Count);
            })
            .OrderByDescending(group => group.LastDate, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Pools are independent, so the luck of several combines; see <see cref="LuckModel.Combine"/>.</summary>
    public static LuckScore? OverallLuck(IEnumerable<PoolAnalysis> pools) => LuckModel.Combine(pools.Select(pool => pool.Luck));

    public static string DefaultName(PullRow row) => row.IsMapped && row.RewardName.Length > 0 ? row.RewardName : row.RewardId;

    private static double? Median(List<int> values)
    {
        if (values.Count == 0)
        {
            return null;
        }
        var sorted = values.Order().ToList();
        var middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2.0;
    }

    /// <summary>Runs to the guaranteed count even where empty, so the shape reads against the pity limit.</summary>
    private static List<CountBucket> Histogram(List<int> intervals, int? limit)
    {
        var top = Math.Max(limit ?? 0, intervals.DefaultIfEmpty(0).Max());
        var buckets = new List<CountBucket>();
        for (var start = 1; start <= top; start += HistogramStep)
        {
            var end = start + HistogramStep - 1;
            buckets.Add(new CountBucket($"{start}–{end}", intervals.Count(value => value >= start && value <= end)));
        }
        return buckets;
    }

    /// <summary>Other rewards also carry the top rank, such as items, so the ones players count are shown apart.</summary>
    private static List<CountBucket> RarityMix(GameDefinition game, List<PullRow> pulls)
    {
        bool IsTarget(PullRow row) => game.Category(row.CategoryId).IsTopRank;
        bool IsRank(PullRow row, string rank) => string.Equals(row.Rank, rank, StringComparison.OrdinalIgnoreCase);
        var buckets = new List<CountBucket> { new(UiText.Current["rarity.topTargets"], pulls.Count(IsTarget)) };
        for (var i = 0; i < game.Ranks.Count; i++)
        {
            var rank = game.Ranks[i];
            var label = i == 0 ? UiText.Current["rarity.topOthers", rank] : rank;
            buckets.Add(new CountBucket(label, pulls.Count(row => IsRank(row, rank) && !IsTarget(row))));
        }
        buckets.Add(new CountBucket(UiText.Current["rarity.unranked"], pulls.Count(row => !IsTarget(row) && game.RankOrder(row.Rank) == int.MaxValue)));
        return buckets;
    }

    /// <summary>Includes empty periods so that gaps between sessions stay visible on the axis.</summary>
    private static (List<CountBucket> Buckets, string Unit) BucketByTime(List<PullRow> pulls)
    {
        var dates = pulls
            .Select(row => DateTime.TryParseExact(row.Timestamp, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date.Date : (DateTime?)null)
            .OfType<DateTime>()
            .ToList();
        if (dates.Count == 0)
        {
            return ([], UiText.Current["time.day"]);
        }
        var first = dates.Min();
        var last = dates.Max();
        var daily = (last - first).TotalDays < MaxDailyBuckets;
        var counts = dates.GroupBy(date => daily ? date : new DateTime(date.Year, date.Month, 1)).ToDictionary(group => group.Key, group => group.Count());
        var buckets = new List<CountBucket>();
        for (var at = daily ? first : new DateTime(first.Year, first.Month, 1); at <= last; at = daily ? at.AddDays(1) : at.AddMonths(1))
        {
            buckets.Add(new CountBucket(at.ToString(daily ? "MM-dd" : "yyyy-MM", CultureInfo.InvariantCulture), counts.GetValueOrDefault(at)));
        }
        return (buckets, daily ? UiText.Current["time.day"] : UiText.Current["time.month"]);
    }
}
