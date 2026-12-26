using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using GachaKit.Localization;
using GachaKit.Model;
using GachaKit.Rewards;

namespace GachaKit.Storage;

/// <param name="HeldBack">Rows left out because nothing confirmed them and saved rows already cover their time.</param>
/// <param name="ChangedSeconds">Times whose saved content new data changed. The old rows are kept in the changes folder.</param>
public sealed record MergeNotes(int HeldBack, int ChangedSeconds);

/// <summary>
/// The cumulative per-account history in the data folder. Games usually only show recent pulls, so rows
/// merge by their stable UID and older pulls are never lost. Every file is backed up before this session
/// first changes it, and every saved row that new data replaces is kept in the changes folder.
/// </summary>
public sealed class HistoryLibrary(string folder, GameDefinition game)
{
    public const int BackupsPerFile = 10;
    private const string PartialMarker = "_partial_";
    private const string SettingsFile = "settings.json";

    private sealed class Account(string uid)
    {
        public string Uid { get; } = uid;
        public string? ServerId { get; set; }
        public string Source { get; set; } = "live_capture";
        public Dictionary<string, List<PullRow>> Rows { get; } = new(StringComparer.OrdinalIgnoreCase);
        public DateTime LastChanged { get; set; }
    }

    private readonly Dictionary<string, Account> _accounts = [];
    private readonly Dictionary<string, string> _writtenText = [];
    private readonly HashSet<string> _unreadable = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<(string Uid, string PoolId)> _dirty = [];
    private readonly HashSet<string> _backedUp = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string File, string Line)> _changes = [];
    private int _heldBack;
    private int _changedSeconds;

    public string Folder { get; } = folder;
    public GameDefinition Game { get; } = game;
    public string BackupFolder => Path.Combine(Folder, "backups");

    /// <summary>Every saved row that new data changed, kept for good so a mistake can be found and undone later.</summary>
    public string ChangesFolder => Path.Combine(Folder, "changes");

    public IReadOnlyList<string> Accounts =>
        _accounts.Values.OrderByDescending(account => account.LastChanged).Select(account => account.Uid).ToList();

    /// <summary>What the merges since the last call held back or changed.</summary>
    public MergeNotes TakeNotes()
    {
        var notes = new MergeNotes(_heldBack, _changedSeconds);
        (_heldBack, _changedSeconds) = (0, 0);
        return notes;
    }

    /// <summary>Reads saved files. Returns one message per file that could not be read.</summary>
    public IReadOnlyList<string> Load(RewardCatalog catalog)
    {
        var issues = new List<string>();
        Directory.CreateDirectory(Folder);
        foreach (var path in Directory.EnumerateFiles(Folder, "*.json").Where(path => !Path.GetFileName(path).Contains(PartialMarker) && Path.GetFileName(path) != SettingsFile))
        {
            try
            {
                var saved = HistoryFile.Read(File.ReadAllText(path));
                if (!saved.GameId.Equals(Game.Id, StringComparison.OrdinalIgnoreCase) || Game.FindPool(saved.PoolId) is not { } pool)
                {
                    continue;
                }
                Merge(saved.Account.Uid, pool.Id, saved.Rows, saved.Account.ServerId, saved.Account.Source, catalog, markDirty: false);
                var account = Find(saved.Account.Uid);
                account.LastChanged = Later(account.LastChanged, File.GetLastWriteTimeUtc(path));
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or FormatException or InvalidOperationException)
            {
                _unreadable.Add(path);
                issues.Add(UiText.Current["error.unreadable", Path.GetFileName(path), exception.Message]);
            }
        }
        return issues;
    }

    public void Merge(string? uid, string poolId, IReadOnlyList<PullRow> rows, string? serverId, string? source, RewardCatalog catalog, bool markDirty = true)
    {
        var account = Find(uid);
        Remember(account, serverId, source);
        var existing = account.Rows.GetValueOrDefault(poolId) ?? [];
        var saved = existing.Select(row => row.Timestamp).ToHashSet(StringComparer.Ordinal);
        var accepted = rows.Where(row => !row.Unverified || !saved.Contains(row.Timestamp)).Select(row => row.Clone()).ToList();
        // Only these are held back. A shorter reading of a saved group, left out below, is the same pulls seen in part.
        var heldBack = rows.Count - accepted.Count;
        var existingPerSecond = existing.GroupBy(row => row.Timestamp).ToDictionary(group => group.Key, group => group.Count());
        if (Game.FindPool(poolId) is { Ordinals: OrdinalScope.Context })
        {
            // Rows known by their neighbours change UIDs with the group they sit in, so a group read only in part
            // would sit beside the saved whole as rows of its own. A shorter reading of a saved group adds nothing.
            var arriving = accepted.GroupBy(row => row.Timestamp).ToDictionary(group => group.Key, group => group.Count());
            accepted = accepted.Where(row => arriving[row.Timestamp] >= existingPerSecond.GetValueOrDefault(row.Timestamp)).ToList();
        }
        KeepKnownEvents(accepted, existing);
        var incoming = accepted.Select(row => row.Uid).ToHashSet();
        var incomingPerSecond = accepted.GroupBy(row => row.Timestamp).ToDictionary(group => group.Key, group => group.Count());
        // Regrouping a batch split across pages changes its UIDs, so rows from a second the
        // new data fully covers are replaced. Fewer new rows may be a cut-off scan, so those stay.
        bool IsReplaced(PullRow row) =>
            incoming.Contains(row.Uid)
            || (row.Timestamp.Length > 0 && incomingPerSecond.GetValueOrDefault(row.Timestamp) >= existingPerSecond[row.Timestamp]);
        var replaced = existing.Where(IsReplaced).ToList();
        // New rows come first so a stable sort keeps the decoder's order within the same second.
        account.Rows[poolId] = accepted.Concat(existing.Where(row => !IsReplaced(row)))
            .OrderByDescending(row => row.Timestamp, StringComparer.Ordinal)
            .ToList();
        foreach (var row in account.Rows[poolId])
        {
            catalog.Apply(row);
        }
        if (markDirty)
        {
            _heldBack += heldBack;
            RecordChanges(account, poolId, replaced);
            account.LastChanged = DateTime.UtcNow;
            _dirty.Add((account.Uid, poolId));
        }
    }

    /// <summary>
    /// Adds rows from elsewhere, such as another tool's export, only at times saved history has none, so what
    /// was captured stays as it was.
    /// </summary>
    public (int Added, int Skipped) Fill(string? uid, string poolId, IReadOnlyList<PullRow> rows, RewardCatalog catalog)
    {
        var account = Find(uid);
        var existing = account.Rows.GetValueOrDefault(poolId) ?? [];
        var known = existing.Select(row => row.Timestamp).ToHashSet(StringComparer.Ordinal);
        var added = rows.Where(row => !known.Contains(row.Timestamp)).Select(row => row.Clone()).ToList();
        if (added.Count == 0)
        {
            return (0, rows.Count);
        }
        account.Rows[poolId] = existing.Concat(added).OrderByDescending(row => row.Timestamp, StringComparer.Ordinal).ToList();
        added.ForEach(catalog.Apply);
        account.LastChanged = DateTime.UtcNow;
        _dirty.Add((account.Uid, poolId));
        return (added.Count, rows.Count - added.Count);
    }

    /// <summary>Re-resolves every saved row, so a mapping fix also corrects history already on disk.</summary>
    public void ApplyCatalog(RewardCatalog catalog)
    {
        foreach (var account in _accounts.Values)
        {
            foreach (var (poolId, rows) in account.Rows)
            {
                rows.ForEach(catalog.Apply);
                _dirty.Add((account.Uid, poolId));
            }
        }
    }

    public void SetServer(string? uid, string? serverId)
    {
        var account = Find(uid);
        if (account.ServerId == serverId)
        {
            return;
        }
        account.ServerId = serverId;
        foreach (var poolId in account.Rows.Keys)
        {
            _dirty.Add((account.Uid, poolId));
        }
    }

    public string? ServerOf(string? uid) => _accounts.GetValueOrDefault(Key(uid))?.ServerId;

    /// <summary>The account's pools in the game's order.</summary>
    public IReadOnlyList<PoolHistory> Histories(string? uid)
    {
        var account = _accounts.GetValueOrDefault(Key(uid));
        return account is null
            ? []
            : Game.Pools.Where(pool => account.Rows.ContainsKey(pool.Id))
                .Select(pool => new PoolHistory(pool, account.Rows[pool.Id], [], []))
                .ToList();
    }

    /// <summary>Writes changed files. Returns how many were written.</summary>
    public int Save()
    {
        Directory.CreateDirectory(Folder);
        // First, so a saved file never holds a change whose old rows were not set aside.
        WriteChanges();
        var written = 0;
        foreach (var (uid, poolId) in _dirty.ToList())
        {
            var account = _accounts[uid];
            var pool = Game.Pool(poolId);
            var text = HistoryFile.ToJson(new SavedHistory(Game.Id, pool.Id, new AccountInfo(uid, account.ServerId, account.Source), account.Rows[poolId]));
            if (WriteIfChanged(Path.Combine(Folder, HistoryFile.FileName(uid, pool)), text, backUp: true))
            {
                written++;
            }
            _dirty.Remove((uid, poolId));
        }
        return written;
    }

    /// <summary>
    /// Saves a capture that missed page 1 on its own. Its ordinals may not match the real group, so merging
    /// could collide with the wrong saved pull.
    /// </summary>
    public string SavePartial(string? uid, PoolHistory history, DateTime stamp)
    {
        Directory.CreateDirectory(Folder);
        var name = Path.GetFileNameWithoutExtension(HistoryFile.FileName(Key(uid), history.Pool));
        var path = Path.Combine(Folder, $"{name}{PartialMarker}{stamp:yyyyMMdd_HHmmss}.json");
        WriteIfChanged(path, HistoryFile.ToJson(new SavedHistory(Game.Id, history.Pool.Id, new AccountInfo(Key(uid), ServerOf(uid), "live_capture"), history.Rows)));
        return path;
    }

    /// <summary>A row that could not read its event keeps the one already saved for that time.</summary>
    private static void KeepKnownEvents(List<PullRow> incoming, List<PullRow> existing)
    {
        var known = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in existing.Where(row => !string.IsNullOrEmpty(row.EventId)))
        {
            known.TryAdd(row.Timestamp, row.EventId!);
        }
        foreach (var row in incoming.Where(row => string.IsNullOrEmpty(row.EventId)))
        {
            row.EventId = known.GetValueOrDefault(row.Timestamp);
        }
    }

    /// <summary>Sets aside saved rows whose content is gone after a merge. A batch that only grew loses nothing and is not a change.</summary>
    private void RecordChanges(Account account, string poolId, List<PullRow> replaced)
    {
        var now = account.Rows[poolId].ToLookup(row => row.Timestamp, StringComparer.Ordinal);
        foreach (var second in replaced.GroupBy(row => row.Timestamp, StringComparer.Ordinal))
        {
            var remaining = now[second.Key].ToList();
            var lost = second.Count(old =>
            {
                var match = remaining.FindIndex(row => HoldsContentOf(row, old));
                if (match >= 0)
                {
                    remaining.RemoveAt(match);
                }
                return match < 0;
            });
            if (lost == 0)
            {
                continue;
            }
            _changedSeconds++;
            var entry = new JsonObject
            {
                ["changed_at"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                ["time"] = second.Key,
                ["replaced"] = new JsonArray(second.Select(row => (JsonNode?)HistoryFile.RowNode(row)).ToArray()),
                ["now"] = new JsonArray(now[second.Key].Select(row => (JsonNode?)HistoryFile.RowNode(row)).ToArray()),
            };
            var file = Path.ChangeExtension(HistoryFile.FileName(account.Uid, Game.Pool(poolId)), ".jsonl");
            _changes.Add((file, entry.ToJsonString(ChangeLineOptions)));
        }
    }

    private static bool HoldsContentOf(PullRow row, PullRow old) =>
        row.RewardId.Equals(old.RewardId, StringComparison.OrdinalIgnoreCase)
        && row.Quantity == old.Quantity
        && row.CountsAsPull == old.CountsAsPull
        && (string.IsNullOrEmpty(old.EventId) || old.EventId == row.EventId);

    private static readonly JsonSerializerOptions ChangeLineOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private void WriteChanges()
    {
        if (_changes.Count == 0)
        {
            return;
        }
        Directory.CreateDirectory(ChangesFolder);
        foreach (var file in _changes.GroupBy(change => change.File))
        {
            File.AppendAllLines(Path.Combine(ChangesFolder, file.Key), file.Select(change => change.Line));
        }
        _changes.Clear();
    }

    /// <summary>
    /// Copies a file aside before this session first changes it, so one bad capture or mapping edit can be
    /// undone. A failed copy stops the save rather than risking the only copy.
    /// </summary>
    private void BackUp(string path)
    {
        if (!_backedUp.Add(path) || !File.Exists(path))
        {
            return;
        }
        Directory.CreateDirectory(BackupFolder);
        var name = Path.GetFileNameWithoutExtension(path);
        File.Copy(path, Path.Combine(BackupFolder, $"{name}.{DateTime.Now:yyyyMMdd-HHmmss}.json"), overwrite: true);
        foreach (var old in Directory.EnumerateFiles(BackupFolder, $"{name}.*.json").Order(StringComparer.Ordinal).SkipLast(BackupsPerFile))
        {
            File.Delete(old);
        }
    }

    private bool WriteIfChanged(string path, string text, bool backUp = false)
    {
        if (_writtenText.GetValueOrDefault(path) == text)
        {
            return false;
        }
        if (backUp && !_unreadable.Contains(path))
        {
            // Loading can re-save a file unchanged, which needs neither a write nor a backup.
            if (File.Exists(path) && File.ReadAllText(path) == text)
            {
                _writtenText[path] = text;
                return false;
            }
            BackUp(path);
        }
        if (_unreadable.Remove(path) && File.Exists(path))
        {
            // Keep a file that could not be parsed rather than replacing what may be hand-edited data.
            File.Move(path, path + ".unreadable", overwrite: true);
        }
        AtomicFile.WriteAllText(path, text);
        _writtenText[path] = text;
        return true;
    }

    private static void Remember(Account account, string? serverId, string? source)
    {
        account.ServerId = string.IsNullOrWhiteSpace(serverId) ? account.ServerId : serverId;
        account.Source = string.IsNullOrWhiteSpace(source) ? account.Source : source;
    }

    private static DateTime Later(DateTime a, DateTime b) => a > b ? a : b;

    private static string Key(string? uid) => string.IsNullOrWhiteSpace(uid) ? "" : uid.Trim();

    private Account Find(string? uid)
    {
        var key = Key(uid);
        if (!_accounts.TryGetValue(key, out var account))
        {
            account = new Account(key);
            _accounts[key] = account;
        }
        return account;
    }
}
