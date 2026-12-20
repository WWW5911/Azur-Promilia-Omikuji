using System.Text;
using GachaKit.Csv;
using GachaKit.Localization;
using GachaKit.Model;
using GachaKit.Storage;

namespace GachaKit.Rewards;

/// <summary>
/// The reward and event tables in the mappings folder beside the exe. Players edit them by hand or in the
/// app, so a game keeps working after its maintainer stops: a new reward only needs a row.
/// </summary>
public sealed class MappingStore(string folder, GameDefinition game)
{
    private const string SeedPrefix = "mappings.";

    public static readonly string[] RewardHeaders = ["id", "type", "rank", "category", "name.zh-hant", "name.en"];
    public static readonly string[] EventHeaders = ["id", RewardCatalog.FeaturedColumn, "name.zh-hant", "name.en"];

    public string Folder { get; } = folder;
    public GameDefinition Game { get; } = game;

    public string RewardsPath => Path.Combine(Folder, RewardCatalog.RewardsFile);
    public string EventsPath => Path.Combine(Folder, RewardCatalog.EventsFile);

    /// <summary>Creates missing files from the game's embedded seeds, or empty tables when it has none.</summary>
    public void EnsureSeeded()
    {
        Directory.CreateDirectory(Folder);
        Seed(RewardCatalog.RewardsFile, RewardHeaders);
        Seed(RewardCatalog.EventsFile, EventHeaders);
    }

    /// <summary>Reads both tables. Bad rows are reported in <paramref name="issues"/>; a broken file falls back to an empty catalog.</summary>
    public RewardCatalog Load(List<string> issues)
    {
        EnsureSeeded();
        try
        {
            var rewards = Read(RewardsPath);
            var events = File.Exists(EventsPath) ? Read(EventsPath) : null;
            return RewardCatalog.FromTables(Game, rewards, events, issues);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            issues.Add(exception.Message);
            return RewardCatalog.Empty(Game);
        }
    }

    /// <summary>The game's bundled tables, for comparing or restoring.</summary>
    public RewardCatalog LoadBundled(List<string> issues)
    {
        var rewards = ReadSeed(RewardCatalog.RewardsFile) ?? new CsvTable(RewardHeaders);
        return RewardCatalog.FromTables(Game, rewards, ReadSeed(RewardCatalog.EventsFile), issues);
    }

    /// <summary>
    /// Adds or changes one reward's row, keeping every other row and column as it was. Empty values clear
    /// the cell; columns not given are left alone.
    /// </summary>
    public void SaveReward(string id, IReadOnlyDictionary<string, string> values) => Upsert(RewardsPath, RewardHeaders, id, values);

    public void SaveEvent(string id, IReadOnlyDictionary<string, string> values) => Upsert(EventsPath, EventHeaders, id, values);

    /// <summary>Watches the folder so hand edits apply without a restart.</summary>
    public FileSystemWatcher Watch(Action changed)
    {
        var watcher = new FileSystemWatcher(Folder, "*.csv") { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
        watcher.Changed += (_, _) => changed();
        watcher.Created += (_, _) => changed();
        watcher.Renamed += (_, _) => changed();
        watcher.EnableRaisingEvents = true;
        return watcher;
    }

    private void Upsert(string path, string[] headers, string id, IReadOnlyDictionary<string, string> values)
    {
        EnsureSeeded();
        var table = File.Exists(path) ? Read(path) : new CsvTable(headers);
        foreach (var column in values.Keys.Prepend("id").Where(column => !table.Has(column)))
        {
            table.Headers.Add(column);
        }
        var row = table.Rows.FirstOrDefault(row => row.Get("id").Equals(id, StringComparison.OrdinalIgnoreCase));
        if (row is null)
        {
            row = new CsvRow(0, new Dictionary<string, string> { ["id"] = id });
            table.Rows.Add(row);
        }
        foreach (var (column, value) in values)
        {
            row.Values[column] = value.Trim();
        }
        // With a BOM, so Excel opens it as UTF-8 rather than the system code page.
        AtomicFile.WriteAllText(path, table.ToText(), withBom: true);
    }

    private void Seed(string fileName, string[] headers)
    {
        var path = Path.Combine(Folder, fileName);
        if (File.Exists(path))
        {
            return;
        }
        var text = ReadSeedText(fileName) ?? new CsvTable(headers).ToText();
        AtomicFile.WriteAllText(path, text, withBom: true);
    }

    private static CsvTable Read(string path) => CsvTable.Parse(CsvTable.DecodeText(File.ReadAllBytes(path)));

    private CsvTable? ReadSeed(string fileName) => ReadSeedText(fileName) is { } text ? CsvTable.Parse(text) : null;

    private string? ReadSeedText(string fileName)
    {
        using var stream = Game.ResourceAssembly.GetManifestResourceStream(SeedPrefix + fileName);
        if (stream is null)
        {
            return null;
        }
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return CsvTable.DecodeText(buffer.ToArray());
    }
}
