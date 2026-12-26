using DemoGame;
using GachaKit.Model;
using GachaKit.Screen;
using GachaKit.Session;
using Xunit;

namespace GachaKit.Core.Tests;

public class ScreenTests
{
    private static ScreenThumbnail Thumb(byte shade, int row = 0)
    {
        var cells = Enumerable.Repeat((byte)200, ScreenThumbnail.Columns * ScreenThumbnail.Rows).ToArray();
        // A band of "text" whose shade marks the page, as different rows would.
        for (var column = 0; column < ScreenThumbnail.Columns; column++)
        {
            for (var y = row * 5; y < (row * 5) + 5; y++)
            {
                cells[(y * ScreenThumbnail.Columns) + column] = shade;
            }
        }
        return new ScreenThumbnail(cells);
    }

    [Fact]
    public void PagesAreNumberedInTheOrderThePlayerTurnsThem()
    {
        var pager = new ScreenPager();

        Assert.Equal((1, true), pager.Place(new ScreenView("standard", Thumb(10))));
        Assert.Equal((2, true), pager.Place(new ScreenView("standard", Thumb(60))));
        Assert.Equal((1, false), pager.Place(new ScreenView("standard", Thumb(10))));
        Assert.Equal((2, false), pager.Place(new ScreenView("standard", Thumb(60))));
        Assert.Equal((3, true), pager.Place(new ScreenView("standard", Thumb(110))));
    }

    [Fact]
    public void ADifferentPoolStartsFromItsFirstPage()
    {
        var pager = new ScreenPager();
        pager.Place(new ScreenView("standard", Thumb(10)));
        pager.Place(new ScreenView("standard", Thumb(60)));

        Assert.Equal((1, true), pager.Place(new ScreenView("limited", Thumb(10, row: 2))));
        Assert.Equal((1, false), pager.Place(new ScreenView("standard", Thumb(10))));
    }

    [Fact]
    public void APoolThatChangedWhileAwayIsNumberedAgain()
    {
        var pager = new ScreenPager();
        pager.Place(new ScreenView("standard", Thumb(10)));
        pager.Place(new ScreenView("standard", Thumb(60)));
        pager.Place(new ScreenView("limited", Thumb(10, row: 2)));

        // New pulls changed the first page.
        Assert.Equal((1, true), pager.Place(new ScreenView("standard", Thumb(150))));
        Assert.Equal((2, true), pager.Place(new ScreenView("standard", Thumb(10))));
    }

    [Fact]
    public void AForgottenPageIsReadAgain()
    {
        var pager = new ScreenPager();
        pager.Place(new ScreenView("standard", Thumb(10)));
        var second = new ScreenView("standard", Thumb(60));
        pager.Place(second);

        pager.Forget(second);

        Assert.Equal((2, true), pager.Place(second));
    }

    [Fact]
    public void ThumbnailsTolerateSmallNoiseButNotADifferentRow()
    {
        Assert.True(Thumb(10).SameAs(Thumb(12)));
        Assert.False(Thumb(10).SameAs(Thumb(10, row: 3)));
    }

    /// <summary>A few changed cells are a different page even when the average hardly moves, as with two pages of one ten-pull.</summary>
    [Fact]
    public void AFewChangedCellsMakeADifferentPage()
    {
        var cells = Enumerable.Repeat((byte)200, ScreenThumbnail.Columns * ScreenThumbnail.Rows).ToArray();
        var other = cells.ToArray();
        for (var i = 0; i < other.Length / 100; i++)
        {
            other[i * 100] = 120;
        }

        Assert.True(new ScreenThumbnail(cells).Distance(new ScreenThumbnail(other)) < 0.02);
        Assert.False(new ScreenThumbnail(cells).SameAs(new ScreenThumbnail(other)));
    }

    [Fact]
    public void EachPartOfAThumbnailIsComparedOnItsOwn()
    {
        var table = Enumerable.Repeat((byte)200, 1000).ToArray();
        var page = Enumerable.Repeat((byte)200, 100).ToArray();
        var turned = page.ToArray();
        turned[3] = turned[4] = turned[5] = 20;

        Assert.False(new ScreenThumbnail(table, page).SameAs(new ScreenThumbnail(table, turned)));
        Assert.True(new ScreenThumbnail(table, page).SameAs(new ScreenThumbnail(table, page.ToArray())));
    }

    [Fact]
    public void TheLayoutScalesAndCentresTheDesign()
    {
        var layout = new ScreenLayout(3840, 2160);

        Assert.Equal(new PixelRect(960, 540, 1920, 1080), layout.Map(new DesignRect(1920, 1080, 3840, 2160), 1920, 1080) with { X = 960, Y = 540 });
        Assert.Equal(new PixelRect(500, 270, 960, 540), layout.Map(new DesignRect(1000, 540, 1920, 1080), 1920, 1080));
        // A 16:10 window keeps the design centred vertically.
        Assert.Equal(new PixelRect(0, 60, 1920, 1080), layout.Map(new DesignRect(0, 0, 3840, 2160), 1920, 1200));
    }

    [Fact]
    public void PagesReadFromTheScreenBuildAHistory()
    {
        var game = DemoGameDefinition.Instance;
        var session = new CaptureSession("screen", game);
        PullRow Row(string time, string id) => new() { TimestampKey = time, Timestamp = time + ":00", RewardId = id, Rank = "B" };

        var page1 = Enumerable.Range(0, 5).Select(i => Row("2026-12-17 21:33", $"item_{i}")).ToList();
        session.AddScreenPage("standard", 1, page1, userId: "123456789");
        session.AddScreenPage("standard", 2, [Row("2026-12-17 21:33", "item_5"), Row("2026-12-17 21:30", "char_aria")]);
        // The first page again, as when the player turns back.
        session.AddScreenPage("standard", 1, page1);
        var history = Assert.Single(session.BuildHistories());

        Assert.Equal(7, history.Rows.Count);
        Assert.False(HistoryAssembler.IsPartial(history));
        Assert.Equal("123456789", session.UserUid);
        Assert.Equal(7, history.Rows.Select(row => row.Uid).Distinct().Count());
        Assert.Equal(Enumerable.Range(0, 6), history.Rows.Take(6).Select(row => row.Ordinal));
    }

    [Fact]
    public void ScreenPagesWithoutTheFirstAreKeptApart()
    {
        var session = new CaptureSession("screen", DemoGameDefinition.Instance);
        session.AddScreenPage("standard", 3, [new PullRow { TimestampKey = "2026-12-17 21:30", RewardId = "char_aria", Rank = "S" }]);

        Assert.True(HistoryAssembler.IsPartial(Assert.Single(session.BuildHistories())));
    }
}

public class ContextMergeTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "gachakit-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private sealed class ContextGame : GameDefinition
    {
        public static readonly PoolDefinition Pool = new("standard", "Standard", new PityRule(90), Ordinals: OrdinalScope.Context);
        public override string Id => "ctx";
        public override string Name => "Ctx";
        public override IReadOnlyList<PoolDefinition> Pools { get; } = [Pool];
        public override IReadOnlyList<RewardCategory> Categories { get; } = [];
        public override IGameProtocol Protocol => DemoGameDefinition.Instance.Protocol;
    }

    private static List<PullRow> Rows(params string[] names)
    {
        var rows = names.Select(name => new PullRow { PoolId = "standard", TimestampKey = "2026-11-29 16:32", Timestamp = "2026-11-29 16:32:00", RewardId = name, Rank = "3★" }).ToList();
        HistoryAssembler.AssignUids(new ContextGame(), ContextGame.Pool, rows);
        return rows;
    }

    /// <summary>Half a ten-pull saved first, the whole later: the whole replaces the half, and a half read again adds nothing.</summary>
    [Fact]
    public void AMinuteReadInPartIsReplacedByTheWhole()
    {
        var game = new ContextGame();
        var library = new GachaKit.Storage.HistoryLibrary(_folder, game);
        var catalog = GachaKit.Rewards.RewardCatalog.Empty(game);
        var whole = Rows("a", "b", "c", "d", "e", "f", "g", "h", "i", "j");

        library.Merge("1", "standard", Rows("a", "b", "c", "d", "e"), null, "screen", catalog);
        library.Merge("1", "standard", whole, null, "screen", catalog);
        library.Merge("1", "standard", Rows("a", "b", "c", "d", "e"), null, "screen", catalog);
        library.Save();
        var reloaded = new GachaKit.Storage.HistoryLibrary(_folder, game);
        reloaded.Load(catalog);

        Assert.Equal(whole.Select(row => row.Uid).Order(), reloaded.Histories("1").Single().Rows.Select(row => row.Uid).Order());
    }

    /// <summary>Reading part of a saved group again is not a format that could not be confirmed.</summary>
    [Fact]
    public void AGroupReadAgainInPartIsNotHeldBack()
    {
        var game = new ContextGame();
        var library = new GachaKit.Storage.HistoryLibrary(_folder, game);
        var catalog = GachaKit.Rewards.RewardCatalog.Empty(game);

        library.Merge("1", "standard", Rows("a", "b", "c", "d", "e", "f", "g", "h", "i", "j"), null, "screen", catalog);
        library.Merge("1", "standard", Rows("a", "b", "c", "d", "e"), null, "screen", catalog);

        Assert.Equal(0, library.TakeNotes().HeldBack);
    }

    [Fact]
    public void AnUnverifiedRowAtASavedTimeIsHeldBack()
    {
        var game = new ContextGame();
        var library = new GachaKit.Storage.HistoryLibrary(_folder, game);
        var catalog = GachaKit.Rewards.RewardCatalog.Empty(game);
        library.Merge("1", "standard", Rows("a"), null, "screen", catalog);
        var unverified = Rows("z");
        unverified[0].Unverified = true;

        library.Merge("1", "standard", unverified, null, "screen", catalog);

        Assert.Equal(1, library.TakeNotes().HeldBack);
        Assert.Equal("a", library.Histories("1").Single().Rows.Single().RewardId);
    }
}
