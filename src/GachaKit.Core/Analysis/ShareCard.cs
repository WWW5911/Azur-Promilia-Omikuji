using GachaKit.Localization;
using GachaKit.Model;

namespace GachaKit.Analysis;

/// <param name="Tier">The tier's position from worst (0) to best (6).</param>
/// <param name="TopText">Where this falls among the outcomes these pulls can bring, luckiest first.</param>
public sealed record ShareLuck(int Tier, string Label, double Sigma, int Hits, int Pulls, double Expected, double StandardDeviation, string TopText);

/// <param name="AtLeast">True for the oldest entry, whose earlier pulls may lie before the saved history.</param>
public sealed record ShareReward(string Name, int Pulls, bool AtLeast, bool Limited);

/// <param name="LimitedCount">Null for a pool without limited rewards.</param>
/// <param name="LuckNote">Why there is no luck tag, when there is none.</param>
/// <param name="Rewards">The rewards the pool is judged on, newest first: every top-rank reward, or only limited ones where the pool guarantees those.</param>
/// <param name="Average">Average pulls per reward in <paramref name="Rewards"/>; the oldest counts at the pulls it took at least when the setting says so.</param>
/// <param name="Scale">Pulls at which the pool guarantees the reward it is judged on.</param>
/// <param name="TargetsLimited">The pool is judged on its limited reward rather than any top-rank one.</param>
/// <param name="TargetLabel">What <paramref name="Rewards"/> holds.</param>
/// <param name="Context">The pool an event belongs to, when this covers one event.</param>
/// <param name="CarriedPulls">Pulls already made toward the next reward when an event began.</param>
/// <param name="EndedPulls">Pulls made toward the next reward when an event ended.</param>
public sealed record SharePool(
    string Id,
    string Label,
    string TopLabel,
    int TotalPulls,
    int TopCount,
    int? LimitedCount,
    double? Average,
    int? Shortest,
    int? Longest,
    string? FirstDate,
    string? LastDate,
    ShareLuck? Luck,
    string? LuckNote,
    PityStatus? Pity,
    PityStatus? LimitedPity,
    IReadOnlyList<ShareReward> Rewards,
    int Scale,
    int? RisesFrom,
    bool TargetsLimited,
    string TargetLabel,
    string? Context = null,
    int CarriedPulls = 0,
    int EndedPulls = 0);

/// <summary>A pool to share, or one event within it.</summary>
public sealed record ShareTarget(string PoolId, string? EventId = null);

/// <summary>What a share image shows. It carries only what is drawn, and the account only when asked and masked.</summary>
/// <param name="Pools">Every pool with records, in the game's order; all of them when none has any.</param>
/// <param name="Selected">The pool or event the single-pool and luck templates show.</param>
public sealed record ShareCard(
    string? FirstDate,
    string? LastDate,
    int TotalPulls,
    int TotalTop,
    int TotalLimited,
    ShareLuck? Overall,
    IReadOnlyList<SharePool> Pools,
    SharePool Selected,
    IReadOnlyList<string> TierLabels,
    string? MaskedUid,
    string Footer);

/// <summary>Builds share images' contents from the saved histories. Drawing them is the app's job.</summary>
public static class ShareCardBuilder
{
    private const int VisibleUidStart = 3;
    private const int VisibleUidEnd = 2;

    /// <param name="footer">The line in the corner, such as the app's name, version and the date.</param>
    /// <param name="uid">Shown masked when given.</param>
    /// <param name="target">What the single-pool template shows. Defaults to the first pool with records.</param>
    public static ShareCard Build(
        GameDefinition game,
        IReadOnlyList<PoolHistory> histories,
        string footer,
        Func<PullRow, string>? nameOf = null,
        IReadOnlyCollection<string>? unsetEvents = null,
        string? uid = null,
        Func<string, string?>? eventName = null,
        ShareTarget? target = null,
        bool countLowerBounds = true)
    {
        var all = game.Pools
            .Select(pool => Pool(game, pool, histories.FirstOrDefault(history => history.Pool.Id == pool.Id), nameOf, unsetEvents, countLowerBounds))
            .ToList();
        var data = all.Where(pool => pool.Data is not null && game.Pool(pool.Share.Id).PullLimit is null).Select(pool => pool.Data!).ToList();
        // A pool the game closes after a few pulls has no luck to share, so it is left off the whole-account images.
        var shown = all.Where(pool => pool.Share.TotalPulls > 0 && game.Pool(pool.Share.Id).PullLimit is null).Select(pool => pool.Share).ToList();
        if (shown.Count == 0)
        {
            shown = all.Select(pool => pool.Share).ToList();
        }
        return new ShareCard(
            data.Select(item => item.FirstDate).Where(date => date is not null).Order(StringComparer.Ordinal).FirstOrDefault(),
            data.Select(item => item.LastDate).Where(date => date is not null).Order(StringComparer.Ordinal).LastOrDefault(),
            data.Sum(item => item.TotalPulls),
            data.Sum(item => item.TopRankCount),
            data.Sum(item => item.LimitedCount),
            ToShare(LuckModel.Combine(data.Select(item => item.Luck))),
            shown,
            Selected(game, all.Select(pool => pool.Share).ToList(), shown, histories, nameOf, eventName, unsetEvents, target, countLowerBounds),
            Enum.GetValues<LuckTier>().Select(LuckModel.LabelOf).ToList(),
            MaskUid(uid),
            footer);
    }

    /// <summary>A file name part for a target. Event IDs come from the game, so only plain characters are kept.</summary>
    public static string FileLabel(ShareTarget target) => string.Concat(
        (target.EventId is { } id ? $"{target.PoolId}_{id}" : target.PoolId).Select(letter => char.IsLetterOrDigit(letter) || letter is '_' or '-' ? letter : '_'));

    /// <summary>Hides the middle of an account ID. Too short an ID to mask is not shown at all.</summary>
    public static string? MaskUid(string? uid) =>
        uid is null || uid.Length <= VisibleUidStart + VisibleUidEnd
            ? null
            : uid[..VisibleUidStart] + new string('*', uid.Length - VisibleUidStart - VisibleUidEnd) + uid[^VisibleUidEnd..];

    private static SharePool Selected(
        GameDefinition game,
        IReadOnlyList<SharePool> all,
        IReadOnlyList<SharePool> shown,
        IReadOnlyList<PoolHistory> histories,
        Func<PullRow, string>? nameOf,
        Func<string, string?>? eventName,
        IReadOnlyCollection<string>? unsetEvents,
        ShareTarget? target,
        bool countLowerBounds)
    {
        var whole = all.FirstOrDefault(pool => pool.Id == target?.PoolId) ?? shown[0];
        if (target?.EventId is not { } id || histories.FirstOrDefault(history => history.Pool.Id == target.PoolId) is not { } history
            || PoolAnalyzer.Events(game, history, nameOf, eventName).FirstOrDefault(group => group.Id == id) is not { } group)
        {
            return whole;
        }

        // Pity carries across events, so an event has no meter of its own to show.
        var data = PoolAnalyzer.Analyze(game, history, nameOf, id, unsetEvents, countLowerBounds);
        var rewards = Rewards(history.Pool, data);
        var costs = Costs(rewards);
        return whole with
        {
            Label = group.Name,
            Context = whole.Label,
            TotalPulls = data.TotalPulls,
            TopCount = data.TopRankCount,
            LimitedCount = data.LimitedCount,
            Average = Average(rewards, countLowerBounds),
            Shortest = costs.Count == 0 ? null : costs.Min(),
            Longest = costs.Count == 0 ? null : costs.Max(),
            FirstDate = data.FirstDate,
            LastDate = data.LastDate,
            Luck = ToShare(data.Luck),
            LuckNote = LuckNote(data),
            Pity = null,
            LimitedPity = null,
            Rewards = rewards,
            CarriedPulls = data.CarriedPulls,
            EndedPulls = data.EndedPulls,
        };
    }

    /// <summary>A pool judged on its limited reward counts each one back to the previous limited one, past ordinary top-rank rewards.</summary>
    private static List<ShareReward> Rewards(PoolDefinition pool, PoolAnalysis data) =>
        TargetsLimited(pool)
            ? data.TopRankPulls.Where(pull => pull.IsLimited)
                .Select(pull => new ShareReward(pull.Name, pull.LimitedSpent ?? pull.PullsSpent, pull.IsLimitedLowerBound, true)).ToList()
            : data.TopRankPulls.Select(pull => new ShareReward(pull.Name, pull.PullsSpent, pull.IsLowerBound, pull.IsLimited)).ToList();

    private static bool TargetsLimited(PoolDefinition pool) => pool.Pity?.LimitedAt is not null;

    private static List<int> Costs(List<ShareReward> rewards) =>
        rewards.Where(reward => !reward.AtLeast).Select(reward => reward.Pulls).ToList();

    /// <summary>Pulls per reward, with or without the oldest one counted at the pulls it took at least.</summary>
    private static double? Average(List<ShareReward> rewards, bool countLowerBounds)
    {
        var counted = countLowerBounds ? rewards : rewards.Where(reward => !reward.AtLeast).ToList();
        return counted.Count == 0 ? null : counted.Average(reward => reward.Pulls);
    }

    private static (SharePool Share, PoolAnalysis? Data) Pool(GameDefinition game, PoolDefinition pool, PoolHistory? history, Func<PullRow, string>? nameOf, IReadOnlyCollection<string>? unsetEvents, bool countLowerBounds)
    {
        var text = UiText.Current;
        var label = text[pool.LabelKey];
        var topLabel = game.TopRank ?? "S";
        var targetLabel = TargetsLimited(pool) ? text["card.limited"] : topLabel;
        // Pools that run events are where limited rewards appear; the others have none to count.
        var hasLimited = pool.HasEvents;
        var scale = pool.Pity is { } rule ? rule.LimitedAt ?? rule.TopRankAt : 90;
        if (history is null || history.Rows.Count == 0)
        {
            return (new SharePool(pool.Id, label, topLabel, 0, 0, hasLimited ? 0 : null, null, null, null, null, null, null, text["common.noRecords"],
                null, null, [], scale, pool.Pity?.RisesFrom, TargetsLimited(pool), targetLabel), null);
        }

        var data = PoolAnalyzer.Analyze(game, history, nameOf, unsetEvents: unsetEvents, countLowerBounds: countLowerBounds);
        var rewards = Rewards(pool, data);
        var costs = Costs(rewards);
        if (pool.Pity is null && rewards.Count > 0)
        {
            scale = Math.Max(1, rewards.Max(reward => reward.Pulls));
        }
        var share = new SharePool(
            pool.Id, label, topLabel, data.TotalPulls, data.TopRankCount, hasLimited ? data.LimitedCount : null,
            Average(rewards, countLowerBounds), costs.Count == 0 ? null : costs.Min(), costs.Count == 0 ? null : costs.Max(), data.FirstDate, data.LastDate,
            ToShare(data.Luck), LuckNote(data), data.TopRankPity, data.LimitedPity, rewards, scale, pool.Pity?.RisesFrom, TargetsLimited(pool), targetLabel);
        return (share, data);
    }

    private static string? LuckNote(PoolAnalysis data) =>
        data.Luck is not null ? null : data.TotalPulls == 0 ? UiText.Current["common.noRecords"] : UiText.Current["common.undetermined"];

    private static ShareLuck? ToShare(LuckScore? score) => score is null ? null : new ShareLuck(
        (int)score.Tier, score.Label, score.Sigma, score.Hits, score.Pulls, score.Expected, score.StandardDeviation, score.TopText);
}
