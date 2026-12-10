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
    private const int PageDownloads = 0;
    private const int PageLibrary = 1;
    private const int PageSettings = 2;
    private const int PageDetail = 3;

    private const int DetailTabInfo = 0;
    private const int DetailTabControls = 1;
    private const int DetailTabSaves = 2;

    private readonly HandheldStorageManager _storage;
    private readonly GolemSyncClient _client;
    private readonly GolemPlayUpdaterService _updater;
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
    private int _activePage = PageLibrary; // Library opens first thing on load
    private int _activeDetailTab = DetailTabInfo;
    private bool _loadingUi;
    private bool _launching;
    private bool _downloading;
    private bool _syncingCatalog;
    private bool _checkingUpdates;
    private bool _installingUpdate;
    private bool _retriedUpdateOnLanPeer;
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

            _server.ActivityLog += msg => Dispatcher.UIThread.Post(() => StatusFooterText.Text = msg);
            _server.LibraryChanged += () => Dispatcher.UIThread.Post(() =>
            {
                RefreshLibrary();
                _ = SyncMissingArtAndMetaFromBuildAsync();
            });
            _server.SaveSynced += resp => Dispatcher.UIThread.Post(() =>
            {
                StatusFooterText.Text = resp.Message;
                RefreshLibrary();
                if (_activePage == PageDetail && _activeDetailTab == DetailTabSaves)
                {
                    RenderDetailSaves();
                }
            });

            _discovery.PeersChanged += () => Dispatcher.UIThread.Post(() =>
            {
                UpdatePeersUi();
                _ = SyncMissingArtAndMetaFromBuildAsync();
                if (_activePage == PageDownloads)
                {
                    _ = LoadCatalogAsync();
                }
                if (!_retriedUpdateOnLanPeer && _pendingUpdate is null && !Program.SkipAutoUpdateArg && !Program.PostUpdateArg)
                {
                    _retriedUpdateOnLanPeer = true;
                    _ = RunUpdateCheckAsync(isStartupAuto: _storage.Settings.AutoUpdateOnLaunch);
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
        HttpPort = _storage.Settings.HttpPort,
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
            HeaderHostInfoText.Text = "Headless Render Preview";
            return;
        }

        if (_server is not null)
        {
            await _server.StartAsync();
        }
        _discovery?.Start();

        string localIp = LanDiscoveryService.GetPrimaryLocalIp();
        HeaderHostInfoText.Text = _server?.IsRunning == true
            ? $"LAN Ready · {localIp}:{_storage.Settings.HttpPort}"
            : $"HTTP Error: {_server?.LastError}";

        UpdatePeersUi();
        _ = SyncMissingArtAndMetaFromBuildAsync();

        if (Program.PostUpdateArg)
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
        RefreshLibrary();
        string v = (viewArg ?? "").Trim().ToLowerInvariant();
        if (v == "downloads")
        {
            SwitchPage(PageDownloads);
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

        LibraryCountText.Text = _games.Count == 1 ? "1 game" : $"{_games.Count} games";
        EmptyLibraryState.IsVisible = _games.Count == 0;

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

        if (game.PendingConflictCount > 0)
        {
            posterPanel.Children.Add(new Border
            {
                Background = Brush.Parse("#9A3412"),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 2),
                Margin = new Thickness(8),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock
                {
                    Text = "SAVE CONFLICT",
                    FontSize = 9.5,
                    FontWeight = FontWeight.Bold,
                    Foreground = Brush.Parse("#FED7AA")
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

        string targetTag = game.HasLinuxBinary ? "Native" : "Proton";
        string romTag = string.IsNullOrWhiteSpace(game.RomFileName)
            ? targetTag
            : (game.HasRom ? $"{targetTag} · Ready" : "Missing ROM");
        footer.Children.Add(new TextBlock
        {
            Text = $"{game.ActiveVersion} · {romTag}",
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

        DetailTitleText.Text = displayTitle;
        DetailPlatformText.Text = string.IsNullOrWhiteSpace(game.Platform) ? "PORT" : game.Platform.ToUpperInvariant();
        DetailVersionBadgeText.Text = game.ActiveVersion;

        Bitmap? coverBmp = TryLoadBitmap(game.CoverImagePath);
        DetailCoverImage.Source = coverBmp;
        DetailCoverImage.IsVisible = coverBmp is not null;
        DetailCoverFallbackText.IsVisible = coverBmp is null;
        DetailCoverFallbackText.Text = displayTitle;

        Bitmap? heroBmp = TryLoadBitmap(game.HeroImagePath) ?? coverBmp;
        DetailHeroBgImage.Source = heroBmp;
        DetailHeroBgImage.IsVisible = heroBmp is not null;

        if (string.IsNullOrWhiteSpace(game.RomFileName))
        {
            DetailRomBadge.Background = Brush.Parse("#132A1F");
            DetailRomBadge.BorderBrush = Brush.Parse("#16A34A");
            DetailRomBadgeText.Foreground = Brush.Parse("#86EFAC");
            DetailRomBadgeText.Text = "Native PC";
        }
        else if (game.HasRom)
        {
            DetailRomBadge.Background = Brush.Parse("#132A1F");
            DetailRomBadge.BorderBrush = Brush.Parse("#16A34A");
            DetailRomBadgeText.Foreground = Brush.Parse("#86EFAC");
            DetailRomBadgeText.Text = $"ROM: {game.RomFileName}";
        }
        else
        {
            DetailRomBadge.Background = Brush.Parse("#3B1219");
            DetailRomBadge.BorderBrush = Brush.Parse("#EF4444");
            DetailRomBadgeText.Foreground = Brush.Parse("#FCA5A5");
            DetailRomBadgeText.Text = $"Missing ROM: {game.RomFileName}";
        }

        var targets = new List<string>();
        if (game.HasLinuxBinary) targets.Add("linux-x64 (Primary)");
        if (game.HasWindowsBinary) targets.Add("win-x64 (Proton fallback)");
        DetailTargetSummaryText.Text = $"Targets: {string.Join(" · ", targets)}";

        bool showProtonFallback = OperatingSystem.IsLinux() && game.HasWindowsBinary && game.HasLinuxBinary;
        PlayProtonBtn.IsVisible = showProtonFallback;
        PlayPrimaryBtn.Content = OperatingSystem.IsLinux() && !game.HasLinuxBinary && game.HasWindowsBinary
            ? "Play (Proton)"
            : "Play";

        _loadingUi = true;
        VersionSelectorBox.ItemsSource = game.InstalledVersions;
        VersionSelectorBox.SelectedItem = game.ActiveVersion;
        _loadingUi = false;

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

        GameControlsConfig cfg = _storage.LoadOrCreateControls(_selectedGame.GameId, _selectedGame.Platform);

        foreach (ControlBindingEntry entry in cfg.Bindings.OrderBy(b => b.DisplayName, StringComparer.OrdinalIgnoreCase))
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

            var nameTb = new TextBlock
            {
                Text = entry.DisplayName,
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                Foreground = Brush.Parse("#F8FAFC"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(nameTb, 0);
            grid.Children.Add(nameTb);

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

    private async Task LoadCatalogAsync()
    {
        if (_headlessRender || _shuttingDown) return;
        (string Host, int Port)? target = ResolveBuildTarget();
        if (target is null)
        {
            DownloadsEmptyState.IsVisible = true;
            DownloadsEmptyTitleText.Text = "No Golem Build PC Connected";
            DownloadsEmptyHintText.Text = "Open Golem on your Windows PC, or enter its IP address in Settings → Manual PC IP.";
            DownloadsCardsWrap.Children.Clear();
            return;
        }

        try
        {
            DownloadsSubtitleText.Text = $"Fetching available finished PC ports & native PC games from {target.Value.Host}:{target.Value.Port}...";
            _catalog = await _client.GetBuildCatalogAsync(target.Value.Host, target.Value.Port);

            // Fetch & cache cover/hero artwork for catalog entries
            foreach (CatalogGameItem item in _catalog)
            {
                if (item.Metadata is not null)
                {
                    _storage.SaveGameMetadata(item.GameId, item.Metadata);
                }
                if (item.HasCoverArt && _storage.GetArtworkPath(item.GameId, "cover") is null)
                {
                    var art = await _client.DownloadArtworkAsync(target.Value.Host, target.Value.Port, item.GameId, "cover");
                    if (art is not null) _storage.SaveArtwork(item.GameId, "cover", art.Value.Ext, art.Value.Bytes);
                }
                if (item.HasHeroArt && _storage.GetArtworkPath(item.GameId, "hero") is null)
                {
                    var hero = await _client.DownloadArtworkAsync(target.Value.Host, target.Value.Port, item.GameId, "hero");
                    if (hero is not null) _storage.SaveArtwork(item.GameId, "hero", hero.Value.Ext, hero.Value.Bytes);
                }
            }

            DownloadsSubtitleText.Text = $"{_catalog.Count} finished PC port(s) & native PC title(s) available from {target.Value.Host}:{target.Value.Port}.";
            RenderDownloadsCards();
        }
        catch (Exception ex)
        {
            DownloadsEmptyState.IsVisible = true;
            DownloadsEmptyTitleText.Text = "Could not load Golem Build catalog";
            DownloadsEmptyHintText.Text = ex.Message;
        }
    }

    private void RenderDownloadsCards()
    {
        DownloadsCardsWrap.Children.Clear();
        string query = (DownloadsSearchBox.Text ?? "").Trim();

        var filtered = _catalog
            .Where(c => string.IsNullOrEmpty(query)
                || c.DisplayTitle.Contains(query, StringComparison.OrdinalIgnoreCase)
                || c.Platform.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList();

        DownloadsEmptyState.IsVisible = filtered.Count == 0;
        if (filtered.Count == 0)
        {
            DownloadsEmptyTitleText.Text = _catalog.Count == 0
                ? "No finished PC ports found on Golem Build"
                : "No matching downloads";
            DownloadsEmptyHintText.Text = _catalog.Count == 0
                ? "Build a PC port (or connect a native PC game) in Golem on your PC and it will appear here."
                : "Try clearing your search filter.";
            return;
        }

        var installedIds = _games.Select(g => g.GameId).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (CatalogGameItem item in filtered)
        {
            bool installed = installedIds.Contains(item.GameId);
            string? coverPath = _storage.GetArtworkPath(item.GameId, "cover");
            Bitmap? coverBmp = TryLoadBitmap(coverPath);

            var card = new Border
            {
                Width = 190,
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
                Width = 190,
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
                    Width = 190,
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

            var tags = new List<string>();
            if (item.HasLinuxBinary) tags.Add("Linux");
            if (item.HasWindowsBinary) tags.Add(item.IsNativePc ? "Native PC" : "Win/Proton");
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
                Classes = { installed ? "secondaryActionBtn" : "primaryActionBtn" },
                Content = installed ? "Update Build" : "Download",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(10, 6),
                FontSize = 12
            };
            dlBtn.Click += (_, _) => _ = DownloadCatalogItemAsync(item);
            body.Children.Add(dlBtn);

            stack.Children.Add(body);
            card.Child = stack;
            DownloadsCardsWrap.Children.Add(card);
        }
    }

    private async Task DownloadCatalogItemAsync(CatalogGameItem item)
    {
        if (_downloading) return;
        (string Host, int Port)? target = ResolveBuildTarget();
        if (target is null)
        {
            StatusFooterText.Text = "No Golem Build PC connected.";
            return;
        }

        _downloading = true;
        TransferProgressBar.IsVisible = true;
        TransferProgressBar.Value = 0;
        string tmpZip = Path.Combine(_storage.ReleasesDir, $".dl_{Guid.NewGuid():N}.zip");
        try
        {
            var progress = new Progress<TransferProgress>(p =>
            {
                TransferProgressBar.Value = p.Percentage;
                StatusFooterText.Text = $"{p.Operation}: {p.FileName} ({p.Percentage:0.0}%)";
            });

            if (item.Metadata is not null)
            {
                _storage.SaveGameMetadata(item.GameId, item.Metadata);
            }

            if (item.HasRom && !string.IsNullOrWhiteSpace(item.RomFileName))
            {
                RomCheckResponse chk = _storage.CheckRom(new RomCheckRequest
                {
                    GameId = item.GameId,
                    Platform = item.Platform,
                    FileName = item.RomFileName
                });
                if (!chk.Exists)
                {
                    StatusFooterText.Text = $"Downloading ROM '{item.RomFileName}'...";
                    var (dlPath, fileName, plat, sha) = await _client.DownloadRomAsync(
                        target.Value.Host, target.Value.Port, item.GameId, _storage.SavesStagingDir, progress);
                    await using var romStream = File.OpenRead(dlPath);
                    await _storage.ReceiveRomStreamAsync(romStream, plat, fileName, sha, item.GameId);
                    try { File.Delete(dlPath); } catch { }
                }
            }

            StatusFooterText.Text = $"Downloading {item.DisplayTitle} RC build...";
            await _client.DownloadRcZipAsync(target.Value.Host, target.Value.Port, item.GameId, tmpZip, progress);
            await using (var rcStream = File.OpenRead(tmpZip))
            {
                await _storage.ReceiveReleaseZipAsync(rcStream);
            }

            StatusFooterText.Text = $"Installed {item.DisplayTitle}!";
            RefreshLibrary();
            RenderDownloadsCards();
        }
        catch (Exception ex)
        {
            StatusFooterText.Text = $"Download failed: {ex.Message}";
        }
        finally
        {
            TransferProgressBar.IsVisible = false;
            _downloading = false;
            try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
        }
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

    private void SwitchPage(int page)
    {
        _activePage = page;
        DownloadsView.IsVisible = page == PageDownloads;
        LibraryView.IsVisible = page == PageLibrary;
        SettingsView.IsVisible = page == PageSettings;
        DetailView.IsVisible = page == PageDetail;

        StyleTab(TabDownloadsBtn, page == PageDownloads);
        StyleTab(TabLibraryBtn, page is PageLibrary or PageDetail);
        StyleTab(TabSettingsBtn, page == PageSettings);
    }

    private static void StyleTab(Button btn, bool active)
    {
        btn.Background = Brush.Parse(active ? "#1E3A8A" : "#14161F");
        btn.BorderBrush = Brush.Parse(active ? "#3B82F6" : "#252836");
        btn.Foreground = Brush.Parse(active ? "#FFFFFF" : "#94A3B8");
    }

    private void OnTabDownloadsClicked(object? sender, RoutedEventArgs e)
    {
        SwitchPage(PageDownloads);
        _ = LoadCatalogAsync();
    }

    private void OnTabLibraryClicked(object? sender, RoutedEventArgs e)
    {
        RefreshLibrary();
        SwitchPage(PageLibrary);
    }

    private void OnTabSettingsClicked(object? sender, RoutedEventArgs e)
        => SwitchPage(PageSettings);

    private void OnBackToLibraryClicked(object? sender, RoutedEventArgs e)
    {
        RefreshLibrary();
        SwitchPage(PageLibrary);
    }

    private void OnSubTabInfoClicked(object? sender, RoutedEventArgs e) => SwitchDetailSubTab(DetailTabInfo);
    private void OnSubTabControlsClicked(object? sender, RoutedEventArgs e) => SwitchDetailSubTab(DetailTabControls);
    private void OnSubTabSavesClicked(object? sender, RoutedEventArgs e) => SwitchDetailSubTab(DetailTabSaves);

    private void OnRefreshClicked(object? sender, RoutedEventArgs e)
    {
        RefreshLibrary();
        _ = SyncMissingArtAndMetaFromBuildAsync();
    }

    private void OnReloadCatalogClicked(object? sender, RoutedEventArgs e)
        => _ = LoadCatalogAsync();

    private void OnLibraryFilterChanged(object? sender, TextChangedEventArgs e)
        => RenderLibraryCards();

    private void OnDownloadsFilterChanged(object? sender, TextChangedEventArgs e)
        => RenderDownloadsCards();

    private void OnResetControlsClicked(object? sender, RoutedEventArgs e)
    {
        if (_selectedGame is null) return;
        GameControlsConfig fresh = PortControlsTranslator.BuildDefaultConfig(_selectedGame.GameId, _selectedGame.Platform);
        _storage.SaveControls(fresh);
        RenderDetailControls();
        StatusFooterText.Text = $"Reset controls for {_selectedGame.GameTitle} to defaults.";
    }

    private void OnVersionSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingUi || _selectedGame is null) return;
        if (VersionSelectorBox.SelectedItem is string ver && !string.IsNullOrWhiteSpace(ver))
        {
            _storage.SetActiveVersion(_selectedGame.GameId, ver);
            RefreshLibrary();
        }
    }

    private async void OnPlayPrimaryClicked(object? sender, RoutedEventArgs e)
        => await LaunchSelectedAsync(forceProton: false);

    private async void OnPlayProtonClicked(object? sender, RoutedEventArgs e)
        => await LaunchSelectedAsync(forceProton: true);

    private async Task LaunchSelectedAsync(bool forceProton)
    {
        if (_launching || _selectedGame is null || _launcher is null) return;
        _launching = true;
        PlayPrimaryBtn.IsEnabled = false;
        PlayProtonBtn.IsEnabled = false;
        try
        {
            LaunchResult res = await _launcher.LaunchGameAsync(
                _selectedGame,
                forceProton,
                _storage.Settings.DeveloperMode,
                msg => Dispatcher.UIThread.Post(() => StatusFooterText.Text = msg));

            StatusFooterText.Text = res.Message;
            RefreshLibrary();
        }
        finally
        {
            _launching = false;
            PlayPrimaryBtn.IsEnabled = true;
            PlayProtonBtn.IsEnabled = true;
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

        string tmpZip = Path.Combine(_storage.SavesStagingDir, $".push_{Guid.NewGuid():N}.zip");
        try
        {
            StatusFooterText.Text = $"Packing & pushing saves for {_selectedGame.GameTitle}...";
            await SaveStagingManager.CreateSaveZipAsync(
                _storage.GetGameMemcardDir(_selectedGame.GameId),
                _selectedGame.GameId,
                _selectedGame.GameTitle,
                _selectedGame.Platform,
                _storage.Settings.DeviceAlias,
                tmpZip);

            SaveSyncResponse? resp = await _client.PushSavesAsync(target.Value.Host, target.Value.Port, _selectedGame.GameId, tmpZip);
            StatusFooterText.Text = resp is null ? "Saves pushed." : $"PC Save Sync: {resp.Status} — {resp.Message}";
        }
        catch (Exception ex)
        {
            StatusFooterText.Text = $"Push saves failed: {ex.Message}";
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

        string tmpZip = Path.Combine(_storage.SavesStagingDir, $".pull_{Guid.NewGuid():N}.zip");
        try
        {
            StatusFooterText.Text = $"Pulling saves for {_selectedGame.GameTitle} from Golem Build...";
            await _client.PullSavesAsync(target.Value.Host, target.Value.Port, _selectedGame.GameId, tmpZip);

            SaveSyncResponse resp = await SaveStagingManager.StageAndEvaluateIncomingSaveZipAsync(
                tmpZip,
                _storage.GetGameMemcardDir(_selectedGame.GameId),
                _storage.GetGameStagingDir(_selectedGame.GameId),
                _storage.GetGameBackupDir(_selectedGame.GameId),
                _selectedGame.GameId,
                _selectedGame.GameTitle,
                _selectedGame.Platform);

            if (resp.Status == SaveSyncStatus.AutoPromoted)
            {
                _storage.MarkAllCurrentSavesOrigin(_selectedGame.GameId, "Golem");
            }
            StatusFooterText.Text = $"Save Pull: {resp.Status} — {resp.Message}";
            RefreshLibrary();
        }
        catch (Exception ex)
        {
            StatusFooterText.Text = $"Pull saves failed: {ex.Message}";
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

        string? detectedProton = GameLauncherService.DiscoverProtonScript(_storage.Settings.CustomProtonPath);
        ProtonDetectedText.Text = detectedProton is not null
            ? $"Detected Proton: {detectedProton}"
            : OperatingSystem.IsLinux()
                ? "Proton not found automatically (add Custom Proton path if needed)."
                : "Running on Windows (native win-x64 mode).";
        StoragePathsText.Text = $"Sacred Storage Root: {_storage.RootDir} ({SyncPathHelper.FormatBytes(_storage.GetFreeSpaceBytes())} free) · ROMs/<game>/ · Saves/<game>/";

        var (_, tokenLabel) = GolemPlayUpdaterService.GetGitHubTokenInfo();
        UpdateVersionText.Text = $"Installed Version: v{_currentBuild.Version} · build {_currentBuild.BuildId}";
        UpdateTokenStatusText.Text = $"GitHub Token: {tokenLabel} · Source: {_storage.Settings.UpdateGitHubRepo} ({_storage.Settings.UpdateReleaseTag})";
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

    private void UpdatePeersUi()
    {
        List<PeerAnnouncement> buildPeers = _discovery?.GetPeers()
            .Where(p => string.Equals(p.Role, "build", StringComparison.OrdinalIgnoreCase))
            .ToList() ?? [];

        if (buildPeers.Count > 0)
        {
            PeerAnnouncement p = buildPeers[0];
            PcPeerBadge.Background = Brush.Parse("#132A1F");
            PcPeerBadge.BorderBrush = Brush.Parse("#16A34A");
            PcPeerBadgeText.Foreground = Brush.Parse("#86EFAC");
            PcPeerBadgeText.Text = $"PC: {p.Alias} ({p.HostIp}:{p.HttpPort})";
            DiscoveredPcsText.Text = "Discovered PCs: " + string.Join(", ", buildPeers.Select(b => $"{b.Alias} ({b.HostIp}:{b.HttpPort})"));
        }
        else if (!string.IsNullOrWhiteSpace(_storage.Settings.ManualBuildHost))
        {
            PcPeerBadge.Background = Brush.Parse("#1E293B");
            PcPeerBadge.BorderBrush = Brush.Parse("#3B82F6");
            PcPeerBadgeText.Foreground = Brush.Parse("#93C5FD");
            PcPeerBadgeText.Text = $"Manual PC: {_storage.Settings.ManualBuildHost}:{_storage.Settings.ManualBuildPort}";
            DiscoveredPcsText.Text = "Discovered PCs: none via UDP multicast (using Manual IP fallback).";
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

    private (string Host, int Port)? ResolveBuildTarget()
    {
        PeerAnnouncement? discovered = _discovery?.GetPeers()
            .FirstOrDefault(p => string.Equals(p.Role, "build", StringComparison.OrdinalIgnoreCase));
        if (discovered is not null)
        {
            return (discovered.HostIp, discovered.HttpPort);
        }
        if (!string.IsNullOrWhiteSpace(_storage.Settings.ManualBuildHost))
        {
            return (_storage.Settings.ManualBuildHost.Trim(), _storage.Settings.ManualBuildPort);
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
        StatusFooterText.Text = "Settings saved.";
    }

    private void OnAutoUpdateToggled(object? sender, RoutedEventArgs e)
    {
        if (_loadingUi) return;
        _storage.Settings.AutoUpdateOnLaunch = AutoUpdateToggle.IsChecked == true;
        _storage.SaveSettings(_storage.Settings);
        StatusFooterText.Text = _storage.Settings.AutoUpdateOnLaunch
            ? "Auto-update on launch enabled."
            : "Auto-update on launch disabled.";
    }

    private async void OnCheckUpdatesClicked(object? sender, RoutedEventArgs e)
        => await RunUpdateCheckAsync(isStartupAuto: false);

    private async void OnInstallUpdateClicked(object? sender, RoutedEventArgs e)
    {
        if (_pendingUpdate is null)
        {
            await RunUpdateCheckAsync(isStartupAuto: false);
            if (_pendingUpdate is null) return;
        }
        await InstallPendingUpdateAsync();
    }

    private void OnDismissUpdateBannerClicked(object? sender, RoutedEventArgs e)
        => UpdateBanner.IsVisible = false;

    private void ShowPostUpdateBanner()
    {
        UpdateBanner.Background = Brush.Parse("#064E3B");
        UpdateBanner.BorderBrush = Brush.Parse("#10B981");
        UpdateBannerPill.Background = Brush.Parse("#059669");
        UpdateBannerBadgeText.Text = "UPDATED";
        UpdateBannerText.Text = $"Golem Play updated to v{_currentBuild.Version} (build {_currentBuild.BuildId}). ROMs, Saves & Controls preserved.";
        UpdateBannerProgress.IsVisible = false;
        BannerInstallUpdateBtn.IsVisible = false;
        UpdateBanner.IsVisible = true;
        UpdateStatusText.Text = $"Updated to v{_currentBuild.Version} (build {_currentBuild.BuildId}).";
    }

    private async Task RunStartupAutoUpdateAsync()
    {
        await Task.Delay(800).ConfigureAwait(false);
        if (_shuttingDown || _headlessRender) return;
        await Dispatcher.UIThread.InvokeAsync(() => RunUpdateCheckAsync(isStartupAuto: _storage.Settings.AutoUpdateOnLaunch));
    }

    private async Task RunUpdateCheckAsync(bool isStartupAuto)
    {
        if (_checkingUpdates || _installingUpdate || _shuttingDown || _headlessRender) return;
        _checkingUpdates = true;
        CheckUpdatesBtn.IsEnabled = false;
        UpdateStatusText.Text = "Checking LAN Golem Build and GitHub Releases for updates...";

        try
        {
            (string Host, int Port)? buildTarget = ResolveBuildTarget();
            UpdateCheckResult res = await _updater.CheckForUpdateAsync(_storage.Settings, buildTarget, _currentBuild);

            if (_shuttingDown) return;

            UpdateStateRecord state = _storage.LoadUpdateState();
            state.LastCheckUtc = DateTime.UtcNow.ToString("O");
            _storage.SaveUpdateState(state);

            UpdateStatusText.Text = res.Message;

            if (!res.UpdateAvailable || res.Manifest is null)
            {
                _pendingUpdate = null;
                InstallUpdateBtn.IsVisible = false;
                if (!isStartupAuto)
                {
                    StatusFooterText.Text = res.Message;
                }
                return;
            }

            _pendingUpdate = res;
            InstallUpdateBtn.IsVisible = true;

            bool recentSameAttempt = string.Equals(state.LastAttemptedBuildId, res.Manifest.BuildId, StringComparison.OrdinalIgnoreCase)
                && DateTimeOffset.TryParse(state.LastAttemptUtc, out DateTimeOffset lastAttempt)
                && (DateTimeOffset.UtcNow - lastAttempt) < TimeSpan.FromMinutes(5);

            bool canAutoInstall = isStartupAuto
                && _storage.Settings.AutoUpdateOnLaunch
                && !AppVersionInfo.IsDevBinDirectory()
                && !recentSameAttempt;

            if (canAutoInstall)
            {
                await InstallPendingUpdateAsync();
            }
            else
            {
                UpdateBanner.Background = Brush.Parse("#172554");
                UpdateBanner.BorderBrush = Brush.Parse("#3B82F6");
                UpdateBannerPill.Background = Brush.Parse("#1D4ED8");
                UpdateBannerBadgeText.Text = "UPDATE READY";
                UpdateBannerText.Text = $"Golem Play v{res.Manifest.Version} ({res.Manifest.BuildId}) available from {res.Source}.";
                UpdateBannerProgress.IsVisible = false;
                BannerInstallUpdateBtn.IsVisible = true;
                UpdateBanner.IsVisible = true;
            }
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = $"Update check error: {ex.Message}";
        }
        finally
        {
            _checkingUpdates = false;
            CheckUpdatesBtn.IsEnabled = true;
        }
    }

    private async Task InstallPendingUpdateAsync()
    {
        if (_installingUpdate || _pendingUpdate is null || _shuttingDown) return;
        _installingUpdate = true;
        CheckUpdatesBtn.IsEnabled = false;
        InstallUpdateBtn.IsEnabled = false;
        BannerInstallUpdateBtn.IsVisible = false;
        UpdateBanner.Background = Brush.Parse("#172554");
        UpdateBanner.BorderBrush = Brush.Parse("#3B82F6");
        UpdateBannerPill.Background = Brush.Parse("#1D4ED8");
        UpdateBannerBadgeText.Text = "UPDATING";
        UpdateBannerText.Text = $"Downloading Golem Play v{_pendingUpdate.Manifest?.Version}...";
        UpdateBannerProgress.Value = 0;
        UpdateBannerProgress.IsVisible = true;
        UpdateBanner.IsVisible = true;

        try
        {
            var progress = new Progress<TransferProgress>(p =>
            {
                UpdateBannerProgress.Value = p.Percentage;
                TransferProgressBar.IsVisible = true;
                TransferProgressBar.Value = p.Percentage;
                UpdateBannerText.Text = $"{p.Operation}: {p.Percentage:0.0}%";
                StatusFooterText.Text = $"{p.Operation}: {p.FileName} ({p.Percentage:0.0}%)";
            });

            bool launchedSwapper = await _updater.DownloadAndInstallAsync(
                _pendingUpdate,
                _storage,
                Program.ExplicitDataDir,
                progress,
                msg => Dispatcher.UIThread.Post(() =>
                {
                    UpdateBannerText.Text = msg;
                    UpdateStatusText.Text = msg;
                    StatusFooterText.Text = msg;
                }));

            if (launchedSwapper)
            {
                Close();
            }
        }
        catch (Exception ex)
        {
            UpdateBannerProgress.IsVisible = false;
            TransferProgressBar.IsVisible = false;
            BannerInstallUpdateBtn.IsVisible = true;
            UpdateBannerBadgeText.Text = "UPDATE FAILED";
            UpdateBanner.Background = Brush.Parse("#3B1219");
            UpdateBanner.BorderBrush = Brush.Parse("#EF4444");
            UpdateBannerText.Text = $"Update failed: {ex.Message}";
            UpdateStatusText.Text = $"Update failed: {ex.Message}";
            StatusFooterText.Text = $"Update failed: {ex.Message}";
        }
        finally
        {
            _installingUpdate = false;
            CheckUpdatesBtn.IsEnabled = true;
            InstallUpdateBtn.IsEnabled = true;
        }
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
            StatusFooterText.Text = peer is not null
                ? $"Connected to {peer.Alias} ({peer.Role}) at {host}:{port}."
                : "No response from peer.";
            if (peer is not null)
            {
                _storage.Settings.ManualBuildHost = host;
                _storage.Settings.ManualBuildPort = port;
                _storage.SaveSettings(_storage.Settings);
                UpdatePeersUi();
                _ = SyncMissingArtAndMetaFromBuildAsync();
            }
        }
        catch (Exception ex)
        {
            StatusFooterText.Text = $"Probe failed: {ex.Message}";
        }
    }

    private void HandleGamepadAction(GamepadNavAction action)
    {
        switch (action)
        {
            case GamepadNavAction.PrevTab:
                if (_activePage == PageDetail)
                {
                    SwitchDetailSubTab((_activeDetailTab + 2) % 3);
                }
                else
                {
                    int prev = (_activePage + 2) % 3;
                    SwitchPage(prev);
                    if (prev == PageDownloads) _ = LoadCatalogAsync();
                }
                return;
            case GamepadNavAction.NextTab:
                if (_activePage == PageDetail)
                {
                    SwitchDetailSubTab((_activeDetailTab + 1) % 3);
                }
                else
                {
                    int next = (_activePage + 1) % 3;
                    SwitchPage(next);
                    if (next == PageDownloads) _ = LoadCatalogAsync();
                }
                return;
            case GamepadNavAction.Back:
                if (_activePage == PageDetail)
                {
                    SwitchPage(PageLibrary);
                }
                else if (_activePage != PageLibrary)
                {
                    SwitchPage(PageLibrary);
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
