using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DecompObserver.Views;
using Golem.Play.Services;
using Golem.Sync;
using Microsoft.AspNetCore.Http;

namespace Golem.Play;

public partial class MainWindow : Window
{
    private const int PageLibrary = 0;
    private const int PageSettings = 1;
    private const int PageDetail = 2;
    private const int PageCatalog = 3;

    private static bool IsBrowsePage(int page) => page is PageLibrary or PageCatalog;

    private const string SettingsSecConnection = "connection";
    private const string SettingsSecDeveloper = "developer";
    private const string SettingsSecDevice = "device";
    private const string SettingsSecProton = "proton";
    private const string SettingsSecUpdates = "updates";
    private const string SettingsSecAbout = "about";

    private enum PendingUpdatePromptKind
    {
        None,
        AppUpdate,
        GameUpdates,
        Proton
    }

    private readonly HandheldStorageManager _storage;
    private readonly GolemSyncClient _client;
    private readonly GolemPlayUpdaterService _updater;
    private readonly GitHubCatalogService _gitHubCatalog;
    private readonly ProtonManagerService _protonManager;
    private readonly LocalBuildInfo _currentBuild;
    private readonly GamepadInputService? _gamepad;
    private readonly GameLauncherService? _launcher;
    private readonly GolemSyncServer? _server;
    private readonly LanDiscoveryService? _discovery;
    private readonly bool _headlessRender;

    private List<InstalledGameState> _games = [];
    private List<CatalogGameItem> _catalog = [];
    private InstalledGameState? _selectedGame;
    private UpdateCheckResult? _pendingAppUpdate;
    private List<(InstalledGameState Game, CatalogGameItem Catalog)> _pendingGameUpdates = [];
    private List<(InstalledGameState Game, CatalogGameItem Catalog, SaveSyncDirection Direction)> _pendingSaveSyncs = [];
    private PendingUpdatePromptKind _activePromptKind;
    private PendingUpdatePromptKind _bannerUpdateKind;
    private CatalogGameItem? _selectedGameCatalogUpdate;
    private List<ProtonReleaseOption> _availableProtonReleases = [];
    private ProtonReleaseOption? _pendingProtonPromptOption;
    private (InstalledGameState Game, bool ForceProton)? _pendingLaunchAfterProtonPrompt;
    private (InstalledGameState Game, bool ForceProton)? _relaunchGameAfterCompleteOk;
    private bool _downloadingProton;
    private int _activePage = PageLibrary; // Library opens first thing on load
    private string _librarySortMode = "title";
    private bool _librarySortAscending = true;
    private string _activeSettingsSection = SettingsSecUpdates;
    private bool _suppressSettingsScrollSpy;
    private GameControlsConfig? _controlsConfig;
    private ControlBindingEntry? _capturingEntry;
    private bool _capturingIsController;
    private Button? _capturingButton;
    private bool _captureReadyForPointer;
    private int _captureSecondsRemaining;
    private readonly DispatcherTimer _captureCountdownTimer;
    private CancellationTokenSource? _controllerCaptureCts;
    private bool _kbmCaptureHandlersAttached;
    private bool _pausedGamepadForCapture;
    private bool _loadingUi;
    private bool _launching;
    private bool _downloading;
    private bool _syncingCatalog;
    private bool _checkingAppUpdates;
    private bool _checkingGameUpdates;
    private bool _installingUpdate;
    private bool _retriedUpdateOnLanPeer;
    private Task<bool>? _activeCatalogTask;
    private bool _catalogLoadedOnce;
    private bool _catalogNeedsLink;
    private string? _catalogStatusError;
    private string? _manualPeerAlias;
    private bool _manualPeerRequiresPin;
    private string? _probedManualHost;
    private readonly object _linkPinLock = new();
    private string? _activePairingPin;
    private (string Host, int Port, string Label)? _lastWorkingBuildTarget;
    private (string Host, int Port, string Alias)? _wiredPushBuildTarget;
    private DateTime _lastWiredPushUtc;
    private bool _catalogViaReversePush;
    private readonly Stack<int> _pageHistory = new();
    private Vector _savedLibraryScrollOffset = Vector.Zero;
    private Vector _savedCatalogScrollOffset = Vector.Zero;
    private int _cardCols = 5;
    private double _cardWidth = 200;
    private double _cardPosterHeight = 284;
    private double _cardGap = 16;
    private double _outerPad = 32;
    private readonly object _pendingReqLock = new();
    private readonly List<HandheldPendingRequest> _pendingRequests = [];
    private readonly ConcurrentDictionary<string, TaskCompletionSource<HandheldTransferStatusUpdate>> _pendingTransferWaiters = new(StringComparer.OrdinalIgnoreCase);
    private TaskCompletionSource<bool>? _catalogPushWaiter;
    private Action<HandheldTransferStatusUpdate>? _activeTransferProgressCallback;
    private readonly CancellationTokenSource _wiredMonitorCts = new();
    private bool _enablingWiredLink;
    private bool _runningSelfTest;
    private bool _shuttingDown;

    private bool IsWiredLinkConfigured => _storage.Settings.WiredLinkEnabled;

    public MainWindow() : this(null, null, false) { }

    public MainWindow(string? explicitDataDir, int? explicitPort, bool headlessRender = false)
    {
        InitializeComponent();
        _headlessRender = headlessRender;
        UpdateLibrarySortButtonVisuals();

        _captureCountdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _captureCountdownTimer.Tick += OnCaptureCountdownTick;

        _storage = new HandheldStorageManager(explicitDataDir);
        if (explicitPort is int p && p > 0)
        {
            _storage.Settings.HttpPort = p;
        }

        _client = new GolemSyncClient
        {
            AuthToken = _storage.Settings.PairedAuthToken
        };
        _updater = new GolemPlayUpdaterService();
        _gitHubCatalog = new GitHubCatalogService();
        _protonManager = new ProtonManagerService();
        _currentBuild = AppVersionInfo.LoadCurrent();
        if (!headlessRender)
        {
            _gamepad = new GamepadInputService();
            _launcher = new GameLauncherService(_storage, _gamepad);

            _server = GolemSyncServer.CreatePlayServer(
                _storage.Settings.HttpPort,
                BuildAnnouncement,
                _storage,
                ValidateIncomingPlayAuth,
                HandleIncomingDeviceLink);

            _discovery = new LanDiscoveryService(BuildAnnouncement, _storage.Settings.DevicePeerId);

            _server.ActivityLog += msg => Dispatcher.UIThread.Post(() => SetStatus(msg));
            _server.LibraryChanged += () => Dispatcher.UIThread.Post(() =>
            {
                RefreshLibrary();
                _ = SyncMissingArtAndMetaFromBuildAsync();
            });
            _server.SaveSynced += resp => Dispatcher.UIThread.Post(() =>
            {
                SetStatus(resp.Message);
                RefreshLibrary();
                if (_activePage == PageDetail)
                {
                    RenderDetailSaves();
                }
            });
            _server.PendingRequestsProvider = DrainPendingRequests;
            _server.CatalogPushed += env => Dispatcher.UIThread.Post(() => HandleCatalogPushed(env));
            _server.ArtworkReceived += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (_shuttingDown) return;
                RefreshLibrary();
            });
            _server.TransferStatusReceived += update => Dispatcher.UIThread.Post(() => HandleTransferStatusUpdate(update));

            _discovery.PeersChanged += () => Dispatcher.UIThread.Post(() =>
            {
                UpdatePeersUi();
                UpdateLanStatusBadge();
                if (IsWiredConnected || IsLatchedToBuild)
                {
                    _ = SyncMissingArtAndMetaFromBuildAsync();
                    if (IsBrowsePage(_activePage))
                    {
                        _ = LoadCatalogAsync(forceRefresh: _catalog.Count == 0);
                    }
                }
                else
                {
                    RenderDownloadsCards();
                }
                if (!_retriedUpdateOnLanPeer && _storage.Settings.AutoUpdateOnLaunch && !Program.SkipAutoUpdateArg && !Program.PostUpdateArg)
                {
                    _retriedUpdateOnLanPeer = true;
                    if (_pendingAppUpdate is null)
                    {
                        _ = RunAppUpdateCheckAsync(isStartupAuto: true);
                    }
                    if (ResolveBuildTarget() is not null)
                    {
                        _ = RunGameUpdateCheckAsync(isStartupAuto: true);
                    }
                }
            });
            _gamepad.ActionTriggered += action => Dispatcher.UIThread.Post(() => HandleGamepadAction(action));
            _ = Task.Run(() => WiredMonitorLoopAsync(_wiredMonitorCts.Token));
        }

        Opened += OnWindowOpened;
        Closed += OnWindowClosed;
        SizeChanged += (_, _) => ApplyResponsiveLayout();
        if (BrowseScrollViewer is not null)
        {
            BrowseScrollViewer.SizeChanged += (_, _) => ApplyResponsiveLayout();
        }
        KeyDown += OnWindowKeyDown;
    }

    private bool ValidateIncomingPlayAuth(HttpContext ctx)
    {
        System.Net.IPAddress? remoteIp = ctx.Connection.RemoteIpAddress;
        if (LanDiscoveryService.IsLinkLocalIpv4(remoteIp) || LanDiscoveryService.IsOnDirectWiredSubnet(remoteIp))
        {
            return true;
        }
        if (remoteIp is not null)
        {
            string remoteStr = remoteIp.IsIPv4MappedToIPv6 ? remoteIp.MapToIPv4().ToString() : remoteIp.ToString();
            if (GetActiveWiredBuildPeer() is { } wired && string.Equals(wired.Host, remoteStr, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        if (string.IsNullOrWhiteSpace(_storage.Settings.PairedBuildPeerId)
            || string.IsNullOrWhiteSpace(_storage.Settings.PairedAuthToken))
        {
            return true;
        }
        string? token = ctx.Request.Headers["X-Golem-Pair-Token"].FirstOrDefault();
        return !string.IsNullOrWhiteSpace(token)
            && string.Equals(token.Trim(), _storage.Settings.PairedAuthToken, StringComparison.Ordinal);
    }

    private (string Host, int Port, string Alias)? GetActiveWiredBuildPeer()
    {
        PeerAnnouncement? wiredDisc = _discovery?.GetPeers()
            .FirstOrDefault(p => string.Equals(p.Role, "build", StringComparison.OrdinalIgnoreCase) && p.IsDirectWired);
        if (wiredDisc is not null && !string.IsNullOrWhiteSpace(wiredDisc.HostIp))
        {
            int port = wiredDisc.HttpPort > 0 ? wiredDisc.HttpPort : GolemSyncDefaults.DefaultBuildPort;
            string alias = string.IsNullOrWhiteSpace(wiredDisc.Alias) ? "Build PC" : wiredDisc.Alias.Trim();
            return (wiredDisc.HostIp.Trim(), port, alias);
        }

        if (_wiredPushBuildTarget is { } pushed && (DateTime.UtcNow - _lastWiredPushUtc) < TimeSpan.FromSeconds(35))
        {
            return pushed;
        }

        return null;
    }

    private bool IsWiredConnected => GetActiveWiredBuildPeer() is not null;

    private async Task WiredMonitorLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                List<string> candidates = LanDiscoveryService.GetWiredNeighborIps();
                foreach (string ip in candidates)
                {
                    if (ct.IsCancellationRequested) break;
                    try
                    {
                        using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        probeCts.CancelAfter(TimeSpan.FromMilliseconds(1200));
                        PeerAnnouncement? info = await _client.ProbePeerAsync(ip, GolemSyncDefaults.DefaultBuildPort, probeCts.Token).ConfigureAwait(false);
                        if (info is not null && string.Equals(info.Role, "build", StringComparison.OrdinalIgnoreCase))
                        {
                            info.HostIp = ip;
                            if (info.HttpPort <= 0) info.HttpPort = GolemSyncDefaults.DefaultBuildPort;
                            info.Transport = "wired";
                            info.LastSeenUtc = DateTime.UtcNow;
                            _discovery?.InjectOrRefreshPeer(info);
                        }
                    }
                    catch
                    {
                    }
                }

                if (_wiredPushBuildTarget is not null && (DateTime.UtcNow - _lastWiredPushUtc) >= TimeSpan.FromSeconds(35))
                {
                    bool hasDiscWired = _discovery?.GetPeers().Any(p => string.Equals(p.Role, "build", StringComparison.OrdinalIgnoreCase) && p.IsDirectWired) == true;
                    if (!hasDiscWired)
                    {
                        _wiredPushBuildTarget = null;
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (_shuttingDown) return;
                            if (_catalogViaReversePush && !IsLatchedToBuild)
                            {
                                _catalog.Clear();
                                _catalogViaReversePush = false;
                                _catalogNeedsLink = true;
                            }
                            UpdatePeersUi();
                            UpdateLanStatusBadge();
                            RenderDownloadsCards();
                        });
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    private bool IsLatchedToBuild => !string.IsNullOrWhiteSpace(_storage.Settings.PairedBuildPeerId);

    private string? GetActivePairingPin()
    {
        lock (_linkPinLock)
        {
            return _activePairingPin;
        }
    }

    private PeerAnnouncement BuildAnnouncement() => new()
    {
        Alias = _storage.Settings.DeviceAlias,
        Role = "play",
        HttpPort = _server?.IsRunning == true ? _server.ListenPort : _storage.Settings.HttpPort,
        DeveloperMode = _storage.Settings.DeveloperMode,
        AwaitingPair = !string.IsNullOrEmpty(GetActivePairingPin()),
        FreeSpaceBytes = _storage.GetFreeSpaceBytes()
    };

    private DeviceLinkResponse HandleIncomingDeviceLink(DeviceLinkRequest req)
    {
        string cleanPin = new string((req.Pin ?? "").Where(char.IsDigit).ToArray());
        lock (_linkPinLock)
        {
            if (string.IsNullOrEmpty(_activePairingPin)
                || !string.Equals(cleanPin, _activePairingPin, StringComparison.Ordinal))
            {
                return new DeviceLinkResponse
                {
                    Success = false,
                    Message = "Incorrect 6-digit PIN or Link Catalog popup is not open on Golem Play."
                };
            }
            _activePairingPin = null;
        }

        string buildAlias = string.IsNullOrWhiteSpace(req.BuildAlias) ? "Build PC" : req.BuildAlias.Trim();
        string buildHost = (req.BuildHost ?? "").Trim();
        int buildPort = req.BuildPort > 0 ? req.BuildPort : GolemSyncDefaults.DefaultBuildPort;
        string assignedName = (req.AssignedDeviceName ?? "").Trim();

        _storage.Settings.PairedBuildPeerId = (req.BuildPeerId ?? "").Trim();
        _storage.Settings.PairedBuildAlias = buildAlias;
        _storage.Settings.PairedBuildHost = buildHost;
        _storage.Settings.PairedBuildPort = buildPort;
        _storage.Settings.PairedAuthToken = (req.AuthToken ?? "").Trim();
        if (!string.IsNullOrWhiteSpace(assignedName))
        {
            _storage.Settings.DeviceAlias = assignedName;
        }
        _storage.SaveSettings(_storage.Settings);
        _client.AuthToken = _storage.Settings.PairedAuthToken;

        string localIp = LanDiscoveryService.GetPrimaryLocalIp();
        int localPort = _server?.IsRunning == true ? _server.ListenPort : _storage.Settings.HttpPort;

        Dispatcher.UIThread.Post(() =>
        {
            _catalogNeedsLink = false;
            _catalogStatusError = null;
            LinkPinOverlay.IsVisible = false;
            DeviceAliasBox.Text = _storage.Settings.DeviceAlias;
            PairStatusText.Foreground = Brush.Parse("#6EE7B7");
            PairStatusText.Text = $"Linked to {buildAlias} ({buildHost}:{buildPort}).";
            PairStatusText.IsVisible = true;
            SetStatus($"Linked to {buildAlias}. Loading catalog...");
            UpdatePeersUi();
            RenderDownloadsCards();
            _ = _discovery?.SendImmediateAnnounceAsync(requestReplies: true);
            _ = LoadCatalogAsync(forceRefresh: true);
            _ = SyncMissingArtAndMetaFromBuildAsync();
        });

        return new DeviceLinkResponse
        {
            Success = true,
            Message = $"Linked to {_storage.Settings.DeviceAlias}.",
            DevicePeerId = _storage.Settings.DevicePeerId,
            DeviceAlias = _storage.Settings.DeviceAlias,
            DeviceHost = localIp,
            DevicePort = localPort
        };
    }

    private async void OnWindowOpened(object? sender, EventArgs e)
    {
        LoadSettingsUi();
        RefreshLibrary();
        SwitchPage(PageLibrary); // Always open on Library first

        if (_headlessRender)
        {
            LanStatusBadge.Background = Brush.Parse("#132A1F");
            LanStatusBadge.BorderBrush = Brush.Parse("#16A34A");
            LanStatusBadgeText.Foreground = Brush.Parse("#86EFAC");
            LanStatusBadgeText.Text = $"LAN Ready (port {_storage.Settings.HttpPort})";
            ConnectionDetailText.Text = $"Listener: active on port {_storage.Settings.HttpPort} · Mode: Headless Preview";
            SetStatus($"HTTP listener active (port {_storage.Settings.HttpPort}).");
            return;
        }

        if (OperatingSystem.IsLinux())
        {
            _ = Task.Run(() => LinuxDesktopIntegrationService.EnsureRegistered(createDesktopShortcut: false));
            if (!_storage.Settings.WiredLinkEnabled)
            {
                _ = Task.Run(() =>
                {
                    if (WiredLinkSetupService.IsHelperInstalledOnLinux())
                    {
                        Dispatcher.UIThread.Post(() =>
                            ApplyWiredLinkEnabled("USB-C Direct-Link helper detected.", showPopup: false, triggerDiscovery: false));
                    }
                });
            }
        }

        if (_server is not null)
        {
            await _server.StartAsync();
        }
        _discovery?.Start();

        UpdateLanStatusBadge();
        SetStatus(_server?.IsRunning == true
            ? $"HTTP listener active (port {_server.ListenPort})."
            : $"HTTP listener error: {_server?.LastError}");

        UpdatePeersUi();
        _ = SyncMissingArtAndMetaFromBuildAsync();
        _ = LoadCatalogAsync();

        UpdateStateRecord postUpdateState = _storage.LoadUpdateState();
        bool matchesPendingBuild = !string.IsNullOrWhiteSpace(postUpdateState.PendingPostUpdateBuildId)
            && string.Equals(postUpdateState.PendingPostUpdateBuildId, _currentBuild.BuildId, StringComparison.OrdinalIgnoreCase);

        if (Program.PostUpdateArg || matchesPendingBuild)
        {
            ShowPostUpdateBanner();
        }
        else if (!Program.SkipAutoUpdateArg)
        {
            _ = RunStartupAutoUpdateAsync();
        }
    }

    public void ApplyCliViewArgs(string? viewArg, string? gameIdArg, string? detailTabArg)
    {
        if (Program.PostUpdateArg)
        {
            ShowPostUpdateBanner();
        }
        RefreshLibrary();
        string v = (viewArg ?? "").Trim().ToLowerInvariant();
        if (v is "downloads" or "catalog")
        {
            SwitchPage(PageCatalog);
            if (Program.ShowLinkPinArg)
            {
                OnLinkCatalogNowClicked(this, new RoutedEventArgs());
            }
            return;
        }
        if (v == "settings")
        {
            SwitchPage(PageSettings);
            if (!string.IsNullOrWhiteSpace(detailTabArg))
            {
                UpdateLayout();
                SelectSettingsSection(detailTabArg);
                UpdateLayout();
            }
            if (Program.ShowLinkPinArg)
            {
                OnLinkCatalogNowClicked(this, new RoutedEventArgs());
            }
            return;
        }
        if (v == "detail" && _games.Count > 0)
        {
            InstalledGameState? target = !string.IsNullOrWhiteSpace(gameIdArg)
                ? _games.FirstOrDefault(g => string.Equals(g.GameId, gameIdArg, StringComparison.OrdinalIgnoreCase))
                : _games[0];
            if (target is not null)
            {
                OpenGameDetail(target, detailTabArg);
                string sec = (detailTabArg ?? "").Trim().ToLowerInvariant();
                if (sec is "saves" or "controls")
                {
                    UpdateLayout();
                    if (sec == "saves")
                        DetailSavesPanel.BringIntoView();
                    else if (sec == "controls")
                        DetailControlsPanel.BringIntoView();
                    UpdateLayout();
                }
                return;
            }
        }
        SwitchPage(PageLibrary);
        if (Program.ShowLinkPinArg)
        {
            OnLinkCatalogNowClicked(this, new RoutedEventArgs());
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _shuttingDown = true;
        try { _wiredMonitorCts.Cancel(); } catch { }
        _wiredMonitorCts.Dispose();
        CancelActiveCapture();
        _gamepad?.Dispose();
        _discovery?.Dispose();
        _server?.Dispose();
        _client.Dispose();
        _updater.Dispose();
        _gitHubCatalog.Dispose();
        _protonManager.Dispose();
    }

    private void RefreshLibrary()
    {
        if (_shuttingDown) return;
        if (!_runningSelfTest)
        {
            _games = _storage.GetInstalledGames();
        }
        if (_selectedGame is not null)
        {
            _selectedGame = _games.FirstOrDefault(g => string.Equals(g.GameId, _selectedGame.GameId, StringComparison.OrdinalIgnoreCase));
        }

        RenderLibraryCards();
        RenderDownloadsCards();
        if (_activePage == PageDetail && _selectedGame is not null)
        {
            RenderDetailHeader(_selectedGame);
            RenderDetailSections(includeControls: _capturingEntry is null);
        }
        UpdateDevModeUi();
    }

    private void OnLibrarySortButtonClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string rawMode }) return;
        string mode = rawMode.Trim().ToLowerInvariant();
        if (string.Equals(_librarySortMode, mode, StringComparison.OrdinalIgnoreCase))
        {
            _librarySortAscending = !_librarySortAscending;
        }
        else
        {
            _librarySortMode = mode;
            _librarySortAscending = mode is "title" or "console";
        }

        UpdateLibrarySortButtonVisuals();
        RenderLibraryCards();
        RenderDownloadsCards();
    }

    private void UpdateLibrarySortButtonVisuals()
    {
        if (SortTitleBtn is null) return;

        IBrush activeBg = Brush.Parse("#1E293B");
        IBrush activeBorder = Brush.Parse("#3B82F6");
        IBrush activeLabel = Brush.Parse("#F8FAFC");
        IBrush activeArrow = Brush.Parse("#60A5FA");

        IBrush idleBg = Brush.Parse("#13151D");
        IBrush idleBorder = Brush.Parse("#252834");
        IBrush idleLabel = Brush.Parse("#94A3B8");
        IBrush idleArrow = Brush.Parse("#475569");

        string dirArrow = _librarySortAscending ? "↑" : "↓";

        void ApplyButton(string mode, Button btn, TextBlock labelTb, TextBlock arrowTb)
        {
            bool active = string.Equals(_librarySortMode, mode, StringComparison.OrdinalIgnoreCase);
            btn.Background = active ? activeBg : idleBg;
            btn.BorderBrush = active ? activeBorder : idleBorder;
            labelTb.Foreground = active ? activeLabel : idleLabel;
            arrowTb.Text = active ? dirArrow : "↕";
            arrowTb.Foreground = active ? activeArrow : idleArrow;
            arrowTb.FontWeight = active ? FontWeight.Bold : FontWeight.SemiBold;
        }

        ApplyButton("title", SortTitleBtn, SortTitleText, SortTitleArrow);
        ApplyButton("console", SortConsoleBtn, SortConsoleText, SortConsoleArrow);
        ApplyButton("recent", SortRecentBtn, SortRecentText, SortRecentArrow);
        ApplyButton("version", SortVersionBtn, SortVersionText, SortVersionArrow);
    }

    private static string GetDisplayTitle(InstalledGameState game)
        => !string.IsNullOrWhiteSpace(game.Metadata?.DisplayTitle) ? game.Metadata!.DisplayTitle! : game.GameTitle;

    private static string GetEffectivePortVersion(InstalledGameState game)
        => !string.IsNullOrWhiteSpace(game.PortVersion) ? game.PortVersion : game.ActiveVersion;

    private static long ParseLaunchTicks(string? utc)
        => DateTimeOffset.TryParse(utc, out DateTimeOffset dt) ? dt.UtcTicks : 0L;

    private List<InstalledGameState> SortInstalledGames(IEnumerable<InstalledGameState> items)
    {
        var catalogById = _catalog.ToDictionary(c => c.GameId, StringComparer.OrdinalIgnoreCase);
        List<InstalledGameState> list = items.ToList();
        list.Sort((a, b) =>
        {
            int cmp = 0;
            if (_librarySortMode == "console")
            {
                cmp = StringComparer.OrdinalIgnoreCase.Compare(a.Platform, b.Platform);
            }
            else if (_librarySortMode == "recent")
            {
                cmp = ParseLaunchTicks(a.LastLaunchUtc).CompareTo(ParseLaunchTicks(b.LastLaunchUtc));
            }
            else if (_librarySortMode == "version")
            {
                bool aUpd = catalogById.TryGetValue(a.GameId, out var ac) && IsGameUpdateAvailable(a, ac);
                bool bUpd = catalogById.TryGetValue(b.GameId, out var bc) && IsGameUpdateAvailable(b, bc);
                cmp = aUpd.CompareTo(bUpd);
                if (cmp == 0)
                {
                    cmp = PortVersionService.CompareVersions(GetEffectivePortVersion(a), GetEffectivePortVersion(b));
                }
            }

            if (cmp == 0)
            {
                cmp = StringComparer.OrdinalIgnoreCase.Compare(GetDisplayTitle(a), GetDisplayTitle(b));
            }

            return _librarySortAscending ? cmp : -cmp;
        });
        return list;
    }

    private List<CatalogGameItem> SortCatalogGames(IEnumerable<CatalogGameItem> items)
    {
        var installedById = _games.ToDictionary(g => g.GameId, StringComparer.OrdinalIgnoreCase);
        List<CatalogGameItem> list = items.ToList();
        list.Sort((a, b) =>
        {
            int cmp = 0;
            if (_librarySortMode == "console")
            {
                cmp = StringComparer.OrdinalIgnoreCase.Compare(a.Platform, b.Platform);
            }
            else if (_librarySortMode == "recent")
            {
                bool aInst = installedById.TryGetValue(a.GameId, out var ag);
                bool bInst = installedById.TryGetValue(b.GameId, out var bg);
                int aRank = aInst ? (IsGameUpdateAvailable(ag!, a) ? 2 : 1) : 0;
                int bRank = bInst ? (IsGameUpdateAvailable(bg!, b) ? 2 : 1) : 0;
                cmp = aRank.CompareTo(bRank);
            }
            else if (_librarySortMode == "version")
            {
                cmp = PortVersionService.CompareVersions(a.PortVersion, b.PortVersion);
            }

            if (cmp == 0)
            {
                cmp = StringComparer.OrdinalIgnoreCase.Compare(a.DisplayTitle, b.DisplayTitle);
            }

            return _librarySortAscending ? cmp : -cmp;
        });
        return list;
    }

    private (int Cols, double CardWidth, double PosterHeight, double Gap, double OuterPad) ComputeResponsiveCardMetrics(double viewportWidth)
    {
        double w = viewportWidth > 100 ? viewportWidth : (Bounds.Width > 100 ? Bounds.Width : Width);
        double outerPad = Math.Clamp(Math.Round(w * 0.028), 20, 56);
        double gap = Math.Clamp(Math.Round(w * 0.014 / 2.0) * 2.0, 14, 28);
        double usableW = Math.Max(320, w - 18 - (outerPad * 2.0));
        const double idealCardW = 196.0;
        const double minCardW = 168.0;
        const double maxCardW = 244.0;

        int cols = Math.Max(2, (int)Math.Round(usableW / (idealCardW + gap)));
        double cardW = Math.Floor(usableW / cols) - gap;
        while (cols > 2 && cardW < minCardW)
        {
            cols--;
            cardW = Math.Floor(usableW / cols) - gap;
        }
        while (cols < 12 && cardW > maxCardW)
        {
            cols++;
            cardW = Math.Floor(usableW / cols) - gap;
        }
        cardW = Math.Clamp(cardW, minCardW, maxCardW);
        double posterH = Math.Round(cardW * 1.42);
        return (cols, cardW, posterH, gap, outerPad);
    }

    private void ApplyResponsiveLayout(bool forcePanelWidthUpdate = false)
    {
        if (BrowseScrollViewer is null || BrowseToolbarGrid is null || BrowseContentStack is null) return;

        double viewportW = BrowseScrollViewer.Bounds.Width > 100
            ? BrowseScrollViewer.Bounds.Width
            : (Bounds.Width > 100 ? Bounds.Width : Width);
        if (viewportW <= 100) return;

        var (cols, cardW, posterH, gap, outerPad) = ComputeResponsiveCardMetrics(viewportW);
        bool metricsChanged = forcePanelWidthUpdate
            || cols != _cardCols
            || Math.Abs(cardW - _cardWidth) > 0.5
            || Math.Abs(gap - _cardGap) > 0.5
            || Math.Abs(outerPad - _outerPad) > 0.5;

        _cardCols = cols;
        _cardWidth = cardW;
        _cardPosterHeight = posterH;
        _cardGap = gap;
        _outerPad = outerPad;

        BrowseToolbarGrid.Margin = new Thickness(outerPad, 16, outerPad, 10);
        BrowseContentStack.Margin = new Thickness(outerPad, 8, outerPad, 28);

        double innerW = Math.Max(600, viewportW - (outerPad * 2.0));
        double sortW = SortButtonsStack?.Bounds.Width > 50 ? SortButtonsStack.Bounds.Width : 296.0;
        double sideW = (innerW - sortW) / 2.0;
        if (LibrarySearchBox is not null)
        {
            LibrarySearchBox.Width = Math.Clamp(Math.Floor(sideW - 16.0), 140.0, 340.0);
        }

        if (metricsChanged)
        {
            ApplyCardMetricsToWrap(LibraryCardsWrap);
            ApplyCardMetricsToWrap(DownloadsCardsWrap);
        }
    }

    private void ApplyCardMetricsToWrap(WrapPanel? wrap)
    {
        if (wrap is null) return;
        double halfGap = _cardGap / 2.0;

        foreach (Control child in wrap.Children)
        {
            child.Width = _cardWidth;
            child.Margin = new Thickness(halfGap);
            if (child is ContentControl { Content: StackPanel root } && root.Children.Count > 0 && root.Children[0] is Border posterBox)
            {
                posterBox.Height = _cardPosterHeight;
            }
        }

        int count = wrap.Children.Count;
        int rowCols = count > 0 ? Math.Min(count, _cardCols) : _cardCols;
        wrap.Width = Math.Ceiling(rowCols * (_cardWidth + _cardGap)) + 1.0;
    }

    private void RenderLibraryCards()
    {
        LibraryCardsWrap.Children.Clear();
        string query = (LibrarySearchBox.Text ?? "").Trim();

        var filtered = SortInstalledGames(_games
            .Where(g => string.IsNullOrEmpty(query)
                || g.GameTitle.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (g.Metadata?.DisplayTitle?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                || g.Platform.Contains(query, StringComparison.OrdinalIgnoreCase)));

        bool hasLibraryGames = _games.Count > 0;
        LibraryCountText.Text = _games.Count == 1 ? "1 game" : $"{_games.Count} games";
        LibraryEmptyState.IsVisible = !hasLibraryGames;
        LibraryFilterEmptyText.IsVisible = hasLibraryGames && filtered.Count == 0;

        foreach (InstalledGameState game in filtered)
        {
            LibraryCardsWrap.Children.Add(BuildLibraryCard(game));
        }

        ApplyCardMetricsToWrap(LibraryCardsWrap);
    }

    private Button BuildLibraryCard(InstalledGameState game)
    {
        string displayTitle = !string.IsNullOrWhiteSpace(game.Metadata?.DisplayTitle)
            ? game.Metadata!.DisplayTitle!
            : game.GameTitle;

        double halfGap = _cardGap / 2.0;
        var cardBtn = new Button
        {
            Classes = { "gameCardBtn" },
            Width = _cardWidth,
            Padding = new Thickness(0),
            Margin = new Thickness(halfGap),
            CornerRadius = new CornerRadius(10),
            Background = Brush.Parse("#141722"),
            BorderBrush = Brush.Parse(game.PendingConflictCount > 0 ? "#F97316" : "#262B3B"),
            BorderThickness = new Thickness(1.5),
            ClipToBounds = true,
            Tag = game.GameId
        };

        var rootStack = new StackPanel();

        // 2:3 Cover Poster Container
        var posterBox = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = _cardPosterHeight,
            Background = Brush.Parse("#181C28"),
            ClipToBounds = true
        };

        var posterPanel = new Panel();
        posterPanel.Children.Add(new TextBlock
        {
            Text = displayTitle,
            FontSize = 14,
            FontWeight = FontWeight.Bold,
            Foreground = Brush.Parse("#64748B"),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(14),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });

        Bitmap? coverBmp = TryLoadBitmap(game.CoverImagePath);
        if (coverBmp is not null)
        {
            posterPanel.Children.Add(new Image
            {
                Source = coverBmp,
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch
            });
        }

        // Top-left platform badge
        string platUpper = string.IsNullOrWhiteSpace(game.Platform) ? "PORT" : game.Platform.ToUpperInvariant();
        string platBg = platUpper == "N64" ? "#991B1B" : platUpper == "PS2" ? "#1E3A8A" : platUpper == "PC" ? "#065F46" : "#312E81";
        posterPanel.Children.Add(new Border
        {
            Background = Brush.Parse(platBg),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(7, 2),
            Margin = new Thickness(8),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock
            {
                Text = platUpper,
                FontSize = 10,
                FontWeight = FontWeight.ExtraBold,
                Foreground = Brush.Parse("#FFFFFF")
            }
        });

        CatalogGameItem? catUpdate = _catalog.FirstOrDefault(c => string.Equals(c.GameId, game.GameId, StringComparison.OrdinalIgnoreCase));
        bool hasUpdateBadge = catUpdate is not null && IsGameUpdateAvailable(game, catUpdate);
        if (hasUpdateBadge || game.PendingConflictCount > 0)
        {
            string badgeText = game.PendingConflictCount > 0
                ? "SAVE CONFLICT"
                : $"UPDATE {PortVersionService.FormatDisplay(catUpdate!.PortVersion)}";
            string bgHex = game.PendingConflictCount > 0 ? "#9A3412" : "#0E7490";
            string fgHex = game.PendingConflictCount > 0 ? "#FED7AA" : "#ECFEFF";
            posterPanel.Children.Add(new Border
            {
                Background = Brush.Parse(bgHex),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 2),
                Margin = new Thickness(8),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock
                {
                    Text = badgeText,
                    FontSize = 9.5,
                    FontWeight = FontWeight.Bold,
                    Foreground = Brush.Parse(fgHex)
                }
            });
        }

        posterBox.Child = posterPanel;
        rootStack.Children.Add(posterBox);

        // Card Footer
        var footer = new StackPanel { Spacing = 3, Margin = new Thickness(10, 9, 10, 10) };
        footer.Children.Add(new TextBlock
        {
            Text = displayTitle,
            FontSize = 13,
            FontWeight = FontWeight.Bold,
            Foreground = Brush.Parse("#F8FAFC"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        string romTag = !string.IsNullOrWhiteSpace(game.RomFileName) && !game.HasRom ? "Missing ROM" : "";
        string verLabel = PortVersionService.FormatDisplay(!string.IsNullOrWhiteSpace(game.PortVersion) ? game.PortVersion : game.ActiveVersion);
        string footerLabel = string.IsNullOrEmpty(romTag) ? verLabel : $"{verLabel} · {romTag}";
        footer.Children.Add(new TextBlock
        {
            Text = footerLabel,
            FontSize = 11,
            Foreground = Brush.Parse(game.HasRom || string.IsNullOrWhiteSpace(game.RomFileName) ? "#94A3B8" : "#FCA5A5"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        rootStack.Children.Add(footer);
        cardBtn.Content = rootStack;
        cardBtn.Click += (_, _) => OpenGameDetail(game);
        return cardBtn;
    }

    private void OpenGameDetail(InstalledGameState game, string? scrollToSection = null)
    {
        CancelActiveCapture();
        _selectedGame = game;
        RenderDetailHeader(game);
        RenderDetailSections();
        SwitchPage(PageDetail);
        DetailView.Offset = Vector.Zero;

        string section = (scrollToSection ?? "").Trim().ToLowerInvariant();
        if (section is "saves" or "controls")
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_activePage != PageDetail || !ReferenceEquals(_selectedGame, game)) return;
                if (section == "saves")
                    DetailSavesPanel.BringIntoView();
                else if (section == "controls")
                    DetailControlsPanel.BringIntoView();
            }, DispatcherPriority.Loaded);
        }
    }

    private void RenderDetailHeader(InstalledGameState game)
    {
        string displayTitle = !string.IsNullOrWhiteSpace(game.Metadata?.DisplayTitle)
            ? game.Metadata!.DisplayTitle!
            : game.GameTitle;

        string verDisplay = PortVersionService.FormatDisplay(!string.IsNullOrWhiteSpace(game.PortVersion) ? game.PortVersion : game.ActiveVersion);
        DetailTitleText.Text = displayTitle;
        DetailPlatformText.Text = string.IsNullOrWhiteSpace(game.Platform) ? "PORT" : game.Platform.ToUpperInvariant();
        DetailVersionText.Text = $"Version {verDisplay}";

        CatalogGameItem? catMatch = _catalog.FirstOrDefault(c => string.Equals(c.GameId, game.GameId, StringComparison.OrdinalIgnoreCase));
        bool canUpdateGame = catMatch is not null && IsGameUpdateAvailable(game, catMatch);
        _selectedGameCatalogUpdate = canUpdateGame ? catMatch : null;
        UpdateGameBtn.IsVisible = canUpdateGame;
        if (canUpdateGame && catMatch is not null)
        {
            UpdateGameBtn.Content = $"Update to {PortVersionService.FormatDisplay(catMatch.PortVersion)}";
        }

        Bitmap? coverBmp = TryLoadBitmap(game.CoverImagePath);
        DetailCoverImage.Source = coverBmp;
        DetailCoverImage.IsVisible = coverBmp is not null;
        DetailCoverFallbackText.IsVisible = coverBmp is null;
        DetailCoverFallbackText.Text = displayTitle;

        Bitmap? heroBmp = TryLoadBitmap(game.HeroImagePath) ?? coverBmp;
        DetailHeroBgImage.Source = heroBmp;
        DetailHeroBgImage.IsVisible = heroBmp is not null;

        PlayPrimaryBtn.Content = "Play";

        UpdateDevModeUi();
    }

    private void RenderDetailSections(bool includeControls = true)
    {
        if (_selectedGame is null) return;
        RenderDetailInfo();
        RenderDetailSaves();
        if (includeControls && _capturingEntry is null)
        {
            RenderDetailControls();
        }
    }

    private void RenderDetailInfo()
    {
        if (_selectedGame is null) return;
        GameMetadataPayload? meta = _selectedGame.Metadata ?? _storage.LoadGameMetadata(_selectedGame.GameId);

        InfoDeveloperText.Text = !string.IsNullOrWhiteSpace(meta?.Developer) ? meta.Developer : "—";
        InfoPublisherText.Text = !string.IsNullOrWhiteSpace(meta?.Publisher) ? meta.Publisher : "—";

        string rel = !string.IsNullOrWhiteSpace(meta?.ReleaseDate)
            ? meta!.ReleaseDate!
            : (!string.IsNullOrWhiteSpace(meta?.ReleaseYear) ? meta!.ReleaseYear! : "—");
        InfoReleaseText.Text = rel;
        InfoGenreText.Text = !string.IsNullOrWhiteSpace(meta?.Genre) ? meta.Genre : "—";

        string platLabel = !string.IsNullOrWhiteSpace(meta?.PlatformLabel)
            ? meta.PlatformLabel!
            : _selectedGame.Platform.ToUpperInvariant();
        string romDesc = string.IsNullOrWhiteSpace(_selectedGame.RomFileName) ? "None (Native PC)" : _selectedGame.RomFileName!;
        InfoPlatformRomText.Text = $"{platLabel} · {romDesc}";

        InfoModsText.Text = _selectedGame.ModCount > 0
            ? $"{_selectedGame.ModCount} mod(s): {string.Join(", ", _selectedGame.ModFolders)}"
            : "None";

        InfoSummaryText.Text = !string.IsNullOrWhiteSpace(meta?.Summary)
            ? meta.Summary
            : "No summary provided by Golem Build yet.";

        bool hasNotes = !string.IsNullOrWhiteSpace(meta?.Notes);
        InfoNotesSection.IsVisible = hasNotes;
        if (hasNotes)
        {
            InfoNotesText.Text = meta!.Notes!;
        }
    }

    private void RenderDetailControls()
    {
        ControlsRowsStack.Children.Clear();
        if (_selectedGame is null) return;

        _controlsConfig = _storage.LoadOrCreateControls(
            _selectedGame.GameId,
            _selectedGame.Platform,
            _selectedGame.GameTitle,
            _selectedGame.Manifest?.DefaultControls);

        if (_controlsConfig.Bindings.Count == 0)
        {
            ControlsRowsStack.Children.Add(new TextBlock
            {
                Text = "No action controls defined for this game yet.",
                FontSize = 12,
                Foreground = Brush.Parse("#64748B"),
                Margin = new Thickness(4, 6)
            });
            return;
        }

        foreach (ControlBindingEntry entry in _controlsConfig.Bindings)
        {
            var rowBorder = new Border
            {
                Background = Brush.Parse("#131620"),
                BorderBrush = Brush.Parse("#222634"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(12, 6)
            };

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,190,190") };

            var nameText = new TextBlock
            {
                Text = entry.DisplayName,
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                Foreground = Brush.Parse("#F8FAFC"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 8, 0)
            };
            Grid.SetColumn(nameText, 0);
            grid.Children.Add(nameText);

            bool capturingKbm = ReferenceEquals(_capturingEntry, entry) && !_capturingIsController;
            var kbmBtn = new Button
            {
                Classes = { "bindingBtn" },
                Margin = new Thickness(8, 0, 0, 0),
                Content = capturingKbm
                    ? BuildCapturingLabel(_captureSecondsRemaining)
                    : XboxGlyphBuilder.BuildKbmBadge(entry.KbmBinding)
            };
            if (capturingKbm) kbmBtn.Classes.Add("capturing");
            ToolTip.SetTip(kbmBtn, "Click to bind key or mouse");
            kbmBtn.Click += (_, _) =>
            {
                if (ReferenceEquals(_capturingEntry, entry) && !_capturingIsController)
                {
                    CancelActiveCapture();
                    return;
                }
                if (_capturingEntry is not null)
                {
                    CancelActiveCapture();
                }
                BeginCaptureBinding(entry, isController: false, kbmBtn);
            };
            Grid.SetColumn(kbmBtn, 1);
            grid.Children.Add(kbmBtn);

            bool capturingCtrl = ReferenceEquals(_capturingEntry, entry) && _capturingIsController;
            var ctrlBtn = new Button
            {
                Classes = { "bindingBtn" },
                Margin = new Thickness(8, 0, 0, 0),
                Content = capturingCtrl
                    ? BuildCapturingLabel(_captureSecondsRemaining)
                    : XboxGlyphBuilder.BuildControllerBadge(entry.ControllerBinding)
            };
            if (capturingCtrl) ctrlBtn.Classes.Add("capturing");
            ToolTip.SetTip(ctrlBtn, "Click to bind controller input");
            ctrlBtn.Click += (_, _) =>
            {
                if (ReferenceEquals(_capturingEntry, entry) && _capturingIsController)
                {
                    CancelActiveCapture();
                    return;
                }
                if (_capturingEntry is not null)
                {
                    CancelActiveCapture();
                }
                BeginCaptureBinding(entry, isController: true, ctrlBtn);
            };
            Grid.SetColumn(ctrlBtn, 2);
            grid.Children.Add(ctrlBtn);

            rowBorder.Child = grid;
            ControlsRowsStack.Children.Add(rowBorder);
        }
    }

    private static TextBlock BuildCapturingLabel(int secondsRemaining) => new()
    {
        Text = $"... {Math.Max(1, secondsRemaining)}s",
        FontSize = 12.5,
        FontWeight = FontWeight.Bold,
        Foreground = Brush.Parse("#93C5FD"),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    private void BeginCaptureBinding(ControlBindingEntry entry, bool isController, Button btn)
    {
        if (_capturingEntry is not null) return;

        _capturingEntry = entry;
        _capturingIsController = isController;
        _capturingButton = btn;
        _captureReadyForPointer = false;
        _captureSecondsRemaining = 5;

        if (!btn.Classes.Contains("capturing"))
        {
            btn.Classes.Add("capturing");
        }
        btn.Content = BuildCapturingLabel(_captureSecondsRemaining);

        _captureCountdownTimer.Stop();
        _captureCountdownTimer.Start();

        if (isController)
        {
            if (_gamepad is not null)
            {
                _gamepad.Pause();
                _pausedGamepadForCapture = true;
            }
            _controllerCaptureCts?.Cancel();
            _controllerCaptureCts?.Dispose();
            _controllerCaptureCts = new CancellationTokenSource();
            _ = RunControllerCaptureAsync(_controllerCaptureCts.Token);
        }
        else
        {
            if (!_kbmCaptureHandlersAttached)
            {
                AddHandler(InputElement.KeyDownEvent, OnCaptureKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
                AddHandler(InputElement.PointerPressedEvent, OnCapturePointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
                AddHandler(InputElement.PointerWheelChangedEvent, OnCapturePointerWheelChanged, RoutingStrategies.Tunnel, handledEventsToo: true);
                _kbmCaptureHandlersAttached = true;
            }
            Dispatcher.UIThread.Post(() => _captureReadyForPointer = true, DispatcherPriority.Input);
        }
    }

    private void OnCaptureCountdownTick(object? sender, EventArgs e)
    {
        if (_capturingEntry is null)
        {
            _captureCountdownTimer.Stop();
            return;
        }

        _captureSecondsRemaining--;
        if (_captureSecondsRemaining <= 0)
        {
            CancelActiveCapture();
            return;
        }

        if (_capturingButton is not null)
        {
            _capturingButton.Content = BuildCapturingLabel(_captureSecondsRemaining);
        }
    }

    private async Task RunControllerCaptureAsync(CancellationToken ct)
    {
        string? matched = await GamepadInputService.CaptureNextBindingAsync(ct);
        if (ct.IsCancellationRequested || string.IsNullOrWhiteSpace(matched))
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (!ct.IsCancellationRequested && _capturingEntry is not null && _capturingIsController)
            {
                CommitCapturedBinding(matched);
            }
        });
    }

    private void OnCaptureKeyDown(object? sender, KeyEventArgs e)
    {
        if (_capturingEntry is null || _capturingIsController) return;
        string? mapped = MapAvaloniaKeyToBinding(e.Key);
        if (mapped is null) return;
        e.Handled = true;
        CommitCapturedBinding(mapped);
    }

    private void OnCapturePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_capturingEntry is null || _capturingIsController || !_captureReadyForPointer) return;
        string? mapped = e.GetCurrentPoint(null).Properties.PointerUpdateKind switch
        {
            PointerUpdateKind.LeftButtonPressed => "Mouse Left",
            PointerUpdateKind.RightButtonPressed => "Mouse Right",
            PointerUpdateKind.MiddleButtonPressed => "Mouse Middle",
            PointerUpdateKind.XButton1Pressed => "Mouse 4",
            PointerUpdateKind.XButton2Pressed => "Mouse 5",
            _ => null
        };
        if (mapped is null) return;
        e.Handled = true;
        CommitCapturedBinding(mapped);
    }

    private void OnCapturePointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (_capturingEntry is null || _capturingIsController || !_captureReadyForPointer) return;
        if (Math.Abs(e.Delta.Y) < 0.05) return;
        e.Handled = true;
        CommitCapturedBinding(e.Delta.Y > 0 ? "Scroll Up" : "Scroll Down");
    }

    private void CommitCapturedBinding(string boundValue)
    {
        if (_capturingEntry is null) return;
        ControlBindingEntry entry = _capturingEntry;
        bool isController = _capturingIsController;

        if (isController)
        {
            entry.ControllerBinding = boundValue;
            entry.DefaultController = boundValue;
        }
        else
        {
            entry.KbmBinding = boundValue;
            entry.DefaultKbm = boundValue;
        }

        if (_controlsConfig is not null)
        {
            _controlsConfig.Customized = true;
            _storage.SaveControls(_controlsConfig);
            StatusFooterText.Text = $"Saved {entry.DisplayName} ({(isController ? "Controller" : "KB/Mouse")} → {boundValue}) into settings.json.";
        }

        StopCaptureOnly();
        RenderDetailControls();
    }

    private void CancelActiveCapture()
    {
        if (_capturingEntry is null) return;
        StopCaptureOnly();
        if (_activePage == PageDetail && _selectedGame is not null)
        {
            RenderDetailControls();
        }
    }

    private void StopCaptureOnly()
    {
        _captureCountdownTimer.Stop();

        if (_controllerCaptureCts is not null)
        {
            try { _controllerCaptureCts.Cancel(); } catch { }
            _controllerCaptureCts.Dispose();
            _controllerCaptureCts = null;
        }

        if (_kbmCaptureHandlersAttached)
        {
            RemoveHandler(InputElement.KeyDownEvent, OnCaptureKeyDown);
            RemoveHandler(InputElement.PointerPressedEvent, OnCapturePointerPressed);
            RemoveHandler(InputElement.PointerWheelChangedEvent, OnCapturePointerWheelChanged);
            _kbmCaptureHandlersAttached = false;
        }

        if (_pausedGamepadForCapture)
        {
            _gamepad?.Resume();
            _pausedGamepadForCapture = false;
        }

        if (_capturingButton is not null)
        {
            _capturingButton.Classes.Remove("capturing");
        }

        _capturingEntry = null;
        _capturingButton = null;
        _captureReadyForPointer = false;
        _captureSecondsRemaining = 0;
    }

    private static string? MapAvaloniaKeyToBinding(Key key)
    {
        if (key is >= Key.A and <= Key.Z)
        {
            return ((char)('A' + (key - Key.A))).ToString();
        }
        if (key is >= Key.D0 and <= Key.D9)
        {
            return ((char)('0' + (key - Key.D0))).ToString();
        }
        if (key is >= Key.F1 and <= Key.F12)
        {
            return $"F{(int)(key - Key.F1) + 1}";
        }
        return key switch
        {
            Key.Space => "Space",
            Key.LeftShift => "Left Shift",
            Key.RightShift => "Right Shift",
            Key.LeftCtrl => "Left Ctrl",
            Key.RightCtrl => "Right Ctrl",
            Key.LeftAlt => "Left Alt",
            Key.RightAlt => "Right Alt",
            Key.Tab => "Tab",
            Key.Enter or Key.Return => "Enter",
            Key.Escape => "Escape",
            Key.Back => "Backspace",
            Key.Up => "Up",
            Key.Down => "Down",
            Key.Left => "Left",
            Key.Right => "Right",
            _ => null
        };
    }

    private void RenderDetailSaves()
    {
        DetailConflictsStack.Children.Clear();
        SavesRowsStack.Children.Clear();
        if (_selectedGame is null) return;

        List<SaveConflictRecord> conflicts = SaveStagingManager.ListPendingConflicts(_storage.GetGameStagingDir(_selectedGame.GameId));
        foreach (SaveConflictRecord c in conflicts)
        {
            var card = new Border
            {
                Background = Brush.Parse("#2B1A12"),
                BorderBrush = Brush.Parse("#F97316"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14)
            };
            var stack = new StackPanel { Spacing = 8 };
            stack.Children.Add(new TextBlock
            {
                Text = $"Save Conflict Held in saves_staging/ (From {c.SourceDevice})",
                FontSize = 13.5,
                FontWeight = FontWeight.Bold,
                Foreground = Brush.Parse("#FED7AA")
            });
            stack.Children.Add(new TextBlock
            {
                Text = c.Summary,
                FontSize = 12,
                Foreground = Brush.Parse("#FDBA74"),
                TextWrapping = TextWrapping.Wrap
            });

            var btnRow = new WrapPanel { Orientation = Orientation.Horizontal };
            var keepBtn = new Button { Classes = { "secondaryActionBtn" }, Content = "Keep Local", Margin = new Thickness(0, 2, 8, 0) };
            var useBtn = new Button { Classes = { "primaryActionBtn" }, Content = "Use Incoming (Golem)", Margin = new Thickness(0, 2, 8, 0) };
            var bothBtn = new Button { Classes = { "secondaryActionBtn" }, Content = "Keep Both", Margin = new Thickness(0, 2, 0, 0) };

            string gameId = _selectedGame.GameId;
            keepBtn.Click += (_, _) => ResolveConflict(gameId, c, SaveConflictResolution.KeepLocal);
            useBtn.Click += (_, _) => ResolveConflict(gameId, c, SaveConflictResolution.UseIncoming);
            bothBtn.Click += (_, _) => ResolveConflict(gameId, c, SaveConflictResolution.KeepBoth);

            btnRow.Children.Add(keepBtn);
            btnRow.Children.Add(useBtn);
            btnRow.Children.Add(bothBtn);
            stack.Children.Add(btnRow);
            card.Child = stack;
            DetailConflictsStack.Children.Add(card);
        }

        List<SaveFileViewItem> saves = _storage.GetSaveEntriesWithOrigin(_selectedGame.GameId);
        if (saves.Count == 0)
        {
            SavesRowsStack.Children.Add(new TextBlock
            {
                Text = "No memcard saves yet for this game.",
                FontSize = 13,
                Foreground = Brush.Parse("#64748B"),
                Margin = new Thickness(6)
            });
            return;
        }

        foreach (SaveFileViewItem s in saves)
        {
            bool fromGolem = string.Equals(s.Origin, "Golem", StringComparison.OrdinalIgnoreCase);
            var row = new Border
            {
                Background = Brush.Parse("#151822"),
                BorderBrush = Brush.Parse("#242838"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(14, 9)
            };

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,180,90,130") };
            var nameTb = new TextBlock
            {
                Text = s.RelativePath,
                FontSize = 12.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = Brush.Parse("#F8FAFC"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(nameTb, 0);
            grid.Children.Add(nameTb);

            var timeTb = new TextBlock
            {
                Text = s.LastWriteUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                FontSize = 12,
                Foreground = Brush.Parse("#CBD5E1"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(timeTb, 1);
            grid.Children.Add(timeTb);

            var sizeTb = new TextBlock
            {
                Text = SyncPathHelper.FormatBytes(s.SizeBytes),
                FontSize = 12,
                Foreground = Brush.Parse("#94A3B8"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(sizeTb, 2);
            grid.Children.Add(sizeTb);

            var originPill = new Border
            {
                Background = Brush.Parse(fromGolem ? "#172554" : "#064E3B"),
                BorderBrush = Brush.Parse(fromGolem ? "#3B82F6" : "#10B981"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(999),
                Padding = new Thickness(10, 2),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = s.Origin,
                    FontSize = 11,
                    FontWeight = FontWeight.Bold,
                    Foreground = Brush.Parse(fromGolem ? "#93C5FD" : "#6EE7B7")
                }
            };
            Grid.SetColumn(originPill, 3);
            grid.Children.Add(originPill);

            row.Child = grid;
            SavesRowsStack.Children.Add(row);
        }
    }

    private void ResolveConflict(string gameId, SaveConflictRecord c, SaveConflictResolution res)
    {
        SaveStagingManager.ResolveConflict(
            c.StagingDir,
            _storage.GetGameMemcardDir(gameId),
            _storage.GetGameBackupDir(gameId),
            res);
        if (res == SaveConflictResolution.UseIncoming)
        {
            _storage.MarkAllCurrentSavesOrigin(gameId, "Golem");
        }
        else if (res == SaveConflictResolution.KeepBoth)
        {
            _storage.ScanAndMarkLocalPlaySaves(gameId);
        }
        StatusFooterText.Text = $"Resolved save conflict ({res}).";
        RefreshLibrary();
    }

    private Task<bool> LoadCatalogAsync(bool forceRefresh = false)
    {
        if (_headlessRender || _shuttingDown) return Task.FromResult(false);
        if (!forceRefresh && _activeCatalogTask is { IsCompleted: false } existing)
        {
            return existing;
        }
        Task<bool> t = LoadCatalogCoreAsync();
        _activeCatalogTask = t;
        return t;
    }

    private async Task<bool> LoadCatalogCoreAsync()
    {
        try
        {
            string org = string.IsNullOrWhiteSpace(_storage.Settings.CatalogGitHubOrg)
                ? GitHubCatalogService.DefaultOrg
                : _storage.Settings.CatalogGitHubOrg.Trim();

            SetStatus($"Syncing catalog from github.com/orgs/{org}...");
            Task<(List<CatalogGameItem> Items, bool AuthUsed, string? Note)> ghTask =
                _gitHubCatalog.FetchOrgCatalogAsync(org);

            List<(string Host, int Port, string Label)> candidates = ResolveBuildCandidates();
            List<CatalogGameItem>? lanFetched = null;
            (string Host, int Port, string Label) workingTarget = ("", 0, "");
            var attemptErrors = new List<string>();
            bool sawUnauthorized = false;

            foreach (var cand in candidates)
            {
                try
                {
                    using var directCts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                    lanFetched = await _client.GetBuildCatalogAsync(cand.Host, cand.Port, directCts.Token);
                    workingTarget = cand;
                    break;
                }
                catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized
                    || ex.Message.Contains("401", StringComparison.OrdinalIgnoreCase)
                    || ex.Message.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase))
                {
                    sawUnauthorized = true;
                    break;
                }
                catch (OperationCanceledException)
                {
                    attemptErrors.Add($"{cand.Host}:{cand.Port} (timed out)");
                }
                catch (Exception ex)
                {
                    attemptErrors.Add($"{cand.Host}:{cand.Port} ({ShortCatalogError(ex)})");
                }
            }

            var (ghItems, ghAuthUsed, ghNote) = await ghTask.ConfigureAwait(false);
            if (_shuttingDown) return false;

            if (lanFetched is null && candidates.Count > 0 && !sawUnauthorized && _catalogViaReversePush && _catalog.Count > 0)
            {
                lanFetched = _catalog.Where(c => !string.Equals(c.SourceKind, "GitHub", StringComparison.OrdinalIgnoreCase)).ToList();
            }

            List<CatalogGameItem> merged = MergeCatalogItems(ghItems, lanFetched);

            if (merged.Count == 0)
            {
                if (!IsLatchedToBuild) _catalog.Clear();
                _lastWorkingBuildTarget = null;
                _catalogLoadedOnce = true;
                _catalogNeedsLink = candidates.Count == 0 || sawUnauthorized;
                _catalogStatusError = !string.IsNullOrWhiteSpace(ghNote)
                    ? ghNote
                    : (attemptErrors.Count > 0 ? $"Tried {string.Join("; ", attemptErrors.Distinct(StringComparer.Ordinal))}" : null);

                string msg = !ghAuthUsed && string.IsNullOrWhiteSpace(DeveloperEnvTokenService.GetGitHubTokenInfo().Token)
                    ? $"No public catalog repos in {org} — enable Developer Mode to add your GitHub API key, or link PC."
                    : (_catalogStatusError ?? $"No catalog games available in {org}.");
                SetStatus(msg);
                RenderDownloadsCards();
                return false;
            }

            _lastWorkingBuildTarget = lanFetched is not null ? workingTarget : null;
            _catalog = merged;
            _catalogNeedsLink = false;
            _catalogStatusError = null;
            _catalogLoadedOnce = true;
            _catalogViaReversePush = false;

            foreach (CatalogGameItem item in _catalog)
            {
                if (item.Metadata is not null)
                {
                    _storage.SaveGameMetadata(item.GameId, item.Metadata);
                }
            }

            string sourceSummary = lanFetched is not null
                ? $"github.com/{org} + {workingTarget.Label}"
                : $"github.com/orgs/{org}";
            SetStatus($"Catalog ready ({_catalog.Count} available from {sourceSummary}).");
            UpdateLanStatusBadge();
            RenderLibraryCards();
            RenderDownloadsCards();

            if (lanFetched is not null)
            {
                _ = FetchMissingArtworkAsync(workingTarget, _catalog.ToList());
            }
            _ = AutoScrapeMissingCatalogCoversAsync(_catalog.ToList());
            return true;
        }
        catch (Exception ex)
        {
            _lastWorkingBuildTarget = null;
            _catalogLoadedOnce = true;
            _catalogStatusError = ex.Message;
            SetStatus($"Catalog unavailable ({ex.Message}). Library games remain ready.");
            RenderDownloadsCards();
            return false;
        }
    }

    private static List<CatalogGameItem> MergeCatalogItems(
        IReadOnlyList<CatalogGameItem> gitHubItems,
        IReadOnlyList<CatalogGameItem>? lanItems)
    {
        var merged = new List<CatalogGameItem>();
        var byKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        static string NormKey(CatalogGameItem c)
        {
            if (!string.IsNullOrWhiteSpace(c.GameId)) return c.GameId.Trim();
            return $"{c.Platform}-{c.DisplayTitle}".ToLowerInvariant();
        }

        foreach (CatalogGameItem gh in gitHubItems)
        {
            string k = NormKey(gh);
            if (byKey.ContainsKey(k)) continue;
            byKey[k] = merged.Count;
            merged.Add(gh);
        }

        if (lanItems is not null)
        {
            foreach (CatalogGameItem lan in lanItems)
            {
                string k = NormKey(lan);
                if (byKey.TryGetValue(k, out int idx))
                {
                    CatalogGameItem gh = merged[idx];
                    if (string.IsNullOrWhiteSpace(gh.ReleaseDownloadApiUrl))
                    {
                        lan.GitHubRepoFullName = gh.GitHubRepoFullName;
                        lan.GitHubRepoUrl = gh.GitHubRepoUrl;
                        lan.IsPrivateRepo = gh.IsPrivateRepo;
                        merged[idx] = lan;
                    }
                    else
                    {
                        gh.HasRom |= lan.HasRom;
                        gh.RomFileName ??= lan.RomFileName;
                        if (gh.RomSizeBytes <= 0) gh.RomSizeBytes = lan.RomSizeBytes;
                    }
                    continue;
                }
                byKey[k] = merged.Count;
                merged.Add(lan);
            }
        }

        return merged
            .OrderBy(c => c.DisplayTitle, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string ShortCatalogError(Exception ex)
    {
        string msg = ex.InnerException?.Message ?? ex.Message;
        if (string.IsNullOrWhiteSpace(msg)) return ex.GetType().Name;
        if (msg.Contains("refused", StringComparison.OrdinalIgnoreCase)) return "connection refused";
        if (msg.Contains("timed out", StringComparison.OrdinalIgnoreCase) || msg.Contains("canceled", StringComparison.OrdinalIgnoreCase)) return "timed out";
        return msg.Length > 80 ? msg[..80] + "..." : msg;
    }

    private List<HandheldPendingRequest> DrainPendingRequests()
    {
        lock (_pendingReqLock)
        {
            if (_pendingRequests.Count == 0) return [];
            var copy = _pendingRequests.ToList();
            _pendingRequests.Clear();
            return copy;
        }
    }

    private string EnqueuePendingRequest(string kind, string gameId = "", string pin = "", string peerId = "", string peerAlias = "")
    {
        string reqId = Guid.NewGuid().ToString("N");
        lock (_pendingReqLock)
        {
            _pendingRequests.RemoveAll(r =>
                string.Equals(r.Kind, kind, StringComparison.OrdinalIgnoreCase)
                && string.Equals(r.GameId, gameId, StringComparison.OrdinalIgnoreCase));
            _pendingRequests.Add(new HandheldPendingRequest
            {
                RequestId = reqId,
                Kind = kind,
                GameId = gameId,
                Pin = pin,
                PeerId = peerId,
                PeerAlias = peerAlias,
                CreatedUtc = DateTime.UtcNow
            });
        }
        return reqId;
    }

    private async Task<HandheldTransferStatusUpdate> SendReverseRequestAndWaitAsync(
        string kind,
        string gameId,
        Action<HandheldTransferStatusUpdate>? onProgress,
        TimeSpan timeout)
    {
        string reqId = EnqueuePendingRequest(kind, gameId);
        var tcs = new TaskCompletionSource<HandheldTransferStatusUpdate>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingTransferWaiters[reqId] = tcs;
        _activeTransferProgressCallback = onProgress;

        if (_discovery is not null)
        {
            _ = _discovery.SendImmediateAnnounceAsync(requestReplies: true);
        }

        try
        {
            Task completed = await Task.WhenAny(tcs.Task, Task.Delay(timeout));
            if (completed != tcs.Task)
            {
                throw new TimeoutException($"Timed out waiting for PC to complete '{kind}'.");
            }
            return await tcs.Task;
        }
        finally
        {
            _pendingTransferWaiters.TryRemove(reqId, out _);
            if (_activeTransferProgressCallback == onProgress)
            {
                _activeTransferProgressCallback = null;
            }
        }
    }

    private void HandleCatalogPushed(CatalogPushEnvelope env)
    {
        if (_shuttingDown) return;
        string label = string.IsNullOrWhiteSpace(env.SourceAlias) ? "Build PC" : env.SourceAlias.Trim();
        _lastWorkingBuildTarget = (env.SourceHost, env.SourcePort, label);
        if (env.IsDirectWired && !string.IsNullOrWhiteSpace(env.SourceHost))
        {
            int port = env.SourcePort > 0 ? env.SourcePort : GolemSyncDefaults.DefaultBuildPort;
            _wiredPushBuildTarget = (env.SourceHost.Trim(), port, label);
            _lastWiredPushUtc = DateTime.UtcNow;
        }
        _catalog = env.Items ?? [];
        _catalogStatusError = null;
        _catalogNeedsLink = false;
        _catalogLoadedOnce = true;
        _catalogViaReversePush = true;

        foreach (CatalogGameItem item in _catalog)
        {
            if (item.Metadata is not null)
            {
                _storage.SaveGameMetadata(item.GameId, item.Metadata);
            }
        }

        UpdatePeersUi();
        UpdateLanStatusBadge();
        SetStatus($"Catalog ready ({_catalog.Count} pushed by {label}).");
        RenderLibraryCards();
        RenderDownloadsCards();
        _catalogPushWaiter?.TrySetResult(true);
    }

    private void HandleTransferStatusUpdate(HandheldTransferStatusUpdate update)
    {
        if (_shuttingDown) return;
        _activeTransferProgressCallback?.Invoke(update);
        if (update.Phase is "completed" or "failed")
        {
            if (_pendingTransferWaiters.TryRemove(update.RequestId, out var tcs))
            {
                tcs.TrySetResult(update);
            }
        }
    }

    private async Task FetchMissingArtworkAsync((string Host, int Port, string Label) target, List<CatalogGameItem> itemsSnapshot)
    {
        try
        {
            var jobs = new List<(string GameId, string Kind)>();
            foreach (CatalogGameItem item in itemsSnapshot)
            {
                if (item.HasCoverArt && _storage.GetArtworkPath(item.GameId, "cover") is null)
                    jobs.Add((item.GameId, "cover"));
                if (item.HasHeroArt && _storage.GetArtworkPath(item.GameId, "hero") is null)
                    jobs.Add((item.GameId, "hero"));
            }
            if (jobs.Count == 0 || _shuttingDown) return;

            int savedCount = 0;
            using var gate = new SemaphoreSlim(4, 4);
            var tasks = jobs.Select(async job =>
            {
                await gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (_shuttingDown) return;
                    var art = await _client.DownloadArtworkAsync(target.Host, target.Port, job.GameId, job.Kind).ConfigureAwait(false);
                    if (art is not null)
                    {
                        _storage.SaveArtwork(job.GameId, job.Kind, art.Value.Ext, art.Value.Bytes);
                        Interlocked.Increment(ref savedCount);
                    }
                }
                catch { }
                finally
                {
                    gate.Release();
                }
            }).ToArray();

            await Task.WhenAll(tasks).ConfigureAwait(false);
            if (savedCount > 0 && !_shuttingDown)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (_shuttingDown) return;
                    RenderLibraryCards();
                    RenderDownloadsCards();
                });
            }
        }
        catch { }
    }

    private void RenderDownloadsCards()
    {
        DownloadsCardsWrap.Children.Clear();
        string query = (LibrarySearchBox.Text ?? "").Trim();

        DownloadsCountText.Text = _catalog.Count == 1 ? "1 available" : $"{_catalog.Count} available";

        var filtered = SortCatalogGames(_catalog
            .Where(c => string.IsNullOrEmpty(query)
                || c.DisplayTitle.Contains(query, StringComparison.OrdinalIgnoreCase)
                || c.Platform.Contains(query, StringComparison.OrdinalIgnoreCase)));

        if (_catalog.Count == 0)
        {
            DownloadsEmptyState.IsVisible = true;
            bool isWired = IsWiredConnected;
            bool needsLink = !isWired && (_catalogNeedsLink || !IsLatchedToBuild);
            bool hasGhKey = !string.IsNullOrWhiteSpace(DeveloperEnvTokenService.GetGitHubTokenInfo().Token);
            LinkCatalogNowBtn.IsVisible = needsLink;
            EnableWiredCatalogBtn.IsVisible = needsLink && !IsWiredLinkConfigured;
            DownloadsRetryBtn.IsVisible = !needsLink && !string.IsNullOrWhiteSpace(_catalogStatusError);
            OpenDevModeCatalogBtn.IsVisible = !hasGhKey && !_runningSelfTest;
            if (isWired)
            {
                string wiredName = GetActiveWiredBuildPeer()?.Alias ?? "Golem Build PC";
                DownloadsEmptyTitleText.Text = $"Plugged into {wiredName} (Wired)";
                DownloadsEmptyHintText.Text = "Connected directly via cable — loading catalog from Golem Build...";
                DownloadsEmptyHintText.IsVisible = true;
                EnqueuePendingRequest("refresh_catalog");
            }
            else if (needsLink)
            {
                DownloadsEmptyTitleText.Text = "Link Your Catalog";
                DownloadsEmptyHintText.IsVisible = false;
            }
            else if (!string.IsNullOrWhiteSpace(_catalogStatusError))
            {
                DownloadsEmptyTitleText.Text = "Could not load Golem Build catalog";
                DownloadsEmptyHintText.Text = $"{_catalogStatusError} [build {_currentBuild.BuildId}] — Your installed Library games still work normally.";
                DownloadsEmptyHintText.IsVisible = true;
            }
            else if (ResolveBuildTarget() is null)
            {
                DownloadsEmptyTitleText.Text = "No Golem Build PC Connected";
                DownloadsEmptyHintText.Text = "Open Golem on your Windows PC, or configure it in Settings.";
                DownloadsEmptyHintText.IsVisible = true;
            }
            else if (!_catalogLoadedOnce || _activeCatalogTask is { IsCompleted: false })
            {
                DownloadsEmptyTitleText.Text = "Searching for Golem Build...";
                DownloadsEmptyHintText.Text = "Looking for Golem on your local network...";
                DownloadsEmptyHintText.IsVisible = true;
            }
            else
            {
                DownloadsEmptyTitleText.Text = "No finished PC ports found on Golem Build";
                DownloadsEmptyHintText.Text = "Build a PC port (or connect a native PC game) in Golem on your PC and it will appear here.";
                DownloadsEmptyHintText.IsVisible = true;
            }
            return;
        }

        LinkCatalogNowBtn.IsVisible = false;
        EnableWiredCatalogBtn.IsVisible = false;
        DownloadsRetryBtn.IsVisible = false;
        OpenDevModeCatalogBtn.IsVisible = false;
        if (filtered.Count == 0)
        {
            DownloadsEmptyState.IsVisible = true;
            DownloadsEmptyTitleText.Text = "No matching catalog games";
            DownloadsEmptyHintText.Text = "Try clearing your search filter.";
            DownloadsEmptyHintText.IsVisible = true;
            return;
        }

        DownloadsEmptyState.IsVisible = false;

        var installedById = _games.ToDictionary(g => g.GameId, StringComparer.OrdinalIgnoreCase);
        double halfGap = _cardGap / 2.0;

        foreach (CatalogGameItem item in filtered)
        {
            installedById.TryGetValue(item.GameId, out InstalledGameState? installedGame);
            bool installed = installedGame is not null;
            bool updateAvail = installedGame is not null && IsGameUpdateAvailable(game: installedGame, item);
            string? coverPath = _storage.GetArtworkPath(item.GameId, "cover");
            Bitmap? coverBmp = TryLoadBitmap(coverPath);

            var cardBtn = new Button
            {
                Classes = { "gameCardBtn" },
                Width = _cardWidth,
                Background = Brush.Parse("#141722"),
                BorderBrush = Brush.Parse(updateAvail ? "#06B6D4" : (installed ? "#16A34A" : "#262B3B")),
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(0),
                Margin = new Thickness(halfGap),
                ClipToBounds = true,
                Tag = item.GameId
            };

            var stack = new StackPanel();

            var posterBox = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Height = _cardPosterHeight,
                Background = Brush.Parse("#181C28"),
                ClipToBounds = true
            };
            var posterPanel = new Panel();
            posterPanel.Children.Add(new TextBlock
            {
                Text = item.DisplayTitle,
                FontSize = 14,
                FontWeight = FontWeight.Bold,
                Foreground = Brush.Parse("#64748B"),
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(14),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
            if (coverBmp is not null)
            {
                posterPanel.Children.Add(new Image
                {
                    Source = coverBmp,
                    Stretch = Stretch.UniformToFill,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch
                });
            }

            string platUpper = string.IsNullOrWhiteSpace(item.Platform) ? "PC" : item.Platform.ToUpperInvariant();
            string platBg = platUpper == "N64" ? "#991B1B" : platUpper == "PS2" ? "#1E3A8A" : platUpper == "PC" ? "#065F46" : "#312E81";
            posterPanel.Children.Add(new Border
            {
                Background = Brush.Parse(platBg),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 2),
                Margin = new Thickness(8),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock { Text = platUpper, FontSize = 10, FontWeight = FontWeight.ExtraBold, Foreground = Brush.Parse("#FFFFFF") }
            });

            if (updateAvail)
            {
                posterPanel.Children.Add(new Border
                {
                    Background = Brush.Parse("#0E7490"),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(7, 2),
                    Margin = new Thickness(8),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Child = new TextBlock
                    {
                        Text = $"UPDATE {PortVersionService.FormatDisplay(item.PortVersion)}",
                        FontSize = 9.5,
                        FontWeight = FontWeight.Bold,
                        Foreground = Brush.Parse("#ECFEFF")
                    }
                });
            }
            else if (installed)
            {
                posterPanel.Children.Add(new Border
                {
                    Background = Brush.Parse("#065F46"),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(7, 2),
                    Margin = new Thickness(8),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Child = new TextBlock { Text = "INSTALLED", FontSize = 9.5, FontWeight = FontWeight.Bold, Foreground = Brush.Parse("#6EE7B7") }
                });
            }

            posterBox.Child = posterPanel;
            stack.Children.Add(posterBox);

            var body = new StackPanel { Spacing = 6, Margin = new Thickness(10) };
            body.Children.Add(new TextBlock
            {
                Text = item.DisplayTitle,
                FontSize = 13,
                FontWeight = FontWeight.Bold,
                Foreground = Brush.Parse("#F8FAFC"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            bool isGitHubRepoOnly = string.Equals(item.SourceKind, "GitHub", StringComparison.OrdinalIgnoreCase)
                && string.IsNullOrWhiteSpace(item.ReleaseDownloadApiUrl);

            var tags = new List<string> { isGitHubRepoOnly ? "Source Repo" : PortVersionService.FormatDisplay(item.PortVersion) };
            if (item.HasRom) tags.Add(SyncPathHelper.FormatBytes(item.RomSizeBytes));
            else if (item.ReleaseAssetSizeBytes > 0) tags.Add(SyncPathHelper.FormatBytes(item.ReleaseAssetSizeBytes));
            body.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", tags),
                FontSize = 11,
                Foreground = Brush.Parse("#94A3B8"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            string pillBg = updateAvail ? "#0E7490" : (installed ? "#132A1F" : (isGitHubRepoOnly ? "#1E293B" : "#1D4ED8"));
            string pillBorder = updateAvail ? "#06B6D4" : (installed ? "#16A34A" : (isGitHubRepoOnly ? "#334155" : "#3B82F6"));
            string pillFg = updateAvail ? "#ECFEFF" : (installed ? "#86EFAC" : (isGitHubRepoOnly ? "#CBD5E1" : "#FFFFFF"));
            string pillLabel = updateAvail ? "View & Update" : (installed ? "In Library" : (isGitHubRepoOnly ? "No Release Yet" : "Download"));

            body.Children.Add(new Border
            {
                Background = Brush.Parse(pillBg),
                BorderBrush = Brush.Parse(pillBorder),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Height = 30,
                Padding = new Thickness(8, 0),
                Margin = new Thickness(0, 2, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Child = new TextBlock
                {
                    Text = pillLabel,
                    FontSize = 12,
                    FontWeight = FontWeight.Bold,
                    Foreground = Brush.Parse(pillFg),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });

            stack.Children.Add(body);
            cardBtn.Content = stack;
            if (installedGame is not null)
            {
                InstalledGameState detailTarget = installedGame;
                cardBtn.Click += (_, _) => OpenGameDetail(detailTarget);
            }
            else
            {
                CatalogGameItem dlTarget = item;
                cardBtn.Click += (_, _) => _ = DownloadCatalogItemAsync(dlTarget, showCompletionPopup: true);
            }
            DownloadsCardsWrap.Children.Add(cardBtn);
        }

        ApplyCardMetricsToWrap(DownloadsCardsWrap);
    }

    private async Task<bool> DownloadCatalogItemAsync(
        CatalogGameItem item,
        bool showCompletionPopup = true,
        int stepIndex = 1,
        int totalSteps = 1)
    {
        if (_downloading) return false;

        bool isGitHubItem = string.Equals(item.SourceKind, "GitHub", StringComparison.OrdinalIgnoreCase);
        if (isGitHubItem && !string.IsNullOrWhiteSpace(item.ReleaseDownloadApiUrl))
        {
            _downloading = true;
            TransferProgressBar.IsVisible = true;
            TransferProgressBar.Value = 0;
            string ghVer = PortVersionService.FormatDisplay(item.PortVersion);
            if (showCompletionPopup)
            {
                ShowProgressOverlay($"Downloading {item.DisplayTitle}", $"Fetching {ghVer} from {item.GitHubRepoFullName}...", 0);
            }
            string dlFile = Path.Combine(_storage.ReleasesDir, $".ghdl_{Guid.NewGuid():N}_{SyncPathHelper.SanitizeSegment(item.ReleaseAssetName ?? "release.zip")}");
            try
            {
                var ghProg = new Progress<TransferProgress>(p =>
                {
                    double pct = Math.Clamp(p.Percentage * 0.85, 0, 85);
                    TransferProgressBar.Value = pct;
                    UpdateProgressOverlayState($"Downloading {item.DisplayTitle} {ghVer} ({p.Percentage:0}%)...", pct);
                    SetStatus($"Downloading {item.DisplayTitle} {ghVer} ({p.Percentage:0}%)");
                });
                using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
                await _gitHubCatalog.DownloadReleaseAssetAsync(
                    item.ReleaseDownloadApiUrl,
                    dlFile,
                    item.ReleaseAssetSizeBytes,
                    item.ReleaseAssetName ?? item.DisplayTitle,
                    ghProg,
                    cts.Token);

                if (item.Metadata is not null)
                {
                    _storage.SaveGameMetadata(item.GameId, item.Metadata);
                }

                if (dlFile.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    UpdateProgressOverlayState($"Extracting {item.DisplayTitle} ({ghVer})...", 90);
                    await using var rs = File.OpenRead(dlFile);
                    await _storage.ReceiveReleaseZipAsync(rs);
                }
                else
                {
                    throw new InvalidOperationException($"Unsupported release archive format '{Path.GetExtension(dlFile)}' (expected .zip).");
                }

                UpdateProgressOverlayState($"Installed {item.DisplayTitle} ({ghVer}).", 100);
                SetStatus($"Installed {item.DisplayTitle} ({ghVer}) from GitHub!");
                RefreshLibrary();
                RenderDownloadsCards();
                if (showCompletionPopup)
                {
                    HideProgressOverlay();
                    ShowUpdateCompletePopup("Download Complete", $"• {item.DisplayTitle}: installed {ghVer} from GitHub");
                }
                return true;
            }
            catch (Exception ex)
            {
                SetStatus($"GitHub download failed: {ex.Message}");
                if (showCompletionPopup)
                {
                    HideProgressOverlay();
                    ShowUpdateCompletePopup("Download Failed", ex.Message);
                }
                return false;
            }
            finally
            {
                TransferProgressBar.IsVisible = false;
                _downloading = false;
                try { if (File.Exists(dlFile)) File.Delete(dlFile); } catch { }
            }
        }

        (string Host, int Port)? target = ResolveBuildTarget();
        if (target is null)
        {
            string msg = isGitHubItem
                ? $"No GitHub Release binary is uploaded for {item.DisplayTitle} ({item.GitHubRepoFullName}) yet, and no Golem Build PC is connected."
                : "No Golem Build PC connected.";
            SetStatus(msg);
            if (showCompletionPopup && isGitHubItem)
            {
                ShowUpdateCompletePopup("Release Not Uploaded Yet", msg);
            }
            return false;
        }

        _downloading = true;
        TransferProgressBar.IsVisible = true;
        TransferProgressBar.Value = 0;

        int safeSteps = Math.Max(1, totalSteps);
        double stepStartPct = ((stepIndex - 1) * 100.0) / safeSteps;
        double stepSpanPct = 100.0 / safeSteps;
        double ToOverallPct(double localPct) => stepStartPct + (Math.Clamp(localPct, 0.0, 100.0) / 100.0) * stepSpanPct;

        if (showCompletionPopup)
        {
            ShowProgressOverlay($"Downloading {item.DisplayTitle}", $"Preparing {PortVersionService.FormatDisplay(item.PortVersion)}...", 0);
        }

        string tmpZip = Path.Combine(_storage.ReleasesDir, $".dl_{Guid.NewGuid():N}.zip");
        try
        {
            if (_catalogViaReversePush)
            {
                return await RequestReverseInstallAsync(item, showCompletionPopup, ToOverallPct);
            }

            bool needsRom = false;
            if (item.HasRom && !string.IsNullOrWhiteSpace(item.RomFileName))
            {
                RomCheckResponse chk = _storage.CheckRom(new RomCheckRequest
                {
                    GameId = item.GameId,
                    Platform = item.Platform,
                    FileName = item.RomFileName
                });
                needsRom = !chk.Exists;
            }

            if (item.Metadata is not null)
            {
                _storage.SaveGameMetadata(item.GameId, item.Metadata);
            }

            if (needsRom && !string.IsNullOrWhiteSpace(item.RomFileName))
            {
                var romProgress = new Progress<TransferProgress>(p =>
                {
                    double localPct = p.Percentage * 0.45;
                    TransferProgressBar.Value = localPct;
                    UpdateProgressOverlayState($"Downloading ROM ({p.Percentage:0}%)...", ToOverallPct(localPct));
                    SetStatus($"Downloading ROM '{p.FileName}' ({p.Percentage:0}%)");
                });
                UpdateProgressOverlayState($"Downloading ROM '{item.RomFileName}'...", ToOverallPct(1));
                SetStatus($"Downloading ROM '{item.RomFileName}'...");
                using var romTimeoutCts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
                var (dlPath, fileName, plat, sha) = await _client.DownloadRomAsync(
                    target.Value.Host, target.Value.Port, item.GameId, _storage.SavesStagingDir, romProgress, romTimeoutCts.Token);
                await using var romStream = File.OpenRead(dlPath);
                await _storage.ReceiveRomStreamAsync(romStream, plat, fileName, sha, item.GameId);
                try { File.Delete(dlPath); } catch { }
            }

            string verDisp = PortVersionService.FormatDisplay(item.PortVersion);
            double dlStart = needsRom ? 45.0 : 0.0;
            double dlSpan = needsRom ? 40.0 : 85.0;
            var rcProgress = new Progress<TransferProgress>(p =>
            {
                double localPct = dlStart + (p.Percentage / 100.0) * dlSpan;
                TransferProgressBar.Value = localPct;
                UpdateProgressOverlayState($"Downloading {item.DisplayTitle} {verDisp} ({p.Percentage:0}%)...", ToOverallPct(localPct));
                SetStatus($"Downloading {item.DisplayTitle} {verDisp} ({p.Percentage:0}%)");
            });

            UpdateProgressOverlayState($"Downloading {item.DisplayTitle} ({verDisp})...", ToOverallPct(dlStart));
            SetStatus($"Downloading {item.DisplayTitle} {verDisp}...");
            using var dlTimeoutCts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            await _client.DownloadRcZipAsync(target.Value.Host, target.Value.Port, item.GameId, tmpZip, rcProgress, dlTimeoutCts.Token);

            UpdateProgressOverlayState($"Extracting {item.DisplayTitle} ({verDisp})...", ToOverallPct(88));
            SetStatus($"Extracting {item.DisplayTitle} ({verDisp})...");
            await using (var rcStream = File.OpenRead(tmpZip))
            {
                await _storage.ReceiveReleaseZipAsync(rcStream);
            }

            UpdateProgressOverlayState($"Installed {item.DisplayTitle} ({verDisp}).", ToOverallPct(100));
            SetStatus($"Installed {item.DisplayTitle} ({verDisp})!");
            RefreshLibrary();
            RenderDownloadsCards();

            if (showCompletionPopup)
            {
                HideProgressOverlay();
                ShowUpdateCompletePopup("Update Complete", $"• {item.DisplayTitle}: installed {verDisp}");
            }
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or TimeoutException)
        {
            if (!_catalogViaReversePush)
            {
                try
                {
                    _catalogViaReversePush = true;
                    return await RequestReverseInstallAsync(item, showCompletionPopup, ToOverallPct);
                }
                catch (Exception revEx)
                {
                    SetStatus($"Download failed: {revEx.Message}");
                    if (showCompletionPopup) HideProgressOverlay();
                    return false;
                }
            }
            SetStatus($"Download failed: {ex.Message}");
            if (showCompletionPopup) HideProgressOverlay();
            return false;
        }
        catch (Exception ex)
        {
            SetStatus($"Download failed: {ex.Message}");
            if (showCompletionPopup)
            {
                HideProgressOverlay();
            }
            return false;
        }
        finally
        {
            TransferProgressBar.IsVisible = false;
            _downloading = false;
            try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
        }
    }

    private async Task<bool> RequestReverseInstallAsync(
        CatalogGameItem item,
        bool showCompletionPopup,
        Func<double, double> toOverallPct)
    {
        if (item.Metadata is not null)
        {
            _storage.SaveGameMetadata(item.GameId, item.Metadata);
        }

        string verDisp = PortVersionService.FormatDisplay(item.PortVersion);
        UpdateProgressOverlayState($"Requesting {item.DisplayTitle} ({verDisp}) from PC...", toOverallPct(2));
        SetStatus($"Waiting for PC to push {item.DisplayTitle} ({verDisp})...");

        HandheldTransferStatusUpdate result = await SendReverseRequestAndWaitAsync(
            "install_game",
            item.GameId,
            upd =>
            {
                double clamped = Math.Clamp(upd.Percentage, 0.0, 100.0);
                TransferProgressBar.Value = clamped;
                UpdateProgressOverlayState(string.IsNullOrWhiteSpace(upd.Message) ? $"Transferring {item.DisplayTitle}..." : upd.Message, toOverallPct(clamped));
                if (!string.IsNullOrWhiteSpace(upd.Message)) SetStatus(upd.Message);
            },
            TimeSpan.FromMinutes(10));

        if (!string.Equals(result.Phase, "completed", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.Message) ? "PC reverse push failed." : result.Message);
        }

        UpdateProgressOverlayState($"Installed {item.DisplayTitle} ({verDisp}).", toOverallPct(100));
        SetStatus($"Installed {item.DisplayTitle} ({verDisp})!");
        RefreshLibrary();
        RenderDownloadsCards();

        if (showCompletionPopup)
        {
            HideProgressOverlay();
            ShowUpdateCompletePopup("Update Complete", $"• {item.DisplayTitle}: installed {verDisp}");
        }
        return true;
    }

    private async Task SyncMissingArtAndMetaFromBuildAsync()
    {
        if (_syncingCatalog || _shuttingDown || _headlessRender) return;
        (string Host, int Port)? target = ResolveBuildTarget();
        if (target is null || _games.Count == 0) return;

        bool needsAny = _games.Any(g => g.CoverImagePath is null || g.Metadata is null);
        if (!needsAny) return;

        _syncingCatalog = true;
        try
        {
            List<CatalogGameItem> cat = await _client.GetBuildCatalogAsync(target.Value.Host, target.Value.Port);
            bool updated = false;
            foreach (InstalledGameState g in _games)
            {
                CatalogGameItem? match = cat.FirstOrDefault(c => string.Equals(c.GameId, g.GameId, StringComparison.OrdinalIgnoreCase));
                if (match is null) continue;

                if (g.Metadata is null && match.Metadata is not null)
                {
                    _storage.SaveGameMetadata(g.GameId, match.Metadata);
                    updated = true;
                }
                if (g.CoverImagePath is null && match.HasCoverArt)
                {
                    var art = await _client.DownloadArtworkAsync(target.Value.Host, target.Value.Port, g.GameId, "cover");
                    if (art is not null)
                    {
                        _storage.SaveArtwork(g.GameId, "cover", art.Value.Ext, art.Value.Bytes);
                        updated = true;
                    }
                }
                if (g.HeroImagePath is null && match.HasHeroArt)
                {
                    var hero = await _client.DownloadArtworkAsync(target.Value.Host, target.Value.Port, g.GameId, "hero");
                    if (hero is not null)
                    {
                        _storage.SaveArtwork(g.GameId, "hero", hero.Value.Ext, hero.Value.Bytes);
                        updated = true;
                    }
                }
            }
            if (updated)
            {
                Dispatcher.UIThread.Post(RefreshLibrary);
            }
        }
        catch
        {
        }
        finally
        {
            _syncingCatalog = false;
        }
    }

    private void SaveCurrentBrowseScrollOffset()
    {
        if (BrowseScrollViewer is null) return;
        if (_activePage == PageLibrary)
        {
            _savedLibraryScrollOffset = BrowseScrollViewer.Offset;
        }
        else if (_activePage == PageCatalog)
        {
            _savedCatalogScrollOffset = BrowseScrollViewer.Offset;
        }
    }

    private void SwitchPage(int page, bool pushHistory = true)
    {
        if (_activePage == PageDetail && page != PageDetail)
        {
            CancelActiveCapture();
        }

        if (IsBrowsePage(_activePage) && _activePage != page)
        {
            SaveCurrentBrowseScrollOffset();
        }

        if (IsBrowsePage(page))
        {
            _pageHistory.Clear();
        }
        else if (pushHistory && _activePage != page)
        {
            _pageHistory.Push(_activePage);
        }

        _activePage = page;
        LibraryView.IsVisible = IsBrowsePage(page);
        LibrarySection.IsVisible = page == PageLibrary;
        DownloadsSection.IsVisible = page == PageCatalog;
        SettingsView.IsVisible = page == PageSettings;
        DetailView.IsVisible = page == PageDetail;
        UniversalBackBtn.IsVisible = !IsBrowsePage(page);

        if (SwitchViewBtn is not null)
        {
            SwitchViewBtn.Content = page == PageCatalog ? "Switch to Library" : "Switch to Catalog";
        }

        if (IsBrowsePage(page))
        {
            ApplyResponsiveLayout(forcePanelWidthUpdate: true);
            Vector restoreOffset = page == PageCatalog ? _savedCatalogScrollOffset : _savedLibraryScrollOffset;
            if (BrowseScrollViewer is not null)
            {
                BrowseScrollViewer.Offset = restoreOffset;
                Dispatcher.UIThread.Post(() =>
                {
                    if (_activePage == page && BrowseScrollViewer is not null)
                    {
                        BrowseScrollViewer.Offset = restoreOffset;
                    }
                }, DispatcherPriority.Loaded);
            }
        }
    }

    private void NavigateBack()
    {
        int target = _pageHistory.Count > 0 ? _pageHistory.Pop() : PageLibrary;
        if (IsBrowsePage(target))
        {
            RefreshLibrary();
        }
        SwitchPage(target, pushHistory: false);
    }

    private void OnSwitchViewClicked(object? sender, RoutedEventArgs e)
    {
        if (_activePage == PageCatalog)
        {
            SwitchPage(PageLibrary);
        }
        else
        {
            SwitchPage(PageCatalog);
            if (_catalog.Count == 0 && !_headlessRender)
            {
                _ = LoadCatalogAsync();
            }
        }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (_capturingEntry is not null) return;
        if (FocusManager?.GetFocusedElement() is TextBox) return;

        if (e.Key is Key.Escape or Key.BrowserBack)
        {
            if (UpdateCompleteOverlay.IsVisible)
            {
                OnUpdateCompleteOkClicked(this, new RoutedEventArgs());
                e.Handled = true;
                return;
            }
            if (LinkPinOverlay.IsVisible)
            {
                OnCancelLinkPinClicked(this, new RoutedEventArgs());
                e.Handled = true;
                return;
            }
            if (UsbSudoPasswordOverlay.IsVisible)
            {
                OnCancelUsbSudoClicked(this, new RoutedEventArgs());
                e.Handled = true;
                return;
            }
            if (UpdatePromptOverlay.IsVisible)
            {
                OnPromptCancelClicked(this, new RoutedEventArgs());
                e.Handled = true;
                return;
            }
            if (!IsBrowsePage(_activePage))
            {
                NavigateBack();
                e.Handled = true;
            }
        }
    }

    private void OnUniversalBackClicked(object? sender, RoutedEventArgs e)
        => NavigateBack();

    private void OnTabLibraryClicked(object? sender, RoutedEventArgs e)
    {
        RefreshLibrary();
        SwitchPage(PageLibrary);
        if (_catalog.Count == 0)
        {
            _ = LoadCatalogAsync();
        }
    }

    private void OnTabSettingsClicked(object? sender, RoutedEventArgs e)
    {
        UpdateLanStatusBadge();
        UpdatePeersUi();
        RefreshWiredLinkUi();
        SwitchPage(PageSettings);
        SelectSettingsSection(_activeSettingsSection);
        if (_availableProtonReleases.Count == 0 && !_headlessRender)
        {
            OnRefreshProtonListClicked(sender, e);
        }
    }

    private void OnSettingsTocClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string secId })
        {
            SelectSettingsSection(secId);
        }
    }

    private void SelectSettingsSection(string sectionId)
    {
        string norm = (sectionId ?? "").Trim().ToLowerInvariant() switch
        {
            SettingsSecDeveloper => SettingsSecDeveloper,
            SettingsSecConnection => SettingsSecConnection,
            SettingsSecDevice => SettingsSecDevice,
            SettingsSecProton => SettingsSecProton,
            SettingsSecAbout => SettingsSecAbout,
            _ => SettingsSecUpdates
        };

        SetActiveSettingsTocButton(norm);
        Control? target = norm switch
        {
            SettingsSecDeveloper => DeveloperSection,
            SettingsSecConnection => ConnectionSection,
            SettingsSecDevice => DeviceSection,
            SettingsSecProton => ProtonSection,
            SettingsSecAbout => AboutSection,
            _ => UpdatesSection
        };
        if (target is null || SettingsScrollViewer is null || SettingsContentStack is null) return;

        Point? pos = target.TranslatePoint(new Point(0, 0), SettingsContentStack);
        if (pos.HasValue)
        {
            _suppressSettingsScrollSpy = true;
            double maxOffsetY = Math.Max(0, SettingsScrollViewer.Extent.Height - SettingsScrollViewer.Viewport.Height);
            double targetY = Math.Clamp(pos.Value.Y - 6, 0, maxOffsetY);
            SettingsScrollViewer.Offset = new Vector(0, targetY);
            Dispatcher.UIThread.Post(() => _suppressSettingsScrollSpy = false, DispatcherPriority.Background);
        }
    }

    private void SetActiveSettingsTocButton(string sectionId)
    {
        _activeSettingsSection = sectionId;
        UpdateSettingsTocButton(TocUpdatesBtn, TocUpdatesIcon, sectionId == SettingsSecUpdates);
        UpdateSettingsTocButton(TocDeveloperBtn, TocDeveloperIcon, sectionId == SettingsSecDeveloper);
        UpdateSettingsTocButton(TocConnectionBtn, TocConnectionIcon, sectionId == SettingsSecConnection);
        UpdateSettingsTocButton(TocDeviceBtn, TocDeviceIcon, sectionId == SettingsSecDevice);
        UpdateSettingsTocButton(TocProtonBtn, TocProtonIcon, sectionId == SettingsSecProton);
        UpdateSettingsTocButton(TocAboutBtn, TocAboutIcon, sectionId == SettingsSecAbout);
    }

    private static void UpdateSettingsTocButton(Button? btn, PathIcon? icon, bool active)
    {
        if (btn is not null)
        {
            btn.Classes.Set("active", active);
        }
        if (icon is not null)
        {
            icon.Foreground = Brush.Parse(active ? "#3B82F6" : "#71717A");
        }
    }

    private void OnSettingsScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_suppressSettingsScrollSpy || SettingsScrollViewer is null || SettingsContentStack is null) return;

        double maxOffsetY = Math.Max(0, SettingsScrollViewer.Extent.Height - SettingsScrollViewer.Viewport.Height);
        if (maxOffsetY <= 1) return;

        double offsetY = SettingsScrollViewer.Offset.Y;
        if (offsetY >= maxOffsetY - 4)
        {
            SetActiveSettingsTocButton(SettingsSecAbout);
            return;
        }

        double threshold = offsetY + 80;
        string current = SettingsSecUpdates;
        foreach ((string id, Control? sec) in new (string, Control?)[]
                 {
                     (SettingsSecUpdates, UpdatesSection),
                     (SettingsSecDeveloper, DeveloperSection),
                     (SettingsSecConnection, ConnectionSection),
                     (SettingsSecDevice, DeviceSection),
                     (SettingsSecProton, ProtonSection),
                     (SettingsSecAbout, AboutSection)
                 })
        {
            Point? pos = sec?.TranslatePoint(new Point(0, 0), SettingsContentStack);
            if (pos.HasValue && pos.Value.Y <= threshold)
            {
                current = id;
            }
        }
        SetActiveSettingsTocButton(current);
    }

    private void OnBackToLibraryClicked(object? sender, RoutedEventArgs e)
        => NavigateBack();

    private async void OnRefreshClicked(object? sender, RoutedEventArgs e)
    {
        if (_server is not null && !_server.IsRunning && !_headlessRender)
        {
            await _server.StartAsync();
            UpdateLanStatusBadge();
            if (_discovery is not null)
            {
                _ = _discovery.SendImmediateAnnounceAsync(requestReplies: true);
            }
        }
        RefreshLibrary();
        _ = SyncMissingArtAndMetaFromBuildAsync();
        _ = LoadCatalogAsync(forceRefresh: true);
    }

    private async void OnRetryLanClicked(object? sender, RoutedEventArgs e)
    {
        if (_server is not null && !_headlessRender)
        {
            if (!_server.IsRunning)
            {
                await _server.StartAsync();
            }
            UpdateLanStatusBadge();
            SetStatus(_server.IsRunning
                ? $"HTTP listener active (port {_server.ListenPort}). Refreshing LAN..."
                : $"HTTP listener error: {_server.LastError}");
        }
        if (_discovery is not null)
        {
            _ = _discovery.SendImmediateAnnounceAsync(requestReplies: true);
        }
        UpdatePeersUi();
        _ = LoadCatalogAsync(forceRefresh: true);
    }

    private void OnLibraryFilterChanged(object? sender, TextChangedEventArgs e)
    {
        RenderLibraryCards();
        RenderDownloadsCards();
    }

    private void OnResetControlsClicked(object? sender, RoutedEventArgs e)
    {
        if (_selectedGame is null) return;
        CancelActiveCapture();
        GameControlsConfig fresh = PortControlsTranslator.BuildDefaultConfig(
            _selectedGame.GameTitle,
            _selectedGame.Platform,
            _selectedGame.Manifest?.DefaultControls);
        fresh.GameId = _selectedGame.GameId;
        _storage.SaveControls(fresh);
        RenderDetailControls();
        StatusFooterText.Text = $"Reset controls for {_selectedGame.GameTitle} to defaults.";
    }

    private async void OnPlayPrimaryClicked(object? sender, RoutedEventArgs e)
        => await LaunchSelectedAsync(forceProton: OperatingSystem.IsLinux() && _selectedGame?.HasWindowsBinary == true);

    private async void OnUpdateSelectedGameClicked(object? sender, RoutedEventArgs e)
    {
        if (_selectedGameCatalogUpdate is null) return;
        await DownloadCatalogItemAsync(_selectedGameCatalogUpdate, showCompletionPopup: true);
    }

    private async Task LaunchSelectedAsync(bool forceProton)
    {
        if (_launching || _downloadingProton || _selectedGame is null || _launcher is null) return;
        InstalledGameState launchedGame = _selectedGame;

        if (GameLauncherService.RequiresProton(launchedGame, forceProton)
            && ProtonManagerService.ResolveProtonForLaunch(_storage) is null)
        {
            await PromptFirstLaunchProtonAsync(launchedGame, forceProton);
            return;
        }

        _launching = true;
        PlayPrimaryBtn.IsEnabled = false;
        string prevPlayText = PlayPrimaryBtn.Content?.ToString() ?? "Play";
        PlayPrimaryBtn.Content = "Running...";
        SetStatus($"Starting {launchedGame.GameTitle}...");

        try
        {
            LaunchResult res = await _launcher.LaunchGameAsync(
                launchedGame,
                forceProton,
                _storage.Settings.DeveloperMode,
                msg => Dispatcher.UIThread.Post(() => SetStatus(msg)));

            SetStatus(res.Message);
            RefreshLibrary();

            if (res.NeedsProtonDownload)
            {
                await PromptFirstLaunchProtonAsync(launchedGame, forceProton);
                return;
            }

            if (!res.Success)
            {
                ShowPopupModal(
                    badge: "LAUNCH FAILED",
                    title: $"Could Not Launch {launchedGame.GameTitle}",
                    summary: res.Message,
                    isError: true);
            }
            else if (_storage.Settings.AutoUpdateOnLaunch)
            {
                (string Host, int Port)? target = ResolveBuildTarget();
                if (target is not null)
                {
                    InstalledGameState? refreshed = _games.FirstOrDefault(g => string.Equals(g.GameId, launchedGame.GameId, StringComparison.OrdinalIgnoreCase)) ?? launchedGame;
                    await PushSavesCoreAsync(refreshed, target.Value, silentIfEmpty: true);
                }
            }
        }
        catch (Exception ex)
        {
            SetStatus($"Launch error: {ex.Message}");
            ShowPopupModal("LAUNCH FAILED", $"Could Not Launch {launchedGame.GameTitle}", ex.Message, isError: true);
        }
        finally
        {
            _launching = false;
            PlayPrimaryBtn.Content = prevPlayText;
            PlayPrimaryBtn.IsEnabled = true;
        }
    }

    private async Task PromptFirstLaunchProtonAsync(InstalledGameState game, bool forceProton)
    {
        StatusFooterText.Text = "Proton runtime required. Checking available GE-Proton versions...";
        try
        {
            List<ProtonReleaseOption> versions = await _protonManager.FetchAvailableVersionsAsync();
            if (versions.Count == 0)
            {
                ShowPopupModal(
                    "PROTON UNAVAILABLE",
                    "Proton Download Unavailable",
                    "Could not fetch GE-Proton releases from GitHub. Check your internet connection or set a Custom Proton script path in Settings.",
                    isError: true);
                return;
            }

            ProtonReleaseOption latest = versions[0];
            _availableProtonReleases = versions;
            _pendingProtonPromptOption = latest;
            _pendingLaunchAfterProtonPrompt = (game, forceProton);
            _activePromptKind = PendingUpdatePromptKind.Proton;

            UpdatePromptBadgeText.Text = "PROTON REQUIRED";
            UpdatePromptTitleText.Text = "Download proton-latest?";
            UpdatePromptSubtitleText.Text = $"{game.GameTitle} is a Windows build and requires Proton to run on Linux/SteamOS.";
            UpdatePromptListText.Text = $"• {latest.DisplayName}\n• Installs to: {_storage.ProtonRuntimesDir}\n• Sacred ROMs, Saves & Controls remain untouched.";
            UpdatePromptInstallBtn.Content = "Download proton-latest";
            UpdatePromptOverlay.IsVisible = true;
            UpdatePromptInstallBtn.Focus();
        }
        catch (Exception ex)
        {
            ShowPopupModal(
                "PROTON CHECK FAILED",
                "Could Not Check Proton",
                $"Failed to reach GE-Proton releases on GitHub: {ex.Message}",
                isError: true);
        }
    }

    private async void OnPushSavesClicked(object? sender, RoutedEventArgs e)
    {
        if (_selectedGame is null) return;
        (string Host, int Port)? target = ResolveBuildTarget();
        if (target is null)
        {
            StatusFooterText.Text = "No Golem Build PC found on LAN. Enter PC IP in Settings.";
            return;
        }

        await PushSavesCoreAsync(_selectedGame, target.Value, silentIfEmpty: false);
    }

    private async Task<bool> PushSavesCoreAsync(InstalledGameState game, (string Host, int Port) target, bool silentIfEmpty)
    {
        string memcardDir = _storage.GetGameMemcardDir(game.GameId);
        if (silentIfEmpty && (!Directory.Exists(memcardDir) || !Directory.EnumerateFiles(memcardDir, "*", SearchOption.AllDirectories).Any()))
        {
            return false;
        }

        string tmpZip = Path.Combine(_storage.SavesStagingDir, $".push_{Guid.NewGuid():N}.zip");
        try
        {
            if (_catalogViaReversePush)
            {
                StatusFooterText.Text = $"Requesting PC to pull saves for {game.GameTitle}...";
                var res = await SendReverseRequestAndWaitAsync("push_saves", game.GameId, null, TimeSpan.FromSeconds(60));
                if (!string.Equals(res.Phase, "completed", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(res.Message);
                }
                StatusFooterText.Text = $"PC Save Sync: {res.Message}";
                RefreshLibrary();
                return true;
            }

            SaveRevisionState rev = _storage.RefreshSaveRevision(game.GameId, "Golem Play");
            StatusFooterText.Text = $"Packing & pushing saves (r{rev.Revision}) for {game.GameTitle}...";
            await SaveStagingManager.CreateSaveZipAsync(
                memcardDir,
                game.GameId,
                game.GameTitle,
                game.Platform,
                _storage.Settings.DeviceAlias,
                tmpZip,
                rev.Revision,
                rev.LastSyncedRevision);

            SaveSyncResponse? resp = await _client.PushSavesAsync(target.Host, target.Port, game.GameId, tmpZip);
            if (resp is not null && resp.Status is SaveSyncStatus.AutoPromoted or SaveSyncStatus.Identical)
            {
                _storage.RecordSyncedSaveRevision(game.GameId, Math.Max(1, rev.Revision), "Golem Play");
            }
            StatusFooterText.Text = resp is null ? "Saves pushed." : $"PC Save Sync: {resp.Status} — {resp.Message}";
            RefreshLibrary();
            return resp is not null && resp.Status == SaveSyncStatus.AutoPromoted;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or TimeoutException)
        {
            if (!_catalogViaReversePush)
            {
                try
                {
                    _catalogViaReversePush = true;
                    StatusFooterText.Text = $"Requesting PC to pull saves for {game.GameTitle}...";
                    var res = await SendReverseRequestAndWaitAsync("push_saves", game.GameId, null, TimeSpan.FromSeconds(60));
                    if (!string.Equals(res.Phase, "completed", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException(res.Message);
                    }
                    StatusFooterText.Text = $"PC Save Sync: {res.Message}";
                    RefreshLibrary();
                    return true;
                }
                catch (Exception revEx)
                {
                    StatusFooterText.Text = $"Push saves failed: {revEx.Message}";
                    return false;
                }
            }
            StatusFooterText.Text = $"Push saves failed: {ex.Message}";
            return false;
        }
        catch (Exception ex)
        {
            StatusFooterText.Text = $"Push saves failed: {ex.Message}";
            return false;
        }
        finally
        {
            try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
        }
    }

    private async void OnPullSavesClicked(object? sender, RoutedEventArgs e)
    {
        if (_selectedGame is null) return;
        (string Host, int Port)? target = ResolveBuildTarget();
        if (target is null)
        {
            StatusFooterText.Text = "No Golem Build PC found on LAN. Enter PC IP in Settings.";
            return;
        }

        await PullSavesCoreAsync(_selectedGame, target.Value);
    }

    private async Task<bool> PullSavesCoreAsync(InstalledGameState game, (string Host, int Port) target)
    {
        string tmpZip = Path.Combine(_storage.SavesStagingDir, $".pull_{Guid.NewGuid():N}.zip");
        try
        {
            if (_catalogViaReversePush)
            {
                StatusFooterText.Text = $"Requesting PC to push saves for {game.GameTitle}...";
                var res = await SendReverseRequestAndWaitAsync("pull_saves", game.GameId, null, TimeSpan.FromSeconds(60));
                if (!string.Equals(res.Phase, "completed", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(res.Message);
                }
                StatusFooterText.Text = $"Save Pull: {res.Message}";
                RefreshLibrary();
                return true;
            }

            StatusFooterText.Text = $"Pulling saves for {game.GameTitle} from Golem Build...";
            await _client.PullSavesAsync(target.Host, target.Port, game.GameId, tmpZip);

            SaveRevisionState localRev = _storage.RefreshSaveRevision(game.GameId, "Golem Play");
            SaveSyncResponse resp = await SaveStagingManager.StageAndEvaluateIncomingSaveZipAsync(
                tmpZip,
                _storage.GetGameMemcardDir(game.GameId),
                _storage.GetGameStagingDir(game.GameId),
                _storage.GetGameBackupDir(game.GameId),
                game.GameId,
                game.GameTitle,
                game.Platform,
                localRev,
                _storage.GetSaveRevisionPath(game.GameId),
                "Golem");

            if (resp.Status == SaveSyncStatus.AutoPromoted)
            {
                _storage.MarkAllCurrentSavesOrigin(game.GameId, "Golem");
            }
            StatusFooterText.Text = $"Save Pull: {resp.Status} — {resp.Message}";
            RefreshLibrary();
            return resp.Status == SaveSyncStatus.AutoPromoted;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or TimeoutException)
        {
            if (!_catalogViaReversePush)
            {
                try
                {
                    _catalogViaReversePush = true;
                    StatusFooterText.Text = $"Requesting PC to push saves for {game.GameTitle}...";
                    var res = await SendReverseRequestAndWaitAsync("pull_saves", game.GameId, null, TimeSpan.FromSeconds(60));
                    if (!string.Equals(res.Phase, "completed", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException(res.Message);
                    }
                    StatusFooterText.Text = $"Save Pull: {res.Message}";
                    RefreshLibrary();
                    return true;
                }
                catch (Exception revEx)
                {
                    StatusFooterText.Text = $"Pull saves failed: {revEx.Message}";
                    return false;
                }
            }
            StatusFooterText.Text = $"Pull saves failed: {ex.Message}";
            return false;
        }
        catch (Exception ex)
        {
            StatusFooterText.Text = $"Pull saves failed: {ex.Message}";
            return false;
        }
        finally
        {
            try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
        }
    }

    private async void OnSendBugBundleClicked(object? sender, RoutedEventArgs e)
    {
        if (_selectedGame is null) return;
        (string Host, int Port)? target = ResolveBuildTarget();
        if (target is null)
        {
            StatusFooterText.Text = "No Golem Build PC found on LAN. Enter PC IP in Settings.";
            return;
        }

        SendBugBundleBtn.IsEnabled = false;
        try
        {
            StatusFooterText.Text = $"Packaging bug bundle for {_selectedGame.GameTitle}...";
            string bundlePath = await BugBundlePacker.CreateHandheldBugBundleAsync(
                _storage,
                _selectedGame,
                DevNoteBox.Text ?? "",
                DevIncludeMemcardBox.IsChecked == true);

            BugBundleUploadResult? res = await _client.SendBugBundleAsync(
                target.Value.Host,
                target.Value.Port,
                _selectedGame.GameId,
                _selectedGame.GameTitle,
                bundlePath);

            foreach (string inGameZip in BugBundlePacker.ListInGameBugReports(_storage, _selectedGame.GameId))
            {
                await _client.SendBugBundleAsync(
                    target.Value.Host,
                    target.Value.Port,
                    _selectedGame.GameId,
                    _selectedGame.GameTitle,
                    inGameZip);
            }

            StatusFooterText.Text = res?.Message ?? "Bug bundle uploaded to PC.";
            DevNoteBox.Text = "";
        }
        catch (Exception ex)
        {
            StatusFooterText.Text = $"Bug bundle upload failed: {ex.Message}";
        }
        finally
        {
            SendBugBundleBtn.IsEnabled = true;
        }
    }

    private void LoadSettingsUi()
    {
        _loadingUi = true;
        DevModeToggle.IsChecked = _storage.Settings.DeveloperMode;
        DeviceAliasBox.Text = _storage.Settings.DeviceAlias;
        HttpPortBox.Text = _storage.Settings.HttpPort.ToString();
        ManualBuildHostBox.Text = _storage.Settings.ManualBuildHost;
        ManualBuildPortBox.Text = _storage.Settings.ManualBuildPort.ToString();
        CustomProtonBox.Text = _storage.Settings.CustomProtonPath;
        AutoUpdateToggle.IsChecked = _storage.Settings.AutoUpdateOnLaunch;
        _loadingUi = false;

        LoadProtonSettingsUi();
        LinuxDesktopRegPanel.IsVisible = OperatingSystem.IsLinux();
        StoragePathsText.Text = $"{_storage.RootDir} ({SyncPathHelper.FormatBytes(_storage.GetFreeSpaceBytes())} free) · ROMs/<game>/ · Saves/<game>/";
        AppUpdateVersionText.Text = $"Installed Version: v{_currentBuild.Version} · build {_currentBuild.BuildId}";
        AboutVersionBadgeText.Text = $"v{_currentBuild.Version}";
        AboutBuildIdText.Text = $"Handheld & SteamOS companion launcher for Golem PC ports (build {_currentBuild.BuildId}).";
        SettingsVersionFooterText.Text = $"Golem Play v{_currentBuild.Version} · build {_currentBuild.BuildId}";
        RefreshPairingUi();
        RefreshWiredLinkUi();
        UpdateDevModeUi();
    }

    private void OnRegisterLinuxAppClicked(object? sender, RoutedEventArgs e)
    {
        var (ok, desktopPath, msg) = LinuxDesktopIntegrationService.EnsureRegistered(createDesktopShortcut: true);
        LinuxDesktopStatusText.Text = ok
            ? $"Registered: {desktopPath} — restart Steam or open Add a Non-Steam Game to select Golem Play."
            : msg;
        SetStatus(msg);
    }

    private void LoadProtonSettingsUi()
    {
        _loadingUi = true;
        try
        {
            var items = new List<ProtonSelectChoice>
            {
                new("proton-latest", string.IsNullOrWhiteSpace(_storage.Settings.InstalledProtonLatestTag)
                    ? "proton-latest (Auto — downloads on first Windows port launch)"
                    : $"proton-latest ({_storage.Settings.InstalledProtonLatestTag}) [Installed]")
            };

            List<InstalledProtonRuntime> installed = ProtonManagerService.ListInstalledRuntimes(_storage);
            foreach (InstalledProtonRuntime rt in installed)
            {
                items.Add(new ProtonSelectChoice(rt.Id, rt.DisplayName));
            }

            ActiveProtonCombo.ItemsSource = items;
            string currentSel = _storage.Settings.SelectedProtonVersion;
            ProtonSelectChoice? match = items.FirstOrDefault(i => string.Equals(i.Id, currentSel, StringComparison.OrdinalIgnoreCase))
                ?? items[0];
            ActiveProtonCombo.SelectedItem = match;

            string? resolved = ProtonManagerService.ResolveProtonForLaunch(_storage);
            ProtonDetectedText.Text = resolved is not null
                ? $"Active Proton script: {resolved}"
                : OperatingSystem.IsLinux()
                    ? "Active Proton: proton-latest (will download automatically on first launch, or pick one above)."
                    : "Running on Windows (native win-x64). Proton manager ready for pre-downloading Linux/SteamOS runtimes.";
        }
        finally
        {
            _loadingUi = false;
        }
    }

    private sealed record ProtonSelectChoice(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    private void OnActiveProtonChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingUi) return;
        if (ActiveProtonCombo.SelectedItem is ProtonSelectChoice choice)
        {
            _storage.Settings.SelectedProtonVersion = choice.Id;
            _storage.SaveSettings(_storage.Settings);
            string? resolved = ProtonManagerService.ResolveProtonForLaunch(_storage);
            ProtonDetectedText.Text = resolved is not null
                ? $"Active Proton script: {resolved}"
                : $"Active Proton: {choice.Id} (not downloaded yet).";
            StatusFooterText.Text = $"Proton runtime set to {choice.Id}.";
        }
    }

    private async void OnRefreshProtonListClicked(object? sender, RoutedEventArgs e)
    {
        RefreshProtonBtn.IsEnabled = false;
        ProtonDownloadStatusText.Text = "Fetching available GE-Proton releases from GitHub...";
        try
        {
            _availableProtonReleases = await _protonManager.FetchAvailableVersionsAsync();
            AvailableProtonCombo.ItemsSource = _availableProtonReleases;
            if (_availableProtonReleases.Count > 0)
            {
                AvailableProtonCombo.SelectedIndex = 0;
                ProtonDownloadStatusText.Text = $"Found {_availableProtonReleases.Count} GE-Proton x86_64 release(s).";
            }
            else
            {
                ProtonDownloadStatusText.Text = "No x86_64 GE-Proton releases returned by GitHub.";
            }
        }
        catch (Exception ex)
        {
            ProtonDownloadStatusText.Text = $"Failed to fetch Proton list: {ex.Message}";
        }
        finally
        {
            RefreshProtonBtn.IsEnabled = true;
        }
    }

    private async void OnDownloadProtonClicked(object? sender, RoutedEventArgs e)
    {
        if (_downloadingProton) return;
        if (AvailableProtonCombo.SelectedItem is not ProtonReleaseOption opt)
        {
            OnRefreshProtonListClicked(sender, e);
            return;
        }
        await InstallProtonReleaseAsync(opt, launchAfter: null);
    }

    private async Task InstallProtonReleaseAsync(
        ProtonReleaseOption option,
        (InstalledGameState Game, bool ForceProton)? launchAfter)
    {
        if (_downloadingProton || _shuttingDown) return;
        _downloadingProton = true;
        DownloadProtonBtn.IsEnabled = false;
        RefreshProtonBtn.IsEnabled = false;

        ShowProgressOverlay(
            $"Downloading {option.TagName}",
            $"Starting download of {option.AssetName}...",
            0);

        try
        {
            var progress = new Progress<TransferProgress>(p =>
            {
                UpdateProgressOverlayState($"{p.Operation}: {p.FileName} ({p.Percentage:0.0}%)", p.Percentage);
                TransferProgressBar.IsVisible = true;
                TransferProgressBar.Value = p.Percentage;
                StatusFooterText.Text = $"{p.Operation}: {p.FileName} ({p.Percentage:0.0}%)";
            });

            InstalledProtonRuntime installed = await _protonManager.DownloadAndInstallAsync(
                option,
                _storage,
                setAsActive: true,
                progress,
                msg => Dispatcher.UIThread.Post(() =>
                {
                    UpdateProgressOverlayState(msg, UpdateModalProgressBar.Value);
                    ProtonDownloadStatusText.Text = msg;
                    StatusFooterText.Text = msg;
                }));

            LoadProtonSettingsUi();
            HideProgressOverlay();
            ProtonDownloadStatusText.Text = $"Installed {installed.DisplayName}.";

            if (launchAfter is not null)
            {
                _relaunchGameAfterCompleteOk = launchAfter;
                ShowUpdateCompletePopup(
                    "Proton Installed",
                    $"• Downloaded & verified {option.TagName}\n• Ready to launch {launchAfter.Value.Game.GameTitle}\n\nClick Okay to start the game.");
            }
            else
            {
                ShowUpdateCompletePopup(
                    "Proton Download Complete",
                    $"• Installed {installed.DisplayName}\n• Path: {installed.ProtonScriptPath}\n• Active Proton runtime updated.");
            }
        }
        catch (Exception ex)
        {
            HideProgressOverlay();
            ProtonDownloadStatusText.Text = $"Proton download failed: {ex.Message}";
            ShowPopupModal("PROTON FAILED", "Proton Download Failed", ex.Message, isError: true);
        }
        finally
        {
            TransferProgressBar.IsVisible = false;
            _downloadingProton = false;
            DownloadProtonBtn.IsEnabled = true;
            RefreshProtonBtn.IsEnabled = true;
        }
    }

    private void UpdateDevModeUi()
    {
        bool on = _storage.Settings.DeveloperMode;
        DevModeBadge.IsVisible = on;
        if (DevGitHubKeyPanel is not null)
        {
            DevGitHubKeyPanel.IsVisible = on;
            if (on)
            {
                RefreshDevGitHubKeyUi();
            }
        }
        DetailDevPanel.IsVisible = on && _selectedGame is not null && _activePage == PageDetail;
        if (DetailDevPanel.IsVisible && _selectedGame is not null)
        {
            DevLastRunText.Text = _selectedGame.LastExitCode.HasValue
                ? $"Last run: {_selectedGame.LastLaunchMode} · ExitCode={_selectedGame.LastExitCode} ({_selectedGame.LastLaunchUtc})"
                : "Last run: none recorded yet";
            string logPath = _storage.GetGameLogPath(_selectedGame.GameId);
            DevLogPreviewText.Text = File.Exists(logPath)
                ? ReadTailText(logPath, 8192)
                : "(port.log has no output yet)";
        }
    }

    private void RefreshDevGitHubKeyUi()
    {
        var (token, sourceLabel, isManaged) = DeveloperEnvTokenService.GetGitHubTokenInfo();
        bool hasToken = !string.IsNullOrWhiteSpace(token);

        DevGitHubKeyBadge.Background = Brush.Parse(hasToken ? "#132A1F" : "#1E293B");
        DevGitHubKeyBadge.BorderBrush = Brush.Parse(hasToken ? "#16A34A" : "#334155");
        DevGitHubKeyBadgeText.Foreground = Brush.Parse(hasToken ? "#86EFAC" : "#94A3B8");
        DevGitHubKeyBadgeText.Text = hasToken ? "ENV SET" : "NOT SET";

        DevGitHubKeySourceText.Text = hasToken
            ? $"Active key source: {sourceLabel}. Never stored in Golem files; unlocks private Golem GitHub releases."
            : "Handed directly to your OS user environment (GOLEM_GITHUB_TOKEN) — never saved inside Golem Play config files.";

        DevVerifyGitHubKeyBtn.IsEnabled = hasToken;
        DevClearGitHubKeyBtn.IsVisible = isManaged;
        RefreshDevSgdbKeyUi();
    }

    private void RefreshDevSgdbKeyUi()
    {
        if (DevSgdbKeyBadgeText is null) return;
        var (sgdbKey, sourceLabel, isManaged) = DeveloperEnvTokenService.GetSteamGridDbKeyInfo();
        bool hasKey = !string.IsNullOrWhiteSpace(sgdbKey);

        DevSgdbKeyBadge.Background = Brush.Parse(hasKey ? "#132A1F" : "#172033");
        DevSgdbKeyBadge.BorderBrush = Brush.Parse(hasKey ? "#16A34A" : "#334155");
        DevSgdbKeyBadgeText.Foreground = Brush.Parse(hasKey ? "#86EFAC" : "#94A3B8");
        DevSgdbKeyBadgeText.Text = hasKey ? "SGDB SET" : "KEYLESS DEFAULT";
        DevSgdbKeySourceText.Text = hasKey
            ? $"Active optional key: {sourceLabel}. Catalog uses exact-ID 2:3 SteamGridDB posters with keyless fallback."
            : "Covers auto-fetch via keyless Libretro Thumbnails + Wikipedia by default. Add an optional SteamGridDB key for exact-ID 2:3 vertical grids.";
        DevClearSgdbKeyBtn.IsVisible = isManaged;
    }

    private async void OnSaveDevSgdbKeyClicked(object? sender, RoutedEventArgs e)
    {
        string raw = DevSgdbTokenBox.Text ?? "";
        DevSgdbTokenBox.Text = "";
        var (ok, msg) = await DeveloperEnvTokenService.SaveSteamGridDbKeyToOsEnvAsync(raw);
        RefreshDevSgdbKeyUi();
        DevGitHubKeyFeedbackText.IsVisible = true;
        DevGitHubKeyFeedbackText.Foreground = Brush.Parse(ok ? "#86EFAC" : "#F87171");
        DevGitHubKeyFeedbackText.Text = msg;
        SetStatus(msg);
        if (ok && _catalog.Count > 0)
        {
            _ = AutoScrapeMissingCatalogCoversAsync(_catalog.ToList(), overwriteExisting: true);
        }
    }

    private async void OnClearDevSgdbKeyClicked(object? sender, RoutedEventArgs e)
    {
        DevSgdbTokenBox.Text = "";
        var (ok, msg) = await DeveloperEnvTokenService.ClearSteamGridDbKeyFromOsEnvAsync();
        RefreshDevSgdbKeyUi();
        DevGitHubKeyFeedbackText.IsVisible = true;
        DevGitHubKeyFeedbackText.Foreground = Brush.Parse(ok ? "#CBD5E1" : "#F87171");
        DevGitHubKeyFeedbackText.Text = msg;
        SetStatus(msg);
    }

    private async Task AutoScrapeMissingCatalogCoversAsync(
        IReadOnlyList<CatalogGameItem> items,
        bool overwriteExisting = false)
    {
        if (_headlessRender || _shuttingDown || items.Count == 0) return;

        var targets = items
            .Where(item => overwriteExisting || string.IsNullOrWhiteSpace(_storage.GetArtworkPath(item.GameId, "cover")))
            .ToList();
        if (targets.Count == 0) return;

        string? sgdbKey = DeveloperEnvTokenService.GetSteamGridDbKeyInfo().Key;
        int downloaded = 0;

        try
        {
            await Parallel.ForEachAsync(
                targets,
                new ParallelOptions { MaxDegreeOfParallelism = 3 },
                async (item, ct) =>
                {
                    if (_shuttingDown) return;
                    var fetched = await BoxArtScraperService.TryFetchCoverAsync(
                        item.Platform,
                        item.DisplayTitle,
                        rawTitle: item.Title,
                        libretroSystem: item.Metadata?.LibretroSystem,
                        libretroName: item.Metadata?.LibretroName,
                        wikipediaSlug: item.Metadata?.WikipediaSlug,
                        steamGridDbGameId: item.Metadata?.SteamGridDbGameId,
                        steamGridDbApiKey: sgdbKey,
                        ct: ct).ConfigureAwait(false);
                    if (fetched is null) return;

                    _storage.SaveArtwork(item.GameId, "cover", fetched.Value.Extension, fetched.Value.Bytes);
                    Interlocked.Increment(ref downloaded);
                }).ConfigureAwait(false);

            if (downloaded > 0 && !_shuttingDown)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    RefreshLibrary();
                    RenderDownloadsCards();
                    SetStatus($"Auto-scraped covers for {downloaded} game(s).");
                });
            }
        }
        catch
        {
        }
    }

    private async void OnSaveDevGitHubKeyClicked(object? sender, RoutedEventArgs e)
    {
        string rawToken = DevGitHubTokenBox.Text ?? "";
        DevGitHubTokenBox.Text = "";

        DevSaveGitHubKeyBtn.IsEnabled = false;
        DevVerifyGitHubKeyBtn.IsEnabled = false;
        DevGitHubKeyFeedbackText.IsVisible = true;
        DevGitHubKeyFeedbackText.Foreground = Brush.Parse("#94A3B8");
        DevGitHubKeyFeedbackText.Text = "Handing key off to OS environment variables...";

        try
        {
            var (ok, saveMsg) = await DeveloperEnvTokenService.SaveTokenToOsEnvAsync(rawToken);
            RefreshDevGitHubKeyUi();
            if (!ok)
            {
                DevGitHubKeyFeedbackText.Foreground = Brush.Parse("#F87171");
                DevGitHubKeyFeedbackText.Text = saveMsg;
                SetStatus(saveMsg);
                return;
            }

            var (verified, verifyMsg) = await DeveloperEnvTokenService.VerifyGitHubAccessAsync(_storage.Settings.UpdateGitHubRepo);
            DevGitHubKeyFeedbackText.Foreground = Brush.Parse(verified ? "#86EFAC" : "#FCD34D");
            DevGitHubKeyFeedbackText.Text = verified ? $"{saveMsg} {verifyMsg}" : $"{saveMsg} ({verifyMsg})";
            SetStatus(verified ? verifyMsg : saveMsg);
            _ = LoadCatalogAsync(forceRefresh: true);
        }
        finally
        {
            DevSaveGitHubKeyBtn.IsEnabled = true;
            RefreshDevGitHubKeyUi();
        }
    }

    private async void OnVerifyDevGitHubKeyClicked(object? sender, RoutedEventArgs e)
    {
        DevVerifyGitHubKeyBtn.IsEnabled = false;
        DevGitHubKeyFeedbackText.IsVisible = true;
        DevGitHubKeyFeedbackText.Foreground = Brush.Parse("#94A3B8");
        DevGitHubKeyFeedbackText.Text = "Checking GitHub API access...";
        try
        {
            var (ok, summary) = await DeveloperEnvTokenService.VerifyGitHubAccessAsync(_storage.Settings.UpdateGitHubRepo);
            DevGitHubKeyFeedbackText.Foreground = Brush.Parse(ok ? "#86EFAC" : "#F87171");
            DevGitHubKeyFeedbackText.Text = summary;
            SetStatus(summary);
        }
        finally
        {
            RefreshDevGitHubKeyUi();
        }
    }

    private async void OnClearDevGitHubKeyClicked(object? sender, RoutedEventArgs e)
    {
        DevGitHubTokenBox.Text = "";
        var (ok, msg) = await DeveloperEnvTokenService.ClearTokenFromOsEnvAsync();
        RefreshDevGitHubKeyUi();
        DevGitHubKeyFeedbackText.IsVisible = true;
        DevGitHubKeyFeedbackText.Foreground = Brush.Parse(ok ? "#CBD5E1" : "#F87171");
        DevGitHubKeyFeedbackText.Text = msg;
        SetStatus(msg);
        _ = LoadCatalogAsync(forceRefresh: true);
    }

    private void OnOpenDevModeCatalogClicked(object? sender, RoutedEventArgs e)
    {
        SwitchPage(PageSettings);
        SelectSettingsSection(SettingsSecDeveloper);
    }

    private void SetStatus(string message)
    {
        StatusFooterText.Text = message;
        ToolTip.SetTip(StatusFooterText, message);
    }

    private void UpdateLanStatusBadge()
    {
        bool ok = _server?.IsRunning == true;
        int port = _server is not null ? _server.ListenPort : _storage.Settings.HttpPort;
        LanStatusBadge.Background = Brush.Parse(ok ? "#132A1F" : "#3B1219");
        LanStatusBadge.BorderBrush = Brush.Parse(ok ? "#16A34A" : "#EF4444");
        LanStatusBadgeText.Foreground = Brush.Parse(ok ? "#86EFAC" : "#FCA5A5");
        LanStatusBadgeText.Text = ok ? $"LAN Ready (port {port})" : "LAN Offline";

        string localIp = LanDiscoveryService.GetPrimaryLocalIp();
        string transport = IsWiredConnected
            ? "Wired Direct Link"
            : (_catalogViaReversePush
                ? "Reverse Push (PC -> Handheld)"
                : (_catalog.Count > 0 ? "Direct LAN" : "Waiting for PC"));
        ConnectionDetailText.Text = ok
            ? $"Handheld IP: {localIp}:{port} · Catalog Transport: {transport} · Build: {_currentBuild.BuildId}"
            : $"Listener failed on port {_storage.Settings.HttpPort}: {_server?.LastError ?? "unknown error"} · Tap Reconnect / Retry LAN";
    }

    private void RefreshPairingUi()
    {
        bool latched = IsLatchedToBuild;
        UnpairPcBtn.IsVisible = latched;
        SettingsLinkCatalogBtn.Content = latched ? "Re-Link Wireless (PIN)" : "Wireless (PIN)";
        if (latched)
        {
            string alias = string.IsNullOrWhiteSpace(_storage.Settings.PairedBuildAlias) ? "Build PC" : _storage.Settings.PairedBuildAlias;
            string endpoint = !string.IsNullOrWhiteSpace(_storage.Settings.PairedBuildHost)
                ? $" ({_storage.Settings.PairedBuildHost}:{_storage.Settings.PairedBuildPort})"
                : "";
            PairedStatusText.Text = $"Linked to {alias}{endpoint}. Only this Golem Build PC can sync with this device.";
            PairedStatusText.Foreground = Brush.Parse("#6EE7B7");
        }
        else
        {
            PairedStatusText.Text = "Not linked wirelessly yet — click Wireless (PIN) to show a 6-digit PIN, then click Add New Device in Golem on your PC.";
            PairedStatusText.Foreground = Brush.Parse(_catalogNeedsLink ? "#FCD34D" : "#94A3B8");
        }
        RefreshWiredLinkUi();
    }

    private void RefreshWiredLinkUi()
    {
        if (WiredEnabledBadge is null || WiredLinkStatusText is null) return;
        bool configured = IsWiredLinkConfigured;
        bool active = IsWiredConnected;

        WiredEnabledBadge.IsVisible = configured;
        EnableWiredSettingsBtn.IsVisible = !configured;
        ReapplyWiredSettingsBtn.IsVisible = configured;
        if (DisableWiredSettingsBtn is not null)
        {
            DisableWiredSettingsBtn.IsVisible = OperatingSystem.IsLinux() && configured;
        }

        if (active && GetActiveWiredBuildPeer() is { } w)
        {
            WiredLinkStatusText.Text = $"Connected directly to {w.Alias} ({w.Host}:{w.Port}) via USB-C — no PIN or work network needed.";
            WiredLinkStatusText.Foreground = Brush.Parse("#67E8F9");
        }
        else if (configured)
        {
            WiredLinkStatusText.Text = "Enabled — connect directly to your Windows PC with a USB-A to USB-C data cable.";
            WiredLinkStatusText.Foreground = Brush.Parse("#6EE7B7");
        }
        else
        {
            WiredLinkStatusText.Text = "Connect directly to your Windows PC with a USB-A to USB-C data cable — no Ethernet adapter or work Wi-Fi needed.";
            WiredLinkStatusText.Foreground = Brush.Parse("#94A3B8");
        }
    }

    private void ApplyWiredLinkEnabled(string summary, bool showPopup = false, bool triggerDiscovery = true, string? details = null)
    {
        if (!_storage.Settings.WiredLinkEnabled)
        {
            _storage.Settings.WiredLinkEnabled = true;
            _storage.SaveSettings(_storage.Settings);
        }

        RefreshWiredLinkUi();
        RenderDownloadsCards();
        UpdateLanStatusBadge();
        UpdatePeersUi();
        SetStatus(summary);

        if (triggerDiscovery)
        {
            _ = _discovery?.SendImmediateAnnounceAsync(requestReplies: true);
            _ = LoadCatalogAsync(forceRefresh: true);
        }

        if (showPopup && !_headlessRender && !_runningSelfTest)
        {
            string body = string.IsNullOrWhiteSpace(details) ? summary : $"{summary}\n\n{details}";
            ShowUpdateCompletePopup("USB-C Direct-Link Enabled", body);
        }
    }

    private void ShowWiredSetupFailure(WiredLinkSetupResult result)
    {
        string errText = string.IsNullOrWhiteSpace(result.Details) ? result.Summary : $"{result.Summary} {result.Details}";
        WiredLinkStatusText.Text = errText;
        WiredLinkStatusText.Foreground = Brush.Parse("#FCD34D");
        SetStatus(result.Summary);
        if (DownloadsEmptyState.IsVisible && _catalog.Count == 0)
        {
            DownloadsEmptyHintText.Text = errText;
            DownloadsEmptyHintText.IsVisible = true;
        }
    }

    private async void OnEnableWiredConnectionClicked(object? sender, RoutedEventArgs e)
    {
        if (_enablingWiredLink) return;
        _enablingWiredLink = true;
        SetWiredActionButtonsEnabled(false);
        SetStatus("Configuring USB-C Direct-Link (CDC-NCM 169.254.77.2)...");

        try
        {
            WiredLinkSetupResult result = await WiredLinkSetupService.EnableWiredLinkAsync();
            if (result.Status == WiredLinkSetupStatus.NeedsPassword)
            {
                OpenUsbSudoPasswordModal();
                SetStatus("Enter your SteamOS password once to install the USB-C Direct-Link helper.");
            }
            else if (result.Success)
            {
                ApplyWiredLinkEnabled(result.Summary, showPopup: true, triggerDiscovery: true, details: result.Details);
            }
            else
            {
                ShowWiredSetupFailure(result);
            }
        }
        catch (Exception ex)
        {
            SetStatus($"USB link setup error: {ex.Message}");
        }
        finally
        {
            _enablingWiredLink = false;
            SetWiredActionButtonsEnabled(true);
        }
    }

    private async void OnDisableWiredConnectionClicked(object? sender, RoutedEventArgs e)
    {
        if (_enablingWiredLink) return;
        _enablingWiredLink = true;
        SetWiredActionButtonsEnabled(false);
        SetStatus("Returning USB-C port to normal Host mode...");

        try
        {
            WiredLinkSetupResult result = await WiredLinkSetupService.DisableWiredLinkAsync();
            SetStatus(result.Summary);
            if (result.Success)
            {
                WiredLinkStatusText.Text = $"{result.Summary} Click Activate USB Link to reconnect via USB-A-to-C.";
                WiredLinkStatusText.Foreground = Brush.Parse("#CBD5E1");
            }
            else
            {
                ShowWiredSetupFailure(result);
            }
        }
        catch (Exception ex)
        {
            SetStatus($"Disable USB link failed: {ex.Message}");
        }
        finally
        {
            _enablingWiredLink = false;
            SetWiredActionButtonsEnabled(true);
        }
    }

    private void SetWiredActionButtonsEnabled(bool enabled)
    {
        EnableWiredCatalogBtn.IsEnabled = enabled;
        EnableWiredSettingsBtn.IsEnabled = enabled;
        ReapplyWiredSettingsBtn.IsEnabled = enabled;
        if (DisableWiredSettingsBtn is not null)
        {
            DisableWiredSettingsBtn.IsEnabled = enabled;
        }
    }

    private void OpenUsbSudoPasswordModal()
    {
        UsbSudoPasswordBox.Text = "";
        UsbSudoErrorText.Text = "";
        UsbSudoErrorText.IsVisible = false;
        CancelUsbSudoBtn.IsEnabled = true;
        ConfirmUsbSudoBtn.IsEnabled = true;
        UsbSudoPasswordOverlay.IsVisible = true;
        Dispatcher.UIThread.Post(() => UsbSudoPasswordBox.Focus(), DispatcherPriority.Loaded);
    }

    private void OnCancelUsbSudoClicked(object? sender, RoutedEventArgs e)
    {
        UsbSudoPasswordBox.Text = "";
        UsbSudoErrorText.Text = "";
        UsbSudoErrorText.IsVisible = false;
        UsbSudoPasswordOverlay.IsVisible = false;
    }

    private void OnUsbSudoPasswordKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            OnConfirmUsbSudoClicked(sender, new RoutedEventArgs());
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            OnCancelUsbSudoClicked(sender, new RoutedEventArgs());
        }
    }

    private async void OnConfirmUsbSudoClicked(object? sender, RoutedEventArgs e)
    {
        if (_enablingWiredLink) return;
        string password = UsbSudoPasswordBox.Text ?? "";
        UsbSudoPasswordBox.Text = "";
        UsbSudoErrorText.IsVisible = false;

        _enablingWiredLink = true;
        CancelUsbSudoBtn.IsEnabled = false;
        ConfirmUsbSudoBtn.IsEnabled = false;
        SetWiredActionButtonsEnabled(false);

        try
        {
            WiredLinkSetupResult result = await WiredLinkSetupService.EnableWiredLinkAsync(password);
            if (result.Success)
            {
                UsbSudoPasswordOverlay.IsVisible = false;
                ApplyWiredLinkEnabled(result.Summary, showPopup: true, triggerDiscovery: true, details: result.Details);
            }
            else
            {
                UsbSudoErrorText.Text = string.IsNullOrWhiteSpace(result.Details)
                    ? result.Summary
                    : $"{result.Summary}\n{result.Details}";
                UsbSudoErrorText.IsVisible = true;
                ShowWiredSetupFailure(result);
                if (result.Status == WiredLinkSetupStatus.WrongPassword)
                {
                    Dispatcher.UIThread.Post(() => UsbSudoPasswordBox.Focus(), DispatcherPriority.Loaded);
                }
            }
        }
        catch (Exception ex)
        {
            UsbSudoErrorText.Text = $"USB link setup error: {ex.Message}";
            UsbSudoErrorText.IsVisible = true;
        }
        finally
        {
            _enablingWiredLink = false;
            CancelUsbSudoBtn.IsEnabled = true;
            ConfirmUsbSudoBtn.IsEnabled = true;
            SetWiredActionButtonsEnabled(true);
        }
    }

    private void UpdatePeersUi()
    {
        List<PeerAnnouncement> buildPeers = _discovery?.GetPeers()
            .Where(p => string.Equals(p.Role, "build", StringComparison.OrdinalIgnoreCase))
            .ToList() ?? [];

        if (GetActiveWiredBuildPeer() is { } wired)
        {
            PcPeerBadge.Background = Brush.Parse("#0E4F5C");
            PcPeerBadge.BorderBrush = Brush.Parse("#22D3EE");
            PcPeerBadgeText.Foreground = Brush.Parse("#A5F3FC");
            PcPeerBadgeText.Text = $"WIRED: {wired.Alias}";
            DiscoveredPcsText.Text = $"Wired link active: {wired.Alias} ({wired.Host}:{wired.Port}) — no PIN or work network needed.";
            RefreshPairingUi();
            return;
        }

        if (IsLatchedToBuild)
        {
            PeerAnnouncement? latchedLive = buildPeers.FirstOrDefault(p =>
                string.Equals(p.PeerId, _storage.Settings.PairedBuildPeerId, StringComparison.OrdinalIgnoreCase));
            string latchedAlias = !string.IsNullOrWhiteSpace(latchedLive?.Alias)
                ? latchedLive!.Alias.Trim()
                : (!string.IsNullOrWhiteSpace(_storage.Settings.PairedBuildAlias) ? _storage.Settings.PairedBuildAlias : "Build PC");

            if (latchedLive is not null)
            {
                PcPeerBadge.Background = Brush.Parse("#132A1F");
                PcPeerBadge.BorderBrush = Brush.Parse("#16A34A");
                PcPeerBadgeText.Foreground = Brush.Parse("#86EFAC");
                PcPeerBadgeText.Text = $"PC: {latchedAlias} (Paired)";
            }
            else
            {
                PcPeerBadge.Background = Brush.Parse("#1E293B");
                PcPeerBadge.BorderBrush = Brush.Parse("#3B82F6");
                PcPeerBadgeText.Foreground = Brush.Parse("#93C5FD");
                PcPeerBadgeText.Text = $"PC: {latchedAlias} (Offline)";
            }
            DiscoveredPcsText.Text = buildPeers.Count > 0
                ? "Discovered PCs: " + string.Join(", ", buildPeers.Select(b => string.IsNullOrWhiteSpace(b.Alias) ? "Build PC" : b.Alias.Trim()))
                : $"Paired PC: {latchedAlias} ({_storage.Settings.PairedBuildHost}:{_storage.Settings.PairedBuildPort}) — waiting on LAN.";
        }
        else if (buildPeers.Count > 0)
        {
            PeerAnnouncement p = buildPeers[0];
            string alias = string.IsNullOrWhiteSpace(p.Alias) ? "Build PC" : p.Alias.Trim();
            bool needsPin = p.RequiresPin;
            PcPeerBadge.Background = Brush.Parse(needsPin ? "#2B1F0E" : "#132A1F");
            PcPeerBadge.BorderBrush = Brush.Parse(needsPin ? "#F59E0B" : "#16A34A");
            PcPeerBadgeText.Foreground = Brush.Parse(needsPin ? "#FCD34D" : "#86EFAC");
            PcPeerBadgeText.Text = needsPin ? $"PC: {alias} (PIN Needed)" : $"PC: {alias}";
            DiscoveredPcsText.Text = "Discovered PCs: " + string.Join(", ", buildPeers.Select(b => string.IsNullOrWhiteSpace(b.Alias) ? "Build PC" : b.Alias.Trim()));
        }
        else if (!string.IsNullOrWhiteSpace(_storage.Settings.ManualBuildHost))
        {
            string manualHost = _storage.Settings.ManualBuildHost.Trim();
            if (!string.Equals(_probedManualHost, manualHost, StringComparison.OrdinalIgnoreCase))
            {
                _probedManualHost = manualHost;
                _manualPeerAlias = null;
                _manualPeerRequiresPin = false;
                _ = ProbeManualPeerAliasAsync(manualHost, _storage.Settings.ManualBuildPort);
            }

            PcPeerBadge.Background = Brush.Parse(_manualPeerRequiresPin ? "#2B1F0E" : "#1E293B");
            PcPeerBadge.BorderBrush = Brush.Parse(_manualPeerRequiresPin ? "#F59E0B" : "#3B82F6");
            PcPeerBadgeText.Foreground = Brush.Parse(_manualPeerRequiresPin ? "#FCD34D" : "#93C5FD");
            PcPeerBadgeText.Text = _manualPeerRequiresPin
                ? $"PC: {_manualPeerAlias ?? "Manual PC"} (PIN Needed)"
                : $"PC: {_manualPeerAlias ?? "Connected"}";
            DiscoveredPcsText.Text = _manualPeerAlias is not null
                ? $"Discovered PCs: {_manualPeerAlias} (manual fallback)"
                : "Discovered PCs: connected via manual fallback.";
        }
        else
        {
            PcPeerBadge.Background = Brush.Parse("#1E1B24");
            PcPeerBadge.BorderBrush = Brush.Parse("#475569");
            PcPeerBadgeText.Foreground = Brush.Parse("#CBD5E1");
            PcPeerBadgeText.Text = "PC: Searching LAN...";
            DiscoveredPcsText.Text = "Discovered PCs: none on LAN yet.";
        }

        RefreshPairingUi();
    }

    private async Task ProbeManualPeerAliasAsync(string host, int port)
    {
        try
        {
            PeerAnnouncement? info = await _client.ProbePeerAsync(host, port);
            if (info is not null)
            {
                if (!string.IsNullOrWhiteSpace(info.Alias))
                {
                    _manualPeerAlias = info.Alias.Trim();
                }
                _manualPeerRequiresPin = info.RequiresPin;
                Dispatcher.UIThread.Post(() =>
                {
                    UpdatePeersUi();
                    RenderDownloadsCards();
                });
            }
        }
        catch
        {
        }
    }

    private List<(string Host, int Port, string Label)> ResolveBuildCandidates()
    {
        var list = new List<(string Host, int Port, string Label)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (GetActiveWiredBuildPeer() is { } wired)
        {
            string key = $"{wired.Host}:{wired.Port}";
            if (seen.Add(key))
            {
                list.Add((wired.Host, wired.Port, wired.Alias));
            }
        }

        if (IsLatchedToBuild)
        {
            string pairedPeerId = _storage.Settings.PairedBuildPeerId.Trim();
            if (_discovery is not null)
            {
                foreach (PeerAnnouncement p in _discovery.GetPeers()
                    .Where(p => string.Equals(p.Role, "build", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(p.PeerId, pairedPeerId, StringComparison.OrdinalIgnoreCase)))
                {
                    if (string.IsNullOrWhiteSpace(p.HostIp)) continue;
                    string key = $"{p.HostIp}:{p.HttpPort}";
                    if (seen.Add(key))
                    {
                        string alias = string.IsNullOrWhiteSpace(p.Alias) ? _storage.Settings.PairedBuildAlias : p.Alias.Trim();
                        list.Add((p.HostIp, p.HttpPort, string.IsNullOrWhiteSpace(alias) ? "Build PC" : alias));
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(_storage.Settings.PairedBuildHost))
            {
                string host = _storage.Settings.PairedBuildHost.Trim();
                int port = _storage.Settings.PairedBuildPort > 0 ? _storage.Settings.PairedBuildPort : GolemSyncDefaults.DefaultBuildPort;
                string key = $"{host}:{port}";
                if (seen.Add(key))
                {
                    string alias = string.IsNullOrWhiteSpace(_storage.Settings.PairedBuildAlias) ? "Build PC" : _storage.Settings.PairedBuildAlias;
                    list.Add((host, port, alias));
                }
            }

            if (!string.IsNullOrWhiteSpace(_storage.Settings.ManualBuildHost))
            {
                string host = _storage.Settings.ManualBuildHost.Trim();
                int port = _storage.Settings.ManualBuildPort > 0 ? _storage.Settings.ManualBuildPort : GolemSyncDefaults.DefaultBuildPort;
                string key = $"{host}:{port}";
                if (seen.Add(key))
                {
                    list.Add((host, port, _manualPeerAlias ?? _storage.Settings.PairedBuildAlias ?? "Build PC"));
                }
            }

            return list;
        }

        if (_lastWorkingBuildTarget is { } last && !string.IsNullOrWhiteSpace(last.Host))
        {
            string lastKey = $"{last.Host}:{last.Port}";
            if (seen.Add(lastKey))
            {
                list.Add(last);
            }
        }

        if (_discovery is not null)
        {
            foreach (PeerAnnouncement p in _discovery.GetPeers()
                .Where(p => string.Equals(p.Role, "build", StringComparison.OrdinalIgnoreCase) && !p.RequiresPin))
            {
                if (string.IsNullOrWhiteSpace(p.HostIp)) continue;
                string key = $"{p.HostIp}:{p.HttpPort}";
                if (seen.Add(key))
                {
                    string alias = string.IsNullOrWhiteSpace(p.Alias) ? "Build PC" : p.Alias.Trim();
                    list.Add((p.HostIp, p.HttpPort, alias));
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(_storage.Settings.ManualBuildHost) && !_manualPeerRequiresPin)
        {
            string host = _storage.Settings.ManualBuildHost.Trim();
            int port = _storage.Settings.ManualBuildPort > 0 ? _storage.Settings.ManualBuildPort : GolemSyncDefaults.DefaultBuildPort;
            string key = $"{host}:{port}";
            if (seen.Add(key))
            {
                list.Add((host, port, _manualPeerAlias ?? "Build PC"));
            }
        }

        return list;
    }

    private void OnLinkCatalogNowClicked(object? sender, RoutedEventArgs e)
    {
        string pin = System.Security.Cryptography.RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
        lock (_linkPinLock)
        {
            _activePairingPin = pin;
        }

        string localIp = LanDiscoveryService.GetPrimaryLocalIp();
        int port = _server?.IsRunning == true ? _server.ListenPort : _storage.Settings.HttpPort;
        LinkPinDisplayText.Text = $"{pin[..3]} {pin[3..]}";
        LinkPinStatusText.Text = $"Waiting for Golem Build to connect... (Handheld IP: {localIp}:{port})";
        LinkPinOverlay.IsVisible = true;
        _ = _discovery?.SendImmediateAnnounceAsync(requestReplies: true);
    }

    private void OnCancelLinkPinClicked(object? sender, RoutedEventArgs e)
    {
        lock (_linkPinLock)
        {
            _activePairingPin = null;
        }
        LinkPinOverlay.IsVisible = false;
        _ = _discovery?.SendImmediateAnnounceAsync(requestReplies: false);
    }

    private void OnUnpairPcClicked(object? sender, RoutedEventArgs e)
    {
        _storage.Settings.PairedBuildPeerId = "";
        _storage.Settings.PairedBuildAlias = "";
        _storage.Settings.PairedBuildHost = "";
        _storage.Settings.PairedBuildPort = GolemSyncDefaults.DefaultBuildPort;
        _storage.Settings.PairedAuthToken = "";
        _storage.SaveSettings(_storage.Settings);

        _client.AuthToken = null;
        _lastWorkingBuildTarget = null;
        _catalog.Clear();
        _catalogNeedsLink = false;
        _catalogStatusError = null;
        _pendingGameUpdates.Clear();
        _pendingSaveSyncs.Clear();
        InstallGameUpdatesBtn.IsVisible = false;

        PairStatusText.Foreground = Brush.Parse("#CBD5E1");
        PairStatusText.Text = "Unlinked from previous Golem Build PC.";
        PairStatusText.IsVisible = true;
        GameUpdateStatusText.Text = "Requires Golem open and linked on your PC to check installed ports & saves.";
        SetStatus("Unlinked from Golem Build PC.");

        UpdatePeersUi();
        RenderLibraryCards();
        RenderDownloadsCards();
    }

    private (string Host, int Port)? ResolveBuildTarget()
    {
        List<(string Host, int Port, string Label)> cands = ResolveBuildCandidates();
        return cands.Count > 0 ? (cands[0].Host, cands[0].Port) : null;
    }

    private (string Host, int Port)? ResolveBuildTargetForAppUpdate()
    {
        (string Host, int Port)? primary = ResolveBuildTarget();
        if (primary is not null) return primary;

        if (_discovery is not null)
        {
            PeerAnnouncement? anyBuild = _discovery.GetPeers()
                .FirstOrDefault(p => string.Equals(p.Role, "build", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(p.HostIp)
                    && p.HttpPort > 0);
            if (anyBuild is not null)
            {
                return (anyBuild.HostIp.Trim(), anyBuild.HttpPort);
            }
        }

        if (!string.IsNullOrWhiteSpace(_storage.Settings.ManualBuildHost))
        {
            string host = _storage.Settings.ManualBuildHost.Trim();
            int port = _storage.Settings.ManualBuildPort > 0 ? _storage.Settings.ManualBuildPort : GolemSyncDefaults.DefaultBuildPort;
            return (host, port);
        }

        return null;
    }

    private void OnDevModeToggled(object? sender, RoutedEventArgs e)
    {
        if (_loadingUi) return;
        _storage.Settings.DeveloperMode = DevModeToggle.IsChecked == true;
        _storage.SaveSettings(_storage.Settings);
        UpdateDevModeUi();
        _ = _discovery?.SendImmediateAnnounceAsync(requestReplies: false);
    }

    private void OnSaveSettingsClicked(object? sender, RoutedEventArgs e)
    {
        _storage.Settings.DeveloperMode = DevModeToggle.IsChecked == true;
        _storage.Settings.DeviceAlias = string.IsNullOrWhiteSpace(DeviceAliasBox.Text) ? Environment.MachineName : DeviceAliasBox.Text.Trim();
        if (int.TryParse(HttpPortBox.Text, out int hp) && hp > 0 && hp <= 65535)
            _storage.Settings.HttpPort = hp;
        _storage.Settings.ManualBuildHost = (ManualBuildHostBox.Text ?? "").Trim();
        if (int.TryParse(ManualBuildPortBox.Text, out int bp) && bp > 0 && bp <= 65535)
            _storage.Settings.ManualBuildPort = bp;
        _storage.Settings.CustomProtonPath = (CustomProtonBox.Text ?? "").Trim();
        _storage.Settings.AutoUpdateOnLaunch = AutoUpdateToggle.IsChecked == true;

        _storage.SaveSettings(_storage.Settings);
        UpdateDevModeUi();
        UpdatePeersUi();
        LoadSettingsUi();
        _ = LoadCatalogAsync();
        StatusFooterText.Text = "Settings saved.";
    }

    private void OnAutoUpdateToggled(object? sender, RoutedEventArgs e)
    {
        if (_loadingUi) return;
        _storage.Settings.AutoUpdateOnLaunch = AutoUpdateToggle.IsChecked == true;
        _storage.SaveSettings(_storage.Settings);
        SetStatus(_storage.Settings.AutoUpdateOnLaunch
            ? "Check for updates on launch enabled (YES)."
            : "Check for updates on launch disabled (NO).");
    }

    private async void OnCheckAppUpdatesClicked(object? sender, RoutedEventArgs e)
        => await RunAppUpdateCheckAsync(isStartupAuto: false);

    private async void OnInstallAppUpdateClicked(object? sender, RoutedEventArgs e)
    {
        if (_pendingAppUpdate is null)
        {
            await RunAppUpdateCheckAsync(isStartupAuto: false);
            if (_pendingAppUpdate is null) return;
        }
        await ExecuteAppUpdateAsync();
    }

    private async void OnCheckGameUpdatesClicked(object? sender, RoutedEventArgs e)
        => await RunGameUpdateCheckAsync(isStartupAuto: false);

    private async void OnInstallGameUpdatesClicked(object? sender, RoutedEventArgs e)
    {
        if (_pendingGameUpdates.Count == 0 && _pendingSaveSyncs.Count == 0)
        {
            await RunGameUpdateCheckAsync(isStartupAuto: false);
            if (_pendingGameUpdates.Count == 0 && _pendingSaveSyncs.Count == 0) return;
        }
        await ExecuteGameUpdatesAsync();
    }

    private async void OnInstallUpdateClicked(object? sender, RoutedEventArgs e)
    {
        if (_bannerUpdateKind == PendingUpdatePromptKind.AppUpdate)
        {
            await ExecuteAppUpdateAsync();
        }
        else if (_bannerUpdateKind == PendingUpdatePromptKind.GameUpdates)
        {
            await ExecuteGameUpdatesAsync();
        }
    }

    private async void OnPromptInstallClicked(object? sender, RoutedEventArgs e)
    {
        UpdatePromptOverlay.IsVisible = false;
        PendingUpdatePromptKind kind = _activePromptKind;
        _activePromptKind = PendingUpdatePromptKind.None;

        if (kind == PendingUpdatePromptKind.Proton || _pendingProtonPromptOption is not null)
        {
            ProtonReleaseOption? opt = _pendingProtonPromptOption;
            var launchAfter = _pendingLaunchAfterProtonPrompt;
            _pendingProtonPromptOption = null;
            _pendingLaunchAfterProtonPrompt = null;
            if (opt is not null)
            {
                await InstallProtonReleaseAsync(opt, launchAfter);
            }
            return;
        }

        if (kind == PendingUpdatePromptKind.AppUpdate)
        {
            await ExecuteAppUpdateAsync();
        }
        else if (kind == PendingUpdatePromptKind.GameUpdates)
        {
            await ExecuteGameUpdatesAsync();
        }
    }

    private void OnPromptCancelClicked(object? sender, RoutedEventArgs e)
    {
        UpdatePromptOverlay.IsVisible = false;
        PendingUpdatePromptKind kind = _activePromptKind;
        _activePromptKind = PendingUpdatePromptKind.None;

        if (kind == PendingUpdatePromptKind.Proton || _pendingProtonPromptOption is not null)
        {
            _pendingProtonPromptOption = null;
            _pendingLaunchAfterProtonPrompt = null;
            StatusFooterText.Text = "Proton download cancelled. Download proton-latest in Settings or try again.";
            return;
        }
        StatusFooterText.Text = kind == PendingUpdatePromptKind.AppUpdate
            ? "App update postponed. Click Install App Update anytime in Settings → Updates."
            : "Game updates postponed. Click Install Game Updates anytime in Settings → Updates.";
    }

    private async void OnUpdateCompleteOkClicked(object? sender, RoutedEventArgs e)
    {
        UpdateCompleteOverlay.IsVisible = false;
        StatusFooterText.Text = "Ready.";
        if (_relaunchGameAfterCompleteOk is not null)
        {
            var pending = _relaunchGameAfterCompleteOk.Value;
            _relaunchGameAfterCompleteOk = null;
            _selectedGame = pending.Game;
            await LaunchSelectedAsync(pending.ForceProton);
        }
    }

    private void OnDismissUpdateBannerClicked(object? sender, RoutedEventArgs e)
        => UpdateBanner.IsVisible = false;

    private void ShowPostUpdateBanner()
    {
        UpdateStateRecord state = _storage.LoadUpdateState();
        var items = new List<string>();
        bool stateDirty = false;
        if (!string.IsNullOrWhiteSpace(state.PendingPostUpdateBuildId))
        {
            state.PendingPostUpdateBuildId = "";
            stateDirty = true;
        }
        if (state.PendingCompleteItems is { Count: > 0 })
        {
            items.AddRange(state.PendingCompleteItems);
            state.PendingCompleteItems.Clear();
            stateDirty = true;
        }
        if (stateDirty)
        {
            _storage.SaveUpdateState(state);
        }
        items.Add($"Golem Play: updated to v{_currentBuild.Version} (build {_currentBuild.BuildId})");

        UpdateBanner.Background = Brush.Parse("#064E3B");
        UpdateBanner.BorderBrush = Brush.Parse("#10B981");
        UpdateBannerPill.Background = Brush.Parse("#059669");
        UpdateBannerBadgeText.Text = "UPDATED";
        UpdateBannerText.Text = $"Golem Play updated to v{_currentBuild.Version} (build {_currentBuild.BuildId}). ROMs, Saves & Controls preserved.";
        UpdateBannerProgress.IsVisible = false;
        BannerInstallUpdateBtn.IsVisible = false;
        UpdateBanner.IsVisible = true;
        AppUpdateStatusText.Text = $"Updated to v{_currentBuild.Version} (build {_currentBuild.BuildId}).";

        ShowUpdateCompletePopup(
            items.Count > 1 ? "Updates Complete" : "Update Complete",
            string.Join("\n", items.Select(x => $"• {x}")));
    }

    private async Task RunStartupAutoUpdateAsync()
    {
        await Task.Delay(800).ConfigureAwait(false);
        if (_shuttingDown || _headlessRender || !_storage.Settings.AutoUpdateOnLaunch) return;
        await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            await RunAppUpdateCheckAsync(isStartupAuto: true);
            if (ResolveBuildTarget() is not null)
            {
                await RunGameUpdateCheckAsync(isStartupAuto: true);
            }
        });
    }

    private static bool IsGameUpdateAvailable(InstalledGameState game, CatalogGameItem cat)
    {
        string localVer = !string.IsNullOrWhiteSpace(game.PortVersion) ? game.PortVersion : game.ActiveVersion;
        int cmp = PortVersionService.CompareVersions(cat.PortVersion, localVer);
        if (cmp > 0) return true;
        if (cmp == 0
            && !string.IsNullOrWhiteSpace(cat.PortBinaryHash)
            && !string.IsNullOrWhiteSpace(game.BinaryHash)
            && !string.Equals(cat.PortBinaryHash, game.BinaryHash, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return false;
    }

    private async Task RunAppUpdateCheckAsync(bool isStartupAuto)
    {
        if (_checkingAppUpdates || _installingUpdate || _shuttingDown || _headlessRender) return;
        _checkingAppUpdates = true;
        CheckAppUpdatesBtn.IsEnabled = false;
        CheckAppUpdatesBtn.Content = "Checking...";
        AppUpdateStatusText.Text = "Checking for Golem Play app updates...";
        SetStatus("Checking for Golem Play app updates...");

        try
        {
            (string Host, int Port)? buildTarget = ResolveBuildTargetForAppUpdate();
            UpdateCheckResult appRes = await _updater.CheckForUpdateAsync(
                _storage.Settings,
                buildTarget,
                _currentBuild,
                lanAuthToken: _storage.Settings.PairedAuthToken);
            if (_shuttingDown) return;

            UpdateStateRecord state = _storage.LoadUpdateState();
            state.LastCheckUtc = DateTime.UtcNow.ToString("O");
            _storage.SaveUpdateState(state);

            bool appUpdateEligible = appRes.UpdateAvailable && appRes.Manifest is not null;
            _pendingAppUpdate = appUpdateEligible ? appRes : null;
            InstallAppUpdateBtn.IsVisible = appUpdateEligible;

            if (!appUpdateEligible)
            {
                AppUpdateStatusText.Text = appRes.Message;
                SetStatus($"Golem Play is up to date (v{_currentBuild.Version}).");
                return;
            }

            string line = $"• Golem Play ({_pendingAppUpdate!.Source}): v{_currentBuild.Version} → v{_pendingAppUpdate.Manifest!.Version} (build {_pendingAppUpdate.Manifest.BuildId})";
            AppUpdateStatusText.Text = $"Update available: v{_pendingAppUpdate.Manifest.Version} ({_pendingAppUpdate.Source}).";
            SetStatus("Golem Play app update available.");

            ShowUpdatePromptModal(
                PendingUpdatePromptKind.AppUpdate,
                "App Update Available",
                "A new version of Golem Play is available. Would you like to download and install it?",
                "Install App Update",
                [line]);
        }
        catch (Exception ex)
        {
            AppUpdateStatusText.Text = $"App update check error: {ex.Message}";
            SetStatus($"App update check failed: {ex.Message}");
        }
        finally
        {
            _checkingAppUpdates = false;
            CheckAppUpdatesBtn.Content = "Check App Updates";
            CheckAppUpdatesBtn.IsEnabled = true;
        }
    }

    private async Task RunGameUpdateCheckAsync(bool isStartupAuto)
    {
        if (_checkingGameUpdates || _installingUpdate || _shuttingDown || _headlessRender) return;
        _checkingGameUpdates = true;
        CheckGameUpdatesBtn.IsEnabled = false;
        CheckGameUpdatesBtn.Content = "Checking...";
        GameUpdateStatusText.Text = "Checking connected Golem Build PC for game & save updates...";
        SetStatus("Checking for game & save updates...");

        try
        {
            (string Host, int Port)? buildTarget = ResolveBuildTarget();
            if (buildTarget is null)
            {
                _pendingGameUpdates.Clear();
                _pendingSaveSyncs.Clear();
                InstallGameUpdatesBtn.IsVisible = false;
                GameUpdateStatusText.Text = !IsLatchedToBuild
                    ? "Linking required — click Link Catalog Now in Downloads (or Settings → Connection) first."
                    : "Golem Build PC is not connected. Open Golem on your PC to check for game updates.";
                if (!isStartupAuto) SetStatus(GameUpdateStatusText.Text);
                return;
            }

            bool catalogOk = await LoadCatalogAsync(forceRefresh: true);
            if (_shuttingDown) return;

            if (!catalogOk)
            {
                _pendingGameUpdates.Clear();
                _pendingSaveSyncs.Clear();
                InstallGameUpdatesBtn.IsVisible = false;
                GameUpdateStatusText.Text = "Could not reach Golem Build PC. Open Golem on your PC to check for game updates.";
                if (!isStartupAuto) SetStatus(GameUpdateStatusText.Text);
                return;
            }

            var gameUpdates = new List<(InstalledGameState Game, CatalogGameItem Catalog)>();
            var saveSyncs = new List<(InstalledGameState Game, CatalogGameItem Catalog, SaveSyncDirection Direction)>();

            foreach (InstalledGameState g in _games)
            {
                CatalogGameItem? match = _catalog.FirstOrDefault(c => string.Equals(c.GameId, g.GameId, StringComparison.OrdinalIgnoreCase));
                if (match is null) continue;

                if (IsGameUpdateAvailable(g, match))
                {
                    gameUpdates.Add((g, match));
                }

                SaveRevisionState localRev = _storage.RefreshSaveRevision(g.GameId, "Golem Play");
                SaveSyncDirection dir = SaveRevisionTracker.EvaluateDirection(localRev, match.SaveRevision, match.SaveCompositeSha256);
                if (dir is SaveSyncDirection.PullFromRemote or SaveSyncDirection.PushToRemote)
                {
                    saveSyncs.Add((g, match, dir));
                }
            }

            RefreshLibrary();

            _pendingGameUpdates = gameUpdates;
            _pendingSaveSyncs = saveSyncs;
            bool anyGameUpdates = gameUpdates.Count > 0 || saveSyncs.Count > 0;
            InstallGameUpdatesBtn.IsVisible = anyGameUpdates;

            if (!anyGameUpdates)
            {
                GameUpdateStatusText.Text = "All installed games & saves are up to date with Golem Build.";
                if (!isStartupAuto) SetStatus("All installed games & saves are up to date.");
                return;
            }

            var summaryLines = new List<string>();
            foreach (var (g, c) in gameUpdates)
            {
                string fromVer = PortVersionService.FormatDisplay(!string.IsNullOrWhiteSpace(g.PortVersion) ? g.PortVersion : g.ActiveVersion);
                string toVer = PortVersionService.FormatDisplay(c.PortVersion);
                string note = !string.IsNullOrWhiteSpace(c.PortVersionNotes) ? $" — {c.PortVersionNotes}" : "";
                summaryLines.Add($"• {g.GameTitle} (PC Port): {fromVer} → {toVer}{note}");
            }
            foreach (var (g, c, dir) in saveSyncs)
            {
                string dirLabel = dir == SaveSyncDirection.PullFromRemote
                    ? $"Pull newer Golem save (r{c.SaveRevision})"
                    : $"Push newer Golem Play save (r{g.SaveRevision})";
                summaryLines.Add($"• {g.GameTitle} (Saves): {dirLabel}");
            }

            GameUpdateStatusText.Text = $"{summaryLines.Count} game/save update(s) available.";
            SetStatus($"{summaryLines.Count} game/save update(s) available.");

            ShowUpdatePromptModal(
                PendingUpdatePromptKind.GameUpdates,
                "Game Updates Available",
                "Updates from your connected Golem Build PC are ready. Would you like to download and install them?",
                "Install Game Updates",
                summaryLines);
        }
        catch (Exception ex)
        {
            _pendingGameUpdates.Clear();
            _pendingSaveSyncs.Clear();
            InstallGameUpdatesBtn.IsVisible = false;
            GameUpdateStatusText.Text = $"Game update check error: {ex.Message}";
            SetStatus($"Game update check failed: {ex.Message}");
        }
        finally
        {
            _checkingGameUpdates = false;
            CheckGameUpdatesBtn.Content = "Check Game Updates";
            CheckGameUpdatesBtn.IsEnabled = true;
        }
    }

    private void ShowUpdatePromptModal(
        PendingUpdatePromptKind kind,
        string title,
        string subtitle,
        string installBtnText,
        List<string> summaryLines)
    {
        _pendingProtonPromptOption = null;
        _pendingLaunchAfterProtonPrompt = null;
        _activePromptKind = kind;
        _bannerUpdateKind = kind;

        UpdatePromptBadgeText.Text = "UPDATE AVAILABLE";
        UpdatePromptTitleText.Text = title;
        UpdatePromptSubtitleText.Text = subtitle;
        UpdatePromptInstallBtn.Content = installBtnText;
        UpdatePromptListText.Text = string.Join("\n", summaryLines);
        UpdatePromptOverlay.IsVisible = true;
        UpdatePromptInstallBtn.Focus();

        UpdateBanner.Background = Brush.Parse("#172554");
        UpdateBanner.BorderBrush = Brush.Parse("#3B82F6");
        UpdateBannerPill.Background = Brush.Parse("#1D4ED8");
        UpdateBannerBadgeText.Text = "UPDATE AVAILABLE";
        UpdateBannerText.Text = subtitle;
        UpdateBannerProgress.IsVisible = false;
        BannerInstallUpdateBtn.Content = installBtnText;
        BannerInstallUpdateBtn.IsVisible = true;
        UpdateBanner.IsVisible = true;
    }

    private async Task ExecuteAppUpdateAsync()
    {
        if (_installingUpdate || _shuttingDown || _pendingAppUpdate?.Manifest is null) return;
        _installingUpdate = true;
        CheckAppUpdatesBtn.IsEnabled = false;
        InstallAppUpdateBtn.IsEnabled = false;
        BannerInstallUpdateBtn.IsVisible = false;
        UpdatePromptOverlay.IsVisible = false;

        UpdateCheckResult appUpdate = _pendingAppUpdate;
        ShowProgressOverlay("Updating Golem Play", $"Downloading v{appUpdate.Manifest.Version} ({appUpdate.Source})...", 0);

        try
        {
            var progress = new Progress<TransferProgress>(p =>
            {
                TransferProgressBar.IsVisible = true;
                TransferProgressBar.Value = p.Percentage;
            });

            InstallUpdateResult installRes = await _updater.DownloadAndInstallAsync(
                appUpdate,
                _storage,
                Program.ExplicitDataDir,
                progress,
                msg => Dispatcher.UIThread.Post(() =>
                {
                    UpdateBannerText.Text = msg;
                    AppUpdateStatusText.Text = msg;
                    SetStatus(msg);
                }),
                (phaseMsg, phasePct) => Dispatcher.UIThread.Post(() =>
                {
                    UpdateProgressOverlayState(phaseMsg, phasePct);
                    UpdateBannerProgress.IsVisible = true;
                    UpdateBannerProgress.Value = phasePct;
                    TransferProgressBar.IsVisible = true;
                    TransferProgressBar.Value = phasePct;
                    SetStatus(phaseMsg);
                }),
                lanAuthToken: _storage.Settings.PairedAuthToken);

            if (installRes.ShouldExitForSwap)
            {
                Program.PendingLinuxExecPath = installRes.LinuxExecPath;
                Program.PendingLinuxExecArgs = installRes.LinuxExecArgs;
                _pendingAppUpdate = null;
                Close();
                return;
            }

            _pendingAppUpdate = null;
            InstallAppUpdateBtn.IsVisible = false;
            UpdateBanner.IsVisible = false;
            HideProgressOverlay();
            ShowUpdateCompletePopup("Update Complete", $"• Golem Play: updated to v{appUpdate.Manifest.Version}");
        }
        catch (Exception ex)
        {
            HideProgressOverlay();
            UpdateBannerProgress.IsVisible = false;
            TransferProgressBar.IsVisible = false;
            BannerInstallUpdateBtn.IsVisible = true;
            UpdateBannerBadgeText.Text = "UPDATE FAILED";
            UpdateBanner.Background = Brush.Parse("#3B1219");
            UpdateBanner.BorderBrush = Brush.Parse("#EF4444");
            UpdateBannerText.Text = $"App update failed: {ex.Message}";
            AppUpdateStatusText.Text = $"App update failed: {ex.Message}";
            SetStatus($"App update failed: {ex.Message}");
        }
        finally
        {
            TransferProgressBar.IsVisible = false;
            _installingUpdate = false;
            CheckAppUpdatesBtn.IsEnabled = true;
            InstallAppUpdateBtn.IsEnabled = true;
        }
    }

    private async Task ExecuteGameUpdatesAsync()
    {
        if (_installingUpdate || _shuttingDown) return;
        _installingUpdate = true;
        CheckGameUpdatesBtn.IsEnabled = false;
        InstallGameUpdatesBtn.IsEnabled = false;
        BannerInstallUpdateBtn.IsVisible = false;
        UpdatePromptOverlay.IsVisible = false;

        var gamesToUpdate = _pendingGameUpdates.ToList();
        var savesToSync = _pendingSaveSyncs.ToList();

        int totalSteps = gamesToUpdate.Count + savesToSync.Count;
        if (totalSteps == 0)
        {
            _installingUpdate = false;
            CheckGameUpdatesBtn.IsEnabled = true;
            InstallGameUpdatesBtn.IsEnabled = true;
            return;
        }

        int stepIdx = 0;
        var completed = new List<string>();
        var failed = new List<string>();

        ShowProgressOverlay(
            totalSteps == 1 ? "Updating Game..." : $"Installing Game Updates (0 of {totalSteps})",
            "Starting updates...",
            0);

        try
        {
            (string Host, int Port)? buildTarget = ResolveBuildTarget();

            foreach (var (game, cat) in gamesToUpdate)
            {
                stepIdx++;
                int capturedStep = stepIdx;
                UpdateProgressTitleText.Text = $"Updating {game.GameTitle} ({capturedStep} of {totalSteps})";
                UpdateProgressOverlayState($"Downloading {PortVersionService.FormatDisplay(cat.PortVersion)}...", ((capturedStep - 1) * 100.0) / totalSteps);

                bool ok = await DownloadCatalogItemAsync(cat, showCompletionPopup: false, capturedStep, totalSteps);
                if (ok)
                {
                    completed.Add($"{game.GameTitle}: updated to {PortVersionService.FormatDisplay(cat.PortVersion)}");
                }
                else
                {
                    failed.Add($"{game.GameTitle}: port update failed");
                }
            }

            if (buildTarget is not null)
            {
                foreach (var (game, cat, dir) in savesToSync)
                {
                    stepIdx++;
                    double basePct = ((stepIdx - 1) * 100.0) / totalSteps;
                    UpdateProgressTitleText.Text = $"Syncing Saves ({stepIdx} of {totalSteps})";
                    UpdateProgressOverlayState($"{game.GameTitle}: syncing saves...", basePct + (50.0 / totalSteps));

                    if (dir == SaveSyncDirection.PullFromRemote)
                    {
                        bool pulled = await PullSavesCoreAsync(game, buildTarget.Value);
                        if (pulled) completed.Add($"{game.GameTitle} Saves: updated from Golem (r{cat.SaveRevision})");
                    }
                    else if (dir == SaveSyncDirection.PushToRemote)
                    {
                        bool pushed = await PushSavesCoreAsync(game, buildTarget.Value, silentIfEmpty: false);
                        if (pushed) completed.Add($"{game.GameTitle} Saves: synced to Golem (r{game.SaveRevision})");
                    }
                    UpdateProgressOverlayState($"{game.GameTitle}: saves synced.", (stepIdx * 100.0) / totalSteps);
                }
            }

            _pendingGameUpdates.Clear();
            _pendingSaveSyncs.Clear();
            InstallGameUpdatesBtn.IsVisible = false;
            UpdateBanner.IsVisible = false;
            UpdateProgressOverlayState("Finished!", 100);
            HideProgressOverlay();

            var lines = new List<string>();
            lines.AddRange(completed.Select(x => $"• {x}"));
            lines.AddRange(failed.Select(x => $"• {x}"));
            if (lines.Count == 0)
            {
                lines.Add("• All checked games are already up to date.");
            }

            string title = lines.Count > 1 ? "Game Updates Complete" : "Game Update Complete";
            ShowUpdateCompletePopup(title, string.Join("\n", lines));
            GameUpdateStatusText.Text = $"{completed.Count} game/save update(s) completed.";
            SetStatus($"{completed.Count} game/save update(s) completed.");
            RefreshLibrary();
        }
        catch (Exception ex)
        {
            HideProgressOverlay();
            UpdateBannerProgress.IsVisible = false;
            TransferProgressBar.IsVisible = false;
            BannerInstallUpdateBtn.IsVisible = true;
            UpdateBannerBadgeText.Text = "UPDATE FAILED";
            UpdateBanner.Background = Brush.Parse("#3B1219");
            UpdateBanner.BorderBrush = Brush.Parse("#EF4444");
            UpdateBannerText.Text = $"Game update failed: {ex.Message}";
            GameUpdateStatusText.Text = $"Game update failed: {ex.Message}";
            SetStatus($"Game update failed: {ex.Message}");
        }
        finally
        {
            TransferProgressBar.IsVisible = false;
            _installingUpdate = false;
            CheckGameUpdatesBtn.IsEnabled = true;
            InstallGameUpdatesBtn.IsEnabled = true;
        }
    }

    private void ShowProgressOverlay(string title, string detail, double pct)
    {
        UpdateProgressTitleText.Text = title;
        UpdateProgressDetailText.Text = detail;
        UpdateModalProgressBar.Value = Math.Clamp(pct, 0, 100);
        UpdateProgressPercentText.Text = $"{Math.Clamp(pct, 0, 100):0}%";
        UpdateProgressOverlay.IsVisible = true;
    }

    private void UpdateProgressOverlayState(string detail, double pct)
    {
        if (!UpdateProgressOverlay.IsVisible) return;
        UpdateProgressDetailText.Text = detail;
        double clamped = Math.Clamp(pct, 0, 100);
        UpdateModalProgressBar.Value = clamped;
        UpdateProgressPercentText.Text = $"{clamped:0}%";
    }

    private void HideProgressOverlay()
        => UpdateProgressOverlay.IsVisible = false;

    private void ShowUpdateCompletePopup(string title, string summary)
        => ShowPopupModal("COMPLETE", title, summary, isError: false);

    private void ShowPopupModal(string badge, string title, string summary, bool isError)
    {
        UpdateCompleteBox.BorderBrush = Brush.Parse(isError ? "#EF4444" : "#10B981");
        UpdateCompletePill.Background = Brush.Parse(isError ? "#B91C1C" : "#059669");
        UpdateCompleteBadgeText.Text = badge;
        UpdateCompleteBadgeText.Foreground = Brush.Parse(isError ? "#FEE2E2" : "#ECFDF5");
        UpdateCompleteOkBtn.Background = Brush.Parse(isError ? "#DC2626" : "#059669");
        UpdateCompleteOkBtn.BorderBrush = Brush.Parse(isError ? "#EF4444" : "#10B981");
        UpdateCompleteTitleText.Text = title;
        UpdateCompleteSummaryText.Text = summary;
        UpdateCompleteOverlay.IsVisible = true;
        UpdateCompleteOkBtn.Focus();
    }

    private async void OnTestPcLinkClicked(object? sender, RoutedEventArgs e)
    {
        string host = (ManualBuildHostBox.Text ?? "").Trim();
        int port = int.TryParse(ManualBuildPortBox.Text, out int p) && p > 0 ? p : GolemSyncDefaults.DefaultBuildPort;
        if (string.IsNullOrWhiteSpace(host))
        {
            StatusFooterText.Text = "Enter a PC IP address or hostname first.";
            return;
        }

        try
        {
            PeerAnnouncement? peer = await _client.ProbePeerAsync(host, port);
            if (peer is not null)
            {
                _probedManualHost = host;
                _manualPeerAlias = string.IsNullOrWhiteSpace(peer.Alias) ? "Build PC" : peer.Alias.Trim();
                _manualPeerRequiresPin = peer.RequiresPin;
                SetStatus(peer.RequiresPin && !IsLatchedToBuild
                    ? $"Found {_manualPeerAlias} — enter its 6-digit Connection PIN above to pair."
                    : $"Connected to {_manualPeerAlias}.");
                _storage.Settings.ManualBuildHost = host;
                _storage.Settings.ManualBuildPort = port;
                _storage.SaveSettings(_storage.Settings);
                UpdatePeersUi();
                if (IsLatchedToBuild || !peer.RequiresPin)
                {
                    _ = SyncMissingArtAndMetaFromBuildAsync();
                    _ = LoadCatalogAsync(forceRefresh: true);
                }
                else
                {
                    RenderDownloadsCards();
                }
            }
            else
            {
                SetStatus("No response from peer.");
            }
        }
        catch (Exception ex)
        {
            SetStatus($"Probe failed: {ex.Message}");
        }
    }

    private void HandleGamepadAction(GamepadNavAction action)
    {
        if (_capturingEntry is not null)
        {
            return;
        }

        if (UpdateCompleteOverlay.IsVisible)
        {
            if (action is GamepadNavAction.Confirm or GamepadNavAction.Back)
            {
                OnUpdateCompleteOkClicked(this, new RoutedEventArgs());
            }
            return;
        }

        if (LinkPinOverlay.IsVisible)
        {
            if (action == GamepadNavAction.Back)
            {
                OnCancelLinkPinClicked(this, new RoutedEventArgs());
            }
            return;
        }

        if (UsbSudoPasswordOverlay.IsVisible)
        {
            if (action == GamepadNavAction.Back)
            {
                OnCancelUsbSudoClicked(this, new RoutedEventArgs());
            }
            return;
        }

        if (UpdatePromptOverlay.IsVisible)
        {
            if (action == GamepadNavAction.Back)
            {
                OnPromptCancelClicked(this, new RoutedEventArgs());
                return;
            }
        }

        switch (action)
        {
            case GamepadNavAction.PrevTab:
                if (_activePage == PageDetail)
                {
                    DetailView.Offset = new Vector(DetailView.Offset.X, Math.Max(0, DetailView.Offset.Y - 260));
                }
                else
                {
                    int targetPage = _activePage switch
                    {
                        PageLibrary => PageSettings,
                        PageCatalog => PageLibrary,
                        _ => PageCatalog
                    };
                    SwitchPage(targetPage);
                    if (targetPage == PageCatalog && _catalog.Count == 0 && !_headlessRender) _ = LoadCatalogAsync();
                }
                return;
            case GamepadNavAction.NextTab:
                if (_activePage == PageDetail)
                {
                    DetailView.Offset = new Vector(DetailView.Offset.X, DetailView.Offset.Y + 260);
                }
                else
                {
                    int targetPage = _activePage switch
                    {
                        PageLibrary => PageCatalog,
                        PageCatalog => PageSettings,
                        _ => PageLibrary
                    };
                    SwitchPage(targetPage);
                    if (targetPage == PageCatalog && _catalog.Count == 0 && !_headlessRender) _ = LoadCatalogAsync();
                }
                return;
            case GamepadNavAction.Back:
                if (!IsBrowsePage(_activePage))
                {
                    NavigateBack();
                }
                return;
            case GamepadNavAction.Confirm:
                if (FocusManager?.GetFocusedElement() is Button focusedBtn)
                {
                    focusedBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                else if (FocusManager?.GetFocusedElement() is ToggleSwitch ts)
                {
                    ts.IsChecked = !(ts.IsChecked == true);
                }
                return;
            case GamepadNavAction.Up:
            case GamepadNavAction.Down:
            case GamepadNavAction.Left:
            case GamepadNavAction.Right:
                MoveGamepadFocus(action);
                return;
        }
    }

    private void MoveGamepadFocus(GamepadNavAction dir)
    {
        var focusables = this.GetVisualDescendants()
            .OfType<Control>()
            .Where(c => c.Focusable && c.IsEffectivelyEnabled && c.IsEffectivelyVisible)
            .ToList();

        if (focusables.Count == 0) return;
        Control? current = FocusManager?.GetFocusedElement() as Control;
        if (current is null || !focusables.Contains(current))
        {
            focusables[0].Focus(NavigationMethod.Directional);
            return;
        }

        Point? curCenter = current.TranslatePoint(new Point(current.Bounds.Width / 2.0, current.Bounds.Height / 2.0), this);
        if (curCenter is null) return;

        Control? best = null;
        double bestScore = double.MaxValue;

        foreach (Control cand in focusables)
        {
            if (ReferenceEquals(cand, current)) continue;
            Point? cCenter = cand.TranslatePoint(new Point(cand.Bounds.Width / 2.0, cand.Bounds.Height / 2.0), this);
            if (cCenter is null) continue;

            double dx = cCenter.Value.X - curCenter.Value.X;
            double dy = cCenter.Value.Y - curCenter.Value.Y;

            bool matches = dir switch
            {
                GamepadNavAction.Up => dy < -8,
                GamepadNavAction.Down => dy > 8,
                GamepadNavAction.Left => dx < -8,
                GamepadNavAction.Right => dx > 8,
                _ => false
            };
            if (!matches) continue;

            double primary = dir is GamepadNavAction.Up or GamepadNavAction.Down ? Math.Abs(dy) : Math.Abs(dx);
            double secondary = dir is GamepadNavAction.Up or GamepadNavAction.Down ? Math.Abs(dx) : Math.Abs(dy);
            double score = primary + secondary * 2.5;
            if (score < bestScore)
            {
                bestScore = score;
                best = cand;
            }
        }

        best?.Focus(NavigationMethod.Directional);
    }

    public bool RunUiSelfTest(int width, int height, string? previewBasePath = null)
    {
        _runningSelfTest = true;
        try
        {
            static void Assert(bool cond, string msg)
            {
                if (!cond) throw new InvalidOperationException("Self-test assertion failed: " + msg);
            }

            // Verify responsive grid column scaling across target aspect ratios (especially 16:10 / 1200p)
            var m1920 = ComputeResponsiveCardMetrics(1920);
            var m1536 = ComputeResponsiveCardMetrics(1536);
            var m1280 = ComputeResponsiveCardMetrics(1280);
            var m1180 = ComputeResponsiveCardMetrics(1180);
            var m920 = ComputeResponsiveCardMetrics(920);
            Assert(m1920.Cols >= 7 && m1920.Cols > m1536.Cols && m1536.Cols >= m1280.Cols && m1280.Cols > m1180.Cols && m1180.Cols > m920.Cols,
                $"Expected monotonic column counts, got 1920={m1920.Cols}, 1536={m1536.Cols}, 1280={m1280.Cols}, 1180={m1180.Cols}, 920={m920.Cols}");
            Assert(m1920.Gap > m1280.Gap && m1280.Gap >= m920.Gap,
                $"Expected gap to scale with width, got 1920={m1920.Gap}, 1280={m1280.Gap}, 920={m920.Gap}");
            Console.WriteLine($"[self-test] Responsive 16:10 grid cols 1920={m1920.Cols}({m1920.CardWidth}px,gap={m1920.Gap}) / 1280={m1280.Cols} / 920={m920.Cols} (OK)");

            // Seed synthetic installed games + 26 catalog items (spanning 4 rows at 1920x1200 for scroll tests)
            var synthGames = new List<InstalledGameState>();
            var synthCatalog = new List<CatalogGameItem>();
            string[] plats = ["N64", "PS2", "PS1", "PC"];
            for (int i = 1; i <= 26; i++)
            {
                string plat = plats[(i - 1) % plats.Length];
                string gid = $"selftest_game_{i:D2}";
                string title = $"Test Title {i:D2}";
                bool isInstalled = i <= 6;
                bool hasUpdate = i == 2;
                if (isInstalled)
                {
                    synthGames.Add(new InstalledGameState
                    {
                        GameId = gid,
                        GameTitle = title,
                        Platform = plat,
                        PortVersion = "1.0.0",
                        ActiveVersion = "1.0.0",
                        HasWindowsBinary = true,
                        HasLinuxBinary = true,
                        Metadata = new GameMetadataPayload
                        {
                            DisplayTitle = title,
                            PlatformLabel = plat,
                            Developer = "Golem Test Studio",
                            Summary = "Self-test synthetic entry."
                        }
                    });
                }

                synthCatalog.Add(new CatalogGameItem
                {
                    GameId = gid,
                    GameKey = gid,
                    Title = title,
                    DisplayTitle = title,
                    Platform = plat,
                    PortVersion = hasUpdate ? "1.2.0" : "1.0.0",
                    HasRom = plat != "PC",
                    RomSizeBytes = 16L * 1024L * 1024L,
                    Metadata = new GameMetadataPayload
                    {
                        DisplayTitle = title,
                        PlatformLabel = plat
                    }
                });
            }

            _games = synthGames;
            _catalog = synthCatalog;

            ApplyResponsiveLayout(forcePanelWidthUpdate: true);
            RenderLibraryCards();
            RenderDownloadsCards();
            SwitchPage(PageLibrary);
            UpdateLayout();

            // 1. Library View assertions + SwitchViewBtn geometry & exact centering
            Assert(_activePage == PageLibrary, "Initial active page must be PageLibrary");
            Assert(LibrarySection.IsVisible && !DownloadsSection.IsVisible, "Library must show only MY LIBRARY");
            Assert(!UniversalBackBtn.IsVisible, "Back button hidden on root Library view");
            Assert(Equals(SwitchViewBtn.Content?.ToString(), "Switch to Catalog"), $"SwitchViewBtn text on Library={SwitchViewBtn.Content}");

            static (Rect Btn, double LeftGap, double RightGap) MeasureSwitchButton(Window win, Button sw, Button leftNeighbor, Button rightNeighbor)
            {
                Point swPos = sw.TranslatePoint(new Point(0, 0), win) ?? throw new InvalidOperationException("No sw transform");
                Point leftPos = leftNeighbor.TranslatePoint(new Point(0, 0), win) ?? throw new InvalidOperationException("No left transform");
                Point rightPos = rightNeighbor.TranslatePoint(new Point(0, 0), win) ?? throw new InvalidOperationException("No right transform");
                var swRect = new Rect(swPos, sw.Bounds.Size);
                double leftEdge = leftPos.X + leftNeighbor.Bounds.Width;
                double rightEdge = rightPos.X;
                return (swRect, swRect.X - leftEdge, rightEdge - (swRect.X + swRect.Width));
            }

            var libMeas = MeasureSwitchButton(this, SwitchViewBtn, SortVersionBtn, RefreshLibraryBtn);
            Assert(Math.Abs(libMeas.LeftGap - libMeas.RightGap) <= 2.0,
                $"SwitchViewBtn not centered on Library: leftGap={libMeas.LeftGap:F2}, rightGap={libMeas.RightGap:F2}");

            // Header centered check (LibraryHeader & Cards)
            Assert(DownloadsHeaderStack.HorizontalAlignment == HorizontalAlignment.Center, "Catalog header must be centered");
            Assert(LibraryCardsWrap.HorizontalAlignment == HorizontalAlignment.Center, "Library wrap must be centered");
            Assert(DownloadsCardsWrap.HorizontalAlignment == HorizontalAlignment.Center, "Catalog wrap must be centered");

            if (!string.IsNullOrWhiteSpace(previewBasePath))
            {
                string libPng = Path.GetFullPath(previewBasePath + "_library.png");
                Directory.CreateDirectory(Path.GetDirectoryName(libPng)!);
                using var rtbLib = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
                rtbLib.Render(this);
                rtbLib.Save(libPng);
            }

            // 2. Click Switch to Catalog -> verify button stays in exact same spot & size
            SwitchViewBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UpdateLayout();

            Assert(_activePage == PageCatalog, "Clicking SwitchViewBtn must switch to PageCatalog");
            Assert(!LibrarySection.IsVisible && DownloadsSection.IsVisible, "Catalog must show only CATALOG");
            Assert(!UniversalBackBtn.IsVisible, "Back button hidden on root Catalog view");
            Assert(Equals(SwitchViewBtn.Content?.ToString(), "Switch to Library"), $"SwitchViewBtn text on Catalog={SwitchViewBtn.Content}");

            var catMeas = MeasureSwitchButton(this, SwitchViewBtn, SortVersionBtn, RefreshLibraryBtn);
            Assert(Math.Abs(libMeas.Btn.X - catMeas.Btn.X) < 0.5
                && Math.Abs(libMeas.Btn.Y - catMeas.Btn.Y) < 0.5
                && Math.Abs(libMeas.Btn.Width - catMeas.Btn.Width) < 0.5
                && Math.Abs(libMeas.Btn.Height - catMeas.Btn.Height) < 0.5,
                $"SwitchViewBtn shifted or resized between views: lib={libMeas.Btn} vs cat={catMeas.Btn}");
            Assert(Math.Abs(catMeas.LeftGap - catMeas.RightGap) <= 2.0,
                $"SwitchViewBtn not centered on Catalog: leftGap={catMeas.LeftGap:F2}, rightGap={catMeas.RightGap:F2}");
            Console.WriteLine($"[self-test] SwitchViewBtn fixed ({catMeas.Btn.Width:F0}x{catMeas.Btn.Height:F0} @ X={catMeas.Btn.X:F1}, leftGap={catMeas.LeftGap:F1}, rightGap={catMeas.RightGap:F1}) (OK)");

            if (!string.IsNullOrWhiteSpace(previewBasePath))
            {
                string catPng = Path.GetFullPath(previewBasePath + "_catalog.png");
                Directory.CreateDirectory(Path.GetDirectoryName(catPng)!);
                using var rtbCat = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
                rtbCat.Render(this);
                rtbCat.Save(catPng);
            }

            // 3. Scroll down in Catalog, click an installed Catalog card -> opens Library Detail -> Back restores Catalog + scroll
            BrowseScrollViewer.Offset = new Vector(0, 120);
            UpdateLayout();
            double appliedScroll = BrowseScrollViewer.Offset.Y;
            Assert(appliedScroll >= 100, $"Expected Catalog scroll offset >= 100 at {width}x{height}, got {appliedScroll} (extent={BrowseScrollViewer.Extent.Height}, viewport={BrowseScrollViewer.Viewport.Height})");

            Button? installedCatalogCard = DownloadsCardsWrap.Children
                .OfType<Button>()
                .FirstOrDefault(b => Equals(b.Tag?.ToString(), "selftest_game_02"));
            Assert(installedCatalogCard is not null, "Installed catalog card selftest_game_02 not found");

            installedCatalogCard!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UpdateLayout();
            Assert(_activePage == PageDetail, "Clicking installed Catalog card must open PageDetail");
            Assert(string.Equals(_selectedGame?.GameId, "selftest_game_02", StringComparison.OrdinalIgnoreCase),
                $"Expected selected game selftest_game_02, got {_selectedGame?.GameId}");
            Assert(UniversalBackBtn.IsVisible, "Back button visible on Detail view");
            Assert(Math.Abs(_savedCatalogScrollOffset.Y - appliedScroll) < 0.5,
                $"Saved catalog scroll offset mismatch: {_savedCatalogScrollOffset.Y} vs {appliedScroll}");

            UniversalBackBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UpdateLayout();
            Assert(_activePage == PageCatalog, $"Back from Detail must return to PageCatalog, got {_activePage}");
            Assert(DownloadsSection.IsVisible && !LibrarySection.IsVisible, "Catalog must be visible after Back from Catalog->Detail");
            Assert(Math.Abs(BrowseScrollViewer.Offset.Y - appliedScroll) < 1.0,
                $"Catalog scroll not restored after Back: got {BrowseScrollViewer.Offset.Y}, expected {appliedScroll}");
            Console.WriteLine($"[self-test] Catalog->Detail->Back navigation + scroll restoration ({appliedScroll:F0}px) (OK)");

            // 4. Wired setup button lifecycle: Catalog (Wireless + Wired, no subtext) -> Enable -> Wired removed, Settings Connection ENABLED
            string savedPairedPeer = _storage.Settings.PairedBuildPeerId;
            bool savedWiredEnabled = _storage.Settings.WiredLinkEnabled;
            _catalog.Clear();
            _storage.Settings.PairedBuildPeerId = "";
            _storage.Settings.WiredLinkEnabled = false;
            _catalogNeedsLink = true;
            SwitchPage(PageCatalog);
            RenderDownloadsCards();
            RefreshWiredLinkUi();
            UpdateLayout();

            Assert(DownloadsEmptyState.IsVisible, "DownloadsEmptyState must be visible when catalog is empty");
            Assert(Equals(DownloadsEmptyTitleText.Text, "Link Your Catalog"), $"Expected 'Link Your Catalog', got '{DownloadsEmptyTitleText.Text}'");
            Assert(!DownloadsEmptyHintText.IsVisible, "Subtext under Link Your Catalog must be hidden");
            Assert(LinkCatalogNowBtn.IsVisible && Equals(LinkCatalogNowBtn.Content?.ToString(), "Wireless"),
                $"Expected visible 'Wireless' button, got IsVisible={LinkCatalogNowBtn.IsVisible}, Content={LinkCatalogNowBtn.Content}");
            Assert(EnableWiredCatalogBtn.IsVisible && Equals(EnableWiredCatalogBtn.Content?.ToString(), "Wired"),
                $"Expected visible 'Wired' button, got IsVisible={EnableWiredCatalogBtn.IsVisible}, Content={EnableWiredCatalogBtn.Content}");
            Assert(EnableWiredSettingsBtn.IsVisible && !WiredEnabledBadge.IsVisible && !ReapplyWiredSettingsBtn.IsVisible,
                "Settings Wired controls must show pre-enabled state");
            Assert(UsbSudoPasswordOverlay is not null && !UsbSudoPasswordOverlay.IsVisible,
                "UsbSudoPasswordOverlay must exist and start hidden");

            if (!string.IsNullOrWhiteSpace(previewBasePath))
            {
                string linkPng = Path.GetFullPath(previewBasePath + "_link_catalog.png");
                Directory.CreateDirectory(Path.GetDirectoryName(linkPng)!);
                using var rtbLink = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
                rtbLink.Render(this);
                rtbLink.Save(linkPng);
            }

            _storage.Settings.WiredLinkEnabled = true;
            RefreshWiredLinkUi();
            RenderDownloadsCards();
            UpdateLayout();

            Assert(!EnableWiredCatalogBtn.IsVisible, "Wired button must disappear from Catalog once enabled");
            Assert(LinkCatalogNowBtn.IsVisible, "Wireless button must remain visible when not wirelessly linked");
            Assert(WiredEnabledBadge.IsVisible && !EnableWiredSettingsBtn.IsVisible && ReapplyWiredSettingsBtn.IsVisible,
                "Settings Connection section must show Wired Direct-Link ENABLED badge + Re-apply");

            if (!string.IsNullOrWhiteSpace(previewBasePath))
            {
                SwitchPage(PageSettings);
                UpdateLayout();
                SelectSettingsSection(SettingsSecConnection);
                UpdateLayout();
                string settingsPng = Path.GetFullPath(previewBasePath + "_settings_wired.png");
                Directory.CreateDirectory(Path.GetDirectoryName(settingsPng)!);
                using var rtbSet = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
                rtbSet.Render(this);
                rtbSet.Save(settingsPng);
            }

            _storage.Settings.PairedBuildPeerId = savedPairedPeer;
            _storage.Settings.WiredLinkEnabled = savedWiredEnabled;
            Console.WriteLine("[self-test] Wired setup button lifecycle (Catalog Wireless+Wired -> remove Wired -> Settings Connection ENABLED) (OK)");

            bool savedDevMode = _storage.Settings.DeveloperMode;
            string? savedProcToken = Environment.GetEnvironmentVariable(DeveloperEnvTokenService.PrimaryEnvVarName, EnvironmentVariableTarget.Process);
            try
            {
                DeveloperEnvTokenService.SetProcessOnlyTokenForSelfTest(null);
                _storage.Settings.DeveloperMode = false;
                UpdateDevModeUi();
                UpdateLayout();
                Assert(!DevGitHubKeyPanel.IsVisible, "DevGitHubKeyPanel must stay hidden when Developer Mode is OFF");

                const string syntheticToken = "ghp_selftest_ephemeral_token_000000";
                _loadingUi = true;
                DevModeToggle.IsChecked = true;
                _loadingUi = false;
                _storage.Settings.DeveloperMode = true;
                DeveloperEnvTokenService.SetProcessOnlyTokenForSelfTest(syntheticToken);
                SwitchPage(PageSettings);
                UpdateDevModeUi();
                UpdateLayout();
                SelectSettingsSection(SettingsSecDeveloper);
                UpdateLayout();

                Assert(TocDeveloperBtn.IsVisible && DeveloperSection.IsVisible, "Settings Developer TOC & section must be visible");
                Assert(DevGitHubKeyPanel.IsVisible, "DevGitHubKeyPanel must be visible when Developer Mode is ON");
                Assert(DevGitHubTokenBox.PasswordChar == '•', "DevGitHubTokenBox must mask input with PasswordChar");
                Assert(DevSaveGitHubKeyBtn.IsVisible, "DevSaveGitHubKeyBtn must be visible");
                Assert(Equals(DevGitHubKeyBadgeText.Text, "ENV SET"), $"Expected 'ENV SET', got '{DevGitHubKeyBadgeText.Text}'");
                Assert(DevClearGitHubKeyBtn.IsVisible, "DevClearGitHubKeyBtn must be visible for GOLEM_GITHUB_TOKEN");

                _storage.SaveSettings(_storage.Settings);
                if (File.Exists(_storage.PlaySettingsPath))
                {
                    string settingsRaw = File.ReadAllText(_storage.PlaySettingsPath);
                    Assert(!settingsRaw.Contains(syntheticToken, StringComparison.Ordinal), "Token must NEVER be saved inside golem_play_settings.json");
                }

                // Verify GitHub org catalog exclusion & parsing
                Assert(GitHubCatalogService.IsExcludedRepo("FarCry-Sheesh-Mod")
                    && GitHubCatalogService.IsExcludedRepo("farcry-sheesh-mod")
                    && GitHubCatalogService.IsExcludedRepo(".github")
                    && GitHubCatalogService.IsExcludedRepo("golem"),
                    "GitHubCatalogService must exclude farcry-sheesh-mod, .github, and golem");
                Assert(!GitHubCatalogService.IsExcludedRepo("evergrace-golem")
                    && !GitHubCatalogService.IsExcludedRepo("midgard98-golem"),
                    "GitHubCatalogService must include -golem game repos");
                const string sampleOrgJson = "["
                    + "{\"name\":\"FarCry-Sheesh-Mod\",\"private\":false,\"archived\":false,\"description\":\"mod\"},"
                    + "{\"name\":\".github\",\"private\":false,\"archived\":false,\"description\":\"\"},"
                    + "{\"name\":\"golem\",\"private\":true,\"archived\":false,\"description\":\"pipeline\"},"
                    + "{\"name\":\"evergrace-golem\",\"private\":true,\"archived\":false,\"description\":\"Evergrace\"},"
                    + "{\"name\":\"jfg64-golem\",\"private\":true,\"archived\":false,\"description\":\"JFG\"},"
                    + "{\"name\":\"twine64-golem\",\"private\":true,\"archived\":false,\"description\":\"TWINE\"},"
                    + "{\"name\":\"armorines64-golem\",\"private\":true,\"archived\":false,\"description\":\"Armorines\"},"
                    + "{\"name\":\"bodyharvest64-golem\",\"private\":true,\"archived\":false,\"description\":\"Body Harvest\"},"
                    + "{\"name\":\"cvlod64-golem\",\"private\":true,\"archived\":false,\"description\":\"CVLoD\"},"
                    + "{\"name\":\"kabus22-golem\",\"private\":true,\"archived\":false,\"description\":\"Kabus 22\"},"
                    + "{\"name\":\"mrfhps2-golem\",\"private\":true,\"archived\":false,\"description\":\"Michigan\"},"
                    + "{\"name\":\"midgard98-golem\",\"private\":true,\"archived\":false,\"description\":\"Midgard\"}"
                    + "]";
                List<CatalogGameItem> parsedOrg = GitHubCatalogService.ParseOrgReposJson(sampleOrgJson);
                Assert(parsedOrg.Count == 9, $"Expected 9 catalog repos after exclusions, got {parsedOrg.Count}");

                // Verify golem_catalog.json hydration & keyless Libretro URL generation
                var hydratedItem = parsedOrg.First(i => string.Equals(i.GameKey, "jet-force-gemini-u", StringComparison.OrdinalIgnoreCase));
                GitHubCatalogService.ApplyCatalogManifest(hydratedItem, new CatalogMetadataManifest
                {
                    GameId = "n64-jet-force-gemini-u",
                    GameKey = "jet-force-gemini-u",
                    DisplayTitle = "Jet Force Gemini",
                    Platform = "n64",
                    LibretroSystem = "Nintendo_-_Nintendo_64",
                    LibretroName = "Jet Force Gemini (USA)",
                    SteamGridDbGameId = 12854
                });
                Assert(hydratedItem.Metadata?.SteamGridDbGameId == 12854
                    && string.Equals(hydratedItem.Metadata?.LibretroName, "Jet Force Gemini (USA)", StringComparison.Ordinal),
                    "CatalogMetadataManifest must hydrate LibretroName and SteamGridDbGameId cleanly");
                string expectedJfgUrl = "https://raw.githubusercontent.com/libretro-thumbnails/Nintendo_-_Nintendo_64/master/Named_Boxarts/Jet%20Force%20Gemini%20%28USA%29.png";
                Assert(string.Equals(
                    BoxArtScraperService.BuildLibretroBoxartUrl(hydratedItem.Metadata!.LibretroSystem!, hydratedItem.Metadata!.LibretroName!),
                    expectedJfgUrl,
                    StringComparison.Ordinal),
                    "Libretro boxart URL builder must produce exact deterministic URL");

                if (!string.IsNullOrWhiteSpace(previewBasePath))
                {
                    string devPng = Path.GetFullPath(previewBasePath + "_settings_devmode.png");
                    Directory.CreateDirectory(Path.GetDirectoryName(devPng)!);
                    using var rtbDev = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
                    rtbDev.Render(this);
                    rtbDev.Save(devPng);
                }

                Console.WriteLine("[self-test] Developer Mode section + OS env handoff + sheeshfr-mods GitHub catalog parser (9 repos, exclusions OK) (OK)");
            }
            finally
            {
                DeveloperEnvTokenService.SetProcessOnlyTokenForSelfTest(savedProcToken);
                _loadingUi = true;
                DevModeToggle.IsChecked = savedDevMode;
                _loadingUi = false;
                _storage.Settings.DeveloperMode = savedDevMode;
                UpdateDevModeUi();
            }

            return true;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[self-test] FAILED: {ex.Message}");
            return false;
        }
        finally
        {
            _runningSelfTest = false;
        }
    }

    private static Bitmap? TryLoadBitmap(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            using var fs = File.OpenRead(path);
            return new Bitmap(fs);
        }
        catch
        {
            return null;
        }
    }

    private static string ReadTailText(string path, int maxBytes)
    {
        try
        {
            var fi = new FileInfo(path);
            if (fi.Length <= maxBytes) return File.ReadAllText(path);
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            fs.Seek(fi.Length - maxBytes, SeekOrigin.Begin);
            byte[] buf = new byte[maxBytes];
            int read = fs.Read(buf, 0, buf.Length);
            return Encoding.UTF8.GetString(buf, 0, read);
        }
        catch
        {
            return "";
        }
    }
}
