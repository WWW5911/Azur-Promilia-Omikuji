using Bunit;
using DemoGame;
using GachaKit.App.Components;
using GachaKit.App.Services;
using GachaKit.Localization;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GachaKit.App.Tests;

/// <summary>Drives the shared app the way a player would, with the demo game and a replayed packet log.</summary>
public sealed class AppStateTests : TestContext
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "gachakit-app-tests", Guid.NewGuid().ToString("N"));
    private readonly GachaAppState _state;

    public AppStateTests()
    {
        _state = new GachaAppState(DemoGameDefinition.Instance, new AppFolders(_folder));
        _state.SetUiLanguage(UiText.Chinese);
        Services.AddSingleton(_state);
        Services.AddSingleton(new GachaShellOptions());
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    protected override void Dispose(bool disposing)
    {
        _state.Dispose();
        base.Dispose(disposing);
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private async Task ReplayDemo(int pulls = 200)
    {
        var path = Path.Combine(_folder, "demo.jsonl");
        Directory.CreateDirectory(_folder);
        using (var output = File.Create(path))
        {
            DemoTraffic.WriteLog(output, DemoTraffic.Generate(pullsPerPool: pulls));
        }
        await _state.ReplayAsync(path);
    }

    private IRenderedFragment RenderApp() =>
        Render(builder =>
        {
            builder.OpenComponent<CascadingValue<UiText>>(0);
            builder.AddAttribute(1, "Value", _state.Text);
            builder.AddAttribute(2, "ChildContent", (RenderFragment)(inner =>
            {
                inner.OpenComponent<GachaShell>(0);
                inner.CloseComponent();
            }));
            builder.CloseComponent();
        });

    [Fact]
    public async Task AReplayFillsAndSavesTheHistory()
    {
        await ReplayDemo();

        Assert.Null(_state.Error);
        Assert.Equal(DemoTraffic.Uid, _state.Account);
        Assert.Equal(3, _state.Histories.Count);
        Assert.All(_state.Histories, history => Assert.Equal(200, history.Rows.Count));
        Assert.Equal(3, Directory.EnumerateFiles(_state.Folders.Data, "*.json").Count(path => !path.EndsWith("settings.json")));
        Assert.Contains(_state.UnmappedRewards, entry => entry.RewardId == "item_unknown_herb");
    }

    [Fact]
    public async Task NamingARewardFixesSavedHistory()
    {
        await ReplayDemo();

        _state.SaveReward("item_unknown_herb", "B", "none", "藥草");

        Assert.DoesNotContain(_state.UnmappedRewards, entry => entry.RewardId == "item_unknown_herb");
        var herb = _state.Histories.SelectMany(history => history.Rows).First(row => row.RewardId == "item_unknown_herb");
        Assert.Equal("藥草", _state.DisplayName(herb));
    }

    [Fact]
    public async Task EveryPageRenders()
    {
        await ReplayDemo();
        var app = RenderApp();

        Assert.Contains("Demo Gacha", app.Markup);
        Assert.Contains("限定祈願", app.Markup);
        foreach (var button in new[] { "#nav-capture", "#nav-records", "#nav-settings" })
        {
            app.Find(button).Click();
            Assert.DoesNotContain("blazor-error", app.Markup);
        }
        foreach (var item in app.FindAll(".side-item").ToList().Select((_, index) => index))
        {
            app.FindAll(".side-item")[item].Click();
            Assert.DoesNotContain("blazor-error", app.Markup);
        }
        // The first pool after the overview shows its pity.
        app.FindAll(".side-item")[1].Click();
        Assert.Contains("pity-meter", app.Markup);
    }

    [Fact]
    public async Task ExportWritesACsv()
    {
        await ReplayDemo(30);

        var path = _state.ExportCsv(_state.Histories, "all");

        Assert.NotNull(path);
        var lines = File.ReadAllLines(path!);
        Assert.Equal(91, lines.Length);
        Assert.StartsWith("pool,event", lines[0].TrimStart('\uFEFF'));
    }

    [Fact]
    public void TickingTheRecordingOptionIsSaved()
    {
        var app = RenderApp();
        app.Find("#nav-settings").Click();

        var box = app.FindAll("input[type=checkbox]").Single(input => input.ParentElement!.TextContent.Contains("UDP"));
        box.Change(true);

        Assert.True(_state.RecordAllUdp);
        Assert.True(File.Exists(Path.Combine(_state.Folders.Data, "settings.json")));
    }

    [Fact]
    public void TheCapturePageShowsTheChoicesOfTheLastCapture()
    {
        // Start itself would ask Windows for elevation, so the test sets what it records.
        _state.LastCaptureChoices = ("192.0.2.1", GachaKit.Capture.CaptureBackendKind.RawSocket, true);

        var app = RenderApp();
        app.Find("#nav-capture").Click();

        var box = app.FindAll("input[type=checkbox]").Single(input => input.ParentElement!.TextContent.Contains(_state.Text["capture.recordPackets"]));
        Assert.True(box.HasAttribute("checked") || box.GetAttribute("value") == "True");
    }

    [Fact]
    public async Task TheSharePageDrawsTheChosenPool()
    {
        await ReplayDemo();
        var app = RenderApp();

        app.Find("#nav-share").Click();
        app.Find("#share-template-pool").Click();

        Assert.NotNull(app.Find("#share-canvas"));
        Assert.Contains(JSInterop.Invocations, call => call.Identifier == "gachakitShare.draw");
        Assert.NotNull(app.Find("#share-pool"));
    }

    /// <summary>As in NTE Omikuji: share and settings sit at the foot of the side navigation, and a pool opens its luck to share.</summary>
    [Fact]
    public async Task ShareAndSettingsSitInTheSideNavigation()
    {
        await ReplayDemo();
        var app = RenderApp();

        Assert.NotNull(app.Find(".sidenav #nav-share"));
        Assert.NotNull(app.Find(".sidenav #nav-settings"));
        Assert.Empty(app.FindAll(".topnav #nav-share"));

        app.FindAll(".side-item")[1].Click();
        app.Find("#pool-share-luck").Click();

        Assert.Contains("active", app.Find("#share-template-luck").ClassList);
    }

    [Fact]
    public void CountingLowerBoundsIsASavedSetting()
    {
        var app = RenderApp();
        app.Find("#nav-settings").Click();

        Assert.True(_state.CountLowerBounds);
        app.Find("#count-lower-bounds").Change(false);

        Assert.False(_state.CountLowerBounds);
        Assert.Contains("\"CountLowerBounds\": false", File.ReadAllText(Path.Combine(_state.Folders.Data, "settings.json")));
    }
}
