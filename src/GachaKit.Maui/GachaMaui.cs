using GachaKit.App.Components;
using GachaKit.App.Services;
using GachaKit.Model;
using GachaKit.Windows;
using Microsoft.AspNetCore.Components.WebView.Maui;
using Microsoft.Extensions.DependencyInjection;

namespace GachaKit.Maui;

public static class GachaMaui
{
    /// <summary>
    /// Sets up the whole app for one game: the shared pages, the state service and the embedded web files.
    /// Call from the game's MauiProgram, then build.
    /// </summary>
    /// <param name="appFolderName">Names the per-user folder that holds WebView2's profile.</param>
    public static MauiAppBuilder UseGachaKit(this MauiAppBuilder builder, GameDefinition game, string appFolderName, Action<GachaShellOptions>? configure = null)
    {
        // WebView2 otherwise writes its profile beside the exe, which may be read-only. An elevated
        // WebView2 also cannot share a profile with a normal one, and the normal one may still be closing.
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER")))
        {
            Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                appFolderName,
                Elevation.IsElevated ? "WebView2-Admin" : "WebView2"));
        }
        EmbeddedBlazorWebView.AddSource(game.ResourceAssembly);
        var options = new GachaShellOptions();
        configure?.Invoke(options);
        builder.Services.AddMauiBlazorWebView();
        builder.Services.AddSingleton(game);
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(_ => new GachaAppState(game)
        {
            QuitApp = () => MainThread.BeginInvokeOnMainThread(() => Application.Current?.Quit()),
        });
        return builder;
    }
}

/// <summary>The one page of the app: a web view showing the shared shell.</summary>
public sealed class GachaMainPage : ContentPage
{
    public GachaMainPage()
    {
        var view = new EmbeddedBlazorWebView { HostPage = "wwwroot/index.html" };
        view.RootComponents.Add(new RootComponent { Selector = "#app", ComponentType = typeof(GachaRoot) });
        Content = view;
    }
}

/// <summary>A game's App class can derive from this instead of writing its own window.</summary>
public class GachaApplication(string title, double width = 1180, double height = 800) : Application
{
    protected override Window CreateWindow(IActivationState? activationState) =>
        new(new GachaMainPage()) { Title = title, Width = width, Height = height };
}
