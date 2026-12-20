using GachaKit.Maui;
using Microsoft.Extensions.Logging;

namespace DemoGame.App;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            // The game's assembly holds the embedded webroot/game.css, so it is the web source; the
            // definition's ResourceAssembly holds its text and mapping seeds.
            .UseGachaKit(DemoGameDefinition.Instance, "DemoGacha");
        GachaKit.Maui.EmbeddedBlazorWebView.AddSource(typeof(MauiProgram).Assembly);

#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
#endif
        return builder.Build();
    }
}

public sealed class App() : GachaApplication("Demo Gacha");
