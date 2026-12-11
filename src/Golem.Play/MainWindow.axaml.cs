using System.Collections.Concurrent;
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
using Golem.Play.Services;
using Golem.Sync;

namespace Golem.Play;

public partial class MainWindow : Window
{
    private const int PageLibrary = 0;
    private const int PageSettings = 1;
    private const int PageDetail = 2;

    private const int DetailTabInfo = 0;
    private const int DetailTabControls = 1;
    private const int DetailTabSaves = 2;

    private readonly HandheldStorageManager _storage;
    private readonly GolemSyncClient _client;
    private readonly GolemPlayUpdaterService _updater;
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
    private UpdateCheckResult? _pendingUpdate;
    private List<(InstalledGameState Game, CatalogGameItem Catalog)> _pendingGameUpdates = [];
    private List<(InstalledGameState Game, CatalogGameItem Catalog, SaveSyncDirection Direction)> _pendingSaveSyncs = [];
    private CatalogGameItem? _selectedGameCatalogUpdate;
    private List<ProtonReleaseOption> _availableProtonReleases = [];
    private ProtonReleaseOption? _pendingProtonPromptOption;
    private (InstalledGameState Game, bool ForceProton)? _pendingLaunchAfterProtonPrompt;
    private (InstalledGameState Game, bool ForceProton)? _relaunchGameAfterCompleteOk;
    private bool _downloadingProton;
    private int _activePage = PageLibrary; // Library opens first thing on load
    private int _activeDetailTab = DetailTabInfo;
    private bool _loadingUi;
    private bool _launching;
    private bool _downloading;
    private bool _syncingCatalog;
    private bool _checkingUpdates;
    private bool _installingUpdate;
    private bool _retriedUpdateOnLanPeer;
    private Task? _activeCatalogTask;
    private bool _catalogLoadedOnce;
    private string? _catalogStatusError;
    private string? _manualPeerAlias;
    private string? _probedManualHost;
    private (string Host, int Port, string Label)? _lastWorkingBuildTarget;
    private bool _catalogViaReversePush;
    private readonly Stack<int> _pageHistory = new();
    private readonly object _pendingReqLock = new();
    private readonly List<HandheldPendingRequest> _pendingRequests = [];
    private readonly ConcurrentDictionary<string, TaskCompletionSource<HandheldTransferStatusUpdate>> _pendingTransferWaiters = new(StringComparer.OrdinalIgnoreCase);
    private TaskCompletionSource<bool>? _catalogPushWaiter;
    private Action<HandheldTransferStatusUpdate>? _activeTransferProgressCallback;
    private bool _shuttingDown;

    public MainWindow() : this(null, null, false) { }

    public MainWindow(string? explicitDataDir, int? explicitPort, bool headlessRender = false)
    {
        InitializeComponent();
        _headlessRender = headlessRender;

        _storage = new HandheldStorageManager(explicitDataDir);
        if (explicitPort is int p && p > 0)
        {
            _storage.Settings.HttpPort = p;
        }

        _client = new GolemSyncClient();
        _updater = new GolemPlayUpdaterService();
        _protonManager = new ProtonManagerService();
        _currentBuild = AppVersionInfo.LoadCurrent();
        if (!headlessRender)
        {
            _gamepad = new GamepadInputService();
            _launcher = new GameLauncherService(_storage, _gamepad);

            _server = GolemSyncServer.CreatePlayServer(
                _storage.Settings.HttpPort,
                BuildAnnouncement,
                _storage);

            _discovery = new LanDiscoveryService(BuildAnnouncement);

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
                if (_activePage == PageDetail && _activeDetailTab == DetailTabSaves)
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
                _ = SyncMissingArtAndMetaFromBuildAsync();
                if (_activePage == PageLibrary)
                {
                    _ = LoadCatalogAsync(forceRefresh: _catalog.Count == 0);
                }
                if (!_retriedUpdateOnLanPeer && _storage.Settings.AutoUpdateOnLaunch && _pendingUpdate is null && !Program.SkipAutoUpdateArg && !Program.PostUpdateArg)
                {
                    _retriedUpdateOnLanPeer = true;
                    _ = RunUpdateCheckAsync(isStartupAuto: true);
                }
            });
            _gamepad.ActionTriggered += action => Dispatcher.UIThread.Post(() => HandleGamepadAction(action));
        }

        Opened += OnWindowOpened;
        Closed += OnWindowClosed;
    }

    private PeerAnnouncement BuildAnnouncement() => new()
    {
        Alias = _storage.Settings.DeviceAlias,
        Role = "play",
        HttpPort = _server?.IsRunning == true ? _server.ListenPort : _storage.Settings.HttpPort,
        DeveloperMode = _storage.Settings.DeveloperMode,
        FreeSpaceBytes = _storage.GetFreeSpaceBytes()
    };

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
        if (v == "downloads")
        {
            SwitchPage(PageLibrary);
            return;
        }
        if (v == "settings")
        {
            SwitchPage(PageSettings);
            return;
        }
        if (v == "detail" && _games.Count > 0)
        {
            InstalledGameState? target = !string.IsNullOrWhiteSpace(gameIdArg)
                ? _games.FirstOrDefault(g => string.Equals(g.GameId, gameIdArg, StringComparison.OrdinalIgnoreCase))
                : _games[0];
            if (target is not null)
            {
                int tab = (detailTabArg ?? "").Trim().ToLowerInvariant() switch
                {
                    "controls" => DetailTabControls,
                    "saves" => DetailTabSaves,
                    _ => DetailTabInfo
                };
                OpenGameDetail(target, tab);
                return;
            }
        }
        SwitchPage(PageLibrary);
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _shuttingDown = true;
        _gamepad?.Dispose();
        _discovery?.Dispose();
        _server?.Dispose();
        _client.Dispose();
        _updater.Dispose();
        _protonManager.Dispose();
    }

    private void RefreshLibrary()
    {
        if (_shuttingDown) return;
        _games = _storage.GetInstalledGames();
        if (_selectedGame is not null)
        {
            _selectedGame = _games.FirstOrDefault(g => string.Equals(g.GameId, _selectedGame.GameId, StringComparison.OrdinalIgnoreCase));
        }

        RenderLibraryCards();
        RenderDownloadsCards();
        if (_activePage == PageDetail && _selectedGame is not null)
        {
            RenderDetailHeader(_selectedGame);
            RenderDetailSubTab();
        }
        UpdateDevModeUi();
    }

    private void RenderLibraryCards()
    {
        LibraryCardsWrap.Children.Clear();
        string query = (LibrarySearchBox.Text ?? "").Trim();

        var filtered = _games
            .Where(g => string.IsNullOrEmpty(query)
                || g.GameTitle.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (g.Metadata?.DisplayTitle?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                || g.Platform.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList();

        bool hasLibraryGames = _games.Count > 0;
        LibrarySection.IsVisible = hasLibraryGames;
        LibraryDownloadsDivider.IsVisible = hasLibraryGames;
        DownloadsHeaderStack.Margin = hasLibraryGames ? new Thickness(0) : new Thickness(0, 0, 380, 0);

        LibraryCountText.Text = _games.Count == 1 ? "1 game" : $"{_games.Count} games";
        LibraryFilterEmptyText.IsVisible = hasLibraryGames && filtered.Count == 0;

        foreach (InstalledGameState game in filtered)
        {
            LibraryCardsWrap.Children.Add(BuildLibraryCard(game));
        }
    }

    private Button BuildLibraryCard(InstalledGameState game)
    {
        string displayTitle = !string.IsNullOrWhiteSpace(game.Metadata?.DisplayTitle)
            ? game.Metadata!.DisplayTitle!
            : game.GameTitle;

        var cardBtn = new Button
        {
            Classes = { "gameCardBtn" },
            Width = 176,
            Padding = new Thickness(0),
            Margin = new Thickness(8),
            CornerRadius = new CornerRadius(10),
            Background = Brush.Parse("#141722"),
            BorderBrush = Brush.Parse(game.PendingConflictCount > 0 ? "#F97316" : "#262B3B"),
            BorderThickness = new Thickness(1.5),
            ClipToBounds = true
        };

        var rootStack = new StackPanel();

        // 2:3 Cover Poster Container
        var posterBox = new Border
        {
            Width = 176,
            Height = 248,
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
                Width = 176,
                Height = 248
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
        cardBtn.Click += (_, _) => OpenGameDetail(game, DetailTabInfo);
        return cardBtn;
    }

    private void OpenGameDetail(InstalledGameState game, int initialTab)
    {
        _selectedGame = game;
        RenderDetailHeader(game);
        SwitchDetailSubTab(initialTab);
        SwitchPage(PageDetail);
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

        PlayPrimaryBtn.Content = OperatingSystem.IsLinux() ? "Play (Proton)" : "Play";

        UpdateDevModeUi();
    }

    private void SwitchDetailSubTab(int subTab)
    {
        _activeDetailTab = subTab;
        DetailInfoPanel.IsVisible = subTab == DetailTabInfo;
        DetailControlsPanel.IsVisible = subTab == DetailTabControls;
        DetailSavesPanel.IsVisible = subTab == DetailTabSaves;

        StyleTab(SubTabInfoBtn, subTab == DetailTabInfo);
        StyleTab(SubTabControlsBtn, subTab == DetailTabControls);
        StyleTab(SubTabSavesBtn, subTab == DetailTabSaves);

        RenderDetailSubTab();
    }

    private void RenderDetailSubTab()
    {
        if (_selectedGame is null) return;
        if (_activeDetailTab == DetailTabInfo)
        {
            RenderDetailInfo();
        }
        else if (_activeDetailTab == DetailTabControls)
        {
            RenderDetailControls();
        }
        else if (_activeDetailTab == DetailTabSaves)
        {
            RenderDetailSaves();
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

        GameControlsConfig cfg = _storage.LoadOrCreateControls(
            _selectedGame.GameId,
            _selectedGame.Platform,
            _selectedGame.GameTitle,
            _selectedGame.Manifest?.DefaultControls);

        foreach (ControlBindingEntry entry in cfg.Bindings)
        {
            var rowBorder = new Border
            {
                Background = Brush.Parse("#151822"),
                BorderBrush = Brush.Parse("#242838"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(14, 8)
            };

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,190,190") };

            var nameStack = new StackPanel
            {
                Spacing = 2,
                VerticalAlignment = VerticalAlignment.Center
            };
            nameStack.Children.Add(new TextBlock
            {
                Text = entry.DisplayName,
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                Foreground = Brush.Parse("#F8FAFC"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrWhiteSpace(entry.Description))
            {
                nameStack.Children.Add(new TextBlock
                {
                    Text = entry.Description,
                    FontSize = 11,
                    Foreground = Brush.Parse("#94A3B8"),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }
            Grid.SetColumn(nameStack, 0);
            grid.Children.Add(nameStack);

            var kbmList = PortControlsTranslator.KbmOptions.ToList();
            if (!kbmList.Contains(entry.KbmBinding, StringComparer.OrdinalIgnoreCase))
                kbmList.Insert(0, entry.KbmBinding);

            var kbmBox = new ComboBox
            {
                ItemsSource = kbmList,
                SelectedItem = kbmList.FirstOrDefault(x => x.Equals(entry.KbmBinding, StringComparison.OrdinalIgnoreCase)) ?? "Unbound",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(10, 0, 0, 0)
            };
            kbmBox.SelectionChanged += (_, _) =>
            {
                if (kbmBox.SelectedItem is string val)
                {
                    entry.KbmBinding = val;
                    cfg.Customized = true;
                    _storage.SaveControls(cfg);
                    StatusFooterText.Text = $"Saved {entry.DisplayName} (KB/Mouse → {val}) into settings.json.";
                }
            };
            Grid.SetColumn(kbmBox, 1);
            grid.Children.Add(kbmBox);

            var ctrlList = PortControlsTranslator.ControllerOptions.ToList();
            if (!ctrlList.Contains(entry.ControllerBinding, StringComparer.OrdinalIgnoreCase))
                ctrlList.Insert(0, entry.ControllerBinding);

            var ctrlBox = new ComboBox
            {
                ItemsSource = ctrlList,
                SelectedItem = ctrlList.FirstOrDefault(x => x.Equals(entry.ControllerBinding, StringComparison.OrdinalIgnoreCase)) ?? "Unbound",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(10, 0, 0, 0)
            };
            ctrlBox.SelectionChanged += (_, _) =>
            {
                if (ctrlBox.SelectedItem is string val)
                {
                    entry.ControllerBinding = val;
                    cfg.Customized = true;
                    _storage.SaveControls(cfg);
                    StatusFooterText.Text = $"Saved {entry.DisplayName} (Controller → {val}) into settings.json.";
                }
            };
            Grid.SetColumn(ctrlBox, 2);
            grid.Children.Add(ctrlBox);

            rowBorder.Child = grid;
            ControlsRowsStack.Children.Add(rowBorder);
        }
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

    private Task LoadCatalogAsync(bool forceRefresh = false)
    {
        if (_headlessRender || _shuttingDown) return Task.CompletedTask;
        if (!forceRefresh && _activeCatalogTask is { IsCompleted: false } existing)
        {
            return existing;
        }
        Task t = LoadCatalogCoreAsync();
        _activeCatalogTask = t;
        return t;
    }

    private async Task LoadCatalogCoreAsync()
    {
        try
        {
            List<(string Host, int Port, string Label)> candidates = ResolveBuildCandidates();
            if (candidates.Count == 0)
            {
                if (!_catalogLoadedOnce) _catalog.Clear();
                _catalogStatusError = null;
                _catalogLoadedOnce = true;
                RenderDownloadsCards();
                return;
            }

            SetStatus("Syncing catalog from PC...");
            Exception? lastEx = null;
            List<CatalogGameItem>? fetched = null;
            (string Host, int Port, string Label) workingTarget = ("", 0, "");
            var attemptErrors = new List<string>();

            foreach (var cand in candidates)
            {
                try
                {
                    using var directCts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                    fetched = await _client.GetBuildCatalogAsync(cand.Host, cand.Port, directCts.Token);
                    workingTarget = cand;
                    lastEx = null;
                    break;
                }
                catch (OperationCanceledException ex)
                {
                    lastEx = ex;
                    attemptErrors.Add($"{cand.Host}:{cand.Port} (timed out)");
                }
                catch (Exception ex)
                {
                    lastEx = ex;
                    attemptErrors.Add($"{cand.Host}:{cand.Port} ({ShortCatalogError(ex)})");
                }
            }

            if (fetched is null)
            {
                if (_catalogViaReversePush && _catalog.Count > 0)
                {
                    return;
                }

                SetStatus("Waiting for PC to push catalog...");
                var waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _catalogPushWaiter = waiter;
                EnqueuePendingRequest("refresh_catalog");
                if (_discovery is not null)
                {
                    _ = _discovery.SendImmediateAnnounceAsync(requestReplies: true);
                }

                await Task.WhenAny(waiter.Task, Task.Delay(TimeSpan.FromSeconds(6)));
                if (_shuttingDown) return;
                if (_catalog.Count > 0 && _catalogStatusError is null)
                {
                    return;
                }

                string detail = attemptErrors.Count > 0
                    ? $"Tried {string.Join("; ", attemptErrors.Distinct(StringComparer.Ordinal))}"
                    : (lastEx?.Message ?? "Could not reach Golem Build on LAN.");
                throw new HttpRequestException(detail, lastEx);
            }

            _lastWorkingBuildTarget = workingTarget;
            _catalog = fetched;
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

            SetStatus($"Catalog ready ({_catalog.Count} available on {workingTarget.Label}).");
            UpdateLanStatusBadge();
            RenderLibraryCards();
            RenderDownloadsCards();

            _ = FetchMissingArtworkAsync(workingTarget, _catalog.ToList());
        }
        catch (Exception ex)
        {
            _lastWorkingBuildTarget = null;
            _catalogStatusError = ex.Message;
            _catalogLoadedOnce = true;
            string reason = ex.Message;
            if (reason.Contains("refused", StringComparison.OrdinalIgnoreCase)
                || reason.Contains("canceled", StringComparison.OrdinalIgnoreCase)
                || reason.Contains("timed out", StringComparison.OrdinalIgnoreCase))
            {
                reason = "cannot reach Golem on PC — ensure Golem is open on your PC";
            }
            SetStatus($"Catalog unavailable ({reason}). Library games remain ready.");
            RenderDownloadsCards();
        }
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

    private string EnqueuePendingRequest(string kind, string gameId = "")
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
        _catalog = env.Items ?? [];
        _catalogStatusError = null;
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

        var filtered = _catalog
            .Where(c => string.IsNullOrEmpty(query)
                || c.DisplayTitle.Contains(query, StringComparison.OrdinalIgnoreCase)
                || c.Platform.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (_catalog.Count == 0)
        {
            DownloadsEmptyState.IsVisible = true;
            DownloadsRetryBtn.IsVisible = !string.IsNullOrWhiteSpace(_catalogStatusError);
            if (!string.IsNullOrWhiteSpace(_catalogStatusError))
            {
                DownloadsEmptyTitleText.Text = "Could not load Golem Build catalog";
                DownloadsEmptyHintText.Text = $"{_catalogStatusError} [build {_currentBuild.BuildId}] — Your installed Library games still work normally.";
            }
            else if (ResolveBuildTarget() is null)
            {
                DownloadsEmptyTitleText.Text = "No Golem Build PC Connected";
                DownloadsEmptyHintText.Text = "Open Golem on your Windows PC, or configure it in Settings.";
            }
            else if (!_catalogLoadedOnce || _activeCatalogTask is { IsCompleted: false })
            {
                DownloadsEmptyTitleText.Text = "Searching for Golem Build...";
                DownloadsEmptyHintText.Text = "Looking for Golem on your local network...";
            }
            else
            {
                DownloadsEmptyTitleText.Text = "No finished PC ports found on Golem Build";
                DownloadsEmptyHintText.Text = "Build a PC port (or connect a native PC game) in Golem on your PC and it will appear here.";
            }
            return;
        }

        DownloadsRetryBtn.IsVisible = false;
        if (filtered.Count == 0)
        {
            DownloadsEmptyState.IsVisible = true;
            DownloadsEmptyTitleText.Text = "No matching downloads";
            DownloadsEmptyHintText.Text = "Try clearing your search filter.";
            return;
        }

        DownloadsEmptyState.IsVisible = false;

        var installedById = _games.ToDictionary(g => g.GameId, StringComparer.OrdinalIgnoreCase);

        foreach (CatalogGameItem item in filtered)
        {
            installedById.TryGetValue(item.GameId, out InstalledGameState? installedGame);
            bool installed = installedGame is not null;
            bool updateAvail = installedGame is not null && IsGameUpdateAvailable(game: installedGame, item);
            string? coverPath = _storage.GetArtworkPath(item.GameId, "cover");
            Bitmap? coverBmp = TryLoadBitmap(coverPath);

            var card = new Border
            {
                Width = 176,
                Background = Brush.Parse("#141722"),
                BorderBrush = Brush.Parse(installed ? "#16A34A" : "#262B3B"),
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(10),
                Margin = new Thickness(8),
                ClipToBounds = true
            };

            var stack = new StackPanel();

            var posterBox = new Border
            {
                Width = 176,
                Height = 248,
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
                    Width = 176,
                    Height = 248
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

            if (installed)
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

            var tags = new List<string> { PortVersionService.FormatDisplay(item.PortVersion) };
            if (item.HasRom) tags.Add(SyncPathHelper.FormatBytes(item.RomSizeBytes));
            body.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", tags),
                FontSize = 11,
                Foreground = Brush.Parse("#94A3B8"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var dlBtn = new Button
            {
                Classes = { updateAvail || !installed ? "primaryActionBtn" : "secondaryActionBtn" },
                Content = updateAvail
                    ? $"Update to {PortVersionService.FormatDisplay(item.PortVersion)}"
                    : (installed ? "Reinstall Build" : "Download"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(8, 6),
                FontSize = 12
            };
            dlBtn.Click += (_, _) => _ = DownloadCatalogItemAsync(item, showCompletionPopup: true);
            body.Children.Add(dlBtn);

            stack.Children.Add(body);
            card.Child = stack;
            DownloadsCardsWrap.Children.Add(card);
        }
    }

    private async Task<bool> DownloadCatalogItemAsync(
        CatalogGameItem item,
        bool showCompletionPopup = true,
        int stepIndex = 1,
        int totalSteps = 1)
    {
        if (_downloading) return false;
        (string Host, int Port)? target = ResolveBuildTarget();
        if (target is null)
        {
            SetStatus("No Golem Build PC connected.");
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

    private void SwitchPage(int page, bool pushHistory = true)
    {
        if (page == PageLibrary)
        {
            _pageHistory.Clear();
        }
        else if (pushHistory && _activePage != page)
        {
            _pageHistory.Push(_activePage);
        }

        _activePage = page;
        LibraryView.IsVisible = page == PageLibrary;
        SettingsView.IsVisible = page == PageSettings;
        DetailView.IsVisible = page == PageDetail;
        UniversalBackBtn.IsVisible = page != PageLibrary;
    }

    private static void StyleTab(Button btn, bool active)
    {
        btn.Background = Brush.Parse(active ? "#1E3A8A" : "#14161F");
        btn.BorderBrush = Brush.Parse(active ? "#3B82F6" : "#252836");
        btn.Foreground = Brush.Parse(active ? "#FFFFFF" : "#94A3B8");
    }

    private void NavigateBack()
    {
        int target = _pageHistory.Count > 0 ? _pageHistory.Pop() : PageLibrary;
        if (target == PageLibrary)
        {
            RefreshLibrary();
        }
        SwitchPage(target, pushHistory: false);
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
        SwitchPage(PageSettings);
        if (_availableProtonReleases.Count == 0 && !_headlessRender)
        {
            OnRefreshProtonListClicked(sender, e);
        }
    }

    private void OnBackToLibraryClicked(object? sender, RoutedEventArgs e)
        => NavigateBack();

    private void OnSubTabInfoClicked(object? sender, RoutedEventArgs e) => SwitchDetailSubTab(DetailTabInfo);
    private void OnSubTabControlsClicked(object? sender, RoutedEventArgs e) => SwitchDetailSubTab(DetailTabControls);
    private void OnSubTabSavesClicked(object? sender, RoutedEventArgs e) => SwitchDetailSubTab(DetailTabSaves);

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
        StoragePathsText.Text = $"Sacred Storage Root: {_storage.RootDir} ({SyncPathHelper.FormatBytes(_storage.GetFreeSpaceBytes())} free) · ROMs/<game>/ · Saves/<game>/";
        UpdateVersionText.Text = $"Installed Version: v{_currentBuild.Version} · build {_currentBuild.BuildId}";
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
        string transport = _catalogViaReversePush
            ? "Reverse Push (PC -> Handheld)"
            : (_catalog.Count > 0 ? "Direct LAN" : "Waiting for PC");
        ConnectionDetailText.Text = ok
            ? $"Handheld IP: {localIp}:{port} · Catalog Transport: {transport} · Build: {_currentBuild.BuildId}"
            : $"Listener failed on port {_storage.Settings.HttpPort}: {_server?.LastError ?? "unknown error"} · Tap Reconnect / Retry LAN";
    }

    private void UpdatePeersUi()
    {
        List<PeerAnnouncement> buildPeers = _discovery?.GetPeers()
            .Where(p => string.Equals(p.Role, "build", StringComparison.OrdinalIgnoreCase))
            .ToList() ?? [];

        if (buildPeers.Count > 0)
        {
            PeerAnnouncement p = buildPeers[0];
            string alias = string.IsNullOrWhiteSpace(p.Alias) ? "Build PC" : p.Alias.Trim();
            PcPeerBadge.Background = Brush.Parse("#132A1F");
            PcPeerBadge.BorderBrush = Brush.Parse("#16A34A");
            PcPeerBadgeText.Foreground = Brush.Parse("#86EFAC");
            PcPeerBadgeText.Text = $"PC: {alias}";
            DiscoveredPcsText.Text = "Discovered PCs: " + string.Join(", ", buildPeers.Select(b => string.IsNullOrWhiteSpace(b.Alias) ? "Build PC" : b.Alias.Trim()));
        }
        else if (!string.IsNullOrWhiteSpace(_storage.Settings.ManualBuildHost))
        {
            string manualHost = _storage.Settings.ManualBuildHost.Trim();
            if (!string.Equals(_probedManualHost, manualHost, StringComparison.OrdinalIgnoreCase))
            {
                _probedManualHost = manualHost;
                _manualPeerAlias = null;
                _ = ProbeManualPeerAliasAsync(manualHost, _storage.Settings.ManualBuildPort);
            }

            PcPeerBadge.Background = Brush.Parse("#1E293B");
            PcPeerBadge.BorderBrush = Brush.Parse("#3B82F6");
            PcPeerBadgeText.Foreground = Brush.Parse("#93C5FD");
            PcPeerBadgeText.Text = $"PC: {_manualPeerAlias ?? "Connected"}";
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
    }

    private async Task ProbeManualPeerAliasAsync(string host, int port)
    {
        try
        {
            PeerAnnouncement? info = await _client.ProbePeerAsync(host, port);
            if (info is not null && !string.IsNullOrWhiteSpace(info.Alias))
            {
                _manualPeerAlias = info.Alias.Trim();
                Dispatcher.UIThread.Post(UpdatePeersUi);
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
                .Where(p => string.Equals(p.Role, "build", StringComparison.OrdinalIgnoreCase)))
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

        if (!string.IsNullOrWhiteSpace(_storage.Settings.ManualBuildHost))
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

    private (string Host, int Port)? ResolveBuildTarget()
    {
        List<(string Host, int Port, string Label)> cands = ResolveBuildCandidates();
        return cands.Count > 0 ? (cands[0].Host, cands[0].Port) : null;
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

    private async void OnCheckUpdatesClicked(object? sender, RoutedEventArgs e)
        => await RunUpdateCheckAsync(isStartupAuto: false);

    private async void OnInstallUpdateClicked(object? sender, RoutedEventArgs e)
    {
        if (!HasAnyPendingUpdates())
        {
            await RunUpdateCheckAsync(isStartupAuto: false);
            if (!HasAnyPendingUpdates()) return;
        }
        await ExecuteAllPendingUpdatesAsync();
    }

    private async void OnPromptInstallClicked(object? sender, RoutedEventArgs e)
    {
        UpdatePromptOverlay.IsVisible = false;
        if (_pendingProtonPromptOption is not null)
        {
            ProtonReleaseOption opt = _pendingProtonPromptOption;
            var launchAfter = _pendingLaunchAfterProtonPrompt;
            _pendingProtonPromptOption = null;
            _pendingLaunchAfterProtonPrompt = null;
            await InstallProtonReleaseAsync(opt, launchAfter);
            return;
        }
        await ExecuteAllPendingUpdatesAsync();
    }

    private void OnPromptCancelClicked(object? sender, RoutedEventArgs e)
    {
        UpdatePromptOverlay.IsVisible = false;
        if (_pendingProtonPromptOption is not null)
        {
            _pendingProtonPromptOption = null;
            _pendingLaunchAfterProtonPrompt = null;
            StatusFooterText.Text = "Proton download cancelled. Download proton-latest in Settings or try again.";
            return;
        }
        StatusFooterText.Text = "Updates postponed. Click Install Updates anytime in Settings.";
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
        UpdateStatusText.Text = $"Updated to v{_currentBuild.Version} (build {_currentBuild.BuildId}).";

        ShowUpdateCompletePopup(
            items.Count > 1 ? "Updates Complete" : "Update Complete",
            string.Join("\n", items.Select(x => $"• {x}")));
    }

    private async Task RunStartupAutoUpdateAsync()
    {
        await Task.Delay(800).ConfigureAwait(false);
        if (_shuttingDown || _headlessRender || !_storage.Settings.AutoUpdateOnLaunch) return;
        await Dispatcher.UIThread.InvokeAsync(() => RunUpdateCheckAsync(isStartupAuto: true));
    }

    private bool HasAnyPendingUpdates()
        => _pendingUpdate is not null || _pendingGameUpdates.Count > 0 || _pendingSaveSyncs.Count > 0;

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

    private async Task RunUpdateCheckAsync(bool isStartupAuto)
    {
        if (_checkingUpdates || _installingUpdate || _shuttingDown || _headlessRender) return;
        _checkingUpdates = true;
        CheckUpdatesBtn.IsEnabled = false;
        CheckUpdatesBtn.Content = "Checking...";
        UpdateStatusText.Text = "Checking for Golem Play, PC port, and save updates...";
        SetStatus("Checking for updates...");

        try
        {
            (string Host, int Port)? buildTarget = ResolveBuildTarget();
            Task<UpdateCheckResult> appTask = _updater.CheckForUpdateAsync(_storage.Settings, buildTarget, _currentBuild);
            Task? catalogTask = buildTarget is not null ? LoadCatalogAsync(forceRefresh: true) : null;

            if (catalogTask is not null)
            {
                await Task.WhenAll(appTask, catalogTask).ConfigureAwait(true);
            }
            else
            {
                await appTask.ConfigureAwait(true);
            }

            UpdateCheckResult appRes;
            try
            {
                appRes = appTask.Result;
            }
            catch (Exception ex)
            {
                appRes = new UpdateCheckResult { UpdateAvailable = false, Message = $"App update check skipped ({ex.Message})." };
            }
            if (_shuttingDown) return;

            var gameUpdates = new List<(InstalledGameState Game, CatalogGameItem Catalog)>();
            var saveSyncs = new List<(InstalledGameState Game, CatalogGameItem Catalog, SaveSyncDirection Direction)>();

            if (buildTarget is not null && catalogTask is not null)
            {
                try
                {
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
                }
                catch
                {
                }
            }

            UpdateStateRecord state = _storage.LoadUpdateState();
            state.LastCheckUtc = DateTime.UtcNow.ToString("O");
            _storage.SaveUpdateState(state);

            bool appUpdateEligible = appRes.UpdateAvailable && appRes.Manifest is not null;

            _pendingUpdate = appUpdateEligible ? appRes : null;
            _pendingGameUpdates = gameUpdates;
            _pendingSaveSyncs = saveSyncs;

            bool anyUpdates = HasAnyPendingUpdates();
            InstallUpdateBtn.IsVisible = anyUpdates;

            if (!anyUpdates)
            {
                UpdateStatusText.Text = appRes.Message;
                SetStatus($"You're up to date (v{_currentBuild.Version}).");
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
            if (_pendingUpdate?.Manifest is not null)
            {
                summaryLines.Add($"• Golem Play ({_pendingUpdate.Source}): v{_currentBuild.Version} → v{_pendingUpdate.Manifest.Version} (build {_pendingUpdate.Manifest.BuildId})");
            }

            UpdateStatusText.Text = $"{summaryLines.Count} update(s) available.";
            SetStatus($"{summaryLines.Count} update(s) available.");

            // Always ask the user before downloading/installing (never silent auto-update)
            ShowUpdatePromptModal(summaryLines);
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = $"Update check error: {ex.Message}";
            SetStatus($"Update check failed: {ex.Message}");
        }
        finally
        {
            _checkingUpdates = false;
            CheckUpdatesBtn.Content = "Check for Updates";
            CheckUpdatesBtn.IsEnabled = true;
        }
    }

    private void ShowUpdatePromptModal(List<string> summaryLines)
    {
        _pendingProtonPromptOption = null;
        _pendingLaunchAfterProtonPrompt = null;
        UpdatePromptBadgeText.Text = "UPDATE AVAILABLE";
        UpdatePromptTitleText.Text = "Update Available";
        UpdatePromptSubtitleText.Text = "An update is available, would you like to download/install?";
        UpdatePromptInstallBtn.Content = "Download & Install";
        UpdatePromptListText.Text = string.Join("\n", summaryLines);
        UpdatePromptOverlay.IsVisible = true;
        UpdatePromptInstallBtn.Focus();

        UpdateBanner.Background = Brush.Parse("#172554");
        UpdateBanner.BorderBrush = Brush.Parse("#3B82F6");
        UpdateBannerPill.Background = Brush.Parse("#1D4ED8");
        UpdateBannerBadgeText.Text = "UPDATE AVAILABLE";
        UpdateBannerText.Text = "An update is available, would you like to download/install?";
        UpdateBannerProgress.IsVisible = false;
        BannerInstallUpdateBtn.IsVisible = true;
        UpdateBanner.IsVisible = true;
    }

    private async Task ExecuteAllPendingUpdatesAsync(bool allowAppSelfUpdate = true)
    {
        if (_installingUpdate || _shuttingDown) return;
        _installingUpdate = true;
        CheckUpdatesBtn.IsEnabled = false;
        InstallUpdateBtn.IsEnabled = false;
        BannerInstallUpdateBtn.IsVisible = false;
        UpdatePromptOverlay.IsVisible = false;

        var gamesToUpdate = _pendingGameUpdates.ToList();
        var savesToSync = _pendingSaveSyncs.ToList();
        UpdateCheckResult? appUpdate = allowAppSelfUpdate ? _pendingUpdate : null;

        int totalSteps = gamesToUpdate.Count + savesToSync.Count + (appUpdate is not null ? 1 : 0);
        if (totalSteps == 0)
        {
            _installingUpdate = false;
            CheckUpdatesBtn.IsEnabled = true;
            InstallUpdateBtn.IsEnabled = true;
            return;
        }

        int stepIdx = 0;
        var completed = new List<string>();
        var failed = new List<string>();

        ShowProgressOverlay(
            totalSteps == 1 ? "Updating..." : $"Installing Updates (0 of {totalSteps})",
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

            if (appUpdate is not null && appUpdate.Manifest is not null)
            {
                stepIdx++;
                int capturedStep = stepIdx;
                UpdateProgressTitleText.Text = totalSteps > 1
                    ? $"Updating Golem Play ({capturedStep} of {totalSteps})"
                    : "Updating Golem Play";
                UpdateProgressOverlayState($"Downloading v{appUpdate.Manifest.Version} ({appUpdate.Source})...", ((capturedStep - 1) * 100.0) / totalSteps);

                if (completed.Count > 0)
                {
                    UpdateStateRecord st = _storage.LoadUpdateState();
                    st.PendingCompleteItems = completed.ToList();
                    _storage.SaveUpdateState(st);
                }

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
                        UpdateStatusText.Text = msg;
                        SetStatus(msg);
                    }),
                    (phaseMsg, phasePct) => Dispatcher.UIThread.Post(() =>
                    {
                        double overall = (((capturedStep - 1) + (phasePct / 100.0)) * 100.0) / totalSteps;
                        UpdateProgressOverlayState(phaseMsg, overall);
                        UpdateBannerProgress.IsVisible = true;
                        UpdateBannerProgress.Value = overall;
                        TransferProgressBar.IsVisible = true;
                        TransferProgressBar.Value = overall;
                        SetStatus(phaseMsg);
                    }));

                if (installRes.ShouldExitForSwap)
                {
                    Program.PendingLinuxExecPath = installRes.LinuxExecPath;
                    Program.PendingLinuxExecArgs = installRes.LinuxExecArgs;
                    _pendingUpdate = null;
                    Close();
                    return;
                }
            }

            _pendingGameUpdates.Clear();
            _pendingSaveSyncs.Clear();
            _pendingUpdate = null;
            InstallUpdateBtn.IsVisible = false;
            UpdateBanner.IsVisible = false;
            UpdateProgressOverlayState("Finished!", 100);
            HideProgressOverlay();

            var lines = new List<string>();
            lines.AddRange(completed.Select(x => $"• {x}"));
            lines.AddRange(failed.Select(x => $"• {x}"));
            if (lines.Count == 0)
            {
                lines.Add("• All checked items are already up to date.");
            }

            string title = lines.Count > 1 ? "Updates Complete" : "Update Complete";
            ShowUpdateCompletePopup(title, string.Join("\n", lines));
            UpdateStatusText.Text = $"{completed.Count} update(s) completed.";
            SetStatus($"{completed.Count} update(s) completed.");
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
            UpdateBannerText.Text = $"Update failed: {ex.Message}";
            UpdateStatusText.Text = $"Update failed: {ex.Message}";
            SetStatus($"Update failed: {ex.Message}");
        }
        finally
        {
            TransferProgressBar.IsVisible = false;
            _installingUpdate = false;
            CheckUpdatesBtn.IsEnabled = true;
            InstallUpdateBtn.IsEnabled = true;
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
                SetStatus($"Connected to {_manualPeerAlias}.");
                _storage.Settings.ManualBuildHost = host;
                _storage.Settings.ManualBuildPort = port;
                _storage.SaveSettings(_storage.Settings);
                UpdatePeersUi();
                _ = SyncMissingArtAndMetaFromBuildAsync();
                _ = LoadCatalogAsync(forceRefresh: true);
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
        if (UpdateCompleteOverlay.IsVisible)
        {
            if (action is GamepadNavAction.Confirm or GamepadNavAction.Back)
            {
                OnUpdateCompleteOkClicked(this, new RoutedEventArgs());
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
                    SwitchDetailSubTab((_activeDetailTab + 2) % 3);
                }
                else
                {
                    int targetPage = _activePage == PageLibrary ? PageSettings : PageLibrary;
                    SwitchPage(targetPage);
                    if (targetPage == PageLibrary && _catalog.Count == 0) _ = LoadCatalogAsync();
                }
                return;
            case GamepadNavAction.NextTab:
                if (_activePage == PageDetail)
                {
                    SwitchDetailSubTab((_activeDetailTab + 1) % 3);
                }
                else
                {
                    int targetPage = _activePage == PageLibrary ? PageSettings : PageLibrary;
                    SwitchPage(targetPage);
                    if (targetPage == PageLibrary && _catalog.Count == 0) _ = LoadCatalogAsync();
                }
                return;
            case GamepadNavAction.Back:
                if (_activePage != PageLibrary)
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
