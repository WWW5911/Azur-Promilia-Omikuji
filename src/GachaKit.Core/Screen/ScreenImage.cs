namespace GachaKit.Screen;

/// <summary>A rectangle in an image's pixels.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
}

/// <summary>A rectangle measured on a game window of its design size.</summary>
public readonly record struct DesignRect(double X, double Y, double Width, double Height);

/// <summary>
/// A captured frame of a game window, as 32-bit BGRA rows from the top. A frame can keep just the regions a
/// reader needs (<see cref="Keep"/>), with coordinates unchanged; pixels outside them read as black.
/// </summary>
public sealed class ScreenImage
{
    private readonly (PixelRect Area, byte[] Bgra)[] _patches;

    public ScreenImage(int width, int height, byte[] bgra)
    {
        if (bgra.Length != width * height * 4)
        {
            throw new ArgumentException("the pixels do not fill the image", nameof(bgra));
        }
        Width = width;
        Height = height;
        _patches = [(new PixelRect(0, 0, width, height), bgra)];
    }

    /// <summary>A frame of this size that holds only these regions, each as BGRA rows.</summary>
    public static ScreenImage FromRegions(int width, int height, IEnumerable<(PixelRect Area, byte[] Bgra)> regions) =>
        new(width, height, regions.Select(region => region.Bgra.Length == region.Area.Width * region.Area.Height * 4
            ? region
            : throw new ArgumentException("the pixels do not fill the region", nameof(regions))).ToArray());

    private ScreenImage(int width, int height, (PixelRect, byte[])[] patches)
    {
        Width = width;
        Height = height;
        _patches = patches;
    }

    public int Width { get; }
    public int Height { get; }

    /// <summary>The bytes this frame holds, for keeping queued frames small.</summary>
    public long StoredBytes => _patches.Sum(patch => (long)patch.Bgra.Length);

    /// <summary>A copy that holds only these regions, for keeping a frame to read later.</summary>
    public ScreenImage Keep(params PixelRect[] regions)
    {
        var patches = regions.Select(Clip).Where(area => area.Width > 0 && area.Height > 0).Select(area =>
        {
            var copy = new byte[area.Width * area.Height * 4];
            for (var y = 0; y < area.Height; y++)
            {
                for (var x = 0; x < area.Width; x++)
                {
                    var (r, g, b) = Pixel(area.X + x, area.Y + y);
                    var i = ((y * area.Width) + x) * 4;
                    copy[i] = b;
                    copy[i + 1] = g;
                    copy[i + 2] = r;
                    copy[i + 3] = 255;
                }
            }
            return (area, copy);
        }).ToArray();
        return new ScreenImage(Width, Height, patches);
    }

    /// <summary>A region's pixels as BGRA rows, for work that touches every pixel. Parts not held read as black.</summary>
    public byte[] Copy(PixelRect region)
    {
        var area = Clip(region);
        var output = new byte[area.Width * area.Height * 4];
        foreach (var (patch, bgra) in _patches)
        {
            var left = Math.Max(area.X, patch.X);
            var right = Math.Min(area.Right, patch.Right);
            var top = Math.Max(area.Y, patch.Y);
            var bottom = Math.Min(area.Bottom, patch.Bottom);
            if (left >= right || top >= bottom)
            {
                continue;
            }
            for (var y = top; y < bottom; y++)
            {
                Buffer.BlockCopy(bgra, (((y - patch.Y) * patch.Width) + left - patch.X) * 4, output, (((y - area.Y) * area.Width) + left - area.X) * 4, (right - left) * 4);
            }
        }
        return output;
    }

    public (byte R, byte G, byte B) Pixel(int x, int y)
    {
        foreach (var (area, bgra) in _patches)
        {
            if (x >= area.X && x < area.Right && y >= area.Y && y < area.Bottom)
            {
                var i = (((y - area.Y) * area.Width) + x - area.X) * 4;
                return (bgra[i + 2], bgra[i + 1], bgra[i]);
            }
        }
        return (0, 0, 0);
    }

    /// <summary>Brightness from 0 to 255, weighted as the eye sees it.</summary>
    public int Luma(int x, int y)
    {
        var (r, g, b) = Pixel(x, y);
        return ((r * 30) + (g * 59) + (b * 11)) / 100;
    }

    /// <summary>The average brightness of a region, sampling every few pixels.</summary>
    public double MeanLuma(PixelRect region)
    {
        var area = Clip(region);
        if (area.Width <= 0 || area.Height <= 0)
        {
            return 0;
        }
        var step = Math.Max(1, Math.Min(area.Width, area.Height) / 24);
        long sum = 0;
        var count = 0;
        for (var y = area.Y; y < area.Bottom; y += step)
        {
            for (var x = area.X; x < area.Right; x += step)
            {
                sum += Luma(x, y);
                count++;
            }
        }
        return count == 0 ? 0 : (double)sum / count;
    }

    public PixelRect Clip(PixelRect region)
    {
        var x = Math.Clamp(region.X, 0, Width);
        var y = Math.Clamp(region.Y, 0, Height);
        return new PixelRect(x, y, Math.Clamp(region.Right, x, Width) - x, Math.Clamp(region.Bottom, y, Height) - y);
    }
}

/// <summary>
/// Maps a game's design coordinates onto a window of any size. The game is assumed to scale its interface
/// with the window and keep it centred when the window's shape differs from the design's.
/// </summary>
public sealed record ScreenLayout(double DesignWidth, double DesignHeight)
{
    public PixelRect Map(DesignRect rect, int width, int height)
    {
        var scale = Math.Min(width / DesignWidth, height / DesignHeight);
        var left = (width - (DesignWidth * scale)) / 2;
        var top = (height - (DesignHeight * scale)) / 2;
        return new PixelRect(
            (int)Math.Round(left + (rect.X * scale)),
            (int)Math.Round(top + (rect.Y * scale)),
            (int)Math.Round(rect.Width * scale),
            (int)Math.Round(rect.Height * scale));
    }

    public PixelRect Map(DesignRect rect, ScreenImage image) => Map(rect, image.Width, image.Height);
}

/// <summary>
/// Small greyscale copies of a few regions, to tell one page of a history from another without reading it.
/// Two frames of the same page match cell for cell; another page, even one whose rows look much alike,
/// changes a few percent of the cells by far more than noise does.
/// </summary>
/// <remarks>
/// Averages hide such differences: on a 3840×2160 window, pages 1 and 2 of one ten-pull differed by 2.5 grey
/// levels on average but in 2.5% of cells by more than 16 levels, while two frames of one page differed in none.
/// </remarks>
public sealed class ScreenThumbnail
{
    public const int Columns = 192;
    public const int Rows = 40;

    /// <summary>How far a cell may drift before it counts as changed.</summary>
    public const int CellTolerance = 16;

    /// <summary>The share of a part's cells that may change while it still shows the same thing.</summary>
    public const double SameFraction = 0.002;

    private readonly byte[][] _parts;

    public ScreenThumbnail(params byte[][] parts)
    {
        _parts = parts.Length > 0 && parts.All(part => part.Length > 0) ? parts : throw new ArgumentException("a thumbnail needs cells", nameof(parts));
    }

    /// <summary>One region at the default size.</summary>
    public static ScreenThumbnail Of(ScreenImage image, PixelRect region) => new(Sample(image, region, Columns, Rows));

    /// <summary>Several regions, such as a table and its page number, each compared on its own.</summary>
    public static ScreenThumbnail Of(ScreenImage image, params (PixelRect Region, int Columns, int Rows)[] parts) =>
        new(parts.Select(part => Sample(image, part.Region, part.Columns, part.Rows)).ToArray());

    public static byte[] Sample(ScreenImage image, PixelRect region, int columns, int rows)
    {
        var area = image.Clip(region);
        var cells = new byte[columns * rows];
        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                var cell = new PixelRect(
                    area.X + (area.Width * column / columns),
                    area.Y + (area.Height * row / rows),
                    Math.Max(1, area.Width / columns),
                    Math.Max(1, area.Height / rows));
                cells[(row * columns) + column] = (byte)Math.Round(image.MeanLuma(cell));
            }
        }
        return cells;
    }

    /// <summary>The share of all cells that changed by more than <see cref="CellTolerance"/>.</summary>
    public double Distance(ScreenThumbnail other) =>
        (double)_parts.Zip(other._parts).Sum(pair => Changed(pair.First, pair.Second)) / _parts.Sum(part => part.Length);

    public bool SameAs(ScreenThumbnail other) =>
        _parts.Length == other._parts.Length
        && _parts.Zip(other._parts).All(pair => pair.First.Length == pair.Second.Length && Changed(pair.First, pair.Second) <= Math.Max(2, pair.First.Length * SameFraction));

    private static int Changed(byte[] a, byte[] b)
    {
        var changed = 0;
        for (var i = 0; i < a.Length; i++)
        {
            if (Math.Abs(a[i] - b[i]) > CellTolerance)
            {
                changed++;
            }
        }
        return changed;
    }
}
