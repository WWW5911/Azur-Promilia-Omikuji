using AzurPromilia;
using GachaKit.Analysis;
using GachaKit.Model;
using Xunit;

namespace AzurPromilia.Tests;

public class RulesTests
{
    private static double Consolidated(PityRule rule)
    {
        var pmf = LuckModel.PullDistribution(rule);
        return 1 / pmf.Select((chance, index) => chance * (index + 1)).Sum();
    }

    [Theory]
    [InlineData(70, 0.008)]
    [InlineData(71, 0.028)]
    [InlineData(80, 0.208)]
    [InlineData(81, 0.288)]
    [InlineData(89, 0.928)]
    [InlineData(90, 1.0)]
    public void CharacterOddsClimbAsPublished(int pull, double rate) =>
        Assert.Equal(rate, AzurPromiliaDefinition.CharacterRule.RateAt(pull), 6);

    [Theory]
    [InlineData(60, 0.012)]
    [InlineData(61, 0.032)]
    [InlineData(70, 0.212)]
    [InlineData(79, 0.932)]
    [InlineData(80, 1.0)]
    public void AnimaOddsClimbAsPublished(int pull, double rate) =>
        Assert.Equal(rate, AzurPromiliaDefinition.AnimaRule.RateAt(pull), 6);

    /// <summary>The notices' consolidated rates follow from the ramps, which is the check that the +8% reading is right.</summary>
    [Fact]
    public void TheRampsGiveThePublishedConsolidatedRates()
    {
        Assert.Equal(0.01716, Consolidated(AzurPromiliaDefinition.CharacterRule), 4);
        Assert.Equal(0.02141, Consolidated(AzurPromiliaDefinition.AnimaRule), 4);
    }

    [Fact]
    public void EveryPoolAndCategoryHasText()
    {
        var game = AzurPromiliaDefinition.Instance;
        foreach (var locale in new[] { "zh-hant", "en" })
        {
            using var stream = game.ResourceAssembly.GetManifestResourceStream($"locales.{locale}.json");
            Assert.NotNull(stream);
            var text = new StreamReader(stream).ReadToEnd();
            Assert.All(game.Pools, pool => Assert.Contains($"\"{pool.LabelKey}\"", text));
            Assert.All(game.Categories, category => Assert.Contains($"\"{category.LabelKey}\"", text));
        }
    }

    /// <summary>TCP 10012 carries a connector's key exchange and ticket, so no TCP may be logged.</summary>
    [Fact]
    public void NoTcpIsLogged() =>
        Assert.Empty(AzurPromiliaDefinition.Instance.LoggedTcpPorts);
}

public class ScreenParsingTests
{
    [Theory]
    [InlineData("陪伴(4星)", "陪伴")]
    [InlineData("淳樸之音(星)", "淳樸之音")]
    [InlineData("五穀豐登星)", "五穀豐登")]
    [InlineData("源千代（5星）", "源千代")]
    [InlineData("水 境 之 靈 ( 3 星 )", "水境之靈")]
    [InlineData("", null)]
    [InlineData("(3星)", null)]
    public void NamesLoseTheirRarity(string read, string? name) => Assert.Equal(name, AzurPromiliaScreen.ParseName(read));

    [Theory]
    [InlineData("2026-12-17 21:33", "2026-12-17 21:33")]
    [InlineData("2026-12-1721:33", "2026-12-17 21:33")]
    [InlineData("2026-12一1721:33", "2026-12-17 21:33")]
    [InlineData("2026-12-1721:", null)]
    [InlineData("2026-13-17 21:33", null)]
    public void TimesNeedEveryDigit(string read, string? time) => Assert.Equal(time, AzurPromiliaScreen.ParseTime(read));

    [Theory]
    [InlineData("萬一刃入鞘", "一刃入鞘", true)]
    [InlineData("桃為契", "桃箋為契", true)]
    [InlineData("朧月綺彩", "朧月綺影", true)]
    [InlineData("一刃入鞘", "一刃入鞘", false)]
    [InlineData("緋影入懷", "桃箋為契", false)]
    public void BannersOneCharacterApartAreTheSame(string read, string known, bool apart) =>
        Assert.Equal(apart, AzurPromiliaScreen.OneApart(read, known));

    [Theory]
    [InlineData("2/14", "14", 2, 14)]
    [InlineData(".114", "14", 1, 14)]
    [InlineData("114", "14", 1, 14)]
    [InlineData("1014", "014", 10, 14)]
    [InlineData("4/4", "4", 4, 4)]
    [InlineData("44", "/4", 4, 4)]
    public void PageNumbersSurviveALostSlash(string whole, string count, int page, int total)
    {
        var number = AzurPromiliaScreen.ParsePageNumber(whole, count);

        Assert.NotNull(number);
        Assert.Equal((page, total), (number.Page, number.Total));
        Assert.Equal(page == total, number.IsLast);
    }

    /// <summary>Nothing before the count, or a page past the count, is no page number: the pager's count is used instead.</summary>
    [Theory]
    [InlineData("", "14")]
    [InlineData("14", "14")]
    [InlineData("154", "4")]
    [InlineData("2/14", "")]
    public void UnclearPageNumbersAreNotGuessed(string whole, string count)
    {
        var number = AzurPromiliaScreen.ParsePageNumber(whole, count);

        Assert.True(number is null || whole.Contains('/'));
        if (whole == "154")
        {
            Assert.Null(number);
        }
    }

    [Fact]
    public void BannerNamesKeepTheirOne() => Assert.Equal("一刃入鞘", AzurPromiliaScreen.ParseBanner("一刃入鞘"));

    [Theory]
    [InlineData("靈子", "靈子")]
    [InlineData("灵子", "靈子")]
    [InlineData("灵", "靈子")]
    [InlineData("子", "靈子")]
    [InlineData("角色", "角色")]
    [InlineData("00", null)]
    public void TypesAreOneOfTwo(string read, string? type) => Assert.Equal(type, AzurPromiliaScreen.ParseType(read));

    [Theory]
    [InlineData("U|D:1234567890123", "1234567890123")]
    [InlineData(":1234567890123", "1234567890123")]
    [InlineData("UID234567890123", "234567890123")]
    [InlineData("06-66697", null)]
    public void UserIdsAreTheLongestDigits(string read, string? id) => Assert.Equal(id, AzurPromiliaScreen.ParseUserId(read));

    /// <summary>OCR drops characters rather than inventing them, so the fuller reading wins over a repeated short one.</summary>
    [Fact]
    public void AFullerReadingWinsOverRepeatedDrops()
    {
        Assert.Equal("五穀豐登", AzurPromiliaScreen.Choose(new Dictionary<string, int> { ["五豐登"] = 2, ["五穀豐登"] = 1 }));
        Assert.Equal("1234567890123", AzurPromiliaScreen.Choose(new Dictionary<string, int> { ["234567890123"] = 2, ["1234567890123"] = 1 }));
        Assert.Equal("水境之靈", AzurPromiliaScreen.Choose(new Dictionary<string, int> { ["水境之靈"] = 3, ["水境之"] = 1 }));
        Assert.Null(AzurPromiliaScreen.Choose(new Dictionary<string, int>()));
    }

    [Fact]
    public void FiveStarsAreSortedByTheTypeColumn()
    {
        var game = AzurPromiliaDefinition.Instance;

        Assert.Equal("anima", game.InferCategory("斬盡妖影", "5★", "anima"));
        Assert.Equal("character", game.InferCategory("某角色", "5★", "character"));
        Assert.Equal("none", game.InferCategory("陪伴", "4★", "anima"));
        // Every 5★ counts, even when the type column could not be read.
        Assert.Equal("anima", game.InferCategory("新生", "5★", ""));
    }

    [Fact]
    public void TheTabsFollowTheGamesOrder() =>
        Assert.Equal(AzurPromiliaDefinition.Instance.Pools.Select(pool => pool.Id), AzurPromiliaScreen.TabPools);
}

public class PageDigitTests
{
    /// <summary>Samples of every large digit ship with the reader; the small ones cover what the counts so far have shown.</summary>
    [Fact]
    public void DigitSamplesAreBuiltIn()
    {
        var samples = PageDigits.Samples;

        Assert.Equal(Enumerable.Range(0, 10), samples.Where(sample => sample.Large).Select(sample => sample.Digit).Distinct().Order());
        Assert.NotEmpty(samples.Where(sample => !sample.Large));
        Assert.All(samples, sample => Assert.Equal(PageDigits.Columns * PageDigits.Rows, sample.Cells.Length));
    }

    [Fact]
    public void SamplesSurviveTheirTextForm()
    {
        var sample = PageDigits.Samples[0];

        var again = PageDigits.LoadSamples(PageDigits.Format(sample)).Single();

        Assert.Equal((sample.Large, sample.Digit), (again.Large, again.Digit));
        Assert.True(PageDigits.Score(sample.Cells, again.Cells) > 0.998);
    }

    [Theory]
    [InlineData("恒常观测", "恆常觀測")]
    [InlineData("胧月绮影", "朧月綺影")]
    [InlineData("涂山小玉", "塗山小玉")]
    [InlineData("飞行试验", "飛行試驗")]
    [InlineData("禁呪", "禁咒")]
    [InlineData("安睡吧，宝贝", "安睡吧，寶貝")]
    [InlineData("源千代", "源千代")]
    [InlineData("一刃入鞘", "一刃入鞘")]
    [InlineData("未知的新灵子", "未知的新灵子")]
    public void SimplifiedNamesAreReadBackToTraditional(string simplified, string traditional) =>
        Assert.Equal(traditional, SimplifiedNames.ToTraditional(simplified));

    [Fact]
    public void TheSimplifiedNamesAreLoaded() =>
        Assert.True(SimplifiedNames.Count > 60, $"Only {SimplifiedNames.Count} names were loaded.");
}
