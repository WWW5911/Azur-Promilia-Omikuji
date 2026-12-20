using System.Text.RegularExpressions;
using DemoGame;
using GachaKit.Localization;
using Xunit;

namespace GachaKit.Core.Tests;

public sealed partial class LocalizationTests
{
    [GeneratedRegex(@"(?:\bL|UiText\.Current)\[""([^""]+)""")]
    private static partial Regex CodeKey();

    [GeneratedRegex(@"\{(\d+)(?:[:,][^}]*)?\}")]
    private static partial Regex Slot();

    static LocalizationTests() => UiText.AddSource(DemoGameDefinition.Instance.ResourceAssembly);

    [Fact]
    public void BuiltInLanguagesHaveTheSameKeys()
    {
        var chinese = UiText.BuiltIn(UiText.Chinese).Keys.ToHashSet();
        var english = UiText.BuiltIn(UiText.English).Keys.ToHashSet();

        Assert.NotEmpty(chinese);
        Assert.Equal(chinese.Except(english).Order(StringComparer.Ordinal), []);
        Assert.Equal(english.Except(chinese).Order(StringComparer.Ordinal), []);
    }

    [Fact]
    public void TranslationsFillTheSameSlots()
    {
        var chinese = UiText.BuiltIn(UiText.Chinese);
        var english = UiText.BuiltIn(UiText.English);

        var mismatched = chinese.Keys.Where(english.ContainsKey)
            .Where(key => !Slots(chinese[key]).SetEquals(Slots(english[key])))
            .ToList();

        Assert.Equal(mismatched, []);
    }

    [Fact]
    public void EveryKeyTheFrameworkUsesExists()
    {
        var known = UiText.BuiltIn(UiText.Chinese);
        var used = Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "src"), "*.*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".cs", StringComparison.Ordinal) || path.EndsWith(".razor", StringComparison.Ordinal))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .SelectMany(path => CodeKey().Matches(File.ReadAllText(path)).Select(match => match.Groups[1].Value))
            .ToHashSet();

        Assert.True(used.Count > 100, $"Only {used.Count} keys were found, so the pattern likely no longer matches the code.");
        Assert.Equal(used.Where(key => !known.ContainsKey(key)).Order(StringComparer.Ordinal), []);
    }

    [Fact]
    public void TheGameNamesEveryPoolAndCategory()
    {
        var game = DemoGameDefinition.Instance;
        foreach (var code in UiText.BuiltInLanguages)
        {
            var text = UiText.BuiltIn(code);
            var keys = game.Pools.Select(pool => pool.LabelKey).Concat(game.AllCategories.Select(category => category.LabelKey));
            Assert.Equal(keys.Where(key => !text.ContainsKey(key)), []);
        }
    }

    [Fact]
    public void AGameOverridesFrameworkText()
    {
        Assert.Equal("S 角色／武器", UiText.Load(UiText.Chinese, null)["rarity.topTargets"]);
    }

    private static HashSet<string> Slots(string text) => Slot().Matches(text).Select(match => match.Groups[1].Value).ToHashSet();

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "GachaKit.sln")))
            {
                return directory.FullName;
            }
        }
        throw new DirectoryNotFoundException("GachaKit.sln not found");
    }
}
