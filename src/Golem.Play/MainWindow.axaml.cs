using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Golem.Play.Services;
using Golem.Sync;

namespace Golem.Play;

public partial class MainWindow : Window
{
    private readonly HandheldStorageManager _storage;
    private readonly GolemSyncClient _client;
    private readonly GamepadInputService _gamepad;
    private readonly GameLauncherService _launcher;
    private readonly GolemSyncServer _server;
    private readonly LanDiscoveryService _discovery;
    private readonly StringBuilder _syncLog = new();

    private List<InstalledGameState> _games = [];
    private InstalledGameState? _selectedGame;
    private int _activeTab;
    private bool _loadingSettings;
    private bool _launching;
    private bool _shuttingDown;

    public MainWindow() : this(null, null) { }

    public MainWindow(string? explicitDataDir, int? explicitPort)
    {
        InitializeComponent();

        _storage = new HandheldStorageManager(explicitDataDir);
        if (explicitPort is int p && p > 0)
        {
            _storage.Settings.HttpPort = p;
        }

        _client = new GolemSyncClient();
        _gamepad = new GamepadInputService();
        _launcher = new GameLauncherService(_storage, _gamepad);

        _server = GolemSyncServer.CreatePlayServer(
            _storage.Settings.HttpPort,
            BuildAnnouncement,
            _storage);

        _discovery = new LanDiscoveryService(BuildAnnouncement);

        _server.ActivityLog += msg => Dispatcher.UIThread.Post(() => AppendSyncLog(msg));
        _server.LibraryChanged += () => Dispatcher.UIThread.Post(RefreshAll);
        _server.SaveSynced += resp => Dispatcher.UIThread.Post(() =>
        {
            StatusFooterText.Text = resp.Message;
            RefreshAll();
        });

        _discovery.PeersChanged += () => Dispatcher.UIThread.Post(UpdatePeersUi);
        _gamepad.ActionTriggered += action => Dispatcher.UIThread.Post(() => HandleGamepadAction(action));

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
        RefreshAll();
        UpdateTabUi(0);

        await _server.StartAsync();
        _discovery.Start();

        string localIp = LanDiscoveryService.GetPrimaryLocalIp();
        HeaderHostInfoText.Text = _server.IsRunning
            ? $"LAN Ready · {localIp}:{_storage.Settings.HttpPort}"
            : $"HTTP Error: {_server.LastError}";

        UpdatePeersUi();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _shuttingDown = true;
        _gamepad.Dispose();
        _discovery.Dispose();
        _server.Dispose();
        _client.Dispose();
    }

    private void RefreshAll()
    {
        if (_shuttingDown) return;

        _games = _storage.GetInstalledGames();
        if (_selectedGame is not null)
        {
            _selectedGame = _games.FirstOrDefault(g => string.Equals(g.GameId, _selectedGame.GameId, StringComparison.OrdinalIgnoreCase));
        }
        _selectedGame ??= _games.FirstOrDefault();

        RenderGameList();
        RenderSelectedGame();
        RenderConflicts();
        UpdateDevModeUi();
    }

    private void RenderGameList()
    {
        GameListStack.Children.Clear();
        EmptyLibraryState.IsVisible = _games.Count == 0;
        GameDetailPanel.IsVisible = _games.Count > 0 && _selectedGame is not null;

        foreach (InstalledGameState game in _games)
        {
            bool selected = _selectedGame is not null && string.Equals(game.GameId, _selectedGame.GameId, StringComparison.OrdinalIgnoreCase);

            var card = new Button
            {
                Classes = { "gameCardBtn" },
                Background = Brush.Parse(selected ? "#1E2436" : "#141720"),
                BorderBrush = Brush.Parse(selected ? "#3B82F6" : "#262A38"),
                Tag = game.GameId
            };

            var stack = new StackPanel { Spacing = 4 };
            var topRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var titleTb = new TextBlock
            {
                Text = game.GameTitle,
                FontSize = 14,
                FontWeight = FontWeight.Bold,
                Foreground = Brush.Parse("#F8FAFC"),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(titleTb, 0);
            topRow.Children.Add(titleTb);

            var platTb = new TextBlock
            {
                Text = game.Platform.ToUpperInvariant(),
                FontSize = 10.5,
                FontWeight = FontWeight.Bold,
                Foreground = Brush.Parse("#60A5FA"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(platTb, 1);
            topRow.Children.Add(platTb);
            stack.Children.Add(topRow);

            string targetTag = game.HasLinuxBinary && game.HasWindowsBinary
                ? "Linux + Proton"
                : game.HasLinuxBinary
                    ? "Linux Native"
                    : "Windows (Proton)";
            string romTag = game.HasRom ? "ROM OK" : "Missing ROM";
            string conflictTag = game.PendingConflictCount > 0 ? $" · {game.PendingConflictCount} Save Conflict!" : "";

            stack.Children.Add(new TextBlock
            {
                Text = $"{game.ActiveVersion} · {targetTag} · {romTag}{conflictTag}",
                FontSize = 11.5,
                Foreground = Brush.Parse(game.PendingConflictCount > 0 ? "#FDBA74" : game.HasRom ? "#94A3B8" : "#FCA5A5"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            card.Content = stack;
            card.Click += (_, _) =>
            {
                _selectedGame = _games.FirstOrDefault(g => string.Equals(g.GameId, game.GameId, StringComparison.OrdinalIgnoreCase));
                RenderGameList();
                RenderSelectedGame();
            };

            GameListStack.Children.Add(card);
        }
    }

    private void RenderSelectedGame()
    {
        if (_selectedGame is null)
        {
            GameDetailPanel.IsVisible = false;
            return;
        }

        GameDetailPanel.IsVisible = true;
        DetailPlatformText.Text = string.IsNullOrWhiteSpace(_selectedGame.Platform) ? "PORT" : _selectedGame.Platform.ToUpperInvariant();
        DetailVersionBadgeText.Text = _selectedGame.ActiveVersion;
        DetailTitleText.Text = _selectedGame.GameTitle;

        if (_selectedGame.HasRom)
        {
            DetailRomBadge.Background = Brush.Parse("#132A1F");
            DetailRomBadge.BorderBrush = Brush.Parse("#16A34A");
            DetailRomBadgeText.Foreground = Brush.Parse("#86EFAC");
            DetailRomBadgeText.Text = $"ROM: {_selectedGame.RomFileName ?? "Ready"}";
        }
        else
        {
            DetailRomBadge.Background = Brush.Parse("#3B1219");
            DetailRomBadge.BorderBrush = Brush.Parse("#EF4444");
            DetailRomBadgeText.Foreground = Brush.Parse("#FCA5A5");
            DetailRomBadgeText.Text = $"Missing ROM: {_selectedGame.RomFileName ?? "Push from PC"}";
        }

        var targets = new List<string>();
        if (_selectedGame.HasLinuxBinary) targets.Add("linux-x64 (Primary)");
        if (_selectedGame.HasWindowsBinary) targets.Add("win-x64 (Proton fallback)");
        DetailTargetSummaryText.Text = $"Targets: {string.Join(" · ", targets)}";

        bool showProtonFallback = OperatingSystem.IsLinux() && _selectedGame.HasWindowsBinary && _selectedGame.HasLinuxBinary;
        PlayProtonBtn.IsVisible = showProtonFallback;
        PlayPrimaryBtn.Content = OperatingSystem.IsLinux() && !_selectedGame.HasLinuxBinary && _selectedGame.HasWindowsBinary
            ? "Play (Proton)"
            : "Play";

        DetailModsText.Text = _selectedGame.ModCount > 0
            ? $"{_selectedGame.ModCount} mod(s): {string.Join(", ", _selectedGame.ModFolders)}"
            : "None bundled";

        _loadingSettings = true;
        VersionSelectorBox.ItemsSource = _selectedGame.InstalledVersions;
        VersionSelectorBox.SelectedItem = _selectedGame.ActiveVersion;
        _loadingSettings = false;

        DetailConflictBanner.IsVisible = _selectedGame.PendingConflictCount > 0;

        bool devOn = _storage.Settings.DeveloperMode;
        DetailDevPanel.IsVisible = devOn;
        if (devOn)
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

    private void RenderConflicts()
    {
        ConflictsStack.Children.Clear();
        List<SaveConflictRecord> conflicts = SaveStagingManager.ListPendingConflicts(_storage.SavesStagingDir);
        TabSavesBtn.Content = conflicts.Count > 0 ? $"Saves & Sync ({conflicts.Count})" : "Saves & Sync";

        if (conflicts.Count == 0)
        {
            ConflictsStack.Children.Add(new TextBlock
            {
                Text = "No pending save conflicts in saves_staging/.",
                FontSize = 13,
                Foreground = Brush.Parse("#94A3B8"),
                Margin = new Thickness(4)
            });
            return;
        }

        foreach (SaveConflictRecord c in conflicts)
        {
            var card = new Border
            {
                Background = Brush.Parse("#181A22"),
                BorderBrush = Brush.Parse("#F97316"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14)
            };

            var stack = new StackPanel { Spacing = 8 };
            stack.Children.Add(new TextBlock
            {
                Text = $"{(string.IsNullOrWhiteSpace(c.GameTitle) ? c.GameId : c.GameTitle)} · From {c.SourceDevice}",
                FontSize = 14,
                FontWeight = FontWeight.Bold,
                Foreground = Brush.Parse("#FED7AA")
            });
            stack.Children.Add(new TextBlock
            {
                Text = $"{c.Summary} (Received {c.ReceivedUtc})",
                FontSize = 12,
                Foreground = Brush.Parse("#CBD5E1"),
                TextWrapping = TextWrapping.Wrap
            });

            foreach (SaveFileDiff d in c.Diffs.Take(6))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = $"• {d.RelativePath}: {d.Reason} (Local: {d.LocalWriteUtc:u} | Incoming: {d.IncomingWriteUtc:u})",
                    FontSize = 11.5,
                    Foreground = Brush.Parse("#94A3B8"),
                    TextWrapping = TextWrapping.Wrap
                });
            }

            var btnRow = new WrapPanel { Orientation = Orientation.Horizontal };
            var keepLocalBtn = new Button { Classes = { "secondaryActionBtn" }, Content = "Keep Local", Margin = new Thickness(0, 4, 8, 0) };
            var useIncomingBtn = new Button { Classes = { "primaryActionBtn" }, Content = "Use Incoming (Backup Local)", Margin = new Thickness(0, 4, 8, 0) };
            var keepBothBtn = new Button { Classes = { "secondaryActionBtn" }, Content = "Keep Both", Margin = new Thickness(0, 4, 8, 0) };

            keepLocalBtn.Click += (_, _) => ResolveConflictChoice(c, SaveConflictResolution.KeepLocal);
            useIncomingBtn.Click += (_, _) => ResolveConflictChoice(c, SaveConflictResolution.UseIncoming);
            keepBothBtn.Click += (_, _) => ResolveConflictChoice(c, SaveConflictResolution.KeepBoth);

            btnRow.Children.Add(keepLocalBtn);
            btnRow.Children.Add(useIncomingBtn);
            btnRow.Children.Add(keepBothBtn);
            stack.Children.Add(btnRow);

            card.Child = stack;
            ConflictsStack.Children.Add(card);
        }
    }

    private void ResolveConflictChoice(SaveConflictRecord c, SaveConflictResolution resolution)
    {
        SaveStagingManager.ResolveConflict(
            c.StagingDir,
            _storage.GetGameMemcardDir(c.GameId),
            _storage.GetGameBackupDir(c.GameId),
            resolution);
        AppendSyncLog($"Resolved save conflict for {c.GameId}: {resolution}.");
        StatusFooterText.Text = $"Save conflict resolved ({resolution}).";
        RefreshAll();
    }

    private void LoadSettingsUi()
    {
        _loadingSettings = true;
        DevModeToggle.IsChecked = _storage.Settings.DeveloperMode;
        DeviceAliasBox.Text = _storage.Settings.DeviceAlias;
        HttpPortBox.Text = _storage.Settings.HttpPort.ToString();
        ManualBuildHostBox.Text = _storage.Settings.ManualBuildHost;
        ManualBuildPortBox.Text = _storage.Settings.ManualBuildPort.ToString();
        CustomProtonBox.Text = _storage.Settings.CustomProtonPath;
        _loadingSettings = false;

        string? detectedProton = GameLauncherService.DiscoverProtonScript(_storage.Settings.CustomProtonPath);
        ProtonDetectedText.Text = detectedProton is not null
            ? $"Detected Proton: {detectedProton}"
            : OperatingSystem.IsLinux()
                ? "Proton not found automatically (add Custom Proton path if needed)."
                : "Running on Windows (native win-x64 mode).";
        StoragePathsText.Text = $"Sacred Storage Root: {_storage.RootDir} ({SyncPathHelper.FormatBytes(_storage.GetFreeSpaceBytes())} free)";
    }

    private void UpdateDevModeUi()
    {
        bool on = _storage.Settings.DeveloperMode;
        DevModeBadge.IsVisible = on;
        DetailDevPanel.IsVisible = on && _selectedGame is not null;
    }

    private void UpdatePeersUi()
    {
        List<PeerAnnouncement> buildPeers = _discovery.GetPeers()
            .Where(p => string.Equals(p.Role, "build", StringComparison.OrdinalIgnoreCase))
            .ToList();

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
        PeerAnnouncement? discovered = _discovery.GetPeers()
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

    private void UpdateTabUi(int tabIndex)
    {
        _activeTab = tabIndex;
        LibraryPanel.IsVisible = tabIndex == 0;
        SavesPanel.IsVisible = tabIndex == 1;
        SettingsPanel.IsVisible = tabIndex == 2;

        StyleTab(TabLibraryBtn, tabIndex == 0);
        StyleTab(TabSavesBtn, tabIndex == 1);
        StyleTab(TabSettingsBtn, tabIndex == 2);
    }

    private static void StyleTab(Button btn, bool active)
    {
        btn.Background = Brush.Parse(active ? "#1E3A8A" : "#14161F");
        btn.BorderBrush = Brush.Parse(active ? "#3B82F6" : "#252836");
        btn.Foreground = Brush.Parse(active ? "#FFFFFF" : "#94A3B8");
    }

    private void OnTabLibraryClicked(object? sender, RoutedEventArgs e) => UpdateTabUi(0);
    private void OnTabSavesClicked(object? sender, RoutedEventArgs e) => UpdateTabUi(1);
    private void OnTabSettingsClicked(object? sender, RoutedEventArgs e) => UpdateTabUi(2);
    private void OnRefreshClicked(object? sender, RoutedEventArgs e) => RefreshAll();

    private void OnVersionSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingSettings || _selectedGame is null) return;
        if (VersionSelectorBox.SelectedItem is string ver && !string.IsNullOrWhiteSpace(ver))
        {
            _storage.SetActiveVersion(_selectedGame.GameId, ver);
            RefreshAll();
        }
    }

    private async void OnPlayPrimaryClicked(object? sender, RoutedEventArgs e)
        => await LaunchSelectedAsync(forceProton: false);

    private async void OnPlayProtonClicked(object? sender, RoutedEventArgs e)
        => await LaunchSelectedAsync(forceProton: true);

    private async Task LaunchSelectedAsync(bool forceProton)
    {
        if (_launching || _selectedGame is null) return;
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
            AppendSyncLog($"{_selectedGame.GameTitle}: {res.Message}");
            RefreshAll();
        }
        finally
        {
            _launching = false;
            PlayPrimaryBtn.IsEnabled = true;
            PlayProtonBtn.IsEnabled = true;
        }
    }

    private async void OnSyncSavesClicked(object? sender, RoutedEventArgs e)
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
            string msg = resp is null ? "Save sync finished." : $"PC Save Sync: {resp.Status} — {resp.Message}";
            StatusFooterText.Text = msg;
            AppendSyncLog(msg);
        }
        catch (Exception ex)
        {
            StatusFooterText.Text = $"Save sync failed: {ex.Message}";
            AppendSyncLog($"Save sync error: {ex.Message}");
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

            // Also forward any un-sent in-game F12 reports
            foreach (string inGameZip in BugBundlePacker.ListInGameBugReports(_storage, _selectedGame.GameId))
            {
                await _client.SendBugBundleAsync(
                    target.Value.Host,
                    target.Value.Port,
                    _selectedGame.GameId,
                    _selectedGame.GameTitle,
                    inGameZip);
            }

            string msg = res?.Message ?? "Bug bundle uploaded to PC.";
            StatusFooterText.Text = msg;
            AppendSyncLog(msg);
            DevNoteBox.Text = "";
        }
        catch (Exception ex)
        {
            StatusFooterText.Text = $"Bug bundle upload failed: {ex.Message}";
            AppendSyncLog($"Bug bundle error: {ex.Message}");
        }
        finally
        {
            SendBugBundleBtn.IsEnabled = true;
        }
    }

    private void OnDevModeToggled(object? sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _storage.Settings.DeveloperMode = DevModeToggle.IsChecked == true;
        _storage.SaveSettings(_storage.Settings);
        UpdateDevModeUi();
        _ = _discovery.SendImmediateAnnounceAsync(requestReplies: false);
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

        _storage.SaveSettings(_storage.Settings);
        UpdateDevModeUi();
        UpdatePeersUi();
        LoadSettingsUi();
        StatusFooterText.Text = "Settings saved.";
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
                UpdateTabUi((_activeTab + 2) % 3);
                FocusDefaultInCurrentTab();
                return;
            case GamepadNavAction.NextTab:
                UpdateTabUi((_activeTab + 1) % 3);
                FocusDefaultInCurrentTab();
                return;
            case GamepadNavAction.SyncAction:
                if (_activeTab == 0 && _selectedGame is not null)
                {
                    OnSyncSavesClicked(null, new RoutedEventArgs());
                }
                return;
            case GamepadNavAction.Back:
                if (_activeTab != 0)
                {
                    UpdateTabUi(0);
                    FocusDefaultInCurrentTab();
                }
                else if (GameListStack.Children.FirstOrDefault() is Control firstCard)
                {
                    firstCard.Focus(NavigationMethod.Directional);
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
                else if (_activeTab == 0 && _selectedGame is not null)
                {
                    PlayPrimaryBtn.Focus(NavigationMethod.Directional);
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

    private void FocusDefaultInCurrentTab()
    {
        Control? target = _activeTab switch
        {
            0 => GameListStack.Children.FirstOrDefault() as Control ?? TabLibraryBtn,
            1 => TabSavesBtn,
            _ => DevModeToggle
        };
        target?.Focus(NavigationMethod.Directional);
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

        Point? curCenter = GetCenter(current);
        if (curCenter is null) return;

        Control? best = null;
        double bestScore = double.MaxValue;

        foreach (Control cand in focusables)
        {
            if (ReferenceEquals(cand, current)) continue;
            Point? cCenter = GetCenter(cand);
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

    private Point? GetCenter(Control c)
    {
        Point? pt = c.TranslatePoint(new Point(c.Bounds.Width / 2.0, c.Bounds.Height / 2.0), this);
        return pt;
    }

    private void AppendSyncLog(string message)
    {
        _syncLog.AppendLine($"[{DateTime.Now:HH:mm:ss}] {message}");
        SyncLogText.Text = _syncLog.ToString();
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
