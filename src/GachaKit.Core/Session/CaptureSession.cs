using GachaKit.Screen;
using GachaKit.Model;

namespace GachaKit.Session;

/// <summary>
/// Pairs the game's history requests with their responses and collects the pages. Knows nothing about any
/// game's bytes: the <see cref="IGameProtocol"/> recognizes requests and decodes responses.
/// </summary>
public sealed class CaptureSession(string localIp, GameDefinition game)
{
    private sealed record Pending(PageRequest Request, string SrcIp, string DstIp, int SrcPort, int DstPort);

    private readonly List<Pending> _pending = [];
    private readonly List<CapturedPage> _pages = [];
    private readonly List<PoolHistory> _superseded = [];
    private readonly Dictionary<string, int> _replies = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _uidCandidates = [];
    private readonly Dictionary<string, Timeline> _timelines = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private string? _lastRequested;

    public string LocalIp { get; } = localIp;
    public GameDefinition Game { get; } = game;
    public long PacketCount { get; private set; }
    public long InboundCount { get; private set; }
    public long OutboundCount { get; private set; }
    public string? UserUid { get; private set; }
    public string? ServerId { get; private set; }

    /// <summary>Optional record of history traffic, for working out a decoder against real bytes.</summary>
    public PacketLog? Log { get; set; }

    /// <summary>The pool the game asked for most recently, which is the one on its screen.</summary>
    public string? LastRequested
    {
        get { lock (_gate) { return _lastRequested; } }
    }

    /// <summary>How many replies have arrived for this pool, including repeats of pages already seen.</summary>
    public int RepliesSeen(string poolId)
    {
        lock (_gate)
        {
            return _replies.GetValueOrDefault(poolId);
        }
    }

    /// <summary>Returns the pages this packet completed.</summary>
    public IReadOnlyList<CapturedPage> Process(IpPacket packet)
    {
        lock (_gate)
        {
            PacketCount++;
            var outbound = packet.SrcIp == LocalIp;
            if (packet.DstIp == LocalIp)
            {
                InboundCount++;
            }
            else if (outbound)
            {
                OutboundCount++;
            }
            var protocol = Game.Protocol;
            foreach (var candidate in protocol.UserIdCandidates(packet))
            {
                _uidCandidates[candidate] = _uidCandidates.GetValueOrDefault(candidate) + 1;
                UserUid = _uidCandidates.MaxBy(entry => entry.Value).Key;
            }
            if (!outbound && protocol.ServerId(packet) is { } server)
            {
                ServerId ??= server;
            }
            if (outbound && protocol.ParseRequest(packet) is { } request)
            {
                Queue(packet, request);
                return [];
            }
            if (outbound)
            {
                Log?.Outbound(packet);
                return [];
            }
            var captured = MatchResponse(packet);
            if (Log is { } log && log.FollowsRequest(packet))
            {
                log.Inbound(packet, captured);
            }
            return captured;
        }
    }

    /// <summary>
    /// Adds a page read off the screen. Such pages are joined by pull time (<see cref="Timeline"/>), so the page
    /// number only orders whole pages within one minute, and a page read twice adds nothing.
    /// </summary>
    /// <param name="page">The page number, as the screen shows it or the pager counted it; 1 is the newest page of the history.</param>
    /// <param name="isLast">Whether the screen shows this is the last page. Unknown, only a short page is taken for the last.</param>
    public void AddScreenPage(string poolId, int page, IReadOnlyList<PullRow> rows, string? userId = null, bool? isLast = null)
    {
        lock (_gate)
        {
            var pool = Game.Pool(poolId);
            if (userId is { Length: > 0 })
            {
                _uidCandidates[userId] = _uidCandidates.GetValueOrDefault(userId) + 1;
                UserUid = _uidCandidates.MaxBy(entry => entry.Value).Key;
            }
            if (!_timelines.TryGetValue(pool.Id, out var timeline))
            {
                timeline = new Timeline(Math.Max(1, Game.Protocol.RowsPerPage));
                _timelines[pool.Id] = timeline;
            }
            var pageRows = rows.Select(row => row.Clone()).ToList();
            pageRows.ForEach(row => row.PoolId = pool.Id);
            // A short page is the last of the history: the game fills every page but the last.
            timeline.Add(pageRows, page, isFirst: page == 1, isLast: isLast ?? pageRows.Count < Math.Max(1, Game.Protocol.RowsPerPage));
            _replies[pool.Id] = _replies.GetValueOrDefault(pool.Id) + 1;
            _lastRequested = pool.Id;
        }
    }

    /// <summary>Screen rows of a pool held back until the page after them is read, for pools known by context.</summary>
    public int PendingScreenRows(string poolId)
    {
        lock (_gate)
        {
            return _timelines.TryGetValue(poolId, out var timeline) && Game.FindPool(poolId) is { Ordinals: OrdinalScope.Context } ? timeline.PendingCount : 0;
        }
    }

    /// <summary>
    /// A timeline as the pages the assembler expects: full pages from 1, or from 2 when the history's first page
    /// was never read, which marks the capture partial so it is not merged.
    /// </summary>
    private IEnumerable<CapturedPage> TimelinePages(string poolId, Timeline timeline)
    {
        var perPage = Math.Max(1, Game.Protocol.RowsPerPage);
        // Everything read is kept, even a minute whose older rows lie on a page not read yet: saving merges such a
        // minute by its row count, so reading the rest later replaces it rather than adding to it.
        var rows = timeline.Rows;
        var first = timeline.HasTop ? 1 : 2;
        for (var start = 0; start < rows.Count; start += perPage)
        {
            var pageRows = rows.Skip(start).Take(perPage).Select(row => row.Clone()).ToList();
            var content = string.Join('\n', pageRows.Select(row => $"{row.TimestampKey}|{row.RewardId}|{row.Quantity}"));
            yield return new CapturedPage(poolId, first + (start / perPage), pageRows, null, content);
        }
    }

    public IReadOnlyList<string> PoolsSeen()
    {
        lock (_gate)
        {
            return _pages.Select(page => page.PoolId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public int PageCount(string poolId)
    {
        lock (_gate)
        {
            return OfPool(poolId).Select(page => (page.SubPool, page.Page)).Distinct().Count();
        }
    }

    public IReadOnlyList<int> MissingPages(string poolId)
    {
        lock (_gate)
        {
            return OfPool(poolId).GroupBy(page => page.SubPool).SelectMany(group =>
            {
                var pages = group.Select(page => page.Page).ToHashSet();
                return Enumerable.Range(1, pages.Max()).Where(page => !pages.Contains(page));
            }).Distinct().Order().ToList();
        }
    }

    public IReadOnlyList<PoolHistory> BuildHistories()
    {
        lock (_gate)
        {
            return _pages.Select(page => page.PoolId).Concat(_timelines.Keys).Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(id => HistoryAssembler.Build(Game, Game.Pool(id), OfPool(id).ToList()))
                .ToList();
        }
    }

    /// <summary>Hands over scans the history has since moved past, oldest first. Merge these before <see cref="BuildHistories"/>.</summary>
    public IReadOnlyList<PoolHistory> TakeSuperseded()
    {
        lock (_gate)
        {
            var taken = _superseded.ToList();
            _superseded.Clear();
            return taken;
        }
    }

    private IEnumerable<CapturedPage> OfPool(string poolId) =>
        _timelines.TryGetValue(poolId, out var timeline)
            ? TimelinePages(Game.Pool(poolId).Id, timeline)
            : _pages.Where(page => page.PoolId.Equals(poolId, StringComparison.OrdinalIgnoreCase));

    private void Queue(IpPacket packet, PageRequest request)
    {
        if (Game.FindPool(request.PoolId) is null)
        {
            return;
        }
        var pending = new Pending(request, packet.SrcIp, packet.DstIp, packet.SrcPort, packet.DstPort);
        // Games often pipeline page requests. Only a repeat of the same page, or a fresh
        // scan from page 1, replaces what is already waiting on this stream.
        _pending.RemoveAll(waiting =>
            SamePool(waiting.Request, request)
            && waiting.SrcIp == pending.SrcIp && waiting.DstIp == pending.DstIp
            && waiting.SrcPort == pending.SrcPort && waiting.DstPort == pending.DstPort
            && (request.Page == 1 || waiting.Request.Page == request.Page));
        _pending.Add(pending);
        _lastRequested = request.PoolId;
        Log?.Request(packet, request);
    }

    private static bool SamePool(PageRequest a, PageRequest b) =>
        a.PoolId.Equals(b.PoolId, StringComparison.OrdinalIgnoreCase) && string.Equals(a.SubPool, b.SubPool, StringComparison.OrdinalIgnoreCase);

    private List<CapturedPage> MatchResponse(IpPacket packet)
    {
        if (packet.DstIp != LocalIp)
        {
            return [];
        }
        var connection = _pending.Where(pending =>
            packet.SrcIp == pending.DstIp && packet.DstIp == pending.SrcIp
            && packet.SrcPort == pending.DstPort && packet.DstPort == pending.SrcPort).ToList();
        if (connection.Count == 0)
        {
            return [];
        }
        var decoded = Game.Protocol.DecodeResponse(packet, connection.Select(pending => pending.Request).ToList());
        if (decoded is null || decoded.Rows.Count == 0)
        {
            return [];
        }
        var candidates = connection.Where(pending => decoded.PoolIds.Contains(pending.Request.PoolId, StringComparer.OrdinalIgnoreCase)).ToList();
        if (decoded.SubPool is { } named && candidates.Where(pending => string.Equals(pending.Request.SubPool, named, StringComparison.OrdinalIgnoreCase)).ToList() is { Count: > 0 } exact)
        {
            candidates = exact;
        }
        if (decoded.Page is { } page)
        {
            // Pages the response skips past were lost, so their requests stop waiting.
            var answered = candidates.FindIndex(pending => pending.Request.Page == page);
            if (answered < 0)
            {
                return [];
            }
            candidates.Take(answered).ToList().ForEach(lost => _pending.Remove(lost));
            candidates = candidates.Skip(answered).ToList();
        }
        if (candidates.Count == 0)
        {
            return [];
        }

        // One response can hold several consecutive pages, answering that many pipelined requests.
        var perPage = Math.Max(1, Game.Protocol.RowsPerPage);
        var rows = decoded.Rows;
        var selected = rows.Count < perPage
            ? [candidates[^1]]
            : candidates.Take(Math.Max(1, (rows.Count + perPage - 1) / perPage)).ToList();
        var captured = new List<CapturedPage>();
        for (var slice = 0; slice < selected.Count; slice++)
        {
            _pending.Remove(selected[slice]);
            var start = slice * perPage;
            var count = Math.Min(perPage, rows.Count - start);
            if (count <= 0)
            {
                break;
            }
            var request = selected[slice].Request;
            var pool = Game.Pool(request.PoolId);
            var subPool = pool.SubPools ? decoded.SubPool ?? request.SubPool : null;
            var pageRows = rows.Skip(start).Take(count).Select(row => row.Clone()).ToList();
            var content = string.Join('\n', pageRows.Select(row => $"{row.TimestampKey}|{row.RewardId}|{row.Quantity}"));
            captured.Add(new CapturedPage(pool.Id, request.Page, pageRows, subPool, content));
        }
        RetireMovedPages(captured);
        _pages.AddRange(captured);
        if (captured.Count > 0)
        {
            _replies[captured[0].PoolId] = _replies.GetValueOrDefault(captured[0].PoolId) + 1;
        }
        return captured;
    }

    /// <summary>
    /// New pulls push every row to a later page, so once a page changes, the pages seen before it no longer line
    /// up with it. Joining them would skip rows and shift the ordinals UIDs rely on. A page that repeats unchanged
    /// is kept, because a second pass is how a missed page gets filled in.
    /// </summary>
    private void RetireMovedPages(List<CapturedPage> captured)
    {
        static bool SamePool(CapturedPage a, CapturedPage b) =>
            a.PoolId.Equals(b.PoolId, StringComparison.OrdinalIgnoreCase) && string.Equals(a.SubPool, b.SubPool, StringComparison.OrdinalIgnoreCase);

        var moved = captured.Where(page => _pages.Any(seen => SamePool(seen, page) && seen.Page == page.Page && seen.Content != page.Content)).ToList();
        foreach (var page in moved)
        {
            var earlier = _pages.Where(seen => SamePool(seen, page)).ToList();
            if (earlier.Count > 0)
            {
                _superseded.Add(HistoryAssembler.Build(Game, Game.Pool(page.PoolId), earlier));
                _pages.RemoveAll(seen => SamePool(seen, page));
            }
        }
    }
}
