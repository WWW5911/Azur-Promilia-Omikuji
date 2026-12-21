using GachaKit.Model;

namespace GachaKit.Screen;

/// <summary>
/// One pool's history stitched together from pages read off the screen, by pull time rather than by page
/// number. Rows of different minutes fall into place by time alone, so a misnumbered or repeated page cannot
/// shift or duplicate them. Only a minute's group that page boundaries cut needs joining, and each piece's
/// place in it is known from where it sat on its page, so no guessing from reward names is needed, which
/// matters because a ten-pull often repeats a reward.
/// </summary>
/// <remarks>
/// Rows are newest first, as the game lists them. A minute that starts at the bottom of one page and ends at the
/// top of a later one has a head (its newest rows, closing a page), a tail (its oldest rows, opening a page)
/// and, when it fills whole pages in between, middles ordered by page number. A minute read whole on one page
/// replaces any pieces. Reading a head, tail or whole minute again replaces it; a middle read again is kept
/// under the page number it was first read under.
/// </remarks>
public sealed class Timeline
{
    private sealed class Group(string time)
    {
        public string Time { get; } = time;
        public List<PullRow>? Whole { get; set; }
        public List<PullRow>? Head { get; set; }
        public List<PullRow>? Tail { get; set; }
        public SortedDictionary<int, List<PullRow>> Middles { get; } = [];

        public IEnumerable<PullRow> Rows => Whole ?? [.. Head ?? [], .. Middles.Values.SelectMany(rows => rows), .. Tail ?? []];

        /// <summary>Its oldest rows have been read: they were read whole, or a page went on past it to older rows.</summary>
        public bool Closed => Whole is not null || Tail is not null;
    }

    private readonly List<Group> _groups = [];

    /// <summary>Whether the newest page of the history has been read, so the timeline starts where the history does.</summary>
    public bool HasTop { get; private set; }

    /// <summary>The rows, newest first.</summary>
    public IReadOnlyList<PullRow> Rows => _groups.SelectMany(group => group.Rows).ToList();

    /// <summary>
    /// The rows whose context is fully known: all but the oldest minute when its older rows may lie on a page not
    /// read yet. Such a minute is left for a later reading, since its rows would be known by a context cut short.
    /// </summary>
    public IReadOnlyList<PullRow> SettledRows =>
        (_groups.Count > 0 && !_groups[^1].Closed ? _groups.Take(_groups.Count - 1) : _groups).SelectMany(group => group.Rows).ToList();

    /// <summary>
    /// Consecutive rows that must match, rewards in order, for a piece to count as rows already read: a whole
    /// page. Shorter runs repeat by chance, as common rewards do within a ten-pull, so a short piece is placed by
    /// where it sat on its page instead.
    /// </summary>
    public int MatchLength { get; }

    /// <param name="matchLength">Usually the rows on a full page.</param>
    public Timeline(int matchLength = 5)
    {
        MatchLength = Math.Max(1, matchLength);
    }

    /// <summary>Rows read but held back with the oldest minute, which may go on to a page not read yet.</summary>
    public int PendingCount => _groups.Count > 0 && !_groups[^1].Closed ? _groups[^1].Rows.Count() : 0;

    /// <summary>Adds a page of rows, newest first.</summary>
    /// <param name="page">The page number as best known, used only to order whole pages within one minute.</param>
    /// <param name="isFirst">The page is the newest of the history, so its first minute starts on it.</param>
    /// <param name="isLast">The page is the oldest of the history, so its last minute ends on it.</param>
    public void Add(IReadOnlyList<PullRow> rows, int page, bool isFirst, bool isLast)
    {
        if (rows.Count == 0)
        {
            return;
        }
        HasTop |= isFirst;
        var parts = new List<List<PullRow>>();
        foreach (var row in rows)
        {
            if (parts.Count > 0 && parts[^1][0].TimestampKey == row.TimestampKey)
            {
                parts[^1].Add(row.Clone());
            }
            else
            {
                parts.Add([row.Clone()]);
            }
        }
        for (var i = 0; i < parts.Count; i++)
        {
            // Only a page's first minute may have begun on a newer page, and only its last may go on to an older one.
            var continuesAbove = i == 0 && !isFirst;
            var continuesBelow = i == parts.Count - 1 && !isLast;
            Place(parts[i], page, continuesAbove, continuesBelow);
        }
    }

    private void Place(List<PullRow> part, int page, bool continuesAbove, bool continuesBelow)
    {
        var time = part[0].TimestampKey;
        var group = _groups.FirstOrDefault(group => group.Time == time);
        if (group is null)
        {
            group = new Group(time);
            // Times sort as text, "yyyy-MM-dd HH:mm" or any other fixed-width form; the newest come first.
            var at = _groups.FindIndex(other => string.CompareOrdinal(other.Time, time) < 0);
            _groups.Insert(at < 0 ? _groups.Count : at, group);
        }
        // Rows already read, recognised by a run of rewards in order rather than by where the page said they were.
        if (part.Count >= MatchLength && Contains(group.Rows.ToList(), part))
        {
            return;
        }
        switch (continuesAbove, continuesBelow)
        {
            case (false, false):
                group.Whole = part;
                break;
            case (false, true):
                group.Head = part;
                break;
            case (true, false):
                group.Tail = part;
                break;
            default:
                // A page wholly inside the minute. The same rows under another page number are that page read again
                // and misnumbered; the number it was first read under is the one more likely right.
                if (!group.Middles.Any(entry => entry.Key != page && SameRows(entry.Value, part)))
                {
                    group.Middles[page] = part;
                }
                break;
        }
    }

    private static bool Contains(List<PullRow> whole, List<PullRow> part)
    {
        for (var start = 0; start + part.Count <= whole.Count; start++)
        {
            if (SameRows(whole.GetRange(start, part.Count), part))
            {
                return true;
            }
        }
        return false;
    }

    private static bool SameRows(List<PullRow> a, List<PullRow> b) =>
        a.Count == b.Count && a.Zip(b).All(pair =>
            pair.First.RewardId == pair.Second.RewardId && string.Equals(pair.First.Rank, pair.Second.Rank, StringComparison.OrdinalIgnoreCase));
}
