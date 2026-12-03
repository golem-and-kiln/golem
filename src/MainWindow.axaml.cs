using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DecompObserver.Models;
using DecompObserver.Platforms;
using DecompObserver.Services;

namespace DecompObserver;

public partial class MainWindow : Window
{
    public const string ViewHome = "home";
    public const string ViewReferenceLibrary = "reference";
    public const string ViewReferenceDetail = "referencedetail";
    public const string ViewObserver = "observer";
    public const string ViewPcPort = "pcport";
    public const string ViewBugReports = "bugreports";
    public const string ViewMods = "mods";
    public const string ViewWorkspace = "workspace";
    public const string ViewToolchain = "toolchain";
    public const string ViewSettings = ViewToolchain;
    public const string ViewHelp = "help";

    private static readonly JsonSerializerOptions MemoryJsonOptions = new() { WriteIndented = true };
    private readonly string _hubRoot;
    private readonly string _stateFilePath;
    private readonly string _uiMemoryFilePath;
    private readonly bool _isHeadlessOrTest;
    private readonly WorkspaceRegistryService _workspaceRegistry;
    private readonly ToolchainManagerService _toolchainService;
    private readonly IReadOnlyList<IPlatformProvider> _providers;
    private List<ResolvedProjectRecord> _resolvedProjects = [];
    private List<ReferenceLibraryEntry> _referenceEntries = [];
    private (string TargetScope, IReadOnlyList<ToolchainToolDef> Missing)? _cachedMissingDeps;
    private List<PortBugReportItem>? _cachedBugReports;
    private readonly Dictionary<string, Control> _platformViews = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<GameCanvasSnapshot>> _gamesByPlatform = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _lastGameByPlatform = new(StringComparer.OrdinalIgnoreCase);

    private readonly Stack<NavEntry> _navHistory = new();
    private string _activePlatformId = PlatformIds.Ps2;
    private string _activeViewId = ViewObserver;
    private string _lastNonSettingsViewId = ViewObserver;
    private string? _selectedGameTitle;
    private GameCanvasSnapshot? _activeSnapshot;
    private ReferenceLibraryEntry? _selectedReferenceEntry;
    private string? _lastPortBoundKey;
    private string _projectsSubTab = Views.HomeWorkspaceView.SubTabAll;
    private string _referenceSubTab = Views.ReferenceLibraryWorkspaceView.SubTabAll;
    private string _lastSyncText = "· Synced --:--:--";
    private bool _sidebarCollapsed;
    private bool _refreshInFlight;
    private long _scanGeneration;
    private bool _isNavigatingBack;
    private bool _isInitialized;
    private PixelPoint? _lastNormalPosition;
    private Size? _lastNormalSize;
    private DateTime _lastStateStamp;
    private FileSystemWatcher? _stateWatcher;
    private DispatcherTimer? _pollTimer;
    private DispatcherTimer? _autoRunPromptResetTimer;

    public MainWindow() : this(null, null, null) { }

    public MainWindow(string? initialPlatform, string? initialGame, string? explicitHubRoot)
    {
        InitializeComponent();
        TryLoadWindowIcon();

        _hubRoot = PlatformRegistry.ResolveHubRoot(explicitHubRoot);
        string exeDir = System.IO.Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        if (string.IsNullOrEmpty(exeDir)) exeDir = _hubRoot;
        string pipelineDir = System.IO.Path.Combine(_hubRoot, "PC Games", "pipeline");
        _stateFilePath = Directory.Exists(pipelineDir)
            ? System.IO.Path.Combine(pipelineDir, "observer_state.json")
            : System.IO.Path.Combine(exeDir, "golem_state.json");
        _uiMemoryFilePath = System.IO.Path.Combine(exeDir, "golem_ui_state.json");
        _isHeadlessOrTest = !string.IsNullOrWhiteSpace(App.RenderPngPathArg)
            || !string.IsNullOrWhiteSpace(App.RenderPortPngPathArg)
            || App.SelfTestArg;
        _workspaceRegistry = new WorkspaceRegistryService();
        if (!_isHeadlessOrTest)
        {
            _workspaceRegistry.EnsureWorkingEnvironmentDirs();
        }
        _toolchainService = new ToolchainManagerService();
        _providers = PlatformRegistry.CreateDefaultProviders();

        foreach (IPlatformProvider p in _providers)
        {
            _platformViews[p.Id] = p.CreatePlatformView(HandlePlatformAction);
        }

        WireWorkspaceEvents();
        SettingsWorkspaceHost.Bind(_hubRoot, _workspaceRegistry);

        ObserverUiMemory? savedMemory = _isHeadlessOrTest ? null : TryLoadUiMemory(_uiMemoryFilePath);
        if (savedMemory is not null)
        {
            foreach (var kv in savedMemory.LastGameByPlatform)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                {
                    _lastGameByPlatform[kv.Key] = kv.Value;
                }
            }

            if (savedMemory.WindowWidth is double w && !double.IsNaN(w) && w >= MinWidth && w <= 3840)
            {
                Width = Math.Clamp(w, MinWidth, 3840);
            }
            if (savedMemory.WindowHeight is double h && !double.IsNaN(h) && h >= MinHeight && h <= 2160)
            {
                Height = Math.Clamp(h, MinHeight, 2160);
            }
            if (savedMemory.WindowX is int wx && savedMemory.WindowY is int wy && IsWindowPointVisible(wx, wy))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = new PixelPoint(wx, wy);
                _lastNormalPosition = Position;
            }
            _lastNormalSize = new Size(Width, Height);
            _sidebarCollapsed = savedMemory.SidebarCollapsed;
        }

        SetSidebarCollapsed(_sidebarCollapsed, persist: false);

        string? startPlatform = NormalizePlatformId(initialPlatform);
        string? startGame = string.IsNullOrWhiteSpace(initialGame) ? null : initialGame;
        if (startPlatform is null && startGame is null)
        {
            if (savedMemory is not null && NormalizePlatformId(savedMemory.ActivePlatform) is string memPlat)
            {
                startPlatform = memPlat;
                startGame = string.IsNullOrWhiteSpace(savedMemory.ActiveGame) ? null : savedMemory.ActiveGame;
            }
            else if (File.Exists(_stateFilePath))
            {
                TryReadStateFile(out startPlatform, out startGame, out _);
            }
        }
        if (startPlatform is not null && startGame is null && _lastGameByPlatform.TryGetValue(startPlatform, out string? rememberedGame))
        {
            startGame = rememberedGame;
        }

        _activePlatformId = startPlatform ?? PlatformIds.Ps2;
        _selectedGameTitle = startGame;

        string? startView = NormalizeViewId(App.InitialViewArg)
            ?? (savedMemory is not null ? NormalizeViewId(savedMemory.ActiveView) : null);
        _activeViewId = startView ?? ViewObserver;
        _projectsSubTab = NormalizeProjectsSubTab(
            startView == ViewHome && !string.IsNullOrWhiteSpace(App.InitialViewArg)
                ? App.InitialViewArg
                : savedMemory?.ActiveProjectsSubTab);
        _referenceSubTab = NormalizeReferenceSubTab(
            startView == ViewReferenceLibrary && !string.IsNullOrWhiteSpace(App.InitialViewArg)
                ? App.InitialViewArg
                : savedMemory?.ActiveReferenceSubTab);
        if (_activeViewId != ViewSettings)
        {
            _lastNonSettingsViewId = _activeViewId;
        }

        ScanAndRenderAll(followStateFile: false);
        SelectWorkspaceView(_activeViewId, persist: false);

        if (!string.IsNullOrWhiteSpace(App.InitialViewArg)
            && App.InitialViewArg.Trim().StartsWith("help:", StringComparison.OrdinalIgnoreCase))
        {
            HelpWorkspaceHost.SelectTopic(App.InitialViewArg.Trim()[5..]);
        }
        else if (!string.IsNullOrWhiteSpace(App.InitialViewArg)
            && TryExtractRefDetailQuery(App.InitialViewArg, out string? refQuery))
        {
            ReferenceLibraryEntry? match = FindReferenceEntryByQuery(refQuery);
            if (match is not null)
            {
                OpenReferenceDetail(match, pushHistory: false);
            }
            else
            {
                SelectWorkspaceView(ViewReferenceLibrary, persist: false);
            }
        }
        else if (!string.IsNullOrWhiteSpace(App.InitialViewArg))
        {
            string trimmedView = App.InitialViewArg.Trim();
            int colonIdx = trimmedView.IndexOf(':');
            if (colonIdx > 0
                && (trimmedView.StartsWith("port:", StringComparison.OrdinalIgnoreCase)
                    || trimmedView.StartsWith("pcport:", StringComparison.OrdinalIgnoreCase))
                && int.TryParse(trimmedView[(colonIdx + 1)..], out int portTabIdx))
            {
                PortWorkspaceHost.SelectTab(portTabIdx);
            }
            else if (colonIdx > 0 && trimmedView.StartsWith("toolchain:", StringComparison.OrdinalIgnoreCase))
            {
                SettingsWorkspaceHost.SelectScope(trimmedView[(colonIdx + 1)..]);
            }
        }

        if (App.InitialStepArg.HasValue && GetActiveCanvas() is Views.KfCanvasView initialCanvas)
        {
            initialCanvas.SelectStep(App.InitialStepArg.Value, userInitiated: true);
        }

        _isInitialized = true;
        if (!_isHeadlessOrTest)
        {
            PositionChanged += OnWindowPositionChanged;
            Resized += OnWindowResized;
            Closing += OnWindowClosing;
            StartWatchers();
        }
    }

    private void TryLoadWindowIcon()
    {
        try
        {
            using Stream s = AssetLoader.Open(new Uri("avares://Golem/Assets/golem.ico"));
            Icon = new WindowIcon(s);
        }
        catch { }
    }

    private void WireWorkspaceEvents()
    {
        PortWorkspaceHost.SettingsSaved += () => ScanAndRenderAll(followStateFile: false);
        BugReportsWorkspaceHost.ReportsChanged += () => ScanAndRenderAll(followStateFile: false);
        BugReportsWorkspaceHost.OpenGameRequested += (platId, title) =>
        {
            PushNavHistory();
            SelectGame(platId, title);
            SelectWorkspaceView(ViewPcPort, persist: true);
        };
        HelpWorkspaceHost.BeforeTopicNavigate += PushNavHistory;
        WorkspaceWorkspaceHost.WorkspaceChanged += () =>
        {
            ScanAndRenderAll(followStateFile: false);
            WriteAiContextIfInteractive();
        };
        WorkspaceWorkspaceHost.OpenGameRequested += (platId, title) =>
        {
            PushNavHistory();
            SelectGame(platId, title);
            SelectWorkspaceView(ViewObserver, persist: true);
        };
        SettingsWorkspaceHost.ToolchainChanged += () =>
        {
            _cachedMissingDeps = null;
            BindActiveWorkspace();
            WriteAiContextIfInteractive();
        };
    }

    public void HandleExternalSummon(string? platform, string? game, bool focus, string? view = null)
    {
        Dispatcher.UIThread.Post(() =>
        {
            string? norm = NormalizePlatformId(platform);
            if (norm is not null)
            {
                _activePlatformId = norm;
            }
            if (!string.IsNullOrWhiteSpace(game))
            {
                _selectedGameTitle = game;
            }
            string? normView = NormalizeViewId(view);
            if (normView is not null)
            {
                _activeViewId = normView;
                if (normView == ViewHome && !string.IsNullOrWhiteSpace(view))
                {
                    _projectsSubTab = NormalizeProjectsSubTab(view);
                }
                if (normView == ViewReferenceLibrary && !string.IsNullOrWhiteSpace(view))
                {
                    _referenceSubTab = NormalizeReferenceSubTab(view);
                }
                if (normView != ViewSettings)
                {
                    _lastNonSettingsViewId = normView;
                }
            }

            ScanAndRenderAll(followStateFile: norm is null && string.IsNullOrWhiteSpace(game));
            SelectWorkspaceView(_activeViewId, persist: true);

            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }
            if (focus)
            {
                Activate();
            }
        });
    }

    private (Dictionary<string, IReadOnlyList<GameCanvasSnapshot>> ByPlatform, List<ResolvedProjectRecord> AllRecords) ScanProvidersSnapshot()
        => _workspaceRegistry.ResolveAllProjects(_hubRoot, _providers);

    private void ScanAndRenderAll(bool followStateFile)
    {
        Interlocked.Increment(ref _scanGeneration);
        var (byPlat, records) = ScanProvidersSnapshot();
        List<ReferenceLibraryEntry> refEntries = _workspaceRegistry.ScanReferenceLibrary();
        var missingDeps = _toolchainService.GetMissingRequiredForPlatform(null, _hubRoot);
        List<PortBugReportItem> bugReports = PortBugReportService.ScanAllProjects(records);
        ApplyScannedGames(
            byPlat,
            records,
            refEntries,
            missingDeps,
            bugReports,
            followStateFile,
            isBackgroundPoll: false,
            skipAiContextWrite: false);
    }

    private void ApplyScannedGames(
        Dictionary<string, IReadOnlyList<GameCanvasSnapshot>> scanned,
        List<ResolvedProjectRecord> records,
        List<ReferenceLibraryEntry> referenceEntries,
        (string TargetScope, IReadOnlyList<ToolchainToolDef> Missing) missingDeps,
        List<PortBugReportItem> bugReports,
        bool followStateFile,
        bool isBackgroundPoll,
        bool skipAiContextWrite)
    {
        _resolvedProjects = records;
        _referenceEntries = referenceEntries;
        _cachedMissingDeps = missingDeps;
        _cachedBugReports = bugReports;
        if (followStateFile && TryReadStateFile(out string? stPlatform, out string? stGame, out _))
        {
            if (stPlatform is not null) _activePlatformId = stPlatform;
            if (!string.IsNullOrWhiteSpace(stGame)) _selectedGameTitle = stGame;
        }

        int totalCount = 0;
        int completedDecomps = 0;
        int completedPcPorts = 0;
        foreach (IPlatformProvider p in _providers)
        {
            IReadOnlyList<GameCanvasSnapshot> list = scanned.GetValueOrDefault(p.Id, []);
            _gamesByPlatform[p.Id] = list;
            totalCount += list.Count;
            foreach (GameCanvasSnapshot snap in list)
            {
                if (Views.HomeWorkspaceView.IsDecompComplete(snap)) completedDecomps++;
                if (Views.HomeWorkspaceView.IsPcPortComplete(p.Id, snap)) completedPcPorts++;
            }
        }

        int refDecompsCount = _referenceEntries.Count(e => !string.Equals(e.Category, "pc_port", StringComparison.OrdinalIgnoreCase));
        int refPcPortsCount = _referenceEntries.Count(e => string.Equals(e.Category, "pc_port", StringComparison.OrdinalIgnoreCase));

        NavProjectsCountText.Text = totalCount.ToString();
        NavDecompsCountText.Text = completedDecomps.ToString();
        NavPcPortsCountText.Text = completedPcPorts.ToString();
        NavReferenceCountText.Text = _referenceEntries.Count.ToString();
        NavRefDecompsCountText.Text = refDecompsCount.ToString();
        NavRefPcPortsCountText.Text = refPcPortsCount.ToString();

        if (!_gamesByPlatform.ContainsKey(_activePlatformId))
        {
            _activePlatformId = _providers[0].Id;
        }

        UpdateSidebarVisuals();
        SyncActiveGame(isBackgroundPoll: isBackgroundPoll);
        if (!skipAiContextWrite)
        {
            WriteAiContextIfInteractive();
        }
        _lastSyncText = $"· Synced {DateTime.Now:HH:mm:ss}";
        SettingsWorkspaceHost.UpdateSyncStatus(_lastSyncText);
    }

    private void WriteAiContextIfInteractive()
    {
        if (_isHeadlessOrTest) return;
        try
        {
            _workspaceRegistry.WriteAiContextSnapshot(
                _hubRoot,
                _toolchainService,
                _resolvedProjects,
                _activePlatformId,
                _selectedGameTitle,
                _activeViewId);
        }
        catch { }
    }

    private void SyncActiveGame(bool isBackgroundPoll = false)
    {
        IPlatformProvider provider = _providers.First(p => string.Equals(p.Id, _activePlatformId, StringComparison.OrdinalIgnoreCase));
        IReadOnlyList<GameCanvasSnapshot> games = _gamesByPlatform.GetValueOrDefault(_activePlatformId, []);

        int selIndex = 0;
        if (!string.IsNullOrWhiteSpace(_selectedGameTitle))
        {
            for (int i = 0; i < games.Count; i++)
            {
                if (games[i].Title.Contains(_selectedGameTitle, StringComparison.OrdinalIgnoreCase)
                    || _selectedGameTitle.Contains(games[i].Title, StringComparison.OrdinalIgnoreCase))
                {
                    selIndex = i;
                    break;
                }
            }
        }
        else if (_activePlatformId == PlatformIds.Ps2)
        {
            int erIdx = -1;
            for (int i = 0; i < games.Count; i++)
            {
                if (games[i].Title.Contains("Eternal Ring", StringComparison.OrdinalIgnoreCase))
                {
                    erIdx = i;
                    break;
                }
            }
            if (erIdx >= 0) selIndex = erIdx;
        }

        BindGameContent(provider, games, selIndex, isBackgroundPoll);
    }

    private void BindGameContent(IPlatformProvider provider, IReadOnlyList<GameCanvasSnapshot> games, int selIndex, bool isBackgroundPoll = false)
    {
        Control platformView = _platformViews[provider.Id];
        if (!ReferenceEquals(PlatformViewHost.Content, platformView))
        {
            PlatformViewHost.Content = platformView;
        }

        if (games.Count == 0 || selIndex < 0 || selIndex >= games.Count)
        {
            _activeSnapshot = null;
            UpdateTopbarHeader();
            BindActiveWorkspace(isBackgroundPoll);
            return;
        }

        GameCanvasSnapshot active = games[selIndex];
        _activeSnapshot = active;
        _selectedGameTitle = active.Title;
        _lastGameByPlatform[provider.Id] = active.Title;

        provider.BindSnapshot(platformView, active);
        UpdateTopbarHeader();
        BindActiveWorkspace(isBackgroundPoll);
    }

    private void BindActiveWorkspace(bool isBackgroundPoll = false)
    {
        HomeWorkspaceHost.Bind(_gamesByPlatform, _projectsSubTab, _hubRoot, (platId, title, targetView) =>
        {
            PushNavHistory();
            if (!string.IsNullOrWhiteSpace(_selectedGameTitle))
            {
                _lastGameByPlatform[_activePlatformId] = _selectedGameTitle;
            }
            _activePlatformId = platId;
            _selectedGameTitle = title;
            _lastGameByPlatform[platId] = title;
            SyncActiveGame();
            string dest = NormalizeViewId(targetView) ?? ViewObserver;
            SelectWorkspaceView(dest, persist: true);
        },
        targetScope =>
        {
            PushNavHistory();
            SettingsWorkspaceHost.SelectScope(targetScope);
            SelectWorkspaceView(ViewToolchain, persist: true);
        },
        () => _ = WorkspaceWorkspaceHost.TriggerConnectRomsFolderAsync(),
        snap => WorkspaceWorkspaceHost.OpenReconnectModalForSnapshot(snap),
        _cachedMissingDeps,
        snap => _ = ConfirmAndDeleteProjectAsync(snap),
        OpenProjectLocationInExplorer);
        ReferenceLibraryWorkspaceHost.Bind(
            _referenceEntries,
            _referenceSubTab,
            () => OpenFolderInExplorer(_workspaceRegistry.ReferenceLibraryRoot),
            () => _ = AddReferenceFolderInteractiveAsync(),
            path =>
            {
                if (_workspaceRegistry.RemoveReferenceFolder(path))
                {
                    ScanAndRenderAll(followStateFile: false);
                }
            },
            entry => OpenReferenceDetail(entry));
        if (_selectedReferenceEntry is not null)
        {
            ReferenceLibraryEntry? refreshed = _referenceEntries.FirstOrDefault(r =>
                string.Equals(r.Path, _selectedReferenceEntry.Path, StringComparison.OrdinalIgnoreCase));
            if (refreshed is not null)
            {
                _selectedReferenceEntry = refreshed;
            }
        }
        WorkspaceWorkspaceHost.Bind(_hubRoot, _workspaceRegistry, _resolvedProjects, skipIfUnchanged: isBackgroundPoll);
        string portKey = _activeSnapshot is not null
            ? $"{_activeSnapshot.PlatformId}|{_activeSnapshot.Title}"
            : "";
        if (!isBackgroundPoll || !string.Equals(_lastPortBoundKey, portKey, StringComparison.Ordinal))
        {
            _lastPortBoundKey = portKey;
            PortWorkspaceHost.Bind(_activeSnapshot);
        }
        if (!isBackgroundPoll || _activeViewId == ViewBugReports)
        {
            BugReportsWorkspaceHost.Bind(_resolvedProjects, _cachedBugReports, skipIfUnchanged: isBackgroundPoll);
        }
        else if (_cachedBugReports is not null)
        {
            BugReportsWorkspaceHost.UpdateOpenCountOnly(_cachedBugReports);
        }
        UpdateBugReportsNavBadge(BugReportsWorkspaceHost.OpenReportCount);
        SettingsWorkspaceHost.UpdateSyncStatus(_lastSyncText);
        SettingsWorkspaceHost.SetActiveGameSnapshot(_activeSnapshot);
    }

    private void UpdateBugReportsNavBadge(int openCount)
    {
        NavBugCountBadge.IsVisible = openCount > 0;
        NavBugCountText.Text = openCount.ToString();
    }

    private void SelectWorkspaceView(string viewId, bool persist)
    {
        string norm = NormalizeViewId(viewId) ?? ViewObserver;
        _activeViewId = norm;
        if (norm != ViewSettings)
        {
            _lastNonSettingsViewId = norm;
        }

        HomeWorkspaceHost.IsVisible = norm == ViewHome;
        ReferenceLibraryWorkspaceHost.IsVisible = norm == ViewReferenceLibrary;
        ReferenceDetailWorkspaceHost.IsVisible = norm == ViewReferenceDetail;
        PlatformViewHost.IsVisible = norm == ViewObserver;
        PortWorkspaceHost.IsVisible = norm == ViewPcPort;
        BugReportsWorkspaceHost.IsVisible = norm == ViewBugReports;
        ModsWorkspaceHost.IsVisible = norm == ViewMods;
        SettingsWorkspaceHost.IsVisible = norm == ViewToolchain;
        HelpWorkspaceHost.IsVisible = norm == ViewHelp;

        if (norm == ViewToolchain)
        {
            SettingsWorkspaceHost.RefreshToolchainStatus();
        }

        BindActiveWorkspace(isBackgroundPoll: true);
        UpdateSidebarVisuals();
        UpdateBackButtonState();
        if (persist)
        {
            SaveUiMemory();
        }
    }

    private void SetSidebarCollapsed(bool collapsed, bool persist)
    {
        _sidebarCollapsed = collapsed;
        SidebarPanel.Width = collapsed ? 64 : 176;
        SidebarBrandWordmark.IsVisible = !collapsed;
        ExpandedNavPanel.IsVisible = !collapsed;
        MiniNavPanel.IsVisible = collapsed;
        SidebarCollapseText.IsVisible = !collapsed;
        SidebarToggleIcon.Data = Geometry.Parse(collapsed
            ? "M10 6L8.59 7.41 13.17 12l-4.58 4.59L10 18l6-6-6-6z"
            : "M15.41 7.41L14 6l-6 6 6 6 1.41-1.41L10.83 12z");

        if (persist)
        {
            SaveUiMemory();
        }
    }

    private void UpdateSidebarVisuals()
    {
        var activeBg = ParseBrush("#232632", "#232632");
        var activeBorder = ParseBrush("#353A4B", "#353A4B");
        var activeFg = ParseBrush("#FFFFFF", "#FFFFFF");
        var idleFg = ParseBrush("#D4D4D8", "#D4D4D8");
        var miniIdleFg = ParseBrush("#A1A1AA", "#A1A1AA");

        void StyleWorkspaceBtn(Button btn, string id, bool isMini)
        {
            bool active = string.Equals(_activeViewId, id, StringComparison.OrdinalIgnoreCase);
            btn.Background = active ? activeBg : Brushes.Transparent;
            btn.BorderBrush = active ? activeBorder : Brushes.Transparent;
            btn.Foreground = active ? activeFg : (isMini ? miniIdleFg : idleFg);
        }

        bool showingGameView = _activeViewId is ViewObserver or ViewPcPort;
        UpdateGamePromptButtonState(showingGameView && _activeSnapshot is not null);
        UpdateGameExplorerButtonState(showingGameView && _activeSnapshot is not null);

        StyleWorkspaceBtn(NavBugReportsBtn, ViewBugReports, false);
        StyleWorkspaceBtn(NavModsBtn, ViewMods, false);
        StyleWorkspaceBtn(NavSettingsBtn, ViewToolchain, false);
        StyleWorkspaceBtn(NavHelpBtn, ViewHelp, false);
        StyleWorkspaceBtn(MiniBugReportsBtn, ViewBugReports, true);
        StyleWorkspaceBtn(MiniModsBtn, ViewMods, true);
        StyleWorkspaceBtn(MiniSettingsBtn, ViewToolchain, true);
        StyleWorkspaceBtn(MiniHelpBtn, ViewHelp, true);

        bool inProjectsFamily = _activeViewId is ViewHome or ViewObserver or ViewPcPort;
        bool inReferenceFamily = _activeViewId is ViewReferenceLibrary or ViewReferenceDetail;
        ProjectsSubNavPanel.IsVisible = !inReferenceFamily;
        ReferenceSubNavPanel.IsVisible = inReferenceFamily;

        bool projectsRootActive = _activeViewId == ViewHome
            && string.Equals(_projectsSubTab, Views.HomeWorkspaceView.SubTabAll, StringComparison.OrdinalIgnoreCase);
        ProjectsTopActionsPanel.IsVisible = projectsRootActive;
        bool decompsActive = _activeViewId == ViewHome
            && string.Equals(_projectsSubTab, Views.HomeWorkspaceView.SubTabDecomps, StringComparison.OrdinalIgnoreCase);
        bool pcPortsActive = _activeViewId == ViewHome
            && string.Equals(_projectsSubTab, Views.HomeWorkspaceView.SubTabPcPorts, StringComparison.OrdinalIgnoreCase);

        bool referenceRootActive = _activeViewId == ViewReferenceLibrary
            && string.Equals(_referenceSubTab, Views.ReferenceLibraryWorkspaceView.SubTabAll, StringComparison.OrdinalIgnoreCase);
        ReferenceTopActionsPanel.IsVisible = referenceRootActive;
        bool refDecompsActive = _activeViewId == ViewReferenceLibrary
            && string.Equals(_referenceSubTab, Views.ReferenceLibraryWorkspaceView.SubTabDecomps, StringComparison.OrdinalIgnoreCase);
        bool refPcPortsActive = _activeViewId == ViewReferenceLibrary
            && string.Equals(_referenceSubTab, Views.ReferenceLibraryWorkspaceView.SubTabPcPorts, StringComparison.OrdinalIgnoreCase);

        IBrush projectsAccent = ParseBrush("#F59E0B", "#F59E0B");
        NavProjectsBtn.Background = projectsRootActive ? activeBg : Brushes.Transparent;
        NavProjectsBtn.BorderBrush = projectsRootActive ? projectsAccent : Brushes.Transparent;
        NavProjectsBtn.Foreground = projectsRootActive ? activeFg : (inProjectsFamily ? ParseBrush("#F4F4F5", "#F4F4F5") : idleFg);
        NavProjectsCountText.Foreground = projectsRootActive ? ParseBrush("#FBBF24", "#FBBF24") : ParseBrush("#71717A", "#71717A");

        MiniProjectsBtn.Background = inProjectsFamily ? activeBg : Brushes.Transparent;
        MiniProjectsBtn.BorderBrush = inProjectsFamily ? projectsAccent : Brushes.Transparent;
        MiniProjectsBtn.Foreground = inProjectsFamily ? activeFg : miniIdleFg;

        NavDecompsSubBtn.Background = decompsActive ? activeBg : Brushes.Transparent;
        NavDecompsSubBtn.Foreground = decompsActive ? activeFg : miniIdleFg;
        NavDecompsSubText.FontWeight = decompsActive ? FontWeight.SemiBold : FontWeight.Medium;
        NavDecompsSubBar.Background = decompsActive ? ParseBrush("#10B981", "#10B981") : Brushes.Transparent;
        NavDecompsCountText.Foreground = decompsActive ? ParseBrush("#34D399", "#34D399") : ParseBrush("#71717A", "#71717A");

        NavPcPortsSubBtn.Background = pcPortsActive ? activeBg : Brushes.Transparent;
        NavPcPortsSubBtn.Foreground = pcPortsActive ? activeFg : miniIdleFg;
        NavPcPortsSubText.FontWeight = pcPortsActive ? FontWeight.SemiBold : FontWeight.Medium;
        NavPcPortsSubBar.Background = pcPortsActive ? ParseBrush("#3B82F6", "#3B82F6") : Brushes.Transparent;
        NavPcPortsCountText.Foreground = pcPortsActive ? ParseBrush("#60A5FA", "#60A5FA") : ParseBrush("#71717A", "#71717A");

        IBrush referenceAccent = ParseBrush("#A855F7", "#A855F7");
        NavReferenceBtn.Background = referenceRootActive ? activeBg : Brushes.Transparent;
        NavReferenceBtn.BorderBrush = referenceRootActive ? referenceAccent : Brushes.Transparent;
        NavReferenceBtn.Foreground = referenceRootActive ? activeFg : (inReferenceFamily ? ParseBrush("#F4F4F5", "#F4F4F5") : idleFg);
        NavReferenceCountText.Foreground = referenceRootActive ? ParseBrush("#C084FC", "#C084FC") : ParseBrush("#71717A", "#71717A");

        MiniReferenceBtn.Background = inReferenceFamily ? activeBg : Brushes.Transparent;
        MiniReferenceBtn.BorderBrush = inReferenceFamily ? referenceAccent : Brushes.Transparent;
        MiniReferenceBtn.Foreground = inReferenceFamily ? activeFg : miniIdleFg;

        NavRefDecompsSubBtn.Background = refDecompsActive ? activeBg : Brushes.Transparent;
        NavRefDecompsSubBtn.Foreground = refDecompsActive ? activeFg : miniIdleFg;
        NavRefDecompsSubText.FontWeight = refDecompsActive ? FontWeight.SemiBold : FontWeight.Medium;
        NavRefDecompsSubBar.Background = refDecompsActive ? ParseBrush("#A855F7", "#A855F7") : Brushes.Transparent;
        NavRefDecompsCountText.Foreground = refDecompsActive ? ParseBrush("#C084FC", "#C084FC") : ParseBrush("#71717A", "#71717A");

        NavRefPcPortsSubBtn.Background = refPcPortsActive ? activeBg : Brushes.Transparent;
        NavRefPcPortsSubBtn.Foreground = refPcPortsActive ? activeFg : miniIdleFg;
        NavRefPcPortsSubText.FontWeight = refPcPortsActive ? FontWeight.SemiBold : FontWeight.Medium;
        NavRefPcPortsSubBar.Background = refPcPortsActive ? ParseBrush("#3B82F6", "#3B82F6") : Brushes.Transparent;
        NavRefPcPortsCountText.Foreground = refPcPortsActive ? ParseBrush("#60A5FA", "#60A5FA") : ParseBrush("#71717A", "#71717A");

        UpdateTopbarHeader();
    }

    private void UpdateTopbarHeader()
    {
        UpdateGameExplorerButtonState(_activeViewId is ViewObserver or ViewPcPort && _activeSnapshot is not null);

        if (_activeViewId == ViewHome)
        {
            TopbarTitleText.Text = _projectsSubTab switch
            {
                Views.HomeWorkspaceView.SubTabDecomps => "Decomps",
                Views.HomeWorkspaceView.SubTabPcPorts => "PC Ports",
                _ => "Projects"
            };
            return;
        }

        if (_activeViewId == ViewReferenceLibrary)
        {
            TopbarTitleText.Text = _referenceSubTab switch
            {
                Views.ReferenceLibraryWorkspaceView.SubTabDecomps => "Reference · Decomps",
                Views.ReferenceLibraryWorkspaceView.SubTabPcPorts => "Reference · PC Ports",
                _ => "Reference"
            };
            return;
        }

        if (_activeViewId == ViewReferenceDetail)
        {
            TopbarTitleText.Text = _selectedReferenceEntry?.Title ?? "Reference";
            return;
        }

        IPlatformProvider? ap = _providers.FirstOrDefault(p => string.Equals(p.Id, _activePlatformId, StringComparison.OrdinalIgnoreCase));
        TopbarTitleText.Text = _activeViewId switch
        {
            ViewBugReports => "Bug Reports",
            ViewMods => "Mods",
            ViewToolchain => "Toolchain",
            ViewHelp => "Help",
            _ => _activeSnapshot?.Title ?? $"{ap?.DisplayName ?? ""} Projects"
        };
    }

    private void OnTopConnectRomsClicked(object? sender, RoutedEventArgs e)
        => _ = WorkspaceWorkspaceHost.TriggerConnectRomsFolderAsync();

    private void OnTopLinkPcGameClicked(object? sender, RoutedEventArgs e)
        => _ = WorkspaceWorkspaceHost.TriggerLinkPcGameAsync();

    private void OnTopRefOpenFolderClicked(object? sender, RoutedEventArgs e)
        => OpenFolderInExplorer(_workspaceRegistry.ReferenceLibraryRoot);

    private void OnTopRefLinkFolderClicked(object? sender, RoutedEventArgs e)
        => _ = AddReferenceFolderInteractiveAsync();

    private void HandlePlatformAction(string actionTag, GameCanvasSnapshot snapshot)
    {
        if (string.Equals(actionTag, "open_port_options", StringComparison.Ordinal))
        {
            PushNavHistory();
            SelectWorkspaceView(ViewPcPort, persist: true);
        }
    }

    public Views.PortSettingsWindow? CreatePortOptionsWindowForCurrentGame()
        => _activeSnapshot is not null ? new Views.PortSettingsWindow(_activeSnapshot) : null;

    private string? _lastPromptFeedbackViewId;

    private void UpdateGamePromptButtonState(bool visible)
    {
        GamePromptBtn.IsVisible = visible;
        if (!visible)
        {
            _autoRunPromptResetTimer?.Stop();
            _lastPromptFeedbackViewId = null;
            return;
        }

        if (_autoRunPromptResetTimer?.IsEnabled == true
            && string.Equals(_lastPromptFeedbackViewId, _activeViewId, StringComparison.Ordinal))
        {
            return;
        }

        _autoRunPromptResetTimer?.Stop();
        _lastPromptFeedbackViewId = null;
        GamePromptBtn.ClearValue(Button.BackgroundProperty);
        GamePromptBtn.ClearValue(Button.BorderBrushProperty);
        GamePromptBtn.ClearValue(Button.ForegroundProperty);

        bool isPcPort = string.Equals(_activeViewId, ViewPcPort, StringComparison.OrdinalIgnoreCase);
        if (isPcPort)
        {
            GamePromptBtn.Classes.Remove("decompPromptBtn");
            if (!GamePromptBtn.Classes.Contains("topbarPromptBtn")) GamePromptBtn.Classes.Add("topbarPromptBtn");
            GamePromptText.Text = "Generate PC Port Prompt";
            ToolTip.SetTip(GamePromptBtn, "Copy an autonomous PC Port prompt with mandatory first-30-seconds live smoke-testing & auto-fix verification");
        }
        else
        {
            GamePromptBtn.Classes.Remove("topbarPromptBtn");
            if (!GamePromptBtn.Classes.Contains("decompPromptBtn")) GamePromptBtn.Classes.Add("decompPromptBtn");
            GamePromptText.Text = "Generate Decomp Prompt";
            ToolTip.SetTip(GamePromptBtn, "Copy an autonomous zero-cheat Stages 0–5 semantic decompilation prompt for this game");
        }
    }

    private async void OnCopyGamePromptClicked(object? sender, RoutedEventArgs e)
    {
        if (_activeSnapshot is null)
        {
            return;
        }

        string? notes = null;
        try
        {
            notes = _workspaceRegistry.GetLlmNotes();
        }
        catch
        {
        }

        bool isPcPort = string.Equals(_activeViewId, ViewPcPort, StringComparison.OrdinalIgnoreCase);
        string prompt = isPcPort
            ? FullRunPromptService.BuildPcPortPrompt(_activeSnapshot, _hubRoot, _toolchainService, notes)
            : FullRunPromptService.BuildDecompPrompt(_activeSnapshot, _hubRoot, _toolchainService, notes);
        try
        {
            TopLevel? top = TopLevel.GetTopLevel(this);
            if (top?.Clipboard is null)
            {
                return;
            }
            await top.Clipboard.SetTextAsync(prompt);
        }
        catch
        {
            return;
        }

        _lastPromptFeedbackViewId = _activeViewId;
        GamePromptText.Text = isPcPort ? "Copied PC Port Prompt ✓" : "Copied Decomp Prompt ✓";
        GamePromptBtn.Background = ParseBrush("#064E3B", "#064E3B");
        GamePromptBtn.BorderBrush = ParseBrush("#10B981", "#10B981");
        GamePromptBtn.Foreground = ParseBrush("#D1FAE5", "#D1FAE5");

        _autoRunPromptResetTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2000) };
        _autoRunPromptResetTimer.Tick -= OnGamePromptResetTick;
        _autoRunPromptResetTimer.Tick += OnGamePromptResetTick;
        _autoRunPromptResetTimer.Stop();
        _autoRunPromptResetTimer.Start();
    }

    private void OnGamePromptResetTick(object? sender, EventArgs e)
    {
        _autoRunPromptResetTimer?.Stop();
        _lastPromptFeedbackViewId = null;
        UpdateGamePromptButtonState(_activeViewId is ViewObserver or ViewPcPort && _activeSnapshot is not null);
    }

    private void UpdateGameExplorerButtonState(bool visible)
    {
        GameExplorerBtn.IsVisible = visible;
        if (!visible)
        {
            return;
        }

        bool isPcPort = string.Equals(_activeViewId, ViewPcPort, StringComparison.OrdinalIgnoreCase);
        GameExplorerText.Text = isPcPort ? "View PC Port in Explorer" : "View Decomp in Explorer";
        string? targetDir = isPcPort
            ? ResolvePcPortExplorerDir(_activeSnapshot)
            : ResolveDecompExplorerDir(_activeSnapshot);
        bool hasDir = !string.IsNullOrWhiteSpace(targetDir);
        GameExplorerBtn.IsEnabled = hasDir;
        GameExplorerBtn.Opacity = hasDir ? 1.0 : 0.45;
        ToolTip.SetTip(GameExplorerBtn, hasDir
            ? $"Open {targetDir} in File Explorer"
            : (isPcPort ? "PC port folder not found on disk" : "Decomp folder not found on disk"));
    }

    private void OnOpenGameExplorerClicked(object? sender, RoutedEventArgs e)
    {
        if (_activeSnapshot is null)
        {
            return;
        }

        bool isPcPort = string.Equals(_activeViewId, ViewPcPort, StringComparison.OrdinalIgnoreCase);
        string? targetDir = isPcPort
            ? ResolvePcPortExplorerDir(_activeSnapshot)
            : ResolveDecompExplorerDir(_activeSnapshot);
        if (!string.IsNullOrWhiteSpace(targetDir))
        {
            OpenExistingFolderInExplorer(targetDir);
        }
    }

    private static string? ResolveDecompExplorerDir(GameCanvasSnapshot? snap)
    {
        if (snap is null) return null;
        foreach (string? candidate in new[] { snap.DecompDir, snap.SemanticDir, snap.GameDir })
        {
            if (!string.IsNullOrWhiteSpace(candidate) && Directory.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }

    private string? ResolvePcPortExplorerDir(GameCanvasSnapshot? snap)
    {
        if (snap is null) return null;
        ResolvedProjectRecord? match = _resolvedProjects.FirstOrDefault(p =>
            string.Equals(p.Title, snap.Title, StringComparison.OrdinalIgnoreCase)
            && string.Equals(p.Platform, snap.PlatformId, StringComparison.OrdinalIgnoreCase));
        foreach (string? candidate in new[] { snap.PortReport?.PortDir, snap.PcPortDir, match?.PcPortDir, match?.Slots.Port })
        {
            if (!string.IsNullOrWhiteSpace(candidate) && Directory.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }

    private void OpenProjectLocationInExplorer(GameCanvasSnapshot snap)
    {
        string? romDir = !string.IsNullOrWhiteSpace(snap.RomFilePath)
            ? System.IO.Path.GetDirectoryName(snap.RomFilePath)
            : null;
        (string? TargetPath, bool SelectFile) resolved = (null, false);

        if (!string.IsNullOrWhiteSpace(snap.RomFilePath) && File.Exists(snap.RomFilePath))
        {
            resolved = (snap.RomFilePath, true);
        }
        else
        {
            foreach (string? dir in new[] { snap.PcInstallDir, snap.RomSourceFolder, romDir, snap.SemanticDir, snap.GameDir, snap.PcPortDir })
            {
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                {
                    resolved = (dir, false);
                    break;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(resolved.TargetPath))
        {
            return;
        }

        if (resolved.SelectFile)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{resolved.TargetPath}\"",
                    UseShellExecute = true
                });
            }
            catch { }
        }
        else
        {
            OpenExistingFolderInExplorer(resolved.TargetPath);
        }
    }

    private void StartWatchers()
    {
        string? dir = System.IO.Path.GetDirectoryName(_stateFilePath);
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
        {
            _stateWatcher = new FileSystemWatcher(dir, System.IO.Path.GetFileName(_stateFilePath))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.CreationTime | NotifyFilters.Size
            };
            _stateWatcher.Changed += OnStateFileChanged;
            _stateWatcher.Created += OnStateFileChanged;
            _stateWatcher.EnableRaisingEvents = true;
        }

        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(9) };
        _pollTimer.Tick += (_, _) => _ = RefreshAsync(followState: false);
        _pollTimer.Start();
    }

    private void OnStateFileChanged(object sender, FileSystemEventArgs e)
    {
        _ = RefreshAsync(followState: true);
    }

    private async Task RefreshAsync(bool followState, bool forcePortRebind = false)
    {
        if (_refreshInFlight) return;
        _refreshInFlight = true;
        try
        {
            if (followState && File.Exists(_stateFilePath))
            {
                DateTime mtime = File.GetLastWriteTimeUtc(_stateFilePath);
                if (mtime <= _lastStateStamp) return;
                _lastStateStamp = mtime;
            }

            string platSnap = _activePlatformId;
            string? gameSnap = _selectedGameTitle;
            string viewSnap = _activeViewId;
            bool isHeadless = _isHeadlessOrTest;
            long myGen = Volatile.Read(ref _scanGeneration);

            var (scanned, records, refEntries, missingDeps, bugReports) = await Task.Run(() =>
            {
                var (byPlat, recs) = ScanProvidersSnapshot();
                List<ReferenceLibraryEntry> refs = _workspaceRegistry.ScanReferenceLibrary();
                var missing = _toolchainService.GetMissingRequiredForPlatform(null, _hubRoot);
                List<PortBugReportItem> bugs = PortBugReportService.ScanAllProjects(recs);
                if (!isHeadless && Volatile.Read(ref _scanGeneration) == myGen)
                {
                    try
                    {
                        _workspaceRegistry.WriteAiContextSnapshot(
                            _hubRoot,
                            _toolchainService,
                            recs,
                            platSnap,
                            gameSnap,
                            viewSnap);
                    }
                    catch { }
                }
                return (byPlat, recs, refs, missing, bugs);
            });

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (Volatile.Read(ref _scanGeneration) != myGen) return;
                ApplyScannedGames(
                    scanned,
                    records,
                    refEntries,
                    missingDeps,
                    bugReports,
                    followState,
                    isBackgroundPoll: !forcePortRebind,
                    skipAiContextWrite: true);
            });
        }
        finally
        {
            _refreshInFlight = false;
        }
    }

    private bool TryReadStateFile(out string? platform, out string? game, out string? liveStatus)
    {
        platform = null;
        game = null;
        liveStatus = null;
        if (!File.Exists(_stateFilePath)) return false;
        try
        {
            ObserverStateFile? st = JsonSerializer.Deserialize<ObserverStateFile>(File.ReadAllText(_stateFilePath));
            if (st is null) return false;
            platform = NormalizePlatformId(st.activePlatform);
            game = st.activeGame;
            liveStatus = st.liveStatus;
            return true;
        }
        catch { return false; }
    }

    private static string? NormalizePlatformId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string t = raw.Trim().ToLowerInvariant();
        if (t is "n64" or "nintendo 64" or "vr4300") return PlatformIds.N64;
        if (t is "ps2" or "playstation 2" or "ee" or "r5900") return PlatformIds.Ps2;
        if (t is "pc" or "win32" or "x86") return PlatformIds.Pc;
        if (t is "ps1" or "psx" or "playstation 1" or "r3000a") return PlatformIds.Ps1;
        return null;
    }

    private static string? NormalizeViewId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string t = raw.Trim().ToLowerInvariant();
        if (t.StartsWith("help:", StringComparison.Ordinal)) return ViewHelp;
        if (t.StartsWith("port:", StringComparison.Ordinal) || t.StartsWith("pcport:", StringComparison.Ordinal)) return ViewPcPort;
        if (t.StartsWith("refdetail:", StringComparison.Ordinal) || t.StartsWith("reference_detail:", StringComparison.Ordinal)) return ViewReferenceDetail;
        if (t.StartsWith("toolchain:", StringComparison.Ordinal)) return ViewToolchain;
        return t switch
        {
            "home" or "projects" or "decomps" or "pcports" or "pc_ports"
                or "projects:all" or "projects:decomps" or "projects:pcports"
                or "workspace" or "library" or "connect" or "games" => ViewHome,
            "reference" or "reference_library" or "ref" or "refs" or "projects:reference"
                or "reference:all" or "reference:decomps" or "reference:pcports" or "ref:decomps" or "ref:pcports" => ViewReferenceLibrary,
            "referencedetail" or "refdetail" or "reference_detail" => ViewReferenceDetail,
            "observer" or "obs" or "decomp" => ViewObserver,
            "pcport" or "pc_port" or "port" => ViewPcPort,
            "bugreports" or "bug_reports" or "bugs" or "reports" => ViewBugReports,
            "mods" or "mod" => ViewMods,
            "toolchain" or "toolkit" or "tools" or "settings" or "config" => ViewToolchain,
            "help" or "docs" or "guide" => ViewHelp,
            _ => null
        };
    }

    private static string NormalizeProjectsSubTab(string? raw)
        => Views.HomeWorkspaceView.NormalizeSubTab(raw);

    private static string NormalizeReferenceSubTab(string? raw)
        => Views.ReferenceLibraryWorkspaceView.NormalizeSubTab(raw);

    private void SelectPlatformTab(string platId)
    {
        if (string.Equals(platId, _activePlatformId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        if (!string.IsNullOrWhiteSpace(_selectedGameTitle))
        {
            _lastGameByPlatform[_activePlatformId] = _selectedGameTitle;
        }
        _activePlatformId = platId;
        _selectedGameTitle = _lastGameByPlatform.TryGetValue(platId, out string? prevGame) ? prevGame : null;
        UpdateSidebarVisuals();
        SyncActiveGame();
        SaveUiMemory();
    }

    public void SelectGame(string platformId, string gameTitle)
    {
        if (!string.Equals(platformId, _activePlatformId, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(_selectedGameTitle))
        {
            _lastGameByPlatform[_activePlatformId] = _selectedGameTitle;
        }
        _activePlatformId = platformId;
        _selectedGameTitle = gameTitle;
        _lastGameByPlatform[platformId] = gameTitle;
        SyncActiveGame();
        UpdateSidebarVisuals();
    }

    private void OnWorkspaceNavClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string viewId })
        {
            string? nextNorm = NormalizeViewId(viewId);
            bool resetHelpChapter = string.Equals(nextNorm, ViewHelp, StringComparison.OrdinalIgnoreCase)
                && string.Equals(_activeViewId, ViewHelp, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(HelpWorkspaceHost.ActiveTopic, "index", StringComparison.OrdinalIgnoreCase);

            if (nextNorm is not null
                && (!string.Equals(nextNorm, _activeViewId, StringComparison.OrdinalIgnoreCase)
                    || (string.Equals(nextNorm, ViewHome, StringComparison.OrdinalIgnoreCase) && _projectsSubTab != Views.HomeWorkspaceView.SubTabAll)
                    || (string.Equals(nextNorm, ViewReferenceLibrary, StringComparison.OrdinalIgnoreCase) && _referenceSubTab != Views.ReferenceLibraryWorkspaceView.SubTabAll)
                    || resetHelpChapter))
            {
                PushNavHistory();
            }
            if (string.Equals(nextNorm, ViewHome, StringComparison.OrdinalIgnoreCase))
            {
                _projectsSubTab = Views.HomeWorkspaceView.SubTabAll;
            }
            if (string.Equals(nextNorm, ViewReferenceLibrary, StringComparison.OrdinalIgnoreCase))
            {
                _referenceSubTab = Views.ReferenceLibraryWorkspaceView.SubTabAll;
            }
            if (resetHelpChapter)
            {
                HelpWorkspaceHost.SelectTopic("index");
            }
            SelectWorkspaceView(viewId, persist: true);
        }
    }

    private void OnProjectsTabClicked(object? sender, RoutedEventArgs e)
    {
        if (_activeViewId != ViewHome || _projectsSubTab != Views.HomeWorkspaceView.SubTabAll)
        {
            PushNavHistory();
        }
        _projectsSubTab = Views.HomeWorkspaceView.SubTabAll;
        SelectWorkspaceView(ViewHome, persist: true);
    }

    private void OnProjectsSubTabClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string rawSub })
        {
            string nextSub = NormalizeProjectsSubTab(rawSub);
            if (_activeViewId != ViewHome || !string.Equals(_projectsSubTab, nextSub, StringComparison.OrdinalIgnoreCase))
            {
                PushNavHistory();
            }
            _projectsSubTab = nextSub;
            SelectWorkspaceView(ViewHome, persist: true);
        }
    }

    private void OnReferenceTabClicked(object? sender, RoutedEventArgs e)
    {
        if (_activeViewId != ViewReferenceLibrary || _referenceSubTab != Views.ReferenceLibraryWorkspaceView.SubTabAll)
        {
            PushNavHistory();
        }
        _referenceSubTab = Views.ReferenceLibraryWorkspaceView.SubTabAll;
        SelectWorkspaceView(ViewReferenceLibrary, persist: true);
    }

    private void OnReferenceSubTabClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string rawSub })
        {
            string nextSub = NormalizeReferenceSubTab(rawSub);
            if (_activeViewId != ViewReferenceLibrary || !string.Equals(_referenceSubTab, nextSub, StringComparison.OrdinalIgnoreCase))
            {
                PushNavHistory();
            }
            _referenceSubTab = nextSub;
            SelectWorkspaceView(ViewReferenceLibrary, persist: true);
        }
    }

    private void OnTopbarBackClicked(object? sender, RoutedEventArgs e) => NavigateBack();

    public void NavigateBack()
    {
        if (_navHistory.Count > 0)
        {
            NavEntry prev = _navHistory.Pop();
            _isNavigatingBack = true;
            try
            {
                _projectsSubTab = prev.ProjectsSubTab;
                _referenceSubTab = prev.ReferenceSubTab;
                _activePlatformId = prev.PlatformId;
                _selectedGameTitle = prev.GameTitle;
                SyncActiveGame();
                if (!string.IsNullOrWhiteSpace(prev.ReferencePath))
                {
                    ReferenceLibraryEntry? refMatch = _referenceEntries.FirstOrDefault(r =>
                        string.Equals(r.Path, prev.ReferencePath, StringComparison.OrdinalIgnoreCase));
                    if (refMatch is not null)
                    {
                        _selectedReferenceEntry = refMatch;
                        if (string.Equals(prev.ViewId, ViewReferenceDetail, StringComparison.OrdinalIgnoreCase))
                        {
                            ReferenceDetailWorkspaceHost.Bind(refMatch, OpenExistingFolderInExplorer, CopyTextToClipboardAsync);
                        }
                    }
                }
                if (string.Equals(prev.ViewId, ViewHelp, StringComparison.OrdinalIgnoreCase))
                {
                    HelpWorkspaceHost.SelectTopic(prev.HelpTopic);
                }
                SelectWorkspaceView(prev.ViewId, persist: true);
            }
            finally
            {
                _isNavigatingBack = false;
                UpdateBackButtonState();
            }
            return;
        }

        if (string.Equals(_activeViewId, ViewReferenceDetail, StringComparison.OrdinalIgnoreCase))
        {
            SelectWorkspaceView(ViewReferenceLibrary, persist: true);
            UpdateBackButtonState();
            return;
        }

        if (string.Equals(_activeViewId, ViewHelp, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(HelpWorkspaceHost.ActiveTopic, "index", StringComparison.OrdinalIgnoreCase))
        {
            HelpWorkspaceHost.SelectTopic("index");
            UpdateBackButtonState();
            return;
        }

        if (!string.Equals(_activeViewId, ViewHome, StringComparison.OrdinalIgnoreCase))
        {
            _projectsSubTab = Views.HomeWorkspaceView.SubTabAll;
            SelectWorkspaceView(ViewHome, persist: true);
        }
        UpdateBackButtonState();
    }

    private void PushNavHistory()
    {
        if (!_isInitialized || _isNavigatingBack) return;
        var current = new NavEntry(
            _activeViewId,
            _activePlatformId,
            _selectedGameTitle,
            _projectsSubTab,
            _referenceSubTab,
            HelpWorkspaceHost.ActiveTopic,
            _selectedReferenceEntry?.Path);
        if (_navHistory.TryPeek(out var top) && top == current) return;
        if (_navHistory.Count >= 50)
        {
            var kept = _navHistory.Take(49).Reverse().ToList();
            _navHistory.Clear();
            foreach (var item in kept) _navHistory.Push(item);
        }
        _navHistory.Push(current);
        UpdateBackButtonState();
    }

    public void OpenReferenceDetail(ReferenceLibraryEntry entry, bool pushHistory = true)
    {
        if (pushHistory)
        {
            PushNavHistory();
        }
        _selectedReferenceEntry = entry;
        ReferenceDetailWorkspaceHost.Bind(entry, OpenExistingFolderInExplorer, CopyTextToClipboardAsync);
        SelectWorkspaceView(ViewReferenceDetail, persist: false);
    }

    private static bool TryExtractRefDetailQuery(string raw, out string? query)
    {
        string trimmed = raw.Trim();
        if (trimmed.StartsWith("refdetail:", StringComparison.OrdinalIgnoreCase))
        {
            query = trimmed[10..].Trim();
            return true;
        }
        if (trimmed.StartsWith("reference_detail:", StringComparison.OrdinalIgnoreCase))
        {
            query = trimmed[17..].Trim();
            return true;
        }
        query = null;
        return false;
    }

    private ReferenceLibraryEntry? FindReferenceEntryByQuery(string? query)
    {
        if (_referenceEntries.Count == 0) return null;
        if (string.IsNullOrWhiteSpace(query)) return _referenceEntries[0];
        return _referenceEntries.FirstOrDefault(e =>
                string.Equals(e.Title, query, StringComparison.OrdinalIgnoreCase)
                || string.Equals(e.RawFolderName, query, StringComparison.OrdinalIgnoreCase))
            ?? _referenceEntries.FirstOrDefault(e =>
                e.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                || e.RawFolderName.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    private void UpdateBackButtonState()
    {
        bool canGoBack = _navHistory.Count > 0 || !string.Equals(_activeViewId, ViewHome, StringComparison.OrdinalIgnoreCase);
        TopbarBackBtn.IsEnabled = canGoBack;
        TopbarBackBtn.Opacity = canGoBack ? 1.0 : 0.35;
    }

    private void OnSidebarToggleClicked(object? sender, RoutedEventArgs e)
    {
        SetSidebarCollapsed(!_sidebarCollapsed, persist: true);
    }

    public void RunInteractionSelfTest()
    {
        SelectWorkspaceView(ViewObserver, persist: false);
        foreach (IPlatformProvider p in _providers)
        {
            SelectPlatformTab(p.Id);
            IReadOnlyList<GameCanvasSnapshot> games = _gamesByPlatform.GetValueOrDefault(p.Id, []);
            for (int i = 0; i < games.Count; i++)
            {
                SelectGame(p.Id, games[i].Title);
                UpdateLayout();
                if (_activeSnapshot is null
                    || !string.Equals(_activeSnapshot.Title, games[i].Title, StringComparison.Ordinal)
                    || !string.Equals(TopbarTitleText.Text, games[i].Title, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"Expected '{games[i].Title}' on platform '{p.Id}', got '{_activeSnapshot?.Title}' / '{TopbarTitleText.Text}'.");
                }
                bool isPcIntake = string.Equals(p.Id, PlatformIds.Pc, StringComparison.OrdinalIgnoreCase)
                    && (games[i].DataSourceNote?.StartsWith("Intake snapshot:", StringComparison.OrdinalIgnoreCase) == true);
                bool kpiValid = isPcIntake
                    ? (games[i].PipelineSteps.Count == 4
                        && games[i].HeroCards.Count == 3
                        && string.Equals(games[i].HeroCards[0].Title, "Binary Intake", StringComparison.OrdinalIgnoreCase)
                        && games[i].HeroCards[1].Title.Contains("Clean Code", StringComparison.OrdinalIgnoreCase)
                        && games[i].Categories.Count == 0)
                    : (games[i].PipelineSteps.Count == 6
                        && games[i].HeroCards.Count == 3
                        && games[i].HeroCards[0].Title.StartsWith("Symbols", StringComparison.OrdinalIgnoreCase)
                        && games[i].HeroCards[1].Title.Contains("Decomp", StringComparison.OrdinalIgnoreCase)
                        && games[i].Categories.Count == 0);
                if (!kpiValid)
                {
                    throw new InvalidOperationException(
                        $"Invalid KPI layout for '{games[i].Title}' on '{p.Id}': pipelineSteps={games[i].PipelineSteps.Count}, heroCards={games[i].HeroCards.Count}.");
                }
                Console.WriteLine($"[self-test] {p.Id} -> {games[i].Title} (OK)");
            }
        }

        // Verify platform accent updates (N64 red, PC bright green)
        IPlatformProvider n64Prov = _providers.First(x => x.Id == PlatformIds.N64);
        IPlatformProvider pcProv = _providers.First(x => x.Id == PlatformIds.Pc);
        if (!string.Equals(n64Prov.AccentHex, "#EF4444", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(pcProv.AccentHex, "#22C55E", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Platform accent colors mismatch: N64={n64Prov.AccentHex}, PC={pcProv.AccentHex}.");
        }
        Console.WriteLine("[self-test] Platform colors N64=#EF4444 / PC=#22C55E (OK)");

        // Test sidebar collapse / expand + workspace switching
        SetSidebarCollapsed(true, persist: false);
        UpdateLayout();
        if (Math.Abs(SidebarPanel.Width - 64) > 0.5 || !MiniNavPanel.IsVisible || ExpandedNavPanel.IsVisible)
        {
            throw new InvalidOperationException($"Collapsed sidebar invalid width={SidebarPanel.Width}.");
        }
        SetSidebarCollapsed(false, persist: false);
        UpdateLayout();
        if (Math.Abs(SidebarPanel.Width - 176) > 0.5 || MiniNavPanel.IsVisible || !ExpandedNavPanel.IsVisible)
        {
            throw new InvalidOperationException($"Expanded sidebar invalid width={SidebarPanel.Width}.");
        }
        Console.WriteLine("[self-test] Sidebar collapse/expand 176 <-> 64 (OK)");

        _projectsSubTab = Views.HomeWorkspaceView.SubTabAll;
        SelectWorkspaceView(ViewHome, persist: false);
        UpdateLayout();
        if ((_resolvedProjects.Count > 0 && !HomeWorkspaceHost.IsProjectsTableVisible) || HomeWorkspaceHost.IsCardsViewVisible)
        {
            throw new InvalidOperationException("Projects view should display the projects table.");
        }
        if (!ProjectsSubNavPanel.IsVisible
            || ReferenceSubNavPanel.IsVisible
            || !ProjectsTopActionsPanel.IsVisible
            || NavProjectsBtn.BorderBrush == Brushes.Transparent
            || NavDecompsSubBar.Background != Brushes.Transparent
            || NavPcPortsSubBar.Background != Brushes.Transparent
            || !string.Equals(TopbarTitleText.Text, "Projects", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Projects root view should show Projects sub-nav, top connect/link buttons, hide Reference sub-nav, and highlight only Projects.");
        }

        _projectsSubTab = Views.HomeWorkspaceView.SubTabDecomps;
        BindActiveWorkspace();
        UpdateSidebarVisuals();
        UpdateLayout();
        if (!HomeWorkspaceHost.IsCardsViewVisible
            || HomeWorkspaceHost.IsProjectsTableVisible
            || ProjectsTopActionsPanel.IsVisible
            || !ProjectsSubNavPanel.IsVisible
            || NavProjectsBtn.BorderBrush != Brushes.Transparent
            || NavDecompsSubBar.Background == Brushes.Transparent
            || NavPcPortsSubBar.Background != Brushes.Transparent
            || !string.Equals(TopbarTitleText.Text, "Decomps", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Decomps sub-tab should show cards view, hide Projects top actions, keep sub-nav open, and highlight Decomps.");
        }

        _projectsSubTab = Views.HomeWorkspaceView.SubTabPcPorts;
        BindActiveWorkspace();
        UpdateSidebarVisuals();
        UpdateLayout();
        if (!HomeWorkspaceHost.IsCardsViewVisible
            || HomeWorkspaceHost.IsProjectsTableVisible
            || ProjectsTopActionsPanel.IsVisible
            || !ProjectsSubNavPanel.IsVisible
            || NavProjectsBtn.BorderBrush != Brushes.Transparent
            || NavDecompsSubBar.Background != Brushes.Transparent
            || NavPcPortsSubBar.Background == Brushes.Transparent
            || !string.Equals(TopbarTitleText.Text, "PC Ports", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("PC Ports sub-tab should show cards view, keep sub-nav open, and highlight PC Ports.");
        }

        _referenceSubTab = Views.ReferenceLibraryWorkspaceView.SubTabAll;
        SelectWorkspaceView(ViewReferenceLibrary, persist: false);
        UpdateLayout();
        if (!ReferenceLibraryWorkspaceHost.IsVisible
            || !ReferenceLibraryWorkspaceHost.IsReferenceTableVisible
            || ReferenceLibraryWorkspaceHost.IsCardsViewVisible
            || HomeWorkspaceHost.IsVisible
            || ProjectsSubNavPanel.IsVisible
            || !ReferenceSubNavPanel.IsVisible
            || NavProjectsBtn.BorderBrush != Brushes.Transparent
            || NavReferenceBtn.BorderBrush == Brushes.Transparent
            || NavRefDecompsSubBar.Background != Brushes.Transparent
            || NavRefPcPortsSubBar.Background != Brushes.Transparent
            || GamePromptBtn.IsVisible
            || GameExplorerBtn.IsVisible
            || !string.Equals(TopbarTitleText.Text, "Reference", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Reference root tab should show list table view, show Reference sub-nav, collapse Projects sub-nav, and highlight Reference.");
        }
        IReadOnlyList<string> refTitles = ReferenceLibraryWorkspaceHost.GetRenderedTitles();
        if (!refTitles.Any(t => string.Equals(t, "ICO", StringComparison.OrdinalIgnoreCase))
            || !refTitles.Any(t => string.Equals(t, "King's Field IV", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"Expected ICO and King's Field IV in Reference, got: {string.Join(", ", refTitles)}");
        }

        List<string> refListTexts = ReferenceLibraryWorkspaceHost
            .GetVisualDescendants()
            .OfType<TextBlock>()
            .Select(tb => tb.Text ?? "")
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .ToList();
        if (!refListTexts.Any(t => string.Equals(t, "Byte-matching decompilation", StringComparison.Ordinal))
            || refListTexts.Any(t => t.Contains("github.com/", StringComparison.OrdinalIgnoreCase))
            || refListTexts.Any(t => t.Contains("Open Folder →", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException("Reference list rows should display material type (Byte-matching decompilation) instead of GitHub URLs or 'Open Folder →'.");
        }

        ReferenceLibraryWorkspaceHost.SetSortMode("alphabet", ascending: true);
        IReadOnlyList<string> refAlphaAsc = ReferenceLibraryWorkspaceHost.GetRenderedTitles().ToList();
        if (!refAlphaAsc.SequenceEqual(refAlphaAsc.OrderBy(t => t, StringComparer.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Reference alphabet ascending sort check failed.");
        }
        ReferenceLibraryWorkspaceHost.ToggleSortMode("alphabet");
        IReadOnlyList<string> refAlphaDesc = ReferenceLibraryWorkspaceHost.GetRenderedTitles().ToList();
        if (ReferenceLibraryWorkspaceHost.SortAscending
            || !refAlphaDesc.SequenceEqual(refAlphaAsc.OrderByDescending(t => t, StringComparer.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Reference alphabet descending toggle check failed.");
        }
        foreach (string sortMode in new[] { "console", "size", "type", "source", "alphabet" })
        {
            ReferenceLibraryWorkspaceHost.SetSortMode(sortMode);
            if (ReferenceLibraryWorkspaceHost.GetRenderedTitles().Count != refAlphaAsc.Count)
            {
                throw new InvalidOperationException($"Reference sort mode '{sortMode}' changed rendered count.");
            }
        }
        ReferenceLibraryWorkspaceHost.SetSortMode("alphabet", ascending: true);

        _referenceSubTab = Views.ReferenceLibraryWorkspaceView.SubTabDecomps;
        BindActiveWorkspace();
        UpdateSidebarVisuals();
        UpdateLayout();
        if (!ReferenceSubNavPanel.IsVisible
            || ReferenceLibraryWorkspaceHost.IsReferenceTableVisible
            || !ReferenceLibraryWorkspaceHost.IsCardsViewVisible
            || NavReferenceBtn.BorderBrush != Brushes.Transparent
            || NavRefDecompsSubBar.Background == Brushes.Transparent
            || NavRefPcPortsSubBar.Background != Brushes.Transparent
            || !string.Equals(TopbarTitleText.Text, "Reference · Decomps", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Reference Decomps sub-tab should show cards view, keep sub-nav open, and highlight Decomps.");
        }
        List<string> refCardTexts = ReferenceLibraryWorkspaceHost
            .GetVisualDescendants()
            .OfType<TextBlock>()
            .Select(tb => tb.Text ?? "")
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .ToList();
        if (!refCardTexts.Any(t => string.Equals(t, "Byte-matching decompilation", StringComparison.Ordinal))
            || refCardTexts.Any(t => t.Contains("github.com/", StringComparison.OrdinalIgnoreCase))
            || refCardTexts.Any(t => t.Contains("Open Folder →", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException("Reference Decomps cards should display material type (Byte-matching decompilation) instead of GitHub URLs or 'Open Folder →'.");
        }
        IReadOnlyList<string> refDecompTitles = ReferenceLibraryWorkspaceHost.GetRenderedTitles().ToList();
        if (!refDecompTitles.Any(t => string.Equals(t, "ICO", StringComparison.OrdinalIgnoreCase))
            || !refDecompTitles.Any(t => string.Equals(t, "King's Field IV", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"Expected ICO and King's Field IV in Reference Decomps, got: {string.Join(", ", refDecompTitles)}");
        }

        ReferenceLibraryEntry icoRef = _referenceEntries.First(r => string.Equals(r.Title, "ICO", StringComparison.OrdinalIgnoreCase));
        ReferenceLibraryEntry kfivRef = _referenceEntries.First(r => string.Equals(r.Title, "King's Field IV", StringComparison.OrdinalIgnoreCase));
        if (!string.Equals(icoRef.MaterialType, "Byte-matching decompilation", StringComparison.Ordinal)
            || !string.Equals(kfivRef.MaterialType, "Byte-matching decompilation", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Expected Byte-matching decompilation material types, got '{icoRef.MaterialType}' and '{kfivRef.MaterialType}'.");
        }

        _navHistory.Clear();
        OpenReferenceDetail(icoRef);
        UpdateLayout();
        if (!ReferenceDetailWorkspaceHost.IsVisible
            || ReferenceLibraryWorkspaceHost.IsVisible
            || !ReferenceSubNavPanel.IsVisible
            || ProjectsSubNavPanel.IsVisible
            || GamePromptBtn.IsVisible
            || GameExplorerBtn.IsVisible
            || !string.Equals(TopbarTitleText.Text, "ICO", StringComparison.Ordinal)
            || ReferenceDetailWorkspaceHost.CurrentReport is null
            || !ReferenceDetailWorkspaceHost.CurrentReport.HasProgressData
            || (ReferenceDetailWorkspaceHost.CurrentReport.MatchedFunctions ?? 0) <= 0
            || ReferenceDetailWorkspaceHost.CurrentReport.TopDirectories.Count == 0)
        {
            throw new InvalidOperationException("Reference detail appraisal view check failed for ICO.");
        }

        OpenReferenceDetail(kfivRef);
        UpdateLayout();
        if (!ReferenceDetailWorkspaceHost.IsVisible
            || !string.Equals(TopbarTitleText.Text, "King's Field IV", StringComparison.Ordinal)
            || ReferenceDetailWorkspaceHost.CurrentReport is null
            || !ReferenceDetailWorkspaceHost.CurrentReport.HasProgressData
            || (ReferenceDetailWorkspaceHost.CurrentReport.MatchedFunctions ?? 0) <= 0
            || ReferenceDetailWorkspaceHost.CurrentReport.TopDirectories.Count == 0)
        {
            throw new InvalidOperationException("Reference detail appraisal view check failed for King's Field IV.");
        }

        NavigateBack();
        UpdateLayout();
        if (!ReferenceDetailWorkspaceHost.IsVisible || !string.Equals(TopbarTitleText.Text, "ICO", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Back from King's Field IV reference detail should return to ICO reference detail.");
        }
        NavigateBack();
        UpdateLayout();
        if (!ReferenceLibraryWorkspaceHost.IsVisible || ReferenceDetailWorkspaceHost.IsVisible)
        {
            throw new InvalidOperationException("Back from ICO reference detail should return to Reference list.");
        }

        // Verify PC port reference appraisal & rendering in an isolated temp folder (never touching reference_library/).
        string tempPortDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"golem_ref_port_test_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(System.IO.Path.Combine(tempPortDir, "src", "renderer"));
            File.WriteAllText(System.IO.Path.Combine(tempPortDir, "README.md"), "# Sample Native Port\n\nA native PC port powered by SDL2, Vulkan, and Dear ImGui.\n");
            File.WriteAllText(System.IO.Path.Combine(tempPortDir, "CMakeLists.txt"), "cmake_minimum_required(VERSION 3.20)\nproject(sample_port)\nfind_package(SDL2 REQUIRED)\nfind_package(Vulkan REQUIRED)\nadd_executable(sample_port src/main.cpp)\n");
            File.WriteAllText(System.IO.Path.Combine(tempPortDir, "src", "main.cpp"), "int main() { return 0; }\n");
            File.WriteAllText(System.IO.Path.Combine(tempPortDir, "src", "renderer", "vk_present.cpp"), "void present_vk() {}\n");

            ReferenceLibraryEntry syntheticPort = WorkspaceRegistryService.InspectReferenceFolder(tempPortDir, labelOverride: "Sample Port", categoryHint: "pc_port", platformOverride: PlatformIds.Ps2);
            ReferenceAppraisalReport syntheticReport = ReferenceAppraisalService.Appraise(syntheticPort);
            if (!string.Equals(syntheticPort.MaterialType, "Native PC port", StringComparison.Ordinal)
                || syntheticReport.PortArchitectureHighlights.Count == 0)
            {
                throw new InvalidOperationException("PC port reference appraisal did not detect Native PC port architecture highlights.");
            }
            ReferenceDetailWorkspaceHost.Bind(syntheticPort, null, null);
            UpdateLayout();
            Console.WriteLine("[self-test] Reference appraisal (Decomp + PC Port) (OK)");
        }
        finally
        {
            try { if (Directory.Exists(tempPortDir)) Directory.Delete(tempPortDir, recursive: true); } catch { }
        }
        _navHistory.Clear();
        _referenceSubTab = Views.ReferenceLibraryWorkspaceView.SubTabAll;
        SelectWorkspaceView(ViewReferenceLibrary, persist: false);
        UpdateLayout();
        if (!ReferenceTopActionsPanel.IsVisible)
        {
            throw new InvalidOperationException("Reference root view should show ReferenceTopActionsPanel in the topbar.");
        }

        _referenceSubTab = Views.ReferenceLibraryWorkspaceView.SubTabPcPorts;
        BindActiveWorkspace();
        UpdateSidebarVisuals();
        UpdateLayout();
        if (!ReferenceSubNavPanel.IsVisible
            || ReferenceTopActionsPanel.IsVisible
            || ReferenceLibraryWorkspaceHost.IsReferenceTableVisible
            || !ReferenceLibraryWorkspaceHost.IsCardsViewVisible
            || NavReferenceBtn.BorderBrush != Brushes.Transparent
            || NavRefDecompsSubBar.Background != Brushes.Transparent
            || NavRefPcPortsSubBar.Background == Brushes.Transparent
            || !string.Equals(TopbarTitleText.Text, "Reference · PC Ports", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Reference PC Ports sub-tab should show cards view, keep sub-nav open, hide ReferenceTopActionsPanel, and highlight PC Ports.");
        }

        IReadOnlyList<string> refPcPortTitles = ReferenceLibraryWorkspaceHost.GetRenderedTitles().ToList();
        if (refDecompTitles.Intersect(refPcPortTitles, StringComparer.OrdinalIgnoreCase).Any()
            || refDecompTitles.Count + refPcPortTitles.Count != _referenceEntries.Count)
        {
            throw new InvalidOperationException(
                $"Reference Decomps ({refDecompTitles.Count}) and PC Ports ({refPcPortTitles.Count}) must partition {_referenceEntries.Count} entries with zero overlap.");
        }
        if (_referenceEntries.Any(e => string.Equals(e.Title, "Silent Hill PC", StringComparison.OrdinalIgnoreCase))
            && (!refPcPortTitles.Any(t => string.Equals(t, "Silent Hill PC", StringComparison.OrdinalIgnoreCase))
                || refDecompTitles.Any(t => string.Equals(t, "Silent Hill PC", StringComparison.OrdinalIgnoreCase))))
        {
            throw new InvalidOperationException("Silent Hill PC should appear strictly in Reference PC Ports, never in Reference Decomps.");
        }
        if (_referenceEntries.Any(e => string.Equals(e.Title, "Silent Hill", StringComparison.OrdinalIgnoreCase))
            && (!refDecompTitles.Any(t => string.Equals(t, "Silent Hill", StringComparison.OrdinalIgnoreCase))
                || refPcPortTitles.Any(t => string.Equals(t, "Silent Hill", StringComparison.OrdinalIgnoreCase))))
        {
            throw new InvalidOperationException("Silent Hill should appear strictly in Reference Decomps, never in Reference PC Ports.");
        }

        foreach (string v in new[] { ViewToolchain, ViewBugReports, ViewMods, ViewHelp })
        {
            SelectWorkspaceView(v, persist: false);
            UpdateLayout();
            if (!ProjectsSubNavPanel.IsVisible || ReferenceSubNavPanel.IsVisible)
            {
                throw new InvalidOperationException($"View '{v}' should keep Projects sub-nav open and Reference sub-nav collapsed.");
            }
            if (v == ViewMods && (!ModsWorkspaceHost.IsVisible || !string.Equals(TopbarTitleText.Text, "Mods", StringComparison.Ordinal) || GamePromptBtn.IsVisible || GameExplorerBtn.IsVisible))
            {
                throw new InvalidOperationException("Mods view should display ModsWorkspaceHost with 'Mods' topbar title and hide game action buttons.");
            }
        }

        _referenceSubTab = Views.ReferenceLibraryWorkspaceView.SubTabAll;
        _projectsSubTab = Views.HomeWorkspaceView.SubTabAll;
        SelectWorkspaceView(ViewHome, persist: false);
        BindActiveWorkspace();

        HomeWorkspaceHost.SetSortMode("alphabet", ascending: true);
        IReadOnlyList<string> alphaAsc = HomeWorkspaceHost.GetRenderedTitles().ToList();
        if (!alphaAsc.SequenceEqual(alphaAsc.OrderBy(t => t, StringComparer.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"Home alphabet ascending sort check failed ({alphaAsc.Count} items).");
        }
        HomeWorkspaceHost.ToggleSortMode("alphabet");
        IReadOnlyList<string> alphaDesc = HomeWorkspaceHost.GetRenderedTitles().ToList();
        if (HomeWorkspaceHost.SortAscending
            || !alphaDesc.SequenceEqual(alphaAsc.OrderByDescending(t => t, StringComparer.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"Home alphabet descending toggle check failed ({alphaDesc.Count} items).");
        }
        foreach (string sortMode in new[] { "console", "size", "completion", "port", "alphabet" })
        {
            HomeWorkspaceHost.SetSortMode(sortMode);
            if (HomeWorkspaceHost.GetRenderedTitles().Count != alphaAsc.Count)
            {
                throw new InvalidOperationException($"Home sort '{sortMode}' changed project count.");
            }
            HomeWorkspaceHost.ToggleSortMode(sortMode);
            if (HomeWorkspaceHost.GetRenderedTitles().Count != alphaAsc.Count)
            {
                throw new InvalidOperationException($"Home sort toggle '{sortMode}' changed project count.");
            }
        }
        HomeWorkspaceHost.SetSortMode("alphabet", ascending: true);
        Console.WriteLine($"[self-test] Home spreadsheet sort modes Project/Console/Size/DecompReady/PcPorted ({alphaAsc.Count} items) (OK)");

        if (_resolvedProjects.Count > 0)
        {
            UpdateLayout();
            Button? firstPortCellBtn = HomeWorkspaceHost.GetVisualDescendants()
                .OfType<Button>()
                .FirstOrDefault(b => b.Classes.Contains("projectPortCellBtn"));
            if (firstPortCellBtn is null)
            {
                throw new InvalidOperationException("Expected at least one projectPortCellBtn in Projects table.");
            }
            firstPortCellBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UpdateLayout();
            if (_activeViewId != ViewPcPort || !PortWorkspaceHost.IsVisible)
            {
                throw new InvalidOperationException($"Clicking PC Port cell should open ViewPcPort, got '{_activeViewId}'.");
            }
            SelectWorkspaceView(ViewHome, persist: false);
            UpdateLayout();
            Console.WriteLine("[self-test] Projects table PC Ported cell -> ViewPcPort (OK)");
        }

        foreach (string topic in new[] { "glossary", "pcport", "publish", "process", "pcgames", "index" })
        {
            HelpWorkspaceHost.SelectTopic(topic);
            if (!string.Equals(HelpWorkspaceHost.ActiveTopic, topic, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Help topic '{topic}' failed.");
            }
        }
        Console.WriteLine("[self-test] Help workspace index + 5 chapters (OK)");

        foreach (string scope in new[] { "shared", "pc", "n64", "ps1", "ps2", "agents" })
        {
            SettingsWorkspaceHost.SelectScope(scope);
            if (!string.Equals(SettingsWorkspaceHost.ActiveScopeId, scope, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Settings toolchain scope '{scope}' failed.");
            }
        }
        if (!SettingsWorkspaceHost.IsAgentsPanelVisible || SettingsWorkspaceHost.IsToolchainCardsPanelVisible)
        {
            throw new InvalidOperationException("Toolchain Agents tab should display AI Agent Guide & Live Context panel without tool cards.");
        }
        if (SettingsWorkspaceHost.AgentDocsCardCount < 8 || SettingsWorkspaceHost.AgentPromptsCardCount < 4)
        {
            throw new InvalidOperationException($"Toolchain Agents tab should list all agent docs (>=8) and prompt generators (>=4), got docs={SettingsWorkspaceHost.AgentDocsCardCount}, prompts={SettingsWorkspaceHost.AgentPromptsCardCount}.");
        }
        SettingsWorkspaceHost.SelectScope("shared");
        ToolchainManagerService.RunSelfTestImportRoundTrip();
        ToolchainManagerService.RunSelfTestExternalLinkRoundTrip();
        WorkspaceRegistryService.RunSelfTest();
        PcGameDeployService.RunSelfTest();
        _ = new ToolchainManagerService().GetMissingRequiredForPlatform(PlatformIds.N64, _hubRoot);
        Console.WriteLine("[self-test] Toolchain 5 scopes + Agents tab + ZIP import + External link + Workspace registry + PC Deploy (OK)");

        // Verify Home empty state when zero projects exist
        var emptyMap = _providers.ToDictionary(p => p.Id, _ => (IReadOnlyList<GameCanvasSnapshot>)Array.Empty<GameCanvasSnapshot>());
        HomeWorkspaceHost.Bind(emptyMap, Views.HomeWorkspaceView.SubTabAll, _hubRoot, (_, _, _) => { });
        if (!HomeWorkspaceHost.IsEmptyStateVisible)
        {
            throw new InvalidOperationException("HomeWorkspaceView empty state did not show when 0 games were bound.");
        }

        // Verify disconnected row UI: shows "Disconnected" (without "ROM moved or unplugged"), only "Reconnect?" inline, plus right-click menu
        var discMap = _providers.ToDictionary(p => p.Id, _ => (IReadOnlyList<GameCanvasSnapshot>)Array.Empty<GameCanvasSnapshot>());
        discMap[PlatformIds.N64] = new[]
        {
            new GameCanvasSnapshot
            {
                PlatformId = PlatformIds.N64,
                Title = "SelfTest Disconnected Game",
                IsRomDisconnected = true
            }
        };
        string? openedViewFromMenu = null;
        bool discGameOpened = false;
        bool discReconnectInvoked = false;
        bool discDeleteInvoked = false;
        bool discExplorerInvoked = false;
        HomeWorkspaceHost.Bind(
            discMap,
            Views.HomeWorkspaceView.SubTabAll,
            _hubRoot,
            (_, _, destView) =>
            {
                discGameOpened = true;
                openedViewFromMenu = destView;
            },
            onReconnectRom: _ => discReconnectInvoked = true,
            onDeleteRom: _ => discDeleteInvoked = true,
            onViewInExplorer: _ => discExplorerInvoked = true);
        UpdateLayout();

        List<TextBlock> discTexts = HomeWorkspaceHost.GetVisualDescendants().OfType<TextBlock>().ToList();
        if (discTexts.Any(t => (t.Text ?? "").Contains("ROM moved or unplugged", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Disconnected row still shows 'ROM moved or unplugged'.");
        }
        if (!discTexts.Any(t => string.Equals(t.Text, "Disconnected", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException("Disconnected row did not render 'Disconnected'.");
        }
        List<Button> discButtons = HomeWorkspaceHost.GetVisualDescendants().OfType<Button>().ToList();
        Button? discReconnectBtn = discButtons.FirstOrDefault(b => Equals(b.Content, "Reconnect?"));
        Button? discDeleteBtn = discButtons.FirstOrDefault(b => Equals(b.Content, "Delete"));
        if (discReconnectBtn is null || discDeleteBtn is not null)
        {
            throw new InvalidOperationException("Disconnected row should show only 'Reconnect?' inline and no inline 'Delete' button.");
        }
        discReconnectBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UpdateLayout();
        if (!discReconnectInvoked || discGameOpened)
        {
            throw new InvalidOperationException($"Disconnected Reconnect? click check failed (reconnect={discReconnectInvoked}, gameOpened={discGameOpened}).");
        }

        Button? discRowBtn = discButtons.FirstOrDefault(b => b.Classes.Contains("projectRowBtn"));
        List<MenuItem> menuItems = discRowBtn?.ContextMenu?.ItemsSource?.OfType<MenuItem>().ToList() ?? [];
        MenuItem? miDecomp = menuItems.FirstOrDefault(m => Equals(m.Header, "Decomp Status"));
        MenuItem? miPcPort = menuItems.FirstOrDefault(m => Equals(m.Header, "PC Port Status"));
        MenuItem? miExplorer = menuItems.FirstOrDefault(m => Equals(m.Header, "View in Explorer"));
        MenuItem? miDelete = menuItems.FirstOrDefault(m => Equals(m.Header, "Delete"));
        if (miDecomp is null || miPcPort is null || miExplorer is null || miDelete is null)
        {
            throw new InvalidOperationException("Project row ContextMenu is missing one or more required items (Decomp Status, PC Port Status, View in Explorer, Delete).");
        }

        miDecomp.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        if (!string.Equals(openedViewFromMenu, ViewObserver, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"ContextMenu 'Decomp Status' expected '{ViewObserver}', got '{openedViewFromMenu}'.");
        }
        miPcPort.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        if (!string.Equals(openedViewFromMenu, ViewPcPort, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"ContextMenu 'PC Port Status' expected '{ViewPcPort}', got '{openedViewFromMenu}'.");
        }
        miExplorer.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        if (!discExplorerInvoked)
        {
            throw new InvalidOperationException("ContextMenu 'View in Explorer' did not invoke explorer callback.");
        }
        miDelete.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        if (!discDeleteInvoked)
        {
            throw new InvalidOperationException("ContextMenu 'Delete' did not invoke delete callback.");
        }
        Console.WriteLine("[self-test] Home disconnected row ('Disconnected', 'Reconnect?') + right-click ContextMenu (OK)");

        BindActiveWorkspace();
        if (_resolvedProjects.Count > 0 && HomeWorkspaceHost.IsEmptyStateVisible)
        {
            throw new InvalidOperationException("HomeWorkspaceView empty state remained visible with projects present.");
        }
        Console.WriteLine("[self-test] Home empty state toggle (OK)");

        if (NormalizeViewId("settings") != ViewToolchain || NormalizeViewId("toolkit") != ViewToolchain || NormalizeViewId("workspace") != ViewHome)
        {
            throw new InvalidOperationException("View alias normalization failed for settings/toolkit/workspace.");
        }

        foreach (string v in new[] { ViewHome, ViewReferenceLibrary, ViewPcPort, ViewBugReports, ViewMods, ViewToolchain, ViewHelp, ViewObserver })
        {
            SelectWorkspaceView(v, persist: false);
            UpdateLayout();
        }
        if (!PlatformViewHost.IsVisible || HomeWorkspaceHost.IsVisible || ReferenceLibraryWorkspaceHost.IsVisible || PortWorkspaceHost.IsVisible || BugReportsWorkspaceHost.IsVisible || ModsWorkspaceHost.IsVisible || SettingsWorkspaceHost.IsVisible || HelpWorkspaceHost.IsVisible || ProjectsTopActionsPanel.IsVisible || ReferenceTopActionsPanel.IsVisible)
        {
            throw new InvalidOperationException("Workspace view visibility switch failed.");
        }
        Console.WriteLine("[self-test] Workspace views Projects/Reference/Observer/PCPort/BugReports/Mods/Toolchain/Help (OK)");

        SelectPlatformTab(PlatformIds.Ps2);
        IReadOnlyList<GameCanvasSnapshot> ps2Games = _gamesByPlatform[PlatformIds.Ps2];
        if (ps2Games.Count > 0)
        {
            int FindPs2(string name)
            {
                for (int i = 0; i < ps2Games.Count; i++)
                    if (ps2Games[i].Title.Contains(name, StringComparison.OrdinalIgnoreCase))
                        return i;
                throw new InvalidOperationException($"Missing PS2 game '{name}'");
            }

            if (ps2Games.Any(g => g.Title.Contains("King's Field 4", StringComparison.OrdinalIgnoreCase))
                && ps2Games.Any(g => g.Title.Contains("Eternal Ring", StringComparison.OrdinalIgnoreCase))
                && ps2Games.Any(g => g.Title.Contains("Shadow Tower Abyss", StringComparison.OrdinalIgnoreCase)))
            {
                foreach (string target in new[] { "Eternal Ring", "King's Field 4", "Shadow Tower Abyss", "King's Field 4" })
                {
                    int idx = FindPs2(target);
                    SelectGame(PlatformIds.Ps2, ps2Games[idx].Title);
                    UpdateLayout();
                    if (!string.Equals(_activeSnapshot?.Title, ps2Games[idx].Title, StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException($"Switch to '{target}' failed: title was '{_activeSnapshot?.Title}'.");
                    }
                }

                ScanAndRenderAll(followStateFile: false);
                UpdateLayout();
                if (_activeSnapshot?.Title?.Contains("King's Field 4", StringComparison.OrdinalIgnoreCase) != true)
                {
                    throw new InvalidOperationException($"Refresh lost active game '{_activeSnapshot?.Title}'.");
                }
                Console.WriteLine($"[self-test] Refresh preserved '{_activeSnapshot.Title}' (OK)");

                // Verify per-platform last-game recall (PS2 King's Field 4 -> PC Kabus 22 -> PS2 restores King's Field 4)
                SelectPlatformTab(PlatformIds.Pc);
                IReadOnlyList<GameCanvasSnapshot> pcGames = _gamesByPlatform[PlatformIds.Pc];
                GameCanvasSnapshot? kabus = pcGames.FirstOrDefault(g => g.Title.Contains("Kabus 22", StringComparison.OrdinalIgnoreCase));
                if (kabus is not null)
                {
                    SelectGame(PlatformIds.Pc, kabus.Title);
                    UpdateLayout();
                }
                SelectPlatformTab(PlatformIds.Ps2);
                UpdateLayout();
                if (!string.Equals(_activeSnapshot?.Title, "King's Field 4", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"Expected per-platform recall 'King's Field 4', got '{_activeSnapshot?.Title}'.");
                }
                Console.WriteLine($"[self-test] Per-platform recall -> {_activeSnapshot?.Title} (OK)");
            }

            // Verify clicking steps 0..4 swaps the detail workspace properly when legacy games are present
            foreach (string stepGame in new[] { "Evergrace", "Eternal Ring" })
            {
                if (!ps2Games.Any(g => g.Title.Contains(stepGame, StringComparison.OrdinalIgnoreCase))) continue;
                int idx = FindPs2(stepGame);
                SelectGame(PlatformIds.Ps2, ps2Games[idx].Title);
                SelectWorkspaceView(ViewObserver, persist: false);
                UpdateLayout();
                Views.KfCanvasView canvas = GetActiveCanvas()
                    ?? throw new InvalidOperationException("Active platform view does not expose KfCanvasView.");

                bool[] expectUnits = [false, true, false, true, true];
                for (int s = 0; s < 5; s++)
                {
                    canvas.SelectStep(s, userInitiated: true);
                    UpdateLayout();
                    if (canvas.ActiveStepIndex != s || canvas.IsUnitsTableVisible != expectUnits[s] || canvas.IsPortCapsVisible)
                    {
                        throw new InvalidOperationException($"Step {s} drilldown failed on '{stepGame}': active={canvas.ActiveStepIndex}, units={canvas.IsUnitsTableVisible}, portCaps={canvas.IsPortCapsVisible}, title='{_activeSnapshot?.Title}', detailKind='{canvas.ActiveDetailKind}'.");
                    }
                }
                Console.WriteLine($"[self-test] Step 0..4 drilldown '{stepGame}' (OK)");
            }
        }

        // Verify atomic SaveUiMemory / TryLoadUiMemory round-trip using temp file
        string tmpMemPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"golem_memtest_{Guid.NewGuid():N}.json");
        try
        {
            bool origColl = _sidebarCollapsed;
            string origView = _activeViewId;
            string origPlat = _activePlatformId;
            string? origGame = _selectedGameTitle;
            _sidebarCollapsed = true;
            _activeViewId = ViewPcPort;
            _activePlatformId = PlatformIds.Ps2;
            _selectedGameTitle = "MemoryTestGame";
            SaveUiMemory(tmpMemPath);
            _sidebarCollapsed = origColl;
            _activeViewId = origView;
            _activePlatformId = origPlat;
            _selectedGameTitle = origGame;

            ObserverUiMemory? loaded = TryLoadUiMemory(tmpMemPath);
            if (loaded is null
                || !string.Equals(loaded.ActivePlatform, PlatformIds.Ps2, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(loaded.ActiveGame, "MemoryTestGame", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(loaded.ActiveView, ViewPcPort, StringComparison.OrdinalIgnoreCase)
                || !loaded.SidebarCollapsed)
            {
                throw new InvalidOperationException("SaveUiMemory / TryLoadUiMemory round-trip verification failed.");
            }
            Console.WriteLine("[self-test] UI memory round-trip (OK)");
        }
        finally
        {
            try { if (File.Exists(tmpMemPath)) File.Delete(tmpMemPath); } catch { }
        }

        // Verify contextual topbar GamePromptBtn & GameExplorerBtn across Decomp, PC Port, and Home views
        SelectWorkspaceView(ViewObserver, persist: false);
        UpdateLayout();
        if ((_activeSnapshot is not null && !GamePromptBtn.IsVisible)
            || (_activeSnapshot is null && GamePromptBtn.IsVisible))
        {
            throw new InvalidOperationException("GamePromptBtn visibility did not match active snapshot in Decomp view.");
        }
        if ((_activeSnapshot is not null && !GameExplorerBtn.IsVisible)
            || (_activeSnapshot is null && GameExplorerBtn.IsVisible))
        {
            throw new InvalidOperationException("GameExplorerBtn visibility did not match active snapshot in Decomp view.");
        }
        if (_activeSnapshot is not null && !string.Equals(GamePromptText.Text, "Generate Decomp Prompt", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Expected 'Generate Decomp Prompt' in Decomp view, got '{GamePromptText.Text}'.");
        }
        if (_activeSnapshot is not null && !string.Equals(GameExplorerText.Text, "View Decomp in Explorer", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Expected 'View Decomp in Explorer' in Decomp view, got '{GameExplorerText.Text}'.");
        }
        SelectWorkspaceView(ViewPcPort, persist: false);
        UpdateLayout();
        if (_activeSnapshot is not null && (!GamePromptBtn.IsVisible || !string.Equals(GamePromptText.Text, "Generate PC Port Prompt", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException($"Expected visible 'Generate PC Port Prompt' in PC Port view, got visible={GamePromptBtn.IsVisible}, text='{GamePromptText.Text}'.");
        }
        if (_activeSnapshot is not null && (!GameExplorerBtn.IsVisible || !string.Equals(GameExplorerText.Text, "View PC Port in Explorer", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException($"Expected visible 'View PC Port in Explorer' in PC Port view, got visible={GameExplorerBtn.IsVisible}, text='{GameExplorerText.Text}'.");
        }
        FullRunPromptService.RunSelfTest(_hubRoot, _toolchainService);
        Console.WriteLine("[self-test] FullRunPromptService & Topbar Decomp/PC Port prompt + explorer buttons (OK)");
        SelectWorkspaceView(ViewHome, persist: false);
        UpdateLayout();
        if (GamePromptBtn.IsVisible || GameExplorerBtn.IsVisible)
        {
            throw new InvalidOperationException("GamePromptBtn and GameExplorerBtn should be hidden in Home view.");
        }
        SelectWorkspaceView(ViewObserver, persist: false);
        UpdateLayout();
        Console.WriteLine("[self-test] Topbar GamePromptBtn & GameExplorerBtn visibility & context switch (OK)");

        // Verify honest progress metrics when legacy hub games are present
        GameCanvasSnapshot? bh = _gamesByPlatform.GetValueOrDefault(PlatformIds.N64, [])
            .FirstOrDefault(g => g.Title.Contains("Body Harvest", StringComparison.OrdinalIgnoreCase));
        if (bh is not null
            && (bh.PipelineSteps[2].Percent >= 5.0
                || bh.PipelineSteps[3].Percent >= 5.0
                || bh.PipelineSteps[4].Percent >= 5.0
                || bh.PipelineSteps[5].Percent >= 5.0))
        {
            throw new InvalidOperationException(
                $"Honest N64 Body Harvest check failed: step2={bh.PipelineSteps[2].Percent}, step3={bh.PipelineSteps[3].Percent}, step4={bh.PipelineSteps[4].Percent}, step5={bh.PipelineSteps[5].Percent}.");
        }
        GameCanvasSnapshot? dw = _gamesByPlatform.GetValueOrDefault(PlatformIds.Ps2, [])
            .FirstOrDefault(g => g.Title.Contains("Darkwatch", StringComparison.OrdinalIgnoreCase));
        if (dw is not null
            && (dw.PipelineSteps[3].Percent >= 5.0
                || dw.PipelineSteps[4].Percent >= 5.0
                || dw.PipelineSteps[5].Percent >= 5.0
                || (dw.PortReport?.PortPercent ?? 0.0) != 0.0))
        {
            throw new InvalidOperationException(
                $"Honest PS2 Darkwatch check failed: step3={dw.PipelineSteps[3].Percent}, step4={dw.PipelineSteps[4].Percent}, step5={dw.PipelineSteps[5].Percent}, port={dw.PortReport?.PortPercent ?? 0.0}.");
        }
        GameCanvasSnapshot? ico = _gamesByPlatform.GetValueOrDefault(PlatformIds.Ps2, [])
            .FirstOrDefault(g => string.Equals(g.Title, "ICO", StringComparison.OrdinalIgnoreCase));
        if (ico is not null && ico.PipelineSteps[4].Percent < 99.9)
        {
            throw new InvalidOperationException($"ICO ref check failed: step4={ico.PipelineSteps[4].Percent}.");
        }
        Console.WriteLine("[self-test] Honest progress bounds check (OK)");

        // Verify topbar Back button navigation stack (Home -> Observer -> Settings -> Back -> Back)
        _navHistory.Clear();
        bool origInit = _isInitialized;
        _isInitialized = true;
        try
        {
            SelectWorkspaceView(ViewHome, persist: false);
            PushNavHistory();
            SelectWorkspaceView(ViewObserver, persist: false);
            PushNavHistory();
            SelectWorkspaceView(ViewSettings, persist: false);
            NavigateBack();
            if (_activeViewId != ViewObserver)
            {
                throw new InvalidOperationException($"First Back expected '{ViewObserver}', got '{_activeViewId}'.");
            }
            NavigateBack();
            if (_activeViewId != ViewHome)
            {
                throw new InvalidOperationException($"Second Back expected '{ViewHome}', got '{_activeViewId}'.");
            }
            SelectWorkspaceView(ViewHelp, persist: false);
            HelpWorkspaceHost.SelectTopic("index");
            PushNavHistory();
            HelpWorkspaceHost.SelectTopic("process");
            NavigateBack();
            if (_activeViewId != ViewHelp || !string.Equals(HelpWorkspaceHost.ActiveTopic, "index", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Help Back expected '{ViewHelp}:index', got '{_activeViewId}:{HelpWorkspaceHost.ActiveTopic}'.");
            }
            Console.WriteLine("[self-test] Topbar Back navigation stack Home -> Observer -> Settings & Help chapter back (OK)");
        }
        finally
        {
            _isInitialized = origInit;
            _navHistory.Clear();
        }
    }

    private void OnWindowPositionChanged(object? sender, PixelPointEventArgs e)
    {
        if (WindowState == WindowState.Normal && e.Point.X > -10000 && e.Point.Y > -10000)
        {
            _lastNormalPosition = e.Point;
        }
    }

    private void OnWindowResized(object? sender, WindowResizedEventArgs e)
    {
        if (WindowState == WindowState.Normal && e.ClientSize.Width >= MinWidth && e.ClientSize.Height >= MinHeight)
        {
            double w = !double.IsNaN(Width) && Width >= MinWidth ? Width : e.ClientSize.Width;
            double h = !double.IsNaN(Height) && Height >= MinHeight ? Height : e.ClientSize.Height;
            _lastNormalSize = new Size(w, h);
        }
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (WindowState == WindowState.Normal)
        {
            if (Position.X > -10000 && Position.Y > -10000)
            {
                _lastNormalPosition = Position;
            }
            if (!double.IsNaN(Width) && !double.IsNaN(Height) && Width >= MinWidth && Height >= MinHeight)
            {
                _lastNormalSize = new Size(Width, Height);
            }
        }
        SaveUiMemory();
    }

    private bool IsWindowPointVisible(int x, int y)
    {
        var probe = new PixelPoint(x + 80, y + 20);
        try
        {
            foreach (var screen in Screens.All)
            {
                if (screen.WorkingArea.Contains(probe))
                {
                    return true;
                }
            }
        }
        catch { }
        return false;
    }

    private static ObserverUiMemory? TryLoadUiMemory(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<ObserverUiMemory>(File.ReadAllText(path));
        }
        catch
        {
            return null;
        }
    }

    private void SaveUiMemory(string? overridePath = null)
    {
        if (overridePath is null && (_isHeadlessOrTest || !_isInitialized))
        {
            return;
        }

        string targetPath = overridePath ?? _uiMemoryFilePath;
        try
        {
            string? dir = System.IO.Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            if (!string.IsNullOrWhiteSpace(_selectedGameTitle))
            {
                _lastGameByPlatform[_activePlatformId] = _selectedGameTitle;
            }

            string persistedView = string.Equals(_activeViewId, ViewReferenceDetail, StringComparison.OrdinalIgnoreCase)
                ? ViewReferenceLibrary
                : _activeViewId;
            var memory = new ObserverUiMemory
            {
                ActivePlatform = _activePlatformId,
                ActiveGame = _selectedGameTitle,
                ActiveView = persistedView,
                ActiveProjectsSubTab = _projectsSubTab,
                ActiveReferenceSubTab = _referenceSubTab,
                SidebarCollapsed = _sidebarCollapsed,
                LastGameByPlatform = new Dictionary<string, string>(_lastGameByPlatform, StringComparer.OrdinalIgnoreCase),
                WindowX = _lastNormalPosition?.X,
                WindowY = _lastNormalPosition?.Y,
                WindowWidth = _lastNormalSize?.Width,
                WindowHeight = _lastNormalSize?.Height,
                SavedAtUtc = DateTime.UtcNow.ToString("O")
            };

            string tmpPath = targetPath + ".tmp";
            File.WriteAllText(tmpPath, JsonSerializer.Serialize(memory, MemoryJsonOptions) + "\n");
            File.Move(tmpPath, targetPath, overwrite: true);
        }
        catch { }
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Handled || IsInteractiveTitleBarTarget(e.Source)) return;
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
    }

    private bool IsInteractiveTitleBarTarget(object? source)
    {
        if (source is not Visual v) return false;
        for (Visual? cur = v; cur is not null; cur = cur.GetVisualParent())
        {
            if (cur is Button or TextBox or ScrollViewer or Avalonia.Controls.Primitives.SelectingItemsControl)
            {
                return true;
            }
            if (cur is StyledElement { TemplatedParent: Button or TextBox or Avalonia.Controls.Primitives.SelectingItemsControl })
            {
                return true;
            }
            if (cur is Control { Parent: Button })
            {
                return true;
            }
        }
        return false;
    }

    private void OnMinimizeClicked(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeRestoreClicked(object? sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClicked(object? sender, RoutedEventArgs e) => Close();

    private Views.KfCanvasView? GetActiveCanvas()
        => PlatformViewHost.Content switch
        {
            Views.ICanvasHost host => host.CanvasView,
            Views.KfCanvasView canvas => canvas,
            _ => null
        };

    private async Task AddReferenceFolderInteractiveAsync()
    {
        try
        {
            TopLevel? top = TopLevel.GetTopLevel(this);
            if (top?.StorageProvider is null) return;
            IStorageFolder? suggested = Directory.Exists(_workspaceRegistry.ReferenceLibraryRoot)
                ? await top.StorageProvider.TryGetFolderFromPathAsync(_workspaceRegistry.ReferenceLibraryRoot)
                : null;
            IReadOnlyList<IStorageFolder> picked = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Link Vanilla Decomp or PC Port Folder (Read-Only)",
                AllowMultiple = false,
                SuggestedStartLocation = suggested
            });
            if (picked.Count == 0) return;
            string? folder = picked[0].TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(folder)) return;
            _workspaceRegistry.AddReferenceFolder(folder);
            ScanAndRenderAll(followStateFile: false);
        }
        catch { }
    }

    private async Task ConfirmAndDeleteProjectAsync(GameCanvasSnapshot snap)
    {
        string heading = "Delete Project?";
        string msg = snap.IsRomDisconnected
            ? $"Are you sure you want to delete \"{snap.Title}\" from Golem? This removes the disconnected entry from your workspace list without deleting any files on disk."
            : $"Are you sure you want to delete \"{snap.Title}\" from Golem? This removes the project entry from your workspace list without deleting any files on disk.";
        bool confirmDelete = await ShowConfirmDialogAsync("Delete Project?", heading, msg, "Cancel", "Yes, Delete");
        if (!confirmDelete)
        {
            return;
        }

        ResolvedProjectRecord? match = _resolvedProjects.FirstOrDefault(p =>
            string.Equals(p.Title, snap.Title, StringComparison.OrdinalIgnoreCase)
            && string.Equals(p.Platform, snap.PlatformId, StringComparison.OrdinalIgnoreCase));

        bool removed = false;
        if (!string.IsNullOrWhiteSpace(match?.Id))
        {
            removed = _workspaceRegistry.RemoveConnectedRom(match.Id, deleteCopiedRomFile: false);
        }
        if (!removed && !string.IsNullOrWhiteSpace(snap.RomFilePath))
        {
            removed = _workspaceRegistry.RemoveConnectedRom(snap.RomFilePath, deleteCopiedRomFile: false);
        }
        if (!removed)
        {
            string? rootPath = !string.IsNullOrWhiteSpace(match?.RootPath) ? match.RootPath : snap.GameDir;
            if (!string.IsNullOrWhiteSpace(rootPath))
            {
                removed = _workspaceRegistry.DisconnectProject(rootPath);
            }
        }

        if (removed)
        {
            ScanAndRenderAll(followStateFile: false);
        }
    }

    private async Task<bool> ShowConfirmDialogAsync(
        string windowTitle,
        string heading,
        string message,
        string cancelText,
        string confirmText)
    {
        bool result = false;
        var dlg = new Window
        {
            Title = windowTitle,
            Width = 430,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = ParseBrush("#0F1117", "#0F1117"),
            SystemDecorations = SystemDecorations.BorderOnly
        };

        var keepBtn = new Button
        {
            Content = cancelText,
            Background = ParseBrush("#1E222D", "#1E222D"),
            BorderBrush = ParseBrush("#334155", "#334155"),
            BorderThickness = new Thickness(1),
            Foreground = ParseBrush("#E2E8F0", "#E2E8F0"),
            Padding = new Thickness(14, 7),
            CornerRadius = new CornerRadius(5)
        };
        var deleteBtn = new Button
        {
            Content = confirmText,
            Background = ParseBrush("#7F1D1D", "#7F1D1D"),
            BorderBrush = ParseBrush("#EF4444", "#EF4444"),
            BorderThickness = new Thickness(1),
            Foreground = ParseBrush("#FEE2E2", "#FEE2E2"),
            FontWeight = FontWeight.SemiBold,
            Padding = new Thickness(14, 7),
            CornerRadius = new CornerRadius(5)
        };

        keepBtn.Click += (_, _) =>
        {
            result = false;
            dlg.Close(false);
        };
        deleteBtn.Click += (_, _) =>
        {
            result = true;
            dlg.Close(true);
        };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10,
            Children = { keepBtn, deleteBtn }
        };

        var body = new StackPanel
        {
            Spacing = 14,
            Children =
            {
                new TextBlock
                {
                    Text = heading,
                    FontSize = 14,
                    FontWeight = FontWeight.Bold,
                    Foreground = ParseBrush("#F8FAFC", "#F8FAFC")
                },
                new TextBlock
                {
                    Text = message,
                    FontSize = 12,
                    Foreground = ParseBrush("#CBD5E1", "#CBD5E1"),
                    TextWrapping = TextWrapping.Wrap,
                    LineHeight = 18
                },
                buttons
            }
        };

        dlg.Content = new Border
        {
            Background = ParseBrush("#13151D", "#13151D"),
            BorderBrush = ParseBrush("#252834", "#252834"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(18, 16),
            Child = body
        };

        try
        {
            await dlg.ShowDialog<bool>(this);
        }
        catch
        {
            return false;
        }
        return result;
    }

    private static void OpenFolderInExplorer(string dir)
    {
        try
        {
            if (!Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = $"\"{dir}\"", UseShellExecute = true });
        }
        catch { }
    }

    private static void OpenExistingFolderInExplorer(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = $"\"{dir}\"", UseShellExecute = true });
            }
        }
        catch { }
    }

    private async Task<bool> CopyTextToClipboardAsync(string text)
    {
        try
        {
            TopLevel? top = TopLevel.GetTopLevel(this);
            if (top?.Clipboard is null || string.IsNullOrEmpty(text)) return false;
            await top.Clipboard.SetTextAsync(text);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static IBrush ParseBrush(string hex, string fallback)
    {
        try { return new SolidColorBrush(Color.Parse(hex)); }
        catch { return new SolidColorBrush(Color.Parse(fallback)); }
    }

    private sealed record NavEntry(
        string ViewId,
        string PlatformId,
        string? GameTitle,
        string ProjectsSubTab,
        string ReferenceSubTab,
        string HelpTopic,
        string? ReferencePath = null);
}
