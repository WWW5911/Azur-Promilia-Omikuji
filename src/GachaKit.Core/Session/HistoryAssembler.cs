using System.Security.Cryptography;
using System.Text;
using GachaKit.Localization;
using GachaKit.Model;

namespace GachaKit.Session;

/// <summary>Turns captured pages into ordered rows with stable UIDs.</summary>
public static class HistoryAssembler
{
    public const string UnverifiedCode = "UNVERIFIED_DECODE";
    public const string PageGapCode = "PAGE_GAP_DETECTED";
    public const string NoFirstPageCode = "DID_NOT_START_AT_PAGE_1";

    /// <summary>A capture that missed page 1 cannot be numbered reliably, so it is not merged into saved history.</summary>
    public static bool IsPartial(PoolHistory history) => history.Warnings.Any(warning => warning.Code == NoFirstPageCode);

    public static PoolHistory Build(GameDefinition game, PoolDefinition pool, IReadOnlyList<CapturedPage> pages)
    {
        var run = new List<CapturedPage>();
        var warnings = new List<CaptureWarning>();
        // Each sub-pool numbers its own pages from 1.
        foreach (var group in pages.GroupBy(page => page.SubPool ?? "", StringComparer.OrdinalIgnoreCase))
        {
            var (groupRun, groupWarnings) = SelectRun(group.ToList());
            run.AddRange(groupRun);
            warnings.AddRange(groupWarnings);
        }
        var rows = new List<PullRow>();
        foreach (var page in run)
        {
            foreach (var row in page.Rows)
            {
                var copy = row.Clone();
                copy.Page = page.Page;
                copy.PoolId = pool.Id;
                copy.SubPool ??= page.SubPool;
                rows.Add(copy);
            }
        }
        if (rows.Any(row => row.Unverified))
        {
            warnings.Add(new CaptureWarning(UnverifiedCode, UiText.Current["warning.unverified"]));
        }
        game.Protocol.Reconcile(pool, rows);
        AssignUids(game, pool, rows);
        return new PoolHistory(pool, rows, warnings, run.Select(page => page.Page).ToList());
    }

    /// <summary>
    /// A UID depends only on the game, the pool, the raw timestamp and the row's place among rows with that
    /// timestamp, so the same pull gets the same UID in every capture.
    /// </summary>
    public static string MakeUid(string gameId, string poolId, string? subPool, string timestampKey, int ordinal)
    {
        var source = string.Join('|', gameId, poolId, subPool ?? "", timestampKey, ordinal);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source)))[..32];
    }

    public static void AssignUids(GameDefinition game, PoolDefinition pool, List<PullRow> rows)
    {
        var seen = new Dictionary<(string?, string), int>();
        (string?, string)? previous = null;
        foreach (var row in rows)
        {
            var key = (row.SubPool?.ToLowerInvariant(), row.TimestampKey);
            if (pool.Ordinals == OrdinalScope.AdjacentOnly && key != previous)
            {
                seen.Remove(key);
            }
            var ordinal = seen.GetValueOrDefault(key);
            seen[key] = ordinal + 1;
            row.Ordinal = ordinal;
            row.Uid = MakeUid(game.Id, pool.Id, row.SubPool, row.TimestampKey, ordinal);
            previous = key;
        }
    }

    /// <summary>
    /// Keeps the pages that run unbroken from page 1. Without page 1, keeps the longest unbroken run and warns,
    /// because rows numbered from the middle of a history cannot be trusted to line up with saved ones.
    /// </summary>
    internal static (List<CapturedPage> Run, List<CaptureWarning> Warnings) SelectRun(IReadOnlyList<CapturedPage> pages)
    {
        var warnings = new List<CaptureWarning>();
        if (pages.Count == 0)
        {
            return ([], warnings);
        }
        var byPage = new Dictionary<int, CapturedPage>();
        foreach (var page in pages)
        {
            byPage[page.Page] = page;
        }
        if (byPage.ContainsKey(1))
        {
            var selected = new List<CapturedPage>();
            for (var number = 1; byPage.TryGetValue(number, out var page); number++)
            {
                selected.Add(page);
            }
            if (selected.Count < byPage.Count)
            {
                var kept = selected.Select(page => page.Page).ToHashSet();
                var ignored = byPage.Keys.Where(page => !kept.Contains(page)).Order().ToList();
                warnings.Add(new CaptureWarning(PageGapCode, UiText.Current["warning.pageGap", selected[^1].Page, string.Join(", ", ignored)], ignored));
            }
            return (selected, warnings);
        }

        warnings.Add(new CaptureWarning(NoFirstPageCode, UiText.Current["warning.noFirstPage"]));
        var best = new List<CapturedPage>();
        var current = new List<CapturedPage>();
        foreach (var page in byPage.Values.OrderBy(page => page.Page))
        {
            if (current.Count > 0 && page.Page != current[^1].Page + 1)
            {
                current = [];
            }
            current.Add(page);
            if (current.Count > best.Count)
            {
                best = current;
            }
        }
        return (best, warnings);
    }
}
