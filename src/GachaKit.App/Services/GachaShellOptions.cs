namespace GachaKit.App.Services;

/// <summary>A page a game adds to the side navigation. The component gets the app state by injection.</summary>
/// <param name="LabelKey">The interface text key of its navigation label.</param>
public sealed record ExtraPage(string Id, string LabelKey, Type Component);

/// <summary>How a game adjusts the shared shell without copying it.</summary>
public sealed class GachaShellOptions
{
    /// <summary>Shown in the top bar. Defaults to the game definition's name.</summary>
    public string? Title { get; set; }

    /// <summary>Pages listed under the pools, such as a game-specific analysis.</summary>
    public List<ExtraPage> ExtraPages { get; } = [];

    /// <summary>Shown on the capture page under the steps, such as where the game's history screen is.</summary>
    public string? CaptureHintKey { get; set; } = "capture.gameHint";

    /// <summary>The sound played when the screen reader keeps a page, as a file's bytes (MP3, WAV…). Null for a built-in chime.</summary>
    public byte[]? PageKeptSound { get; set; }

    /// <summary>The sound played when a kept page could not be read. Null for a built-in chime.</summary>
    public byte[]? PageFailedSound { get; set; }

    /// <summary>The looks share images can be drawn in, the first being the default.</summary>
    public List<ShareTheme> ShareThemes { get; } = [ShareTheme.Light, ShareTheme.Night];
}
