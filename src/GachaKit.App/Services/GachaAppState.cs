using System.Diagnostics;
using System.Globalization;
using GachaKit.Analysis;
using GachaKit.Capture;
using GachaKit.Export;
using GachaKit.Localization;
using GachaKit.Model;
using GachaKit.Rewards;
using GachaKit.Session;
using GachaKit.Storage;
using GachaKit.Windows;

namespace GachaKit.App.Services;

public enum AppStatus
{
    Idle,
    Capturing,
    Stopping,
}

/// <summary>Where the app keeps its files. Everything sits beside the exe by default, so the folder can be moved or backed up whole.</summary>
public sealed record AppFolders(string Base)
{
    public string Data => Path.Combine(Base, "user_data");
    public string Mappings => Path.Combine(Base, "mappings");
    public string Locales => Path.Combine(Base, "locales");
    public string Exports => Path.Combine(Base, "exports");
    public string PacketLogs => Path.Combine(Base, PacketLog.FolderName);
    public string Screenshots => Path.Combine(Base, "screenshots");

    public static AppFolders BesideExe() => new(Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory);
}

/// <summary>
/// Everything the pages show and do, for any game: capture, merging into saved history, mappings, settings
/// and auto paging. One instance lives for the whole app.
/// </summary>
public sealed partial class GachaAppState : IDisposable
{
    private const int MaxActivityLines = 200;
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan InboundGracePeriod = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MappingReloadDelay = TimeSpan.FromMilliseconds(600);
    private static readonly TimeSpan AutoPageSwitchWait = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan AutoPageStartDelay = TimeSpan.FromMilliseconds(800);

    private readonly object _gate = new();
    private readonly object _dataGate = new();
    private readonly List<string> _activity = [];
    private readonly MappingStore _mappings;
    private readonly HistoryLibrary _library;
    private readonly AppSettings _settings;
    private readonly Dictionary<string, PoolHistory> _partial = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<CaptureWarning>> _warnings = new(StringComparer.OrdinalIgnoreCase);
    private readonly FileSystemWatcher? _mappingWatcher;
    private readonly Timer _mappingTimer;

    private RewardCatalog _catalog;
    private CancellationTokenSource? _cancellation;
    private CancellationTokenSource? _autoPageCancellation;
    private Task? _captureTask;
    private CaptureSession? _session;
    private string? _account;
    private string? _sessionAccount;
    private string? _typedUid;
    private DateTime _sessionStamp = DateTime.Now;
    private volatile bool _dirty;
    private DateTime _lastRefresh;

    public GachaAppState(GameDefinition game, AppFolders? folders = null)
    {
        Game = game;
        Folders = folders ?? AppFolders.BesideExe();
        UiText.AddSource(game.ResourceAssembly);
        _catalog = RewardCatalog.Empty(game);
        _mappings = new MappingStore(Folders.Mappings, game);
        _library = new HistoryLibrary(Folders.Data, game);
        _settings = AppSettings.Load(Folders.Data);
        ApplyUiLanguage();
        _mappingTimer = new Timer(_ => ReloadMappings());
        try
        {
            _mappings.EnsureSeeded();
            LoadMappings();
            _mappingWatcher = _mappings.Watch(() => _mappingTimer.Change(MappingReloadDelay, Timeout.InfiniteTimeSpan));
            foreach (var issue in _library.Load(_catalog))
            {
                Log(issue);
            }
            _account = _library.Accounts.FirstOrDefault();
            RefreshView();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Error = L["app.folderUnusable", exception.Message];
        }
    }

    public event Action? Changed;

    /// <summary>Set by the host: closes the app after it restarted itself elevated.</summary>
    public Action? QuitApp { get; set; }

    public GameDefinition Game { get; }
    public AppFolders Folders { get; }
    public UiText Text => UiText.Current;
    private static UiText L => UiText.Current;

    public AppStatus Status { get; private set; }
    public string? Error { get; private set; }
    public string? Notice { get; private set; }
    public string? CaptureName { get; private set; }
    public string? FallbackReason { get; private set; }
    public IReadOnlyList<PoolHistory> Histories { get; private set; } = [];
    public IReadOnlyList<string> MappingIssues { get; private set; } = [];
    public RewardCatalog Catalog => _catalog;
    public bool AutoPaging { get; private set; }
    public string? AutoPageStatus { get; private set; }
    public DateTime? LastSaved { get; private set; }
    public long PacketCount => _session?.PacketCount ?? 0;
    public long InboundCount => _session?.InboundCount ?? 0;
    public long OutboundCount => _session?.OutboundCount ?? 0;
    public string? Account => _account;
    public IReadOnlyList<string> Accounts => _library.Accounts.Where(uid => uid.Length > 0).ToList();
    public string? ServerId => _session?.ServerId ?? _library.ServerOf(_account);
    public string DisplayLanguage => _settings.DisplayLanguage;
    public string? UiLanguageChoice => _settings.UiLanguage;
    public IReadOnlyList<UiLanguage> UiLanguages => UiText.Available(Folders.Locales);
    public string SystemUiLanguage => UiText.Match(CultureInfo.CurrentUICulture, UiLanguages.Select(language => language.Code).ToList());

    /// <summary>Rewards in this account's history that the reward table does not name yet, most frequent first.</summary>
    public IReadOnlyList<(string RewardId, int Count)> UnmappedRewards { get; private set; } = [];

    public IReadOnlyList<string> Activity
    {
        get { lock (_gate) { return _activity.ToList(); } }
    }

    public PoolHistory? History(string poolId) => Histories.FirstOrDefault(history => history.Pool.Id.Equals(poolId, StringComparison.OrdinalIgnoreCase));

    public string PoolLabel(PoolDefinition pool) => L[pool.LabelKey];

    public string CategoryLabel(string categoryId) => L[$"category.{categoryId}"];

    /// <summary>A reward as the player reads it: its name in the display language, or the game's text when unmapped.</summary>
    public string DisplayName(PullRow row) =>
        _catalog.Find(row.RewardId) is { } meta && meta.Localized(_settings.DisplayLanguage) is { Length: > 0 } name ? name : row.RewardId;

    public string? EventName(string eventId) => _catalog.FindEvent(eventId)?.Localized(_settings.DisplayLanguage);

    /// <summary>Events in pools that judge limited rewards by event, whose featured list is not set yet.</summary>
    public IReadOnlyList<string> UnsetEvents =>
        Histories.Where(history => history.Pool.HasEvents && history.Pool.Pity?.LimitedAt is not null)
            .SelectMany(history => history.Rows).Select(row => row.EventId).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(id => _catalog.FindEvent(id) is not { Featured.Count: > 0 })
            .ToList();

    public PoolAnalysis Analyze(PoolHistory history, string? eventId = null) =>
        PoolAnalyzer.Analyze(Game, history, DisplayName, eventId, UnsetEvents, CountLowerBounds);

    /// <summary>Whether the oldest reward, known only as at least so many pulls, counts in the spread, average and median.</summary>
    public bool CountLowerBounds => _settings.CountLowerBounds;

    public void SetCountLowerBounds(bool enabled)
    {
        _settings.CountLowerBounds = enabled;
        SaveSettings();
        NotifyChanged();
    }

    public IReadOnlyList<EventGroup> EventsOf(PoolHistory history) => PoolAnalyzer.Events(Game, history, DisplayName, EventName);

    // ----- Capture -----

    /// <summary>
    /// The choices of the last capture asked for, so the capture page shows them again, as after the restart
    /// that elevation needs.
    /// </summary>
    public (string LocalIp, CaptureBackendKind Backend, bool RecordPackets)? LastCaptureChoices { get; internal set; }

    public void Start(string localIp, CaptureBackendKind backend, bool recordPackets = false)
    {
        if (Status != AppStatus.Idle)
        {
            return;
        }
        LastCaptureChoices = (localIp, backend, recordPackets);
        BeginSession();
        IPacketCapture capture;
        try
        {
            capture = CaptureFactory.Open(localIp, backend);
        }
        catch (CaptureRequiresElevationException exception) when (!Elevation.IsElevated)
        {
            if (Elevation.RelaunchForCapture(localIp, backend, recordPackets))
            {
                QuitApp?.Invoke();
                return;
            }
            Notice = L["app.elevationCancelled", exception.Message];
            NotifyChanged();
            return;
        }
        catch (CaptureUnavailableException exception)
        {
            Fail(exception.Message);
            return;
        }

        var session = new CaptureSession(localIp, Game);
        _session = session;
        _sessionAccount = _account;
        CaptureName = capture.Name;
        FallbackReason = capture.FallbackReason;
        Status = AppStatus.Capturing;
        Log(L["app.captureStarted", capture.Name, capture.Detail]);
        if (recordPackets)
        {
            OpenPacketLog(session, capture.Name, _settings.RecordAllUdp || !Game.Protocol.RecognizesHistory ? PacketLogMode.AllTraffic : PacketLogMode.HistoryOnly);
        }
        _cancellation = new CancellationTokenSource();
        var token = _cancellation.Token;
        _captureTask = Task.Factory.StartNew(() => ReadPackets(capture, session, token), token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        NotifyChanged();
    }

    /// <summary>Starts a capture asked for on the command line, as after an elevated restart.</summary>
    public void StartPendingCapture()
    {
        if (Elevation.TakePendingCapture() is { } pending)
        {
            Start(pending.LocalIp, pending.Backend, pending.RecordPackets);
        }
    }

    public async Task StopAsync()
    {
        if (Status != AppStatus.Capturing || _captureTask is null)
        {
            return;
        }
        StopAutoPage();
        Status = AppStatus.Stopping;
        NotifyChanged();
        _cancellation?.Cancel();
        await _captureTask;
        await Task.Run(() => Ingest());
        Status = AppStatus.Idle;
        Log(L["app.stopped", PacketCount.ToString("N0")]);
        NotifyChanged();
    }

    /// <summary>
    /// Feeds a recorded packet log through the decoder as if it were live, for developing a decoder or
    /// re-reading an old capture after a decoder fix.
    /// </summary>
    public async Task ReplayAsync(string path)
    {
        if (Status != AppStatus.Idle)
        {
            return;
        }
        BeginSession();
        try
        {
            var packets = await Task.Run(() => PacketLog.Read(path));
            var localIp = packets.FirstOrDefault(packet => Game.Protocol.ParseRequest(packet) is not null)?.SrcIp;
            if (localIp is null)
            {
                Fail(L["app.replayNoRequests", Path.GetFileName(path)]);
                return;
            }
            var session = new CaptureSession(localIp, Game);
            _session = session;
            _sessionAccount = _account;
            CaptureName = "replay";
            var pages = 0;
            await Task.Run(() =>
            {
                foreach (var packet in packets)
                {
                    pages += session.Process(packet).Count;
                }
                Ingest("replay");
            });
            Log(L["app.replayDone", Path.GetFileName(path), packets.Count.ToString("N0"), pages]);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FormatException or System.Text.Json.JsonException or InvalidOperationException)
        {
            Fail(L["app.replayFailed", Path.GetFileName(path), exception.Message]);
        }
        finally
        {
            _session = null;
            NotifyChanged();
        }
    }

    // ----- Auto paging -----

    /// <summary>The pool auto paging would turn: open in the game as far as the packets show, and one with a known button.</summary>
    public PoolDefinition? PageablePool =>
        Status == AppStatus.Capturing && _session?.LastRequested is { } id && Game.FindPool(id) is { } pool && GameWindowInput.CanPage(Game.Window, pool) ? pool : null;

    /// <summary>Waits for the player to switch to the game, then turns pages until the history ends or the player steps in.</summary>
    public async Task StartAutoPageAsync()
    {
        if (AutoPaging || PageablePool is not { } pool || _session is not { } session || Game.Window is not { } window)
        {
            return;
        }
        var cancellation = new CancellationTokenSource();
        _autoPageCancellation = cancellation;
        AutoPaging = true;
        AutoPageStatus = L["autopage.switch", (int)AutoPageSwitchWait.TotalSeconds, PoolLabel(pool)];
        NotifyChanged();
        var outcome = await Task.Run(async () =>
        {
            try
            {
                var deadline = DateTime.UtcNow + AutoPageSwitchWait;
                while (!GameWindowInput.GameIsForeground(window))
                {
                    if (DateTime.UtcNow >= deadline)
                    {
                        return AutoPageOutcome.LostFocus;
                    }
                    await Task.Delay(100, cancellation.Token);
                }
                await Task.Delay(AutoPageStartDelay, cancellation.Token);
            }
            catch (OperationCanceledException)
            {
                return AutoPageOutcome.Cancelled;
            }
            using var input = new GameWindowInput(window, pool.Id);
            if (!input.HoldsPhysicalMouse)
            {
                Log(L["autopage.noMouseHold"]);
            }
            var pager = new AutoPager(input, () => session.RepliesSeen(pool.Id));
            return await pager.RunAsync(clicks =>
            {
                AutoPageStatus = L["autopage.progress", clicks];
                NotifyChanged();
            }, cancellation.Token);
        });
        AutoPaging = false;
        _autoPageCancellation = null;
        cancellation.Dispose();
        AutoPageStatus = outcome switch
        {
            AutoPageOutcome.ReachedEnd => L["autopage.reachedEnd", PoolLabel(pool)],
            AutoPageOutcome.LostFocus => L["autopage.lostFocus"],
            AutoPageOutcome.Interrupted => L["autopage.interrupted"],
            AutoPageOutcome.ClickRefused => L["autopage.refused"],
            AutoPageOutcome.ReachedLimit => L["autopage.limit", AutoPager.MaxClicks],
            _ => L["autopage.cancelled"],
        };
        Log(AutoPageStatus);
        NotifyChanged();
    }

    public void StopAutoPage() => _autoPageCancellation?.Cancel();

    // ----- Accounts, export, settings -----

    /// <summary>Switches to a saved account, or names the account of the current capture when its UID was not read.</summary>
    public void SelectAccount(string? typed)
    {
        var uid = string.IsNullOrWhiteSpace(typed) ? null : typed.Trim();
        lock (_dataGate)
        {
            _typedUid = Status == AppStatus.Capturing ? uid : null;
            _account = uid;
            RefreshView();
        }
        NotifyChanged();
    }

    public void SetServer(string? serverId)
    {
        lock (_dataGate)
        {
            _library.SetServer(_account, string.IsNullOrWhiteSpace(serverId) ? null : serverId.Trim());
        }
        Persist();
        NotifyChanged();
    }

    /// <summary>Writes the CSV to the exports folder and returns its path, or null when it could not be written.</summary>
    public string? ExportCsv(IReadOnlyList<PoolHistory> histories, string label)
    {
        try
        {
            Directory.CreateDirectory(Folders.Exports);
            var path = Path.Combine(Folders.Exports, $"{Game.Id}_{label}_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
            AtomicFile.WriteAllText(path, HistoryCsv.ToText(histories, DisplayName, EventName), withBom: true);
            Log(L["app.exported", path]);
            return path;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Fail(L["app.writeFailed", Folders.Exports, exception.Message]);
            return null;
        }
    }

    /// <summary>Copies a PNG to the clipboard. Set by the Windows shell; null where the app cannot.</summary>
    public Func<byte[], Task>? CopyImage { get; init; }

    /// <summary>Saves a share image to the exports folder. Returns the file, or null when it could not be written.</summary>
    public string? SaveShareImage(byte[] image, string label)
    {
        try
        {
            Directory.CreateDirectory(Folders.Exports);
            var path = Path.Combine(Folders.Exports, $"{Game.Id}_share_{label}_{DateTime.Now:yyyyMMdd_HHmmss}.png");
            File.WriteAllBytes(path, image);
            Log(L["app.shareSaved", path]);
            return path;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Fail(L["app.shareFailed", exception.Message]);
            return null;
        }
    }

    /// <summary>The corner line of share images: the app, its version and today.</summary>
    public string ShareFooter(string? title) =>
        $"{title ?? Game.Name} {GachaKit.Storage.HistoryFile.FrameworkVersion}・{DateTime.Now:yyyy-MM-dd}";

    public void OpenFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
    }

    public void SetDisplayLanguage(string locale)
    {
        _settings.DisplayLanguage = locale;
        SaveSettings();
        NotifyChanged();
    }

    public bool RecordAllUdp => _settings.RecordAllUdp;

    /// <summary>Records every UDP packet rather than only recognized history traffic, for writing a new decoder.</summary>
    public void SetRecordAllUdp(bool enabled)
    {
        _settings.RecordAllUdp = enabled;
        SaveSettings();
        NotifyChanged();
    }

    public void SetUiLanguage(string? code)
    {
        _settings.UiLanguage = code;
        SaveSettings();
        ApplyUiLanguage();
        NotifyChanged();
    }

    /// <summary>Names an unmapped reward from the app. Writes the row to rewards.csv, so it is the same as a hand edit.</summary>
    public void SaveReward(string rewardId, string? rank, string? categoryId, string? name)
    {
        var values = new Dictionary<string, string>();
        if (rank is not null)
        {
            values["rank"] = rank;
        }
        if (categoryId is not null)
        {
            values["category"] = categoryId;
        }
        if (name is not null)
        {
            values[Languages.NamePrefix + _settings.DisplayLanguage] = name;
        }
        try
        {
            _mappings.SaveReward(rewardId, values);
            ReloadMappings();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Fail(L["app.writeFailed", _mappings.Folder, exception.Message]);
        }
    }

    /// <summary>Sets which rewards are limited on an event. Separate IDs with semicolons.</summary>
    public void SaveEvent(string eventId, string featured)
    {
        try
        {
            _mappings.SaveEvent(eventId, new Dictionary<string, string> { [RewardCatalog.FeaturedColumn] = featured });
            ReloadMappings();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Fail(L["app.writeFailed", _mappings.Folder, exception.Message]);
        }
    }

    public void ReloadMappings()
    {
        lock (_dataGate)
        {
            LoadMappings();
            _library.ApplyCatalog(_catalog);
            RefreshView();
        }
        Persist();
        NotifyChanged();
    }

    public void Dispose()
    {
        _cancellation?.Cancel();
        _autoPageCancellation?.Cancel();
        _mappingWatcher?.Dispose();
        _mappingTimer.Dispose();
    }

    // ----- Internals -----

    private void LoadMappings()
    {
        var issues = new List<string>();
        _catalog = _mappings.Load(issues);
        MappingIssues = issues;
    }

    private void ApplyUiLanguage()
    {
        var text = UiText.Load(_settings.UiLanguage ?? SystemUiLanguage, Folders.Locales);
        UiText.Current = text;
        foreach (var issue in text.Issues)
        {
            Log(L["app.localeUnreadable", issue]);
        }
    }

    private void SaveSettings()
    {
        try
        {
            _settings.Save(Folders.Data);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Error = L["app.writeFailed", Folders.Data, exception.Message];
        }
    }

    private void ReadPackets(IPacketCapture capture, CaptureSession session, CancellationToken token)
    {
        var startedAt = DateTime.UtcNow;
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (capture.Read() is { } packet)
                {
                    foreach (var page in session.Process(packet))
                    {
                        Log(L["app.pageCaptured", PoolLabel(Game.Pool(page.PoolId)), page.Page]);
                        _dirty = true;
                    }
                }
                if (DateTime.UtcNow - _lastRefresh >= RefreshInterval)
                {
                    _lastRefresh = DateTime.UtcNow;
                    if (Notice is null && session.OutboundCount > 0 && session.InboundCount == 0 && _lastRefresh - startedAt > InboundGracePeriod)
                    {
                        Notice = L["app.noInbound"];
                    }
                    if (_dirty)
                    {
                        _dirty = false;
                        Ingest();
                    }
                    NotifyChanged();
                }
            }
        }
        catch (Exception exception) when (exception is IOException or System.Net.Sockets.SocketException)
        {
            Fail(L["app.captureInterrupted", exception.Message]);
            Status = AppStatus.Stopping;
        }
        finally
        {
            capture.Dispose();
            ClosePacketLog(session);
        }
    }

    private void OpenPacketLog(CaptureSession session, string captureName, PacketLogMode mode)
    {
        try
        {
            session.Log = PacketLog.Create(Folders.PacketLogs, Game.Id, captureName, mode, Game.LoggedTcpPorts);
            Log(L[mode == PacketLogMode.AllTraffic ? "app.packetLogStartedAll" : "app.packetLogStarted", session.Log.Path]);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Notice = L["app.packetLogFailed", exception.Message];
        }
    }

    private void ClosePacketLog(CaptureSession session)
    {
        if (session.Log is not { } log)
        {
            return;
        }
        log.Dispose();
        var count = log.EntryCount.ToString("N0");
        Log(log.Failure is { } failure ? L["app.packetLogBroken", count, failure]
            : log.Truncated ? L["app.packetLogFull", count, log.Path]
            : L["app.packetLogDone", count, log.Path]);
    }

    /// <summary>Moves what the current session decoded into the library and saves it.</summary>
    private void Ingest(string source = "live_capture")
    {
        lock (_dataGate)
        {
            if (_session is { } session)
            {
                _account = _typedUid ?? session.UserUid ?? _sessionAccount;
                foreach (var earlier in session.TakeSuperseded().Where(history => !HistoryAssembler.IsPartial(history)))
                {
                    _library.Merge(_account, earlier.Pool.Id, earlier.Rows, session.ServerId, source, _catalog);
                }
                foreach (var history in session.BuildHistories())
                {
                    _warnings[history.Pool.Id] = history.Warnings;
                    if (HistoryAssembler.IsPartial(history))
                    {
                        _partial[history.Pool.Id] = history;
                        TrySave(() => _library.SavePartial(_account, history, _sessionStamp));
                    }
                    else
                    {
                        _partial.Remove(history.Pool.Id);
                        _library.Merge(_account, history.Pool.Id, history.Rows, session.ServerId, source, _catalog);
                    }
                }
            }
            ReportMergeNotes(_library.TakeNotes());
            RefreshView();
        }
        Persist();
    }

    private void ReportMergeNotes(MergeNotes notes)
    {
        if (notes.ChangedSeconds > 0)
        {
            Notice = L["app.changedSeconds", notes.ChangedSeconds, _library.ChangesFolder, _library.BackupFolder];
            Log(Notice);
        }
        else if (notes.HeldBack > 0 && Notice != L["app.heldBack"])
        {
            Notice = L["app.heldBack"];
            Log(Notice);
        }
    }

    private void Persist()
    {
        lock (_dataGate)
        {
            TrySave(() =>
            {
                if (_library.Save() > 0)
                {
                    LastSaved = DateTime.Now;
                }
            });
        }
    }

    private void TrySave(Action save)
    {
        try
        {
            save();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Error = L["app.writeFailed", _library.Folder, exception.Message];
        }
    }

    private void RefreshView()
    {
        var saved = _library.Histories(_account);
        Histories = Game.Pools
            .Where(pool => saved.Any(history => history.Pool.Id == pool.Id) || _partial.ContainsKey(pool.Id))
            .Select(pool =>
            {
                IReadOnlyList<PullRow> rows = saved.FirstOrDefault(history => history.Pool.Id == pool.Id)?.Rows ?? [];
                if (_partial.TryGetValue(pool.Id, out var partial))
                {
                    var known = rows.Select(row => row.Uid).ToHashSet();
                    rows = partial.Rows.Where(row => !known.Contains(row.Uid)).Concat(rows)
                        .OrderByDescending(row => row.Timestamp, StringComparer.Ordinal).ToList();
                }
                var warnings = _warnings.GetValueOrDefault(pool.Id) ?? [];
                // The flag is saved with the rows, so this still shows after a restart.
                if (rows.Any(row => row.Unverified) && warnings.All(warning => warning.Code != HistoryAssembler.UnverifiedCode))
                {
                    warnings = [.. warnings, new CaptureWarning(HistoryAssembler.UnverifiedCode, L["warning.unverified"])];
                }
                return new PoolHistory(pool, rows, warnings, []);
            }).ToList();
        UnmappedRewards = Histories.SelectMany(history => history.Rows)
            .Where(row => !row.IsMapped && row.RewardId.Length > 0)
            .GroupBy(row => row.RewardId, StringComparer.OrdinalIgnoreCase)
            .Select(group => (group.Key, group.Count()))
            .OrderByDescending(entry => entry.Item2).ThenBy(entry => entry.Key, StringComparer.Ordinal)
            .ToList();
    }

    private void BeginSession()
    {
        lock (_dataGate)
        {
            Error = null;
            Notice = null;
            CaptureName = null;
            FallbackReason = null;
            _session = null;
            _partial.Clear();
            _warnings.Clear();
            _sessionStamp = DateTime.Now;
            RefreshView();
        }
    }

    private void Fail(string message)
    {
        Error = message;
        Log(message);
        NotifyChanged();
    }

    private void Log(string message)
    {
        lock (_gate)
        {
            _activity.Insert(0, $"{DateTime.Now:HH:mm:ss}  {message}");
            if (_activity.Count > MaxActivityLines)
            {
                _activity.RemoveAt(_activity.Count - 1);
            }
        }
    }

    private void NotifyChanged() => Changed?.Invoke();
}
