using GachaKit.Model;

namespace AzurPromilia;

/// <summary>
/// 藍色星原：旅謠 (Azur Promilia). Rates are those the launch notices give, as reported by guide sites in
/// November and December 2026; no official text was found, so check them against the in-game details page.
/// </summary>
/// <remarks>
/// Limited banners have no 50/50: every 5★ is the featured one, so the 5★ guarantee is also the limited one
/// and no <see cref="PityRule.LimitedAt"/> is set. Pity carries between banners of the same type and resets on
/// any 5★. The standard character banner's pick-a-5★ at 50 and then every 200 pulls is not modelled.
/// The history is read off the screen to the minute, so rows are known by their minute and the rewards around
/// them (<see cref="OrdinalScope.Context"/>) rather than by their place among rows of that minute.
/// </remarks>
public sealed class AzurPromiliaDefinition : GameDefinition
{
    /// <summary>Base 0.8%; from pull 71 each pull adds 2%, from 81 each adds 8%; 90 is certain. Consolidated 1.716%.</summary>
    internal static readonly PityRule CharacterRule = new(90, RisesFrom: 70, SecondRankAt: 10, BaseRate: 0.008,
        Ramp: [new RampStep(71, 0.02), new RampStep(81, 0.08)]);

    /// <summary>Base 1.2%; from pull 61 each pull adds 2%, from 71 each adds 8%; 80 is certain. Consolidated 2.141%.</summary>
    internal static readonly PityRule AnimaRule = new(80, RisesFrom: 60, SecondRankAt: 10, BaseRate: 0.012,
        Ramp: [new RampStep(61, 0.02), new RampStep(71, 0.08)]);

    /// <summary>弦定觀測: the limited character banner.</summary>
    public static readonly PoolDefinition LimitedCharacter = new("limited_character", "LimitedCharacter", CharacterRule, HasEvents: true, Ordinals: OrdinalScope.Context);

    /// <summary>羈點觀測: the limited anima (靈子) banner.</summary>
    public static readonly PoolDefinition LimitedAnima = new("limited_anima", "LimitedAnima", AnimaRule, HasEvents: true, Ordinals: OrdinalScope.Context);

    /// <summary>角色常駐 (guides call it 恆常觀測): the standard character banner.</summary>
    public static readonly PoolDefinition StandardCharacter = new("standard_character", "StandardCharacter", CharacterRule, Ordinals: OrdinalScope.Context);

    /// <summary>靈子常駐 (guides call it 恆序觀測): the standard anima banner.</summary>
    public static readonly PoolDefinition StandardAnima = new("standard_anima", "StandardAnima", AnimaRule, Ordinals: OrdinalScope.Context);

    /// <summary>
    /// 新手觀測 (guides call it 始源觀測): the beginner banner, 30 pulls at most with a 5★ by the 30th. Its published consolidated rate
    /// (3.419%) does not follow from a flat 0.8%, so the climb is unknown and luck is left unscored.
    /// </summary>
    public static readonly PoolDefinition Beginner = new("beginner", "Beginner", new PityRule(30, SecondRankAt: 10), Ordinals: OrdinalScope.Context, PullLimit: 30);

    /// <summary>Declared after the pools, because static fields initialize in order and the instance lists them.</summary>
    public static readonly AzurPromiliaDefinition Instance = new();

    public override string Id => "azurpromilia";

    public override string Name => "Azur Promilia Omikuji";

    public override IReadOnlyList<PoolDefinition> Pools { get; } = [LimitedCharacter, LimitedAnima, Beginner, StandardCharacter, StandardAnima];

    public override IReadOnlyList<RewardCategory> Categories { get; } =
    [
        new("character", IsTopRank: true, LimitedVariant: "limited_character"),
        new("limited_character", IsTopRank: true, IsLimited: true, BaseVariant: "character"),
        new("anima", IsTopRank: true, LimitedVariant: "limited_anima"),
        new("limited_anima", IsTopRank: true, IsLimited: true, BaseVariant: "anima"),
    ];

    public override IReadOnlyList<string> Ranks => ["5★", "4★", "3★"];

    public override IGameProtocol Protocol { get; } = new AzurPromiliaProtocol();

    /// <summary>The traffic is encrypted, so the history is read from the screen while the player turns its pages.</summary>
    public override GachaKit.Screen.IHistoryScreen? Screen { get; } = new AzurPromiliaScreen();

    /// <summary>
    /// Rewards are named, not numbered, so what they are comes from the type column the screen shows. Every 5★
    /// is a top reward: one not shown as a character is taken for anima, so a misread type never drops it.
    /// </summary>
    public override string InferCategory(string rewardId, string? rank, string type) => (type, rank) switch
    {
        ("character", "5★") => "character",
        (_, "5★") => "anima",
        _ => RewardCategory.NoneId,
    };

    // No TCP is logged. The game itself talks KCP over UDP; TCP 10012 turned out to be a Tencent connector
    // whose first messages carry an ECDH public key and a base64 ticket, which must stay out of logs.
}
