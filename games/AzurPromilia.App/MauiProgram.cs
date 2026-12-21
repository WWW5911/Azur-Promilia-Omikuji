using GachaKit.Maui;
using Microsoft.Extensions.Logging;

using AzurPromilia;
using GachaKit.App.Services;

namespace AzurPromilia.App;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            // The game's assembly holds the embedded webroot/game.css, so it is the web source; the
            // definition's ResourceAssembly holds its text and mapping seeds.
            .UseGachaKit(AzurPromiliaDefinition.Instance, "AzurPromiliaOmikuji", options =>
            {
                // Share images in the app's own jacaranda colours, light and dark, with jacaranda blossoms.
                options.PageKeptSound = Sound("coin03.mp3");
                options.PageFailedSound = Sound("pickup02.mp3");
                options.ShareThemes.Clear();
                options.ShareThemes.Add(new ShareTheme("jacaranda", "share.themeJacaranda",
                    "#f5f3fa", "#fcfbfe", "#efecf7", "#e2ddef", "#3f3a4d", "#686180", "#6e5ea8", "#ebe6f7", "#9b8fcf", "#e8e4f3", "#9a8bd8", "jacaranda"));
                options.ShareThemes.Add(new ShareTheme("night", "share.themeNight",
                    "#26242e", "#2f2c39", "#383443", "#4a4558", "#eeebf6", "#bfb8d2", "#b9adeb", "#3d3754", "#a89be0", "#423d50", "#b3a7e6", "jacaranda", Dark: true));
            });
        GachaKit.Maui.EmbeddedBlazorWebView.AddSource(typeof(MauiProgram).Assembly);

#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
#endif
        return builder.Build();
    }

    /// <summary>A sound embedded from Resources/Sounds.</summary>
    private static byte[] Sound(string name)
    {
        using var stream = typeof(MauiProgram).Assembly.GetManifestResourceStream($"sounds/{name}")
            ?? throw new InvalidOperationException($"missing sound {name}");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}

public sealed class App() : GachaApplication("Azur Promilia Omikuji");
