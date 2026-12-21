using GachaKit.Csv;
using GachaKit.Localization;
using GachaKit.Model;

namespace GachaKit.Rewards;

/// <summary>A reward as the mapping table describes it.</summary>
public sealed record RewardInfo(string Id, string Type, string? Rank, string CategoryId, IReadOnlyDictionary<string, string> Names)
{
    /// <summary>Falls back to English, then Chinese, then any language, so a gap never hides a reward.</summary>
    public string Localized(string locale) => Languages.Pick(Names, locale);
}

/// <summary>An event (banner period) as the mapping table describes it.</summary>
/// <param name="Featured">Rewards that are limited on this event. Empty means the reward table decides.</param>
public sealed record EventInfo(string Id, IReadOnlySet<string> Featured, IReadOnlyDictionary<string, string> Names)
{
    public string? Localized(string locale) => Names.Count == 0 ? null : Languages.Pick(Names, locale);
}

public static class Languages
{
    public const string Chinese = UiText.Chinese;
    public const string English = UiText.English;
    public const string NamePrefix = "name.";

    public static string Pick(IReadOnlyDictionary<string, string> names, string locale) =>
        names.GetValueOrDefault(locale)
        ?? names.GetValueOrDefault(English)
        ?? names.GetValueOrDefault(Chinese)
        ?? names.Values.FirstOrDefault()
        ?? "";

    /// <summary>The languages a table has name columns for, such as name.en.</summary>
    public static IReadOnlyList<string> In(CsvTable table) =>
        table.Headers.Where(header => header.StartsWith(NamePrefix, StringComparison.Ordinal) && header.Length > NamePrefix.Length)
            .Select(header => header[NamePrefix.Length..])
            .ToList();

    public static Dictionary<string, string> Names(CsvTable table, CsvRow row) =>
        In(table).Where(locale => row.Get(NamePrefix + locale).Length > 0)
            .ToDictionary(locale => locale, locale => row.Get(NamePrefix + locale));
}

/// <summary>
/// Optional display metadata. A reward missing from the catalog still decodes and is saved under the text
/// the game sent; the catalog only adds a name, a rank and a category.
/// </summary>
public sealed class RewardCatalog
{
    public const string RewardsFile = "rewards.csv";
    public const string EventsFile = "events.csv";
    public const string FeaturedColumn = "featured";

    private readonly Dictionary<string, RewardInfo> _rewards = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, EventInfo> _events = new(StringComparer.OrdinalIgnoreCase);

    private RewardCatalog(GameDefinition game) => Game = game;

    public GameDefinition Game { get; }

    public int RewardCount => _rewards.Count;

    public IReadOnlyCollection<RewardInfo> Rewards => _rewards.Values;

    public IReadOnlyCollection<EventInfo> Events => _events.Values;

    public static RewardCatalog Empty(GameDefinition game) => new(game);

    public RewardInfo? Find(string rewardId) => _rewards.GetValueOrDefault(rewardId);

    public EventInfo? FindEvent(string eventId) => _events.GetValueOrDefault(eventId);

    /// <summary>A reward with no row is still sorted by its ID, so a new reward counts before anyone maps it.</summary>
    /// <param name="rank">The rank the game sent, which helps sort a reward the table does not have.</param>
    public string CategoryOf(string rewardId, string? rank = null) => BaseCategory(rewardId, rank, null);

    /// <param name="type">The kind of reward the game showed, for a game whose IDs do not tell it.</param>
    private string BaseCategory(string rewardId, string? rank, string? type) =>
        Find(rewardId) is { } known ? known.CategoryId
        : Game.InferCategory(rewardId, rank, type is { Length: > 0 } ? type : Game.InferRewardType(rewardId));

    /// <summary>
    /// The reward's category on one event. An event with a featured list decides what is limited there: its
    /// featured reward is limited however it is mapped, and a reward marked limited elsewhere is ordinary.
    /// </summary>
    public string CategoryOf(string rewardId, string? eventId, string? rank, string? type = null)
    {
        var category = Game.Category(BaseCategory(rewardId, rank, type));
        if (eventId is null || FindEvent(eventId) is not { Featured.Count: > 0 } featured)
        {
            return category.Id;
        }
        if (featured.Featured.Contains(rewardId))
        {
            return category.IsLimited ? category.Id : category.LimitedVariant ?? category.Id;
        }
        return category.IsLimited ? category.BaseVariant ?? category.Id : category.Id;
    }

    /// <summary>Names, ranks and sorts a row from the table. Run again whenever the table changes.</summary>
    public void Apply(PullRow row)
    {
        var meta = Find(row.RewardId);
        row.IsMapped = meta is not null;
        row.RewardId = meta?.Id ?? row.RewardId;
        row.RewardName = meta?.Localized(Languages.English) ?? "";
        row.Rank = meta?.Rank ?? row.Rank;
        row.RewardType = meta?.Type is { Length: > 0 } type ? type : row.RewardType.Length > 0 ? row.RewardType : Game.InferRewardType(row.RewardId);
        row.CategoryId = CategoryOf(row.RewardId, row.EventId, row.Rank, row.RewardType);
    }

    /// <summary>Builds a catalog, reporting bad rows in <paramref name="issues"/> instead of failing on them.</summary>
    public static RewardCatalog FromTables(GameDefinition game, CsvTable rewards, CsvTable? events, List<string> issues)
    {
        var L = UiText.Current;
        if (!rewards.Has("id"))
        {
            throw new InvalidDataException(L["error.missingColumn", RewardsFile, "id"]);
        }
        var catalog = new RewardCatalog(game);
        foreach (var row in rewards.Rows)
        {
            var id = row.Get("id");
            if (id.Length == 0)
            {
                issues.Add(L["error.rowNoId", RewardsFile, row.Line]);
                continue;
            }
            var names = Languages.Names(rewards, row);
            var rank = row.Get("rank");
            var categoryText = row.Get("category");
            // A row with only an ID is a placeholder, so the reward still counts as unmapped.
            if (names.Count == 0 && rank.Length == 0 && categoryText.Length == 0)
            {
                continue;
            }
            if (catalog._rewards.ContainsKey(id))
            {
                issues.Add(L["error.rowDuplicate", RewardsFile, row.Line, id]);
            }
            var type = row.Get("type") is { Length: > 0 } given ? given : game.InferRewardType(id);
            string category;
            if (categoryText.Length == 0)
            {
                category = game.InferCategory(id, rank.Length > 0 ? rank : null, type);
            }
            else if (game.AllCategories.FirstOrDefault(known => known.Id.Equals(categoryText, StringComparison.OrdinalIgnoreCase)) is { } known)
            {
                category = known.Id;
            }
            else
            {
                issues.Add(L["error.rowBadCategory", RewardsFile, row.Line, categoryText]);
                category = game.InferCategory(id, rank.Length > 0 ? rank : null, type);
            }
            catalog._rewards[id] = new RewardInfo(id, type, rank.Length > 0 ? rank : null, category, names);
        }
        foreach (var row in events?.Rows ?? [])
        {
            var id = row.Get("id");
            if (id.Length == 0)
            {
                continue;
            }
            var featured = row.Get(FeaturedColumn).Split([';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            catalog._events[id] = new EventInfo(id, new HashSet<string>(featured, StringComparer.OrdinalIgnoreCase), Languages.Names(events!, row));
        }
        return catalog;
    }
}
