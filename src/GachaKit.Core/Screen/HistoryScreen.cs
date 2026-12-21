using GachaKit.Model;

namespace GachaKit.Screen;

/// <summary>How to read text out of part of a frame. The Windows app supplies one built on Windows OCR.</summary>
public interface ITextRecognizer
{
    /// <summary>Which engine reads the text, as shown to the player.</summary>
    string Name => "OCR";

    /// <summary>
    /// Reads reliably enough that one reading of a cell can be trusted. A reader asks an imprecise one several ways
    /// and goes by the readings that agree.
    /// </summary>
    bool Precise => false;

    /// <summary>
    /// The text in a region, lines joined by newlines. <paramref name="scale"/> enlarges the region first, which
    /// helps with small text; <paramref name="binarize"/> turns it into black ink on white first, which helps with
    /// faint or coloured text but can lose thin strokes. Recognition is imperfect: read a cell several ways.
    /// </summary>
    Task<string> ReadAsync(ScreenImage image, PixelRect region, double scale = 2, bool binarize = false, CancellationToken cancellation = default);

    /// <summary>Reads several regions, each one line of text, at once where the engine can batch them.</summary>
    async Task<IReadOnlyList<string>> ReadLinesAsync(ScreenImage image, IReadOnlyList<PixelRect> regions, CancellationToken cancellation = default)
    {
        var lines = new List<string>(regions.Count);
        foreach (var region in regions)
        {
            lines.Add(await ReadAsync(image, region, 1, false, cancellation));
        }
        return lines;
    }
}

/// <summary>Captures the game's window, as the screen shows it.</summary>
public interface IWindowCapture
{
    /// <summary>The game window's client area, or null when it is not open, minimized or behind another window.</summary>
    /// <param name="areas">
    /// Given the client area's size, the regions to copy; the rest of the frame reads as black. Copying a 4K frame
    /// whole takes several times as long as copying the parts a reader looks at. Null copies everything.
    /// </param>
    ScreenImage? Capture(string processName, Func<int, int, IReadOnlyList<PixelRect>>? areas = null);

    /// <summary>Decodes a saved screenshot, for working on a reader without the game.</summary>
    Task<ScreenImage> LoadAsync(string path);

    /// <summary>Saves a frame as a PNG, as for a demonstration or for working on a reader later.</summary>
    Task SaveAsync(ScreenImage image, string path);
}

/// <summary>Sounds that tell the player how reading goes while they look at the game, not the app.</summary>
public interface IPageCue
{
    /// <summary>The page on screen has been kept: the next one can be turned.</summary>
    void PageKept();

    /// <summary>A kept page could not be read.</summary>
    void PageFailed();
}

/// <summary>A history page's number as the screen shows it, such as 2 of 14.</summary>
public sealed record ScreenPageNumber(int Page, int Total)
{
    public bool IsLast => Page == Total;
}

/// <summary>What the history screen shows right now, found without reading any text.</summary>
/// <param name="PoolId">The pool whose history is open.</param>
/// <param name="Thumbnail">The table, to tell its pages apart.</param>
public sealed record ScreenView(string PoolId, ScreenThumbnail Thumbnail);

/// <summary>
/// Reads one game's history screen, for games whose traffic cannot be decoded. The player turns the pages; the
/// app watches the window, and each time the table settles on a page it has not read, asks for its rows.
/// </summary>
public interface IHistoryScreen
{
    /// <summary>The game's process name, without .exe.</summary>
    string ProcessName { get; }

    /// <summary>OCR languages to try, best first, as BCP-47 tags. The screen's text is in one of them.</summary>
    IReadOnlyList<string> TextLanguages => ["en-US"];

    /// <summary>Whether the frame shows the history, which pool, and a thumbnail of the table. Cheap: no OCR.</summary>
    ScreenView? Locate(ScreenImage image);

    /// <summary>
    /// The rows of the page on screen, newest first, with <see cref="PullRow.PoolId"/> set. Null when they could
    /// not all be read with confidence; the app then tries again on a later frame.
    /// </summary>
    Task<IReadOnlyList<PullRow>?> ReadRowsAsync(ScreenImage image, ScreenView view, ITextRecognizer text, CancellationToken cancellation = default);

    /// <summary>
    /// The regions <see cref="Locate"/>, <see cref="ReadRowsAsync"/> and <see cref="ReadUserIdAsync"/> look at, on a
    /// window of this size, so that only they are captured. Null captures the whole window.
    /// </summary>
    IReadOnlyList<PixelRect>? WatchAreas(int width, int height) => null;

    /// <summary>
    /// The regions <see cref="ReadRowsAsync"/> and <see cref="ReadUserIdAsync"/> look at. A frame waiting to be read
    /// keeps only these, since whole frames are tens of megabytes. Null keeps the whole frame.
    /// </summary>
    IReadOnlyList<PixelRect>? ReadAreas(ScreenImage image) => null;

    /// <summary>
    /// The page number from pixels alone, fast enough to read on every frame, or null where only OCR can read it.
    /// The watcher numbers pages by it, falling back to counting pages turned.
    /// </summary>
    ScreenPageNumber? QuickPageNumber(ScreenImage image) => null;

    /// <summary>
    /// The page on screen and the number of pages, when the screen shows them. Knowing the last page lets the
    /// oldest rows be saved even when that page is full.
    /// </summary>
    Task<ScreenPageNumber?> ReadPageNumberAsync(ScreenImage image, ITextRecognizer text, CancellationToken cancellation = default) => Task.FromResult<ScreenPageNumber?>(null);

    /// <summary>The account ID the screen shows, if any.</summary>
    Task<string?> ReadUserIdAsync(ScreenImage image, ITextRecognizer text, CancellationToken cancellation = default) => Task.FromResult<string?>(null);
}

/// <summary>
/// Numbers the pages a player turns through by hand. The game opens a pool's history at page 1 and the
/// player moves one page at a time, so a table not seen before in this pool is the page after the current
/// one, and a table seen before is that page again.
/// </summary>
public sealed class ScreenPager
{
    private readonly Dictionary<string, List<ScreenThumbnail>> _pages = new(StringComparer.OrdinalIgnoreCase);
    private string? _pool;
    private int _current;

    /// <summary>The page number this view shows, and whether it is one not numbered before.</summary>
    public (int Page, bool IsNew) Place(ScreenView view)
    {
        if (!_pages.TryGetValue(view.PoolId, out var seen))
        {
            seen = [];
            _pages[view.PoolId] = seen;
        }
        var known = seen.FindIndex(view.Thumbnail.SameAs);
        if (known >= 0)
        {
            _pool = view.PoolId;
            _current = known + 1;
            return (_current, false);
        }
        // Switching pools opens the new one at its first page, so a table it has not shown starts again from 1.
        if (!string.Equals(_pool, view.PoolId, StringComparison.OrdinalIgnoreCase) && seen.Count > 0)
        {
            seen.Clear();
        }
        _pool = view.PoolId;
        seen.Add(view.Thumbnail);
        _current = seen.Count;
        return (_current, true);
    }

    /// <summary>Forgets a page whose rows could not be read, so the next frame of it is read again.</summary>
    public void Forget(ScreenView view)
    {
        if (_pages.TryGetValue(view.PoolId, out var seen) && seen.FindIndex(view.Thumbnail.SameAs) is var index and >= 0 && index == seen.Count - 1)
        {
            seen.RemoveAt(index);
            _current = seen.Count;
        }
    }
}
