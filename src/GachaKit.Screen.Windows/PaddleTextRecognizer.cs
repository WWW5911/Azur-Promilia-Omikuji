using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace GachaKit.Screen.Windows;

/// <summary>
/// PaddleOCR's text-line recognizer (PP-OCRv6 small, which reads simplified and traditional Chinese, English and
/// Japanese) run through ONNX Runtime, on the GPU through DirectML where it can be and on the processor
/// otherwise. Each call reads one line of text, which is what a table cell holds, so no text detection is
/// needed. It reads the game's font far more reliably than Windows OCR, so one reading of a cell is enough.
/// </summary>
public sealed class PaddleTextRecognizer : ITextRecognizer, IDisposable
{
    private const int InputHeight = 48;
    private const int MaxInputWidth = 1600;
    private const int WidthStep = 64;

    private readonly InferenceSession _session;
    private readonly string _input;
    private readonly string[] _characters;

    // DirectML runs one inference at a time per session.
    private readonly SemaphoreSlim _gate = new(1, 1);

    private PaddleTextRecognizer(InferenceSession session, string[] characters, string device)
    {
        _session = session;
        _input = session.InputMetadata.Keys.First();
        _characters = characters;
        Device = device;
    }

    /// <summary>"GPU" when DirectML runs the model, "CPU" otherwise.</summary>
    public string Device { get; }

    public string Name => $"PaddleOCR ({Device})";

    public bool Precise => true;

    /// <summary>
    /// A recognizer for a PP-OCR rec model whose ONNX metadata holds its character list, as RapidOCR's exports do.
    /// Null when the model cannot be loaded at all, so the caller falls back to another recognizer.
    /// </summary>
    public static PaddleTextRecognizer? Create(byte[]? model, bool preferGpu = true)
    {
        if (model is not { Length: > 0 })
        {
            return null;
        }
        if (preferGpu && TryCreate(model, gpu: true) is { } onGpu)
        {
            return onGpu;
        }
        return TryCreate(model, gpu: false);
    }

    /// <summary>The model built into this library, or null when the build could not fetch it.</summary>
    public static byte[]? BuiltInModel()
    {
        using var stream = typeof(PaddleTextRecognizer).Assembly.GetManifestResourceStream("ocr/PP-OCRv6_rec_small.onnx");
        if (stream is null)
        {
            return null;
        }
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static PaddleTextRecognizer? TryCreate(byte[] model, bool gpu)
    {
        try
        {
            using var options = new SessionOptions { LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
            if (gpu)
            {
                options.AppendExecutionProvider_DML(0);
            }
            var session = new InferenceSession(model, options);
            if (!session.ModelMetadata.CustomMetadataMap.TryGetValue("character", out var list))
            {
                session.Dispose();
                return null;
            }
            // Class 0 is CTC's blank; the list follows, then a space.
            string[] characters = ["", .. list.Split('\n').Select(line => line.TrimEnd('\r')), " "];
            var recognizer = new PaddleTextRecognizer(session, characters, gpu ? "GPU" : "CPU");
            // A first run catches a device that loads the model but cannot run it.
            recognizer.Recognize(new float[3 * InputHeight * InputHeight], 1, InputHeight);
            return recognizer;
        }
        catch (Exception exception) when (exception is OnnxRuntimeException or DllNotFoundException or EntryPointNotFoundException or TypeInitializationException or InvalidOperationException)
        {
            return null;
        }
    }

    public async Task<string> ReadAsync(ScreenImage image, PixelRect region, double scale = 2, bool binarize = false, CancellationToken cancellation = default) =>
        (await ReadLinesAsync(image, [region], cancellation))[0];

    /// <summary>
    /// All regions in one run of the model: each is scaled to the model's height and padded to the widest, as
    /// PaddleOCR batches lines. One run costs little more than one line, where a run per line pays each time.
    /// </summary>
    public async Task<IReadOnlyList<string>> ReadLinesAsync(ScreenImage image, IReadOnlyList<PixelRect> regions, CancellationToken cancellation = default)
    {
        var lines = regions.Select(region => TrimToInk(image, image.Clip(region))).Select(area =>
            area.Width <= 0 || area.Height <= 0 ? ((float[] Input, int Width)?)null : Prepare(image.Copy(area), area.Width, area.Height)).ToList();
        var prepared = lines.Where(line => line is not null).Select(line => line!.Value).ToList();
        if (prepared.Count == 0)
        {
            return regions.Select(_ => "").ToList();
        }
        // Widths in steps keep the number of shapes the GPU sees small, since each new shape is prepared anew.
        var width = (int)Math.Ceiling(prepared.Max(line => line.Width) / (double)WidthStep) * WidthStep;
        var batch = new float[prepared.Count * 3 * InputHeight * width];
        for (var i = 0; i < prepared.Count; i++)
        {
            var (input, lineWidth) = prepared[i];
            for (var c = 0; c < 3; c++)
            {
                for (var y = 0; y < InputHeight; y++)
                {
                    Array.Copy(input, (c * InputHeight * lineWidth) + (y * lineWidth), batch, (((i * 3) + c) * InputHeight * width) + (y * width), lineWidth);
                }
            }
        }
        await _gate.WaitAsync(cancellation);
        List<string> texts;
        try
        {
            texts = await Task.Run(() => Recognize(batch, prepared.Count, width), cancellation);
        }
        finally
        {
            _gate.Release();
        }
        var next = 0;
        return lines.Select(line => line is null ? "" : texts[next++]).ToList();
    }

    /// <summary>
    /// The part of a cell that holds text, with a margin. Centred text in a wide cell leaves long blanks, and the
    /// model sometimes reads a character into them, as 始源觀測廣 for 始源觀測. Above and below, the text is given
    /// about a third of its height, which the model was trained on: a tighter or looser crop of the same cell
    /// sometimes turns a traditional character into its simplified form, as 残局 for 殘局.
    /// </summary>
    private static PixelRect TrimToInk(ScreenImage image, PixelRect area)
    {
        if (area.Width <= 0 || area.Height <= 0)
        {
            return area;
        }
        var background = (int)image.MeanLuma(area);
        bool IsInk(int x, int y)
        {
            var (r, g, b) = image.Pixel(x, y);
            var luma = ((r * 30) + (g * 59) + (b * 11)) / 100;
            return Math.Abs(luma - background) > 40 || Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) > 80;
        }
        int left = -1, right = -1;
        for (var x = area.X; x < area.Right; x++)
        {
            for (var y = area.Y; y < area.Bottom; y += 2)
            {
                if (IsInk(x, y))
                {
                    if (left < 0)
                    {
                        left = x;
                    }
                    right = x;
                    break;
                }
            }
        }
        if (left < 0)
        {
            return area;
        }
        int top = -1, bottom = -1;
        for (var y = area.Y; y < area.Bottom; y++)
        {
            for (var x = left; x <= right; x++)
            {
                if (IsInk(x, y))
                {
                    if (top < 0)
                    {
                        top = y;
                    }
                    bottom = y;
                    break;
                }
            }
        }
        var margin = area.Height / 3;
        var start = Math.Max(area.X, left - margin);
        var end = Math.Min(area.Right, right + 1 + margin);
        // Left at the cell's height, text half of it comes out half the model's: its digits blur together, and a 22 is read as 2.
        var inkHeight = bottom - top + 1;
        var spare = Math.Max(2, inkHeight * 35 / 100);
        var upper = Math.Max(area.Y, top - spare);
        var lower = Math.Min(area.Bottom, bottom + 1 + spare);
        return new PixelRect(start, upper, end - start, lower - upper);
    }

    /// <summary>
    /// Scales the cell to the model's height, keeping its shape, as BGR planes normalised to -1..1, the way
    /// PaddleOCR feeds its recognizer.
    /// </summary>
    private static (float[] Input, int Width) Prepare(byte[] bgra, int sourceWidth, int sourceHeight)
    {
        var width = Math.Clamp((int)Math.Ceiling(sourceWidth * (double)InputHeight / sourceHeight), 8, MaxInputWidth);
        var input = new float[3 * InputHeight * width];
        var plane = InputHeight * width;
        for (var y = 0; y < InputHeight; y++)
        {
            var sourceY = Math.Clamp(((y + 0.5) * sourceHeight / InputHeight) - 0.5, 0, sourceHeight - 1);
            var y0 = (int)sourceY;
            var y1 = Math.Min(sourceHeight - 1, y0 + 1);
            var fy = sourceY - y0;
            for (var x = 0; x < width; x++)
            {
                var sourceX = Math.Clamp(((x + 0.5) * sourceWidth / width) - 0.5, 0, sourceWidth - 1);
                var x0 = (int)sourceX;
                var x1 = Math.Min(sourceWidth - 1, x0 + 1);
                var fx = sourceX - x0;
                for (var c = 0; c < 3; c++)
                {
                    double At(int px, int py) => bgra[(((py * sourceWidth) + px) * 4) + c];
                    var value = (At(x0, y0) * (1 - fx) * (1 - fy)) + (At(x1, y0) * fx * (1 - fy)) + (At(x0, y1) * (1 - fx) * fy) + (At(x1, y1) * fx * fy);
                    input[(c * plane) + (y * width) + x] = (float)((value / 255.0 - 0.5) / 0.5);
                }
            }
        }
        return (input, width);
    }

    /// <summary>Runs the model on a batch and reads each line greedily: the likeliest class at each step, repeats and blanks dropped.</summary>
    private List<string> Recognize(float[] input, int count, int width)
    {
        var tensor = new DenseTensor<float>(input, [count, 3, InputHeight, width]);
        using var results = _session.Run([NamedOnnxValue.CreateFromTensor(_input, tensor)]);
        var output = results.First().AsTensor<float>();
        var steps = output.Dimensions[1];
        var classes = output.Dimensions[2];
        var data = output is DenseTensor<float> dense ? dense.Buffer.Span : output.ToArray();
        var texts = new List<string>(count);
        for (var line = 0; line < count; line++)
        {
            var text = new System.Text.StringBuilder();
            var previous = 0;
            for (var step = 0; step < steps; step++)
            {
                var row = data.Slice(((line * steps) + step) * classes, classes);
                var best = 0;
                var bestScore = float.MinValue;
                for (var c = 0; c < row.Length; c++)
                {
                    if (row[c] > bestScore)
                    {
                        bestScore = row[c];
                        best = c;
                    }
                }
                if (best != 0 && best != previous && best < _characters.Length)
                {
                    text.Append(_characters[best]);
                }
                previous = best;
            }
            texts.Add(text.ToString());
        }
        return texts;
    }

    public void Dispose()
    {
        _session.Dispose();
        _gate.Dispose();
    }
}
