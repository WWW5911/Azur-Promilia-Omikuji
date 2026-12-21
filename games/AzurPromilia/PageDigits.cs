using System.Globalization;
using GachaKit.Screen;

namespace AzurPromilia;

/// <summary>
/// Reads the page number under the history table by matching its digits against samples, since the display
/// face always draws them the same way and OCR reads it poorly. The current page is large and bold and ends at a
/// thin grey slash; the page count is small and starts after it. Ink is taken only where it is darker than the
/// slash, inside a band that leaves out the decoration below and the dotted lines beside.
/// </summary>
public static class PageDigits
{
    public const int Columns = 16;
    public const int Rows = 24;

    /// <summary>Below this score a glyph is not trusted, and the page number is left to OCR.</summary>
    public const double MinimumScore = 0.82;

    /// <summary>From the top of the large digits down to their baseline, above the decoration under them.</summary>
    private static readonly DesignRect Band = new(1980, 1505, 260, 75);

    /// <summary>
    /// The slash, the same on every page: a thin line through these two points. Pixels this near it are not ink,
    /// so it neither joins the digits beside it nor passes for a digit itself.
    /// </summary>
    private static readonly (double X, double Y) SlashA = (2091, 1570);
    private static readonly (double X, double Y) SlashB = (2145, 1521);
    private const double SlashHalfWidth = 3.5;

    /// <summary>Darker than the grey slash and anything in the background.</summary>
    private const int InkLuma = 90;

    /// <summary>Glyphs taller than this share of the band are the large current page; shorter ones the count.</summary>
    private const double LargeShare = 0.5;

    /// <summary>A glyph found in the page number, its ink scaled to <see cref="Columns"/>×<see cref="Rows"/>.</summary>
    public sealed record Glyph(bool Large, double[] Cells, int Left, int Width = 0, int Top = 0, int Height = 0);

    public sealed record Sample(bool Large, int Digit, double[] Cells);

    private static readonly Lazy<IReadOnlyList<Sample>> BuiltIn = new(() => LoadSamples(
        typeof(PageDigits).Assembly.GetManifestResourceStream("pagedigits.txt") is { } stream ? new StreamReader(stream).ReadToEnd() : ""));

    public static IReadOnlyList<Sample> Samples => BuiltIn.Value;

    /// <summary>The glyphs left to right, with the dots, slash and decoration left out.</summary>
    public static IReadOnlyList<Glyph> Segment(ScreenImage image)
    {
        var band = AzurPromiliaScreen.Layout.Map(Band, image);
        var layout = AzurPromiliaScreen.Layout;
        var scale = Math.Min(image.Width / layout.DesignWidth, image.Height / layout.DesignHeight);
        var left = (image.Width - (layout.DesignWidth * scale)) / 2;
        var top = (image.Height - (layout.DesignHeight * scale)) / 2;
        var slope = (SlashB.Y - SlashA.Y) / (SlashB.X - SlashA.X);
        bool OnSlash(int x, int y)
        {
            var designX = (x - left) / scale;
            var designY = (y - top) / scale;
            return designX >= SlashA.X - 15 && designX <= SlashB.X + 25
                && Math.Abs(designY - (SlashA.Y + (slope * (designX - SlashA.X)))) <= SlashHalfWidth;
        }
        // A small window blurs the slash over more of its neighbours, so it is masked a little wider there.
        var slashWidth = SlashHalfWidth + (0.6 / scale);
        bool OnSlashScaled(int x, int y)
        {
            var designX = (x - left) / scale;
            var designY = (y - top) / scale;
            return designX >= SlashA.X - 15 && designX <= SlashB.X + 25
                && Math.Abs(designY - (SlashA.Y + (slope * (designX - SlashA.X)))) <= slashWidth;
        }
        bool Ink(int x, int y) => image.Luma(x, y) < InkLuma && !OnSlashScaled(x, y);
        var glyphs = new List<Glyph>();
        var x0 = -1;
        for (var x = band.X; x <= band.Right; x++)
        {
            var any = false;
            if (x < band.Right)
            {
                for (var y = band.Y; y < band.Bottom && !any; y++)
                {
                    any = Ink(x, y);
                }
            }
            if (any && x0 < 0)
            {
                x0 = x;
            }
            else if (!any && x0 >= 0)
            {
                var glyphTop = band.Bottom;
                var bottom = band.Y - 1;
                for (var cx = x0; cx < x; cx++)
                {
                    for (var y = band.Y; y < band.Bottom; y++)
                    {
                        if (Ink(cx, y))
                        {
                            glyphTop = Math.Min(glyphTop, y);
                            bottom = Math.Max(bottom, y);
                        }
                    }
                }
                var height = bottom - glyphTop + 1;
                // Dots of the dotted lines and specks are far shorter than the smaller digits.
                if (height >= band.Height * 0.25)
                {
                    glyphs.Add(new Glyph(height >= band.Height * LargeShare, Cells(image, new PixelRect(x0, glyphTop, x - x0, height), OnSlashScaled), x0, x - x0, glyphTop, height));
                }
                x0 = -1;
            }
        }
        return glyphs;
    }

    /// <summary>
    /// How dark each cell of the glyph's box is, from 0 for the background to 1 for full ink. Darkness rather than
    /// ink or no ink keeps the thin, anti-aliased strokes of a small window, where digits are a few pixels wide.
    /// </summary>
    private static double[] Cells(ScreenImage image, PixelRect box, Func<int, int, bool> onSlash)
    {
        const double background = 215;
        const double full = 40;
        var cells = new double[Columns * Rows];
        for (var row = 0; row < Rows; row++)
        {
            for (var column = 0; column < Columns; column++)
            {
                var left = box.X + (box.Width * column / Columns);
                var right = Math.Max(left + 1, box.X + (box.Width * (column + 1) / Columns));
                var top = box.Y + (box.Height * row / Rows);
                var bottom = Math.Max(top + 1, box.Y + (box.Height * (row + 1) / Rows));
                var darkness = 0.0;
                var total = 0;
                for (var y = top; y < bottom; y++)
                {
                    for (var x = left; x < right; x++)
                    {
                        total++;
                        if (!onSlash(x, y))
                        {
                            darkness += Math.Clamp((background - image.Luma(x, y)) / (background - full), 0, 1);
                        }
                    }
                }
                cells[(row * Columns) + column] = darkness / total;
            }
        }
        return cells;
    }

    /// <summary>1 for identical ink, falling as the cells differ.</summary>
    public static double Score(double[] a, double[] b) => 1 - (a.Zip(b).Sum(pair => Math.Abs(pair.First - pair.Second)) / a.Length);

    /// <summary>
    /// The page number, when every glyph matches a sample well. A small digit with no small sample of its own is
    /// matched against the large ones, which share its shapes.
    /// </summary>
    public static ScreenPageNumber? Read(ScreenImage image, IReadOnlyList<Sample>? samples = null)
    {
        samples ??= Samples;
        if (samples.Count == 0)
        {
            return null;
        }
        var glyphs = Segment(image);
        var large = glyphs.Where(glyph => glyph.Large).OrderBy(glyph => glyph.Left).ToList();
        var small = glyphs.Where(glyph => !glyph.Large).OrderBy(glyph => glyph.Left).ToList();
        if (large.Count is 0 or > 3 || small.Count is 0 or > 3 || large[^1].Left > small[0].Left)
        {
            return null;
        }
        var page = Number(large, samples);
        var total = Number(small, samples);
        return page is { } p && total is { } t && p >= 1 && p <= t ? new ScreenPageNumber(p, t) : null;
    }

    private static int? Number(List<Glyph> glyphs, IReadOnlyList<Sample> samples)
    {
        var value = 0;
        foreach (var glyph in glyphs)
        {
            var ownSize = samples.Where(sample => sample.Large == glyph.Large).ToList();
            var candidates = ownSize.Concat(samples.Where(sample => sample.Large != glyph.Large && ownSize.All(own => own.Digit != sample.Digit)));
            var best = candidates.Select(sample => (sample.Digit, Score: Score(sample.Cells, glyph.Cells))).MaxBy(match => match.Score);
            if (best.Score < MinimumScore)
            {
                return null;
            }
            value = (value * 10) + best.Digit;
        }
        return value;
    }

    /// <summary>Samples as text: one per line, "L" or "S", the digit, and the cells as two-digit hex.</summary>
    public static IReadOnlyList<Sample> LoadSamples(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split(' '))
            .Where(parts => parts.Length == 3)
            .Select(parts => new Sample(parts[0] == "L", int.Parse(parts[1], CultureInfo.InvariantCulture),
                Convert.FromHexString(parts[2]).Select(value => value / 255.0).ToArray()))
            .ToList();

    public static string Format(Sample sample) =>
        $"{(sample.Large ? "L" : "S")} {sample.Digit} {Convert.ToHexString(sample.Cells.Select(value => (byte)Math.Round(value * 255)).ToArray())}";
}
