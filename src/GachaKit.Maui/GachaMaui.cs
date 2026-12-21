using GachaKit.App.Components;
using GachaKit.App.Services;
using GachaKit.Model;
using GachaKit.Screen;
using GachaKit.Screen.Windows;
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
            WindowCapture = game.Screen is null ? null : new WindowCapture(),
            TextRecognizer = game.Screen is { } screen ? ChooseRecognizer(screen) : null,
            PageCue = game.Screen is null ? null : new PageCue(options.PageKeptSound, options.PageFailedSound),
            CopyImage = CopyImageAsync,
        });
        return builder;
    }

    /// <summary>
    /// PaddleOCR, on the GPU where it can run, for the languages it reads; otherwise, or when it cannot load,
    /// Windows OCR for the game's language.
    /// </summary>
    private static ITextRecognizer? ChooseRecognizer(IHistoryScreen screen)
    {
        var paddleReads = screen.TextLanguages.Any(tag => tag.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
            || tag.StartsWith("en", StringComparison.OrdinalIgnoreCase) || tag.StartsWith("ja", StringComparison.OrdinalIgnoreCase));
        return (paddleReads ? PaddleTextRecognizer.Create(PaddleTextRecognizer.BuiltInModel()) : null)
            ?? (ITextRecognizer?)WindowsTextRecognizer.Create([.. screen.TextLanguages]);
    }

    /// <summary>Puts a PNG on the Windows clipboard, as share images are pasted into chats.</summary>
    private static Task CopyImageAsync(byte[] image) => MainThread.InvokeOnMainThreadAsync(async () =>
    {
        var stream = new global::Windows.Storage.Streams.InMemoryRandomAccessStream();
        await stream.WriteAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(image));
        stream.Seek(0);
        var package = new global::Windows.ApplicationModel.DataTransfer.DataPackage();
        package.SetBitmap(global::Windows.Storage.Streams.RandomAccessStreamReference.CreateFromStream(stream));
        global::Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        global::Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
    });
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
