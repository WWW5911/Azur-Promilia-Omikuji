using GachaKit.Model;
using GachaKit.Screen;
using GachaKit.Session;

namespace GachaKit.App.Services;

/// <summary>Reading the history off the game's screen while the player turns its pages, for games whose traffic cannot be read.</summary>
public sealed partial class GachaAppState
{
    private static readonly TimeSpan ScreenPollInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>The account ID is read from the first few pages only; the session keeps the reading seen most.</summary>
    private const int UserIdReadings = 3;

    /// <summary>Captures the game window. Set by the Windows shell; null where screen reading is not available.</summary>
    public IWindowCapture? WindowCapture { get; init; }

    /// <summary>Reads text in screen captures. Null when Windows has no OCR for the game's language.</summary>
    public ITextRecognizer? TextRecognizer { get; init; }

    /// <summary>Plays the page sounds. Set by the Windows shell.</summary>
    public IPageCue? PageCue { get; init; }

    /// <summary>Chime when a page is kept, so the player can turn pages without watching the app.</summary>
    public bool ScreenSound => _settings.ScreenSound;

    public void SetScreenSound(bool enabled)
    {
        _settings.ScreenSound = enabled;
        SaveSettings();
        NotifyChanged();
    }

    /// <summary>Keeps a PNG of the whole game window for every page kept, in the screenshots folder.</summary>
    public bool SaveScreenshots => _settings.SaveScreenshots;

    public void SetSaveScreenshots(bool enabled)
    {
        _settings.SaveScreenshots = enabled;
        SaveSettings();
        NotifyChanged();
    }

    public bool CanReadScreen => Game.Screen is not null && WindowCapture is not null && TextRecognizer is not null;

    /// <summary>The game reads its history from the screen only: its packets are not decoded.</summary>
    public bool ScreenOnly => Game.Screen is not null && !Game.Protocol.RecognizesHistory;

    /// <summary>What the screen reader is waiting for, or doing, as text for the capture page.</summary>
    public string? ScreenStatus { get; private set; }

    public int ScreenPagesRead { get; private set; }

    public bool ReadingScreen => Status != AppStatus.Idle && CaptureName == ScreenCaptureName;

    private const string ScreenCaptureName = "screen";

    /// <summary>Starts watching the game window. The player opens the history and turns its pages; each new page is read once.</summary>
    public void StartScreenReading()
    {
        if (Status != AppStatus.Idle || !CanReadScreen)
        {
            return;
        }
        BeginSession();
        var session = new CaptureSession(ScreenCaptureName, Game);
        _session = session;
        _sessionAccount = _account;
        CaptureName = ScreenCaptureName;
        ScreenPagesRead = 0;
        lock (_screenGate)
        {
            _screenPagesDone.Clear();
            _screenPagesQueued.Clear();
        }
        ScreenStatus = L["screen.waitGame"];
        Status = AppStatus.Capturing;
        Log(L["screen.started"]);
        Log(L["screen.engine", TextRecognizer!.Name]);
        _cancellation = new CancellationTokenSource();
        var token = _cancellation.Token;
        _captureTask = Task.Run(() => WatchScreenAsync(session, token), CancellationToken.None);
        NotifyChanged();
    }

    /// <summary>Reads a saved screenshot as if it were on screen and logs what it finds, for checking a reader.</summary>
    public async Task ReadScreenshotAsync(string path)
    {
        if (Game.Screen is not { } screen || WindowCapture is null || TextRecognizer is null)
        {
            return;
        }
        try
        {
            var image = await WindowCapture.LoadAsync(path);
            if (screen.Locate(image) is not { } view)
            {
                Log(L["screen.shotNotHistory", Path.GetFileName(path)]);
                return;
            }
            var rows = await screen.ReadRowsAsync(image, view, TextRecognizer);
            var user = await screen.ReadUserIdAsync(image, TextRecognizer);
            Log(L["screen.shotRead", Path.GetFileName(path), PoolLabel(Game.Pool(view.PoolId)), rows?.Count ?? 0, user ?? "-"]);
            foreach (var row in rows ?? [])
            {
                Log($"    {row.TimestampKey}  {row.RewardId}  {row.Rank}  {row.RewardType}  {row.EventId}");
            }
            if (rows is null)
            {
                Log(L["screen.shotUnreadable"]);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            Log(L["screen.shotFailed", Path.GetFileName(path), exception.Message]);
        }
        finally
        {
            NotifyChanged();
        }
    }

    /// <summary>A settled frame of a page, waiting to be read.</summary>
    private sealed record ScreenWork(ScreenImage Image, ScreenView View, int Page);

    /// <summary>
    /// Two loops: one watches the window and numbers each page as soon as the table settles on it, keeping that
    /// frame; the other reads the kept frames in order. Reading takes seconds, so the player need not wait for
    /// it before turning the page: no page shown long enough to settle is missed.
    /// </summary>
    private async Task WatchScreenAsync(CaptureSession session, CancellationToken token)
    {
        var queue = System.Threading.Channels.Channel.CreateUnbounded<ScreenWork>(new() { SingleReader = true, SingleWriter = true });
        var reading = Task.Run(() => ReadScreenPagesAsync(session, queue.Reader), CancellationToken.None);
        var screen = Game.Screen!;
        var pager = new ScreenPager();
        ScreenThumbnail? previous = null;
        ScreenView? placed = null;
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(ScreenPollInterval, token);
                var image = WindowCapture!.Capture(screen.ProcessName, screen.WatchAreas);
                var view = image is null ? null : screen.Locate(image);
                if (image is null || view is null)
                {
                    SetScreenStatus(image is null ? L["screen.waitGame"] : L["screen.waitHistory"]);
                    previous = null;
                    continue;
                }
                // A page is kept once the table has stopped changing, so a turn's animation is never read.
                var settled = previous is not null && previous.SameAs(view.Thumbnail);
                previous = view.Thumbnail;
                if (!settled || (placed is not null && SameView(placed, view)))
                {
                    continue;
                }
                placed = view;
                var (counted, isNew) = pager.Place(view);
                // The number on screen, where it can be read from pixels, beats the count of pages turned, which
                // goes wrong when reading starts on a page other than the first.
                var page = screen.QuickPageNumber(image)?.Page ?? counted;
                // The frame is safe in hand from here, so the player may turn the page.
                if (ScreenSound)
                {
                    PageCue?.PageKept();
                }
                int waiting;
                lock (_screenGate)
                {
                    if (isNew && SaveScreenshots)
                    {
                        // The whole window, not just the parts read: these are for showing how reading goes.
                        if (WindowCapture!.Capture(screen.ProcessName) is { } whole)
                        {
                            var shot = Path.Combine(Folders.Screenshots, $"{view.PoolId}_p{page:00}_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");
                            _ = WindowCapture.SaveAsync(whole, shot).ContinueWith(task => Log(L["screen.shotSaveFailed", task.Exception?.GetBaseException().Message ?? ""]), TaskContinuationOptions.OnlyOnFaulted);
                        }
                    }
                    if ((isNew || !_screenPagesDone.Contains((view.PoolId, page))) && _screenPagesQueued.Add((view.PoolId, page)))
                    {
                        var kept = screen.ReadAreas(image) is { } areas ? image.Keep([.. areas]) : image;
                        queue.Writer.TryWrite(new ScreenWork(kept, view, page));
                    }
                    waiting = _screenPagesQueued.Count;
                }
                SetScreenStatus(L["screen.watching", PoolLabel(Game.Pool(view.PoolId)), page, waiting]);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped by the player; the pages already kept are still read.
        }
        finally
        {
            queue.Writer.TryComplete();
            await reading;
            ScreenStatus = null;

        }
    }

    private readonly object _screenGate = new();
    private readonly HashSet<(string Pool, int Page)> _screenPagesDone = [];
    private readonly HashSet<(string Pool, int Page)> _screenPagesQueued = [];

    private async Task ReadScreenPagesAsync(CaptureSession session, System.Threading.Channels.ChannelReader<ScreenWork> queue)
    {
        var screen = Game.Screen!;
        var userIdReadings = 0;
        await foreach (var work in queue.ReadAllAsync())
        {
            var pool = Game.Pool(work.View.PoolId);
            try
            {
                var rows = await screen.ReadRowsAsync(work.Image, work.View, TextRecognizer!);
                if (rows is null)
                {
                    Log(L["screen.unreadable", PoolLabel(pool), work.Page]);
                    if (ScreenSound)
                    {
                        PageCue?.PageFailed();
                    }
                    continue;
                }
                string? userId = null;
                if (userIdReadings < UserIdReadings)
                {
                    userIdReadings++;
                    userId = await screen.ReadUserIdAsync(work.Image, TextRecognizer!);
                }
                // The page number on screen, where it can be read, beats the count of pages turned, and tells the last page.
                var number = await screen.ReadPageNumberAsync(work.Image, TextRecognizer!);
                var page = number?.Page ?? work.Page;
                session.AddScreenPage(pool.Id, page, rows, userId, number?.IsLast);
                lock (_screenGate)
                {
                    _screenPagesDone.Add((pool.Id, work.Page));
                }
                ScreenPagesRead++;
                Log(number is null
                    ? L["screen.pageRead", PoolLabel(pool), page, rows.Count]
                    : L["screen.pageReadOf", PoolLabel(pool), page, number.Total, rows.Count]);
                Ingest("screen");
            }
            finally
            {
                lock (_screenGate)
                {
                    _screenPagesQueued.Remove((pool.Id, work.Page));
                }
                NotifyChanged();
            }
        }
    }

    private static bool SameView(ScreenView a, ScreenView b) =>
        a.PoolId.Equals(b.PoolId, StringComparison.OrdinalIgnoreCase) && a.Thumbnail.SameAs(b.Thumbnail);

    private void SetScreenStatus(string status)
    {
        if (ScreenStatus != status)
        {
            ScreenStatus = status;
            NotifyChanged();
        }
    }
}
