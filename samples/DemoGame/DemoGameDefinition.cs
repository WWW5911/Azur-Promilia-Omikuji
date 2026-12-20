using GachaKit.Model;

namespace DemoGame;

/// <summary>
/// Everything the framework needs to know about the demo game. A real game replaces the protocol with
/// its own decoder and the numbers below with its published rates.
/// </summary>
public sealed class DemoGameDefinition : GameDefinition
{
    public static readonly PoolDefinition Standard = new("standard", "Standard",
        new PityRule(90, RisesFrom: 73, SecondRankAt: 10, BaseRate: 0.006, RaisedRate: 0.06),
        CanAutoPage: true);

    /// <summary>A featured banner: half of its S rewards are the featured one, and the second is guaranteed.</summary>
    public static readonly PoolDefinition Limited = new("limited", "Limited",
        new PityRule(90, LimitedAt: 180, LimitedChance: 0.5, SecondRankAt: 10, BaseRate: 0.006),
        HasEvents: true, CanAutoPage: true);

    public static readonly PoolDefinition Weapon = new("weapon", "Weapon",
        new PityRule(80, SecondRankAt: 10, BaseRate: 0.007),
        CanAutoPage: true);

    /// <summary>Declared after the pools, because static fields initialize in order and the instance lists them.</summary>
    public static readonly DemoGameDefinition Instance = new();

    public override string Id => "demo";

    public override string Name => "Demo Gacha";

    public override IReadOnlyList<PoolDefinition> Pools { get; } = [Limited, Standard, Weapon];

    public override IReadOnlyList<RewardCategory> Categories { get; } =
    [
        new("character", IsTopRank: true, LimitedVariant: "limited_character"),
        new("limited_character", IsTopRank: true, IsLimited: true, BaseVariant: "character"),
        new("weapon", IsTopRank: true),
        new("cosmetic", IsCosmetic: true),
    ];

    public override IGameProtocol Protocol { get; } = new DemoProtocol();

    /// <summary>Button positions measured on a 1280×720 window. The demo has no window, so these are placeholders.</summary>
    public override GameWindowProfile? Window { get; } = new("DemoGame", 1280, 720, new Dictionary<string, (double X, double Y)>
    {
        ["standard"] = (815, 594),
        ["limited"] = (815, 594),
        ["weapon"] = (815, 594),
    });

    public override string InferRewardType(string rewardId) => rewardId switch
    {
        _ when rewardId.StartsWith("char_", StringComparison.OrdinalIgnoreCase) => "character",
        _ when rewardId.StartsWith("wpn_", StringComparison.OrdinalIgnoreCase) => "weapon",
        _ when rewardId.StartsWith("skin_", StringComparison.OrdinalIgnoreCase) => "cosmetic",
        _ => "item",
    };

    /// <summary>A new S character or weapon counts as soon as it appears, before anyone names it.</summary>
    public override string InferCategory(string rewardId, string? rank, string type) => (type, rank) switch
    {
        ("cosmetic", _) => "cosmetic",
        ("character", "S") => "character",
        ("weapon", "S") => "weapon",
        _ => RewardCategory.NoneId,
    };
}
