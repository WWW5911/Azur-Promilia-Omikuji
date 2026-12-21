namespace GachaKit.App.Services;

/// <summary>
/// The colours and decoration of share images. A game lists its own in <see cref="GachaShellOptions.ShareThemes"/>,
/// usually a light and a dark one matching its interface.
/// </summary>
/// <param name="LabelKey">The interface text key of its name on the share page.</param>
/// <param name="Decoration">Drawn faintly in the corners: "sakura", "jacaranda" or "none".</param>
/// <param name="Dark">Dims the decoration, which reads stronger on a dark background.</param>
public sealed record ShareTheme(
    string Id,
    string LabelKey,
    string Bg,
    string Surface,
    string Surface2,
    string Border,
    string Text,
    string Muted,
    string Accent,
    string Soft,
    string Bar,
    string Track,
    string Petal,
    string Decoration = "none",
    bool Dark = false)
{
    /// <summary>The framework's dusty rose, as in its interface.</summary>
    public static readonly ShareTheme Light = new("light", "share.themeLight",
        "#f9f3f1", "#fefbfa", "#f7eeec", "#eee2df", "#4d4240", "#756663", "#96606d", "#f7e7e7", "#b4838d", "#f1e4e2", "#c7a0a8", "sakura");

    public static readonly ShareTheme Night = new("dark", "share.themeDark",
        "#2c2728", "#362f30", "#3f3839", "#4d4445", "#f2e9e6", "#bcaeab", "#dcb0b7", "#4d3b3f", "#c79aa3", "#4a4142", "#dcb0b7", "sakura", Dark: true);
}

/// <summary>Where the share page opens: on a pool or event, or on the whole account, in a template.</summary>
/// <param name="Template">"overview", "luck" or "pool".</param>
public sealed record ShareRequest(GachaKit.Analysis.ShareTarget? Target, string Template = "pool");
