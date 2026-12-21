using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace GachaKit.Screen.Windows;

/// <summary>
/// Windows OCR, which ships with Windows and reads the languages whose packs are installed. It misses short
/// text on a plain background more often than long text, so each region is copied onto a margin of its own
/// background before reading.
/// </summary>
public sealed class WindowsTextRecognizer : ITextRecognizer
{
    private const int Margin = 40;

    /// <summary>How far below the background's brightness a pixel must be to count as ink when binarizing.</summary>
    private const int InkContrast = 45;

    private const int InkChroma = 70;

    private readonly Language _language;

    /// <summary>Engines not in use. One engine reads one image at a time, so parallel reads each take their own.</summary>
    private readonly System.Collections.Concurrent.ConcurrentBag<OcrEngine> _idle = [];

    private WindowsTextRecognizer(Language language, OcrEngine engine)
    {
        _language = language;
        _idle.Add(engine);
    }

    /// <summary>Null when Windows has no OCR for any of these languages.</summary>
    public static WindowsTextRecognizer? Create(params string[] languages)
    {
        foreach (var tag in languages)
        {
            if (OcrEngine.IsLanguageSupported(new Language(tag)) && OcrEngine.TryCreateFromLanguage(new Language(tag)) is { } engine)
            {
                return new WindowsTextRecognizer(new Language(tag), engine);
            }
        }
        return null;
    }

    public string Name => "Windows OCR";

    public async Task<string> ReadAsync(ScreenImage image, PixelRect region, double scale = 2, bool binarize = false, CancellationToken cancellation = default)
    {
        var area = image.Clip(region);
        if (area.Width <= 0 || area.Height <= 0)
        {
            return "";
        }
        var (pixels, width, height) = Prepare(image, area, scale, binarize);
        if (Math.Max(width, height) > OcrEngine.MaxImageDimension)
        {
            return "";
        }
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Premultiplied);
        var engine = _idle.TryTake(out var free) ? free : OcrEngine.TryCreateFromLanguage(_language);
        try
        {
            var result = await engine.RecognizeAsync(bitmap).AsTask(cancellation);
            return string.Join('\n', result.Lines.Select(line => string.Concat(line.Words.Select(word => word.Text))));
        }
        finally
        {
            _idle.Add(engine);
        }
    }

    /// <summary>Enlarges the region by bilinear sampling and pads it with its background, optionally as black on white.</summary>
    private static (byte[] Pixels, int Width, int Height) Prepare(ScreenImage image, PixelRect area, double scale, bool binarize)
    {
        var scaledWidth = Math.Max(1, (int)Math.Round(area.Width * scale));
        var scaledHeight = Math.Max(1, (int)Math.Round(area.Height * scale));
        var width = scaledWidth + (Margin * 2);
        var height = scaledHeight + (Margin * 2);
        var output = new byte[width * height * 4];

        var background = Background(image, area);
        var source = image.Copy(area);
        Span<double> channel = stackalloc double[3];
        for (var i = 0; i < width * height; i++)
        {
            var value = binarize ? (byte)255 : (byte)background;
            output[i * 4] = output[i * 4 + 1] = output[i * 4 + 2] = value;
            output[i * 4 + 3] = 255;
        }
        for (var y = 0; y < scaledHeight; y++)
        {
            var sourceY = Math.Min(area.Height - 1.0, Math.Max(0, ((y + 0.5) / scale) - 0.5));
            var y0 = (int)sourceY;
            var y1 = Math.Min(area.Height - 1, y0 + 1);
            var fy = sourceY - y0;
            for (var x = 0; x < scaledWidth; x++)
            {
                var sourceX = Math.Min(area.Width - 1.0, Math.Max(0, ((x + 0.5) / scale) - 0.5));
                var x0 = (int)sourceX;
                var x1 = Math.Min(area.Width - 1, x0 + 1);
                var fx = sourceX - x0;
                var target = (((y + Margin) * width) + x + Margin) * 4;
                var i00 = ((y0 * area.Width) + x0) * 4;
                var i10 = ((y0 * area.Width) + x1) * 4;
                var i01 = ((y1 * area.Width) + x0) * 4;
                var i11 = ((y1 * area.Width) + x1) * 4;
                for (var c = 0; c < 3; c++)
                {
                    channel[c] = (source[i00 + c] * (1 - fx) * (1 - fy)) + (source[i10 + c] * fx * (1 - fy)) + (source[i01 + c] * (1 - fx) * fy) + (source[i11 + c] * fx * fy);
                }
                if (binarize)
                {
                    var luma = ((channel[2] * 30) + (channel[1] * 59) + (channel[0] * 11)) / 100;
                    var chroma = Math.Max(channel[0], Math.Max(channel[1], channel[2])) - Math.Min(channel[0], Math.Min(channel[1], channel[2]));
                    var ink = luma < background - InkContrast || chroma > InkChroma;
                    output[target] = output[target + 1] = output[target + 2] = ink ? (byte)0 : (byte)255;
                }
                else
                {
                    output[target] = (byte)channel[0];
                    output[target + 1] = (byte)channel[1];
                    output[target + 2] = (byte)channel[2];
                }
            }
        }
        return (output, width, height);
    }

    /// <summary>The brightness most of the region has: text covers far less of a cell than its background.</summary>
    private static int Background(ScreenImage image, PixelRect area)
    {
        var histogram = new int[256];
        var step = Math.Max(1, Math.Min(area.Width, area.Height) / 32);
        for (var y = area.Y; y < area.Bottom; y += step)
        {
            for (var x = area.X; x < area.Right; x += step)
            {
                histogram[image.Luma(x, y)]++;
            }
        }
        return Array.IndexOf(histogram, histogram.Max());
    }
}
