using System.Globalization;
using System.Text.RegularExpressions;
using GachaKit.Model;
using GachaKit.Screen;

namespace AzurPromilia;

/// <summary>
/// The 歷史記錄 tab of the observation screen. The left column lists the five pools, the selected one in a dark
/// pill; the table shows five rows of 類型, 名稱 such as 陪伴(4星), 卡池名稱 and 抽卡時間 to the minute, newest
/// first; the player turns pages with the arrows below it. Positions were measured on a 3840×2160 window.
/// </summary>
/// <remarks>
/// Names carry their rarity, and the game colours them by it as well: orange for 5★, purple for 4★, grey
/// for 3★. The colour decides when the digit is misread, which Windows OCR often does with the 3. Times are in
/// the server's time zone, as the screen says.
/// A client in simplified Chinese, such as the Japanese one under a simplified fan translation, is taken to draw
/// the same screen in simplified characters, 灵子 for 靈子 and 恒常观测 for 恆常觀測; its names are read back to
/// the traditional ones (<see cref="SimplifiedNames"/>), so its records are the same as the traditional client's.
/// No capture of such a client has been checked yet.
/// </remarks>
public sealed partial class AzurPromiliaScreen : IHistoryScreen
{
    public static readonly ScreenLayout Layout = new(3840, 2160);

    /// <summary>The pool tabs from top to bottom, as the game lists them.</summary>
    public static readonly IReadOnlyList<string> TabPools =
    [
        AzurPromiliaDefinition.LimitedCharacter.Id,
        AzurPromiliaDefinition.LimitedAnima.Id,
        AzurPromiliaDefinition.Beginner.Id,
        AzurPromiliaDefinition.StandardCharacter.Id,
        AzurPromiliaDefinition.StandardAnima.Id,
    ];

    internal const int RowCount = 5;
    private const double TableLeft = 979;
    private const double TableRight = 3224;
    private const double FirstRowTop = 895;
    private const double RowHeight = 105.6;
    private static readonly double[] ColumnEdges = [TableLeft, 1260, 2054, 2621, TableRight];
    private static readonly double[] TabCentres = [806, 933, 1060, 1187, 1313];

    private static readonly DesignRect HeaderBar = new(1000, 845, 2200, 40);
    private static readonly DesignRect HistoryTab = new(1950, 550, 650, 70);
    private static readonly DesignRect DetailsTab = new(1250, 550, 600, 70);
    private static readonly DesignRect TableBody = new(TableLeft, FirstRowTop, TableRight - TableLeft, RowHeight * RowCount);

    /// <summary>The page number under the table, a large current page, a slash and a small page count.</summary>
    private static readonly DesignRect PageNumber = new(2000, 1495, 200, 115);

    /// <summary>The page number with room for two- and three-digit pages, and its right part, where the page count sits.</summary>
    private static readonly DesignRect PageNumberWide = new(1940, 1495, 320, 115);
    private static readonly DesignRect PageCount = new(2112, 1495, 120, 115);
    /// <summary>The digits after UID:, which OCR otherwise reads together with the 3 that follows it.</summary>
    private static readonly DesignRect UserIdArea = new(330, 2108, 300, 48);

    /// <summary>Ways to read a cell. Each fixes misses the others make.</summary>
    private static readonly (double Scale, bool Binarize)[] Attempts = [(3, false), (2, false), (1.5, true), (2.5, true), (2.5, false), (3, true), (1.5, false)];

    /// <summary>The type column's two short words are the hardest to read, so it gets more tries.</summary>
    private static readonly (double Scale, bool Binarize)[] TypeAttempts = [.. Attempts, (1, false), (2, true)];

    /// <summary>Binarizing loses the UID's thin digits.</summary>
    private static readonly (double Scale, bool Binarize)[] UserIdAttempts = [(1, false), (2.5, false), (3, false), (1.5, false), (2, false)];

    public string ProcessName => "AzurPromilia";

    /// <summary>
    /// The traditional Chinese client, then the simplified one. Windows ships each OCR with its language pack;
    /// either reads the other script's common characters, so whichever is installed is better than none.
    /// </summary>
    public IReadOnlyList<string> TextLanguages => ["zh-Hant-TW", "zh-Hant", "zh-TW", "zh-Hans-CN", "zh-Hans", "zh-CN"];

    public ScreenView? Locate(ScreenImage image)
    {
        // The table header and the selected 歷史記錄 pill are dark on the panel's light grey.
        var header = image.MeanLuma(Layout.Map(HeaderBar, image));
        var history = image.MeanLuma(Layout.Map(HistoryTab, image));
        var details = image.MeanLuma(Layout.Map(DetailsTab, image));
        if (header > 140 || history > 120 || details < 170)
        {
            return null;
        }
        var tabs = TabCentres.Select(centre => image.MeanLuma(Layout.Map(new DesignRect(600, centre - 28, 250, 56), image))).ToList();
        var darkest = tabs.IndexOf(tabs.Min());
        var others = tabs.Where((_, index) => index != darkest).ToList();
        if (others.Min() - tabs[darkest] < 40)
        {
            return null;
        }
        return new ScreenView(TabPools[darkest], ScreenThumbnail.Of(image,
            (Layout.Map(TableBody, image), ScreenThumbnail.Columns, ScreenThumbnail.Rows),
            (Layout.Map(PageNumber, image), 24, 16)));
    }

    /// <summary>From the pool tabs and the 歷史記錄 pill down to the page number, and the UID in the corner.</summary>
    private static readonly DesignRect WatchedPanel = new(480, 540, 2760, 1080);

    public IReadOnlyList<PixelRect> WatchAreas(int width, int height) =>
        [Layout.Map(WatchedPanel, width, height), Layout.Map(UserIdArea, width, height)];

    public IReadOnlyList<PixelRect> ReadAreas(ScreenImage image) =>
        [Layout.Map(new DesignRect(TableLeft, FirstRowTop, TableRight - TableLeft, RowHeight * RowCount), image), Layout.Map(UserIdArea, image), Layout.Map(PageNumberWide, image)];

    /// <summary>
    /// For OCR, the display face loses the slash: 1/14 reads as 114. The page count alone, read from the right, tells
    /// where the current page ends: what is left before it is the current page.
    /// </summary>
    public ScreenPageNumber? QuickPageNumber(ScreenImage image) => PageDigits.Read(image);

    public async Task<ScreenPageNumber?> ReadPageNumberAsync(ScreenImage image, ITextRecognizer text, CancellationToken cancellation = default)
    {
        // The display face is drawn the same way every time, so its digits are matched against samples first;
        // OCR, which often loses the slash, is the fallback for a digit no sample matches.
        if (PageDigits.Read(image) is { } matched)
        {
            return matched;
        }
        var lines = await text.ReadLinesAsync(image, [Layout.Map(PageNumberWide, image), Layout.Map(PageCount, image)], cancellation);
        return ParsePageNumber(lines[0], lines[1]);
    }

    internal static ScreenPageNumber? ParsePageNumber(string whole, string countPart)
    {
        static string Digits(string value) => new(value.Where(char.IsAsciiDigit).ToArray());
        int page, total;
        var parts = whole.Split('/', '／');
        if (parts.Length == 2 && Digits(parts[0]) is { Length: > 0 } left && Digits(parts[1]) is { Length: > 0 } right)
        {
            page = int.Parse(left);
            total = int.Parse(right);
        }
        else
        {
            // The count's crop may catch the end of a two-digit page or the slash: keep what follows them.
            var count = Digits(countPart.Split('/', '／')[^1]).TrimStart('0');
            var digits = Digits(whole);
            if (count.Length == 0 || digits.Length <= count.Length || !digits.EndsWith(count, StringComparison.Ordinal))
            {
                return null;
            }
            page = int.Parse(digits[..^count.Length]);
            total = int.Parse(count);
        }
        return page >= 1 && page <= total && total <= 999 ? new ScreenPageNumber(page, total) : null;
    }

    /// <summary>Banner names read so far, and how often, to correct a one-character slip against.</summary>
    private readonly Dictionary<string, int> _bannersSeen = [];

    /// <summary>The banners the game's event table starts with, known before anything is read.</summary>
    private static readonly IReadOnlyList<string> SeedBanners = LoadSeedBanners();

    public async Task<IReadOnlyList<PullRow>?> ReadRowsAsync(ScreenImage image, ScreenView view, ITextRecognizer text, CancellationToken cancellation = default)
    {
        var rows = await ReadRowsUncorrectedAsync(image, view, text, cancellation);
        if (rows is not null)
        {
            CorrectBanners(rows);
        }
        return rows;
    }

    /// <summary>
    /// A banner name is a handful of known ones. OCR now and then adds or drops a character on a highlighted row,
    /// as 萬一刃入鞘 for 一刃入鞘 or 桃為契 for 桃箋為契; such a reading one character off a single known name
    /// is taken for that name. Known names are the seeded events, names read twice or more, and the page's others.
    /// </summary>
    private void CorrectBanners(IReadOnlyList<PullRow> rows)
    {
        lock (_bannersSeen)
        {
            var onPage = rows.Select(row => row.EventId).OfType<string>().ToList();
            var known = SeedBanners
                .Concat(_bannersSeen.Where(entry => entry.Value >= 2).Select(entry => entry.Key))
                .Concat(onPage.GroupBy(name => name).Where(group => group.Count() >= 2).Select(group => group.Key))
                .ToHashSet();
            foreach (var row in rows)
            {
                if (row.EventId is { } read && !known.Contains(read) && known.Where(name => OneApart(read, name)).ToList() is [var only])
                {
                    row.EventId = only;
                }
            }
            foreach (var name in rows.Select(row => row.EventId).OfType<string>())
            {
                _bannersSeen[name] = _bannersSeen.GetValueOrDefault(name) + 1;
            }
        }
    }

    /// <summary>One character added, dropped or changed.</summary>
    internal static bool OneApart(string a, string b)
    {
        if (a == b || Math.Abs(a.Length - b.Length) > 1)
        {
            return false;
        }
        if (a.Length == b.Length)
        {
            return a.Zip(b).Count(pair => pair.First != pair.Second) == 1;
        }
        var (longer, shorter) = a.Length > b.Length ? (a, b) : (b, a);
        return Enumerable.Range(0, longer.Length).Any(skip => longer.Remove(skip, 1) == shorter);
    }

    private static IReadOnlyList<string> LoadSeedBanners()
    {
        using var stream = typeof(AzurPromiliaScreen).Assembly.GetManifestResourceStream("mappings.events.csv");
        if (stream is null)
        {
            return [];
        }
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n').Skip(1)
            .Select(line => line.Split(',')[0].Trim().TrimStart('\uFEFF'))
            .Where(name => name.Length > 0)
            .ToList();
    }

    private async Task<IReadOnlyList<PullRow>?> ReadRowsUncorrectedAsync(ScreenImage image, ScreenView view, ITextRecognizer text, CancellationToken cancellation)
    {
        // A short last page leaves its lower rows empty, and nothing follows an empty row.
        var filled = Enumerable.Range(0, RowCount).TakeWhile(index => HasInk(image, Cell(image, index, 1))).ToList();
        if (text.Precise)
        {
            return await ReadPreciselyAsync(image, view, filled, text, cancellation);
        }
        // Rows are read at once: OCR waits on itself more than on the processor.
        var rows = await Task.WhenAll(filled.Select(index => ReadRowAsync(image, index, text, cancellation)));
        if (rows.Length == 0 || rows.Any(row => row is null))
        {
            return null;
        }
        foreach (var row in rows)
        {
            row!.PoolId = view.PoolId;
        }
        return rows!;
    }

    public async Task<string?> ReadUserIdAsync(ScreenImage image, ITextRecognizer text, CancellationToken cancellation = default)
    {
        return await AgreeAsync(image, Layout.Map(UserIdArea, image), text, ParseUserId, UserIdAttempts, cancellation);
    }

    /// <summary>Every cell of the page in one batch, each read once, for a recognizer that reads this font reliably.</summary>
    private static async Task<IReadOnlyList<PullRow>?> ReadPreciselyAsync(ScreenImage image, ScreenView view, List<int> filled, ITextRecognizer text, CancellationToken cancellation)
    {
        if (filled.Count == 0)
        {
            return null;
        }
        var cells = filled.SelectMany(index => Enumerable.Range(0, 4).Select(column => Cell(image, index, column))).ToList();
        var lines = await text.ReadLinesAsync(image, cells, cancellation);
        var rows = new List<PullRow>();
        for (var i = 0; i < filled.Count; i++)
        {
            var row = BuildRow(image, filled[i], ParseType(lines[i * 4]), ParseName(lines[(i * 4) + 1]), ParseBanner(lines[(i * 4) + 2]), ParseTime(lines[(i * 4) + 3]));
            if (row is null)
            {
                return null;
            }
            row.PoolId = view.PoolId;
            rows.Add(row);
        }
        return rows;
    }

    private async Task<PullRow?> ReadRowAsync(ScreenImage image, int index, ITextRecognizer text, CancellationToken cancellation)
    {
        var nameTask = AgreeAsync(image, Cell(image, index, 1), text, ParseName, Attempts, cancellation);
        var timeTask = AgreeAsync(image, Cell(image, index, 3), text, ParseTime, Attempts, cancellation);
        var bannerTask = AgreeAsync(image, Cell(image, index, 2), text, ParseBanner, Attempts, cancellation);
        var typeTask = AgreeAsync(image, Cell(image, index, 0), text, ParseType, TypeAttempts, cancellation);
        return BuildRow(image, index, await typeTask, await nameTask, await bannerTask, await timeTask);
    }

    private static PullRow? BuildRow(ScreenImage image, int index, string? type, string? name, string? banner, string? time)
    {
        if (name is null || time is null)
        {
            return null;
        }
        var rank = RankByColour(image, Cell(image, index, 1));
        var parsedTime = DateTime.ParseExact(time, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        var row = new PullRow
        {
            Page = 0,
            TimestampKey = time,
            Timestamp = parsedTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            RewardId = SimplifiedNames.ToTraditional(name),
            RewardName = SimplifiedNames.ToTraditional(name),
            Rank = rank,
            RewardType = type switch
            {
                "角色" => "character",
                "靈子" => "anima",
                _ => "",
            },
            EventId = banner is null ? null : SimplifiedNames.ToTraditional(banner),
        };
        row.Extra["type_text"] = type ?? "";
        return row;
    }

    /// <summary>
    /// Reads a cell in several ways and picks the reading most of them support. OCR drops characters far more
    /// often than it invents them, so a reading also counts the shorter readings it contains: 五穀豐登 wins over
    /// 五豐登. Stops as soon as one reading has the support of two.
    /// </summary>
    private static async Task<string?> AgreeAsync(ScreenImage image, PixelRect cell, ITextRecognizer text, Func<string, string?> parse,
        (double Scale, bool Binarize)[] attempts, CancellationToken cancellation)
    {
        if (text.Precise)
        {
            // One reading from a recognizer that reads this font reliably; a second could only repeat it.
            return parse(await text.ReadAsync(image, cell, 1, false, cancellation));
        }
        var votes = new Dictionary<string, int>();
        foreach (var (scale, binarize) in attempts)
        {
            if (parse(await text.ReadAsync(image, cell, scale, binarize, cancellation)) is not { } value)
            {
                continue;
            }
            votes[value] = votes.GetValueOrDefault(value) + 1;
            if (votes.Keys.Any(candidate => Support(votes, candidate) >= 2))
            {
                break;
            }
        }
        return Choose(votes);
    }

    private static int Support(IReadOnlyDictionary<string, int> votes, string candidate) =>
        votes.Where(other => Contains(candidate, other.Key)).Sum(other => other.Value);

    internal static string? Choose(IReadOnlyDictionary<string, int> votes) =>
        votes.Count == 0 ? null
        : votes.Keys
            .Select(candidate => (Candidate: candidate, Support: Support(votes, candidate)))
            .OrderByDescending(entry => entry.Support)
            .ThenByDescending(entry => entry.Candidate.Length)
            .First().Candidate;

    /// <summary>Whether every character of <paramref name="part"/> appears in <paramref name="whole"/>, in order.</summary>
    internal static bool Contains(string whole, string part)
    {
        var at = 0;
        foreach (var character in part)
        {
            at = whole.IndexOf(character, at);
            if (at < 0)
            {
                return false;
            }
            at++;
        }
        return true;
    }

    internal static string? ParseName(string read)
    {
        var line = Normalize(read);
        var match = NamePattern().Match(line);
        return match.Success && match.Groups[1].Value.Length > 0 ? match.Groups[1].Value : null;
    }

    internal static string? ParseTime(string read)
    {
        // In a date, OCR takes the hyphen for 一; elsewhere 一 is a real character, as in 一刃入鞘.
        var match = TimePattern().Match(Normalize(read).Replace('一', '-'));
        if (!match.Success)
        {
            return null;
        }
        var value = $"{match.Groups[1].Value}-{match.Groups[2].Value}-{match.Groups[3].Value} {match.Groups[4].Value}:{match.Groups[5].Value}";
        return DateTime.TryParseExact(value, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? value : null;
    }

    /// <summary>The longest run of digits: the UID: before it is often misread, the digits rarely.</summary>
    internal static string? ParseUserId(string read) =>
        DigitRun().Matches(read.Replace(" ", "")).Select(match => match.Value).OrderByDescending(value => value.Length).FirstOrDefault();

    internal static string? ParseBanner(string read)
    {
        var line = Normalize(read);
        return line.Length >= 2 && !line.Any(char.IsDigit) ? line : null;
    }

    internal static string? ParseType(string read)
    {
        var line = Normalize(read);
        return line.Contains('角') || line.Contains('色') ? "角色"
            : line.Contains('靈') || line.Contains('灵') || line.Contains('子') ? "靈子"
            : null;
    }

    /// <summary>5★ names are orange, 4★ purple, and 3★ grey, which no reading of the digit can get wrong.</summary>
    internal static string RankByColour(ScreenImage image, PixelRect cell)
    {
        long red = 0, green = 0, blue = 0;
        var count = 0;
        for (var y = cell.Y; y < cell.Bottom; y += 2)
        {
            for (var x = cell.X; x < cell.Right; x += 2)
            {
                var (r, g, b) = image.Pixel(x, y);
                if (Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) > 80)
                {
                    red += r;
                    green += g;
                    blue += b;
                    count++;
                }
            }
        }
        if (count < 20)
        {
            return "3★";
        }
        return red > blue ? "5★" : "4★";
    }

    private static bool HasInk(ScreenImage image, PixelRect cell)
    {
        var background = image.MeanLuma(cell);
        var ink = 0;
        for (var y = cell.Y; y < cell.Bottom; y += 2)
        {
            for (var x = cell.X; x < cell.Right; x += 2)
            {
                if (image.Luma(x, y) < background - 40)
                {
                    ink++;
                }
            }
        }
        return ink > 30;
    }

    private static PixelRect Cell(ScreenImage image, int row, int column)
    {
        var top = FirstRowTop + (row * RowHeight);
        var left = ColumnEdges[column];
        var right = ColumnEdges[column + 1];
        return Layout.Map(new DesignRect(left + 10, top + 8, right - left - 20, RowHeight - 16), image);
    }

    /// <summary>OCR's usual slips with this font: full-width brackets, and spaces between characters.</summary>
    private static string Normalize(string read) =>
        read.Replace('（', '(').Replace('）', ')').Replace('《', '(').Replace('》', ')').Replace('丨', '|')
            .Replace(" ", "").Replace("\n", "").Trim();

    [GeneratedRegex(@"^([^\(\)\d]+?)\(?\d?星?\)?$")]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"(20\d{2})\D?(\d{2})\D?(\d{2})\D*?(\d{2})\D?(\d{2})")]
    private static partial Regex TimePattern();

    [GeneratedRegex(@"\d{8,}")]
    private static partial Regex DigitRun();
}
