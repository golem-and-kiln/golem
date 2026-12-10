using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DecompObserver.Models;
using DecompObserver.Services;
using Golem.Sync;

namespace DecompObserver.Views;

public partial class HandheldWorkspaceView : UserControl
{
    private readonly StringBuilder _logSb = new();
    private WorkspaceRegistryService? _registry;
    private GolemBuildSyncService? _syncService;
    private List<ResolvedProjectRecord> _projects = [];
    private List<PeerAnnouncement> _peers = [];
    private PeerAnnouncement? _probedManualPeer;
    private string? _highlightedGameTitle;
    private bool _loadingUi;
    private bool _busy;

    public event Action? ProjectsRefreshRequested;

    public HandheldWorkspaceView()
    {
        InitializeComponent();
    }

    public void Bind(
        WorkspaceRegistryService registry,
        GolemBuildSyncService? syncService,
        List<ResolvedProjectRecord> projects,
        string? highlightGameTitle = null)
    {
        bool firstBind = _syncService is null && syncService is not null;
        _registry = registry;
        _syncService = syncService;
        _projects = projects.ToList();
        if (!string.IsNullOrWhiteSpace(highlightGameTitle))
        {
            _highlightedGameTitle = highlightGameTitle;
        }

        if (firstBind && _syncService is not null)
        {
            _syncService.PeersChanged += () => Dispatcher.UIThread.Post(RefreshPeersUi);
            _syncService.ActivityLog += msg => Dispatcher.UIThread.Post(() => AppendLog(msg));
            _syncService.SaveSynced += resp => Dispatcher.UIThread.Post(() =>
            {
                StatusText.Text = resp.Message;
                RefreshConflictsUi();
            });
        }

        LoadManualSettings();
        RefreshReceiverHeader();
        RefreshPeersUi();
        RenderGamesList();
        RefreshConflictsUi();
    }

    private void LoadManualSettings()
    {
        if (_registry is null) return;
        HandheldSyncSettings cfg = _registry.LoadConfigReadOnly().HandheldSync ?? new HandheldSyncSettings();
        _loadingUi = true;
        if (string.IsNullOrWhiteSpace(ManualHostBox.Text) && !string.IsNullOrWhiteSpace(cfg.ManualTargetHost))
        {
            ManualHostBox.Text = cfg.ManualTargetHost;
        }
        if (string.IsNullOrWhiteSpace(ManualPortBox.Text))
        {
            ManualPortBox.Text = (cfg.ManualTargetPort > 0 ? cfg.ManualTargetPort : GolemSyncDefaults.DefaultPlayPort).ToString();
        }
        _loadingUi = false;
    }

    private void RefreshReceiverHeader()
    {
        if (_syncService is null)
        {
            ReceiverStatusText.Text = "PC Receiver: disabled in headless mode.";
            return;
        }
        string localIp = LanDiscoveryService.GetPrimaryLocalIp();
        ReceiverStatusText.Text = _syncService.IsServerRunning
            ? $"PC Receiver listening on {localIp}:{_syncService.ListenPort} (receives handheld saves & Developer Mode bug bundles)"
            : $"PC Receiver error on port {_syncService.ListenPort}: {_syncService.ServerError ?? "not started"}";
    }

    private void RefreshPeersUi()
    {
        if (_syncService is null) return;
        _peers = _syncService.GetPlayPeers().ToList();
        if (_probedManualPeer is not null && !_peers.Any(p => string.Equals(p.HostIp, _probedManualPeer.HostIp, StringComparison.OrdinalIgnoreCase) && p.HttpPort == _probedManualPeer.HttpPort))
        {
            _peers.Add(_probedManualPeer);
        }

        _loadingUi = true;
        int prevIndex = TargetPeerCombo.SelectedIndex;
        var items = _peers.Select(p =>
        {
            string dev = p.DeveloperMode ? " · DEV" : "";
            string space = p.FreeSpaceBytes > 0 ? $" · {SyncPathHelper.FormatBytes(p.FreeSpaceBytes)} free" : "";
            return $"{p.Alias} — Ready ({p.HostIp}:{p.HttpPort}{dev}{space})";
        }).ToList();

        if (items.Count == 0)
        {
            items.Add("(No Golem Play device discovered yet — use Manual IP fallback)");
        }
        TargetPeerCombo.ItemsSource = items;
        TargetPeerCombo.SelectedIndex = prevIndex >= 0 && prevIndex < items.Count ? prevIndex : 0;
        _loadingUi = false;
    }

    private (string Host, int Port)? ResolveTarget()
    {
        int idx = TargetPeerCombo.SelectedIndex;
        if (idx >= 0 && idx < _peers.Count)
        {
            PeerAnnouncement peer = _peers[idx];
            return (peer.HostIp, peer.HttpPort);
        }

        string manualHost = (ManualHostBox.Text ?? "").Trim();
        int manualPort = int.TryParse(ManualPortBox.Text, out int p) && p > 0 ? p : GolemSyncDefaults.DefaultPlayPort;
        if (!string.IsNullOrWhiteSpace(manualHost))
        {
            return (manualHost, manualPort);
        }
        return null;
    }

    private void OnGameFilterChanged(object? sender, RoutedEventArgs e)
        => RenderGamesList();

    private void RenderGamesList()
    {
        GamesStack.Children.Clear();

        string query = (GameSearchBox?.Text ?? "").Trim();
        bool readyOnly = ReadyOnlyCheck?.IsChecked == true;

        var consoleProjects = _projects
            .Where(p => p.Snapshot.PlatformId is "n64" or "ps1" or "ps2")
            .Select(p => new
            {
                Project = p,
                Targets = string.IsNullOrWhiteSpace(p.Snapshot.PcPortDir)
                    ? new PortTargetDiscovery()
                    : ReleaseBundlePacker.DiscoverPortTargets(p.Snapshot.PcPortDir)
            })
            .Where(x => !readyOnly || x.Targets.HasAnyBinary)
            .Where(x => string.IsNullOrEmpty(query)
                || x.Project.Snapshot.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                || x.Project.Snapshot.PlatformId.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => !string.IsNullOrWhiteSpace(_highlightedGameTitle)
                && string.Equals(x.Project.Snapshot.Title, _highlightedGameTitle, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(x => x.Targets.HasAnyBinary)
            .ThenBy(x => x.Project.Snapshot.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (consoleProjects.Count == 0)
        {
            GamesStack.Children.Add(new TextBlock
            {
                Text = readyOnly || !string.IsNullOrEmpty(query)
                    ? "No matching ports for current filter."
                    : "No N64/PS1/PS2 projects found in workspace.",
                Foreground = Brush.Parse("#94A3B8"),
                FontSize = 12.5,
                Margin = new Thickness(4)
            });
            return;
        }

        foreach (var item in consoleProjects)
        {
            ResolvedProjectRecord proj = item.Project;
            PortTargetDiscovery targets = item.Targets;
            bool highlighted = !string.IsNullOrWhiteSpace(_highlightedGameTitle)
                && string.Equals(proj.Snapshot.Title, _highlightedGameTitle, StringComparison.OrdinalIgnoreCase);

            var card = new Border
            {
                Background = Brush.Parse(highlighted ? "#192033" : "#171A24"),
                BorderBrush = Brush.Parse(highlighted ? "#3B82F6" : targets.HasAnyBinary ? "#2A3347" : "#232632"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 11)
            };

            var cardStack = new StackPanel { Spacing = 8 };

            // Row 0: Platform pill + Game Title + Status badges
            var topRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var leftTitle = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(0, 0, 12, 0) };

            string platUpper = proj.Snapshot.PlatformId.ToUpperInvariant();
            string platBg = platUpper == "N64" ? "#7F1D1D" : platUpper == "PS2" ? "#1E3A8A" : "#312E81";
            string platFg = platUpper == "N64" ? "#FCA5A5" : platUpper == "PS2" ? "#DBEAFE" : "#C7D2FE";

            var platBadge = new Border
            {
                Background = Brush.Parse(platBg),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(7, 2),
                Margin = new Thickness(0, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = platUpper,
                    FontSize = 10,
                    FontWeight = FontWeight.ExtraBold,
                    Foreground = Brush.Parse(platFg)
                }
            };
            Grid.SetColumn(platBadge, 0);
            leftTitle.Children.Add(platBadge);

            var titleTb = new TextBlock
            {
                Text = proj.Snapshot.Title,
                FontSize = 14,
                FontWeight = FontWeight.Bold,
                Foreground = Brush.Parse("#F8FAFC"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(titleTb, 1);
            leftTitle.Children.Add(titleTb);
            Grid.SetColumn(leftTitle, 0);
            topRow.Children.Add(leftTitle);

            var badgesPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            PortVersionInfo portVer = PortVersionService.LoadOrDefault(proj.Snapshot.PcPortDir);
            badgesPanel.Children.Add(MakePill(PortVersionService.FormatDisplay(portVer.Version), "#1E293B", "#475569", "#E2E8F0"));
            if (!string.IsNullOrWhiteSpace(targets.LinuxExePath))
            {
                badgesPanel.Children.Add(MakePill("linux-x64", "#064E3B", "#10B981", "#6EE7B7"));
            }
            if (!string.IsNullOrWhiteSpace(targets.WindowsExePath))
            {
                badgesPanel.Children.Add(MakePill("win-x64", "#172554", "#3B82F6", "#93C5FD"));
            }
            if (!targets.HasAnyBinary)
            {
                badgesPanel.Children.Add(MakePill("Not Built", "#1E202B", "#334155", "#94A3B8"));
            }

            bool hasRom = !string.IsNullOrWhiteSpace(proj.RomFilePath) && File.Exists(proj.RomFilePath);
            badgesPanel.Children.Add(hasRom
                ? MakePill("ROM OK", "#0B291E", "#16A34A", "#86EFAC")
                : MakePill("No ROM", "#3B1219", "#EF4444", "#FCA5A5"));

            if (targets.ModFolders.Count > 0)
            {
                badgesPanel.Children.Add(MakePill($"{targets.ModFolders.Count} mod(s)", "#241738", "#A855F7", "#D8B4FE"));
            }

            Grid.SetColumn(badgesPanel, 1);
            topRow.Children.Add(badgesPanel);
            cardStack.Children.Add(topRow);

            // Row 1: Single-line metadata (with tooltip for long names)
            var binParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(targets.LinuxExePath)) binParts.Add(Path.GetFileName(targets.LinuxExePath));
            if (!string.IsNullOrWhiteSpace(targets.WindowsExePath)) binParts.Add(Path.GetFileName(targets.WindowsExePath));
            string binSummary = binParts.Count > 0 ? $"Binaries: {string.Join(" · ", binParts)}" : "No built binary in out/";
            string romSummary = hasRom ? $"ROM: {Path.GetFileName(proj.RomFilePath)}" : "ROM missing";
            string metaFull = $"{binSummary}   |   {romSummary}";

            var metaTb = new TextBlock
            {
                Text = metaFull,
                FontSize = 11.5,
                Foreground = Brush.Parse(targets.HasAnyBinary ? "#94A3B8" : "#64748B"),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            ToolTip.SetTip(metaTb, metaFull);
            cardStack.Children.Add(metaTb);

            // Row 2: Dedicated action bar (cleanly spaced, never wraps awkwardly or squeezes text)
            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };

            var pushBuildBtn = new Button
            {
                Classes = { "primaryPillBtn" },
                Content = "Push RC Build",
                MinHeight = 30,
                Padding = new Thickness(12, 4),
                FontSize = 11.5,
                IsEnabled = targets.HasAnyBinary
            };
            pushBuildBtn.Click += (_, _) => _ = PushRcBuildAsync(proj);

            var pushRomBtn = new Button
            {
                Classes = { "secondaryPillBtn" },
                Content = "Push ROM",
                MinHeight = 30,
                Padding = new Thickness(12, 4),
                FontSize = 11.5,
                IsEnabled = hasRom
            };
            pushRomBtn.Click += (_, _) => _ = PushRomAsync(proj);

            bool hasMemcard = !string.IsNullOrWhiteSpace(proj.Snapshot.PcPortDir)
                && Directory.Exists(Path.Combine(proj.Snapshot.PcPortDir, "userdata", "memcard"));

            var pushSavesBtn = new Button
            {
                Classes = { "secondaryPillBtn" },
                Content = "Push Saves",
                MinHeight = 30,
                Padding = new Thickness(12, 4),
                FontSize = 11.5,
                IsEnabled = hasMemcard
            };
            pushSavesBtn.Click += (_, _) => _ = PushSavesAsync(proj);

            var pullSavesBtn = new Button
            {
                Classes = { "secondaryPillBtn" },
                Content = "Pull Saves",
                MinHeight = 30,
                Padding = new Thickness(12, 4),
                FontSize = 11.5,
                IsEnabled = !string.IsNullOrWhiteSpace(proj.Snapshot.PcPortDir)
            };
            pullSavesBtn.Click += (_, _) => _ = PullSavesAsync(proj);

            btnRow.Children.Add(pushBuildBtn);
            btnRow.Children.Add(pushRomBtn);
            btnRow.Children.Add(pushSavesBtn);
            btnRow.Children.Add(pullSavesBtn);
            cardStack.Children.Add(btnRow);

            card.Child = cardStack;
            GamesStack.Children.Add(card);
        }
    }

    private static Border MakePill(string text, string bgHex, string borderHex, string fgHex) => new()
    {
        Background = Brush.Parse(bgHex),
        BorderBrush = Brush.Parse(borderHex),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(5),
        Padding = new Thickness(7, 2),
        Child = new TextBlock
        {
            Text = text,
            FontSize = 10.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brush.Parse(fgHex)
        }
    };

    private void RefreshConflictsUi()
    {
        PcConflictsStack.Children.Clear();
        if (_syncService is null) return;

        var conflicts = _syncService.ListAllPcSaveConflicts();
        if (conflicts.Count == 0)
        {
            PcConflictsStack.Children.Add(new TextBlock
            {
                Text = "No pending PC save conflicts.",
                FontSize = 12,
                Foreground = Brush.Parse("#64748B")
            });
            return;
        }

        foreach (var (proj, c) in conflicts)
        {
            var card = new Border
            {
                Background = Brush.Parse("#2B1A12"),
                BorderBrush = Brush.Parse("#F97316"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10)
            };
            var stack = new StackPanel { Spacing = 6 };
            stack.Children.Add(new TextBlock
            {
                Text = $"{proj.Snapshot.Title} ({c.SourceDevice})",
                FontSize = 12.5,
                FontWeight = FontWeight.Bold,
                Foreground = Brush.Parse("#FED7AA")
            });
            stack.Children.Add(new TextBlock
            {
                Text = c.Summary,
                FontSize = 11.5,
                Foreground = Brush.Parse("#FDBA74"),
                TextWrapping = TextWrapping.Wrap
            });

            var btns = new WrapPanel { Orientation = Orientation.Horizontal };
            string portDir = proj.Snapshot.PcPortDir ?? "";
            string memcardDir = Path.Combine(portDir, "userdata", "memcard");
            string backupDir = Path.Combine(portDir, "userdata", "saves_backup");

            var keepBtn = new Button { Classes = { "secondaryPillBtn" }, Content = "Keep PC", Margin = new Thickness(0, 2, 6, 0) };
            keepBtn.Click += (_, _) =>
            {
                SaveStagingManager.ResolveConflict(c.StagingDir, memcardDir, backupDir, SaveConflictResolution.KeepLocal);
                RefreshConflictsUi();
            };

            var useBtn = new Button { Classes = { "primaryPillBtn" }, Content = "Use Handheld", Margin = new Thickness(0, 2, 6, 0) };
            useBtn.Click += (_, _) =>
            {
                SaveStagingManager.ResolveConflict(c.StagingDir, memcardDir, backupDir, SaveConflictResolution.UseIncoming);
                RefreshConflictsUi();
            };

            var bothBtn = new Button { Classes = { "secondaryPillBtn" }, Content = "Keep Both", Margin = new Thickness(0, 2, 0, 0) };
            bothBtn.Click += (_, _) =>
            {
                SaveStagingManager.ResolveConflict(c.StagingDir, memcardDir, backupDir, SaveConflictResolution.KeepBoth);
                RefreshConflictsUi();
            };

            btns.Children.Add(keepBtn);
            btns.Children.Add(useBtn);
            btns.Children.Add(bothBtn);
            stack.Children.Add(btns);
            card.Child = stack;
            PcConflictsStack.Children.Add(card);
        }
    }

    private async Task PushRcBuildAsync(ResolvedProjectRecord proj)
    {
        if (_busy || _syncService is null) return;
        (string Host, int Port)? target = ResolveTarget();
        if (target is null)
        {
            StatusText.Text = "Select a discovered handheld or enter its IP first.";
            return;
        }
        string? portDir = proj.Snapshot.PcPortDir;
        if (string.IsNullOrWhiteSpace(portDir)) return;

        _busy = true;
        TransferProgress.IsVisible = true;
        TransferProgress.Value = 0;
        string tmpZip = Path.Combine(Path.GetTempPath(), $"golem_rc_{Guid.NewGuid():N}.zip");
        try
        {
            PortVersionInfo portVer = PortVersionService.LoadOrDefault(portDir);
            string version = PortVersionService.FormatDisplay(portVer.Version);
            StatusText.Text = $"Packing RC bundle for {proj.Snapshot.Title} ({version})...";
            AppendLog($"Packing RC bundle for {proj.Snapshot.Title} ({version})...");

            string gameId = SyncPathHelper.SlugifyGameId(proj.Snapshot.Title);
            UnifiedGameEntry? unified = _syncService.FindUnifiedByIdOrTitle(gameId, proj.Snapshot.Title);
            GameMetadataPayload? meta = _syncService.BuildMetadataPayload(unified, proj);
            (string? coverPath, string? heroPath) = _syncService.ResolveArtworkPaths(unified, proj);

            var (_, manifest) = await ReleaseBundlePacker.PackRcBundleAsync(
                proj.Snapshot.Title,
                proj.Snapshot.PlatformId,
                portDir,
                proj.RomFilePath,
                version,
                _syncService.GetDeviceAlias(),
                tmpZip,
                includeMods: IncludeModsCheck.IsChecked == true,
                metadata: meta,
                coverImagePath: coverPath,
                heroImagePath: heroPath,
                portVersion: portVer.Version,
                versionNotes: portVer.Notes);

            var progress = new Progress<TransferProgress>(p =>
            {
                TransferProgress.Value = p.Percentage;
                StatusText.Text = $"{p.Operation}: {p.FileName} ({p.Percentage:0.0}%)";
            });

            ReleaseManifest? installed = await _syncService.Client.PushReleaseAsync(target.Value.Host, target.Value.Port, tmpZip, progress);
            string msg = installed is not null
                ? $"Pushed {installed.GameTitle} ({installed.Version}) to {target.Value.Host}:{target.Value.Port}."
                : "Push completed.";
            StatusText.Text = msg;
            AppendLog(msg);
            PersistManualTargetIfUsed();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Push RC Build failed: {ex.Message}";
            AppendLog($"Push RC Build failed: {ex.Message}");
        }
        finally
        {
            TransferProgress.IsVisible = false;
            _busy = false;
            try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
        }
    }

    private async Task PushRomAsync(ResolvedProjectRecord proj)
    {
        if (_busy || _syncService is null || string.IsNullOrWhiteSpace(proj.RomFilePath) || !File.Exists(proj.RomFilePath)) return;
        (string Host, int Port)? target = ResolveTarget();
        if (target is null)
        {
            StatusText.Text = "Select a discovered handheld or enter its IP first.";
            return;
        }

        _busy = true;
        TransferProgress.IsVisible = true;
        TransferProgress.Value = 0;
        try
        {
            var progress = new Progress<TransferProgress>(p =>
            {
                TransferProgress.Value = p.Percentage;
                StatusText.Text = $"{p.Operation}: {p.FileName} ({p.Percentage:0.0}%)";
            });

            string gameId = SyncPathHelper.SlugifyGameId(proj.Snapshot.Title);
            var (skipped, _) = await _syncService.Client.PushRomAsync(target.Value.Host, target.Value.Port, proj.RomFilePath, proj.Snapshot.PlatformId, progress, gameId);
            string msg = skipped
                ? $"ROM '{Path.GetFileName(proj.RomFilePath)}' already exists on handheld (SHA-256 verified, skipped upload)."
                : $"Transferred ROM '{Path.GetFileName(proj.RomFilePath)}' to {target.Value.Host}:{target.Value.Port}.";
            StatusText.Text = msg;
            AppendLog(msg);
            PersistManualTargetIfUsed();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Push ROM failed: {ex.Message}";
            AppendLog($"Push ROM failed: {ex.Message}");
        }
        finally
        {
            TransferProgress.IsVisible = false;
            _busy = false;
        }
    }

    private async Task PushSavesAsync(ResolvedProjectRecord proj)
    {
        if (_busy || _syncService is null || string.IsNullOrWhiteSpace(proj.Snapshot.PcPortDir)) return;
        (string Host, int Port)? target = ResolveTarget();
        if (target is null)
        {
            StatusText.Text = "Select a discovered handheld or enter its IP first.";
            return;
        }

        _busy = true;
        string tmpZip = Path.Combine(Path.GetTempPath(), $"golem_saves_{Guid.NewGuid():N}.zip");
        try
        {
            string gameId = SyncPathHelper.SlugifyGameId(proj.Snapshot.Title);
            string memcardDir = Path.Combine(proj.Snapshot.PcPortDir, "userdata", "memcard");
            string revStatePath = Path.Combine(proj.Snapshot.PcPortDir, "userdata", "save_revision.json");
            SaveRevisionState revState = SaveRevisionTracker.RefreshAndGetState(memcardDir, revStatePath, gameId, "Golem");
            await SaveStagingManager.CreateSaveZipAsync(
                memcardDir,
                gameId,
                proj.Snapshot.Title,
                proj.Snapshot.PlatformId,
                _syncService.GetDeviceAlias(),
                tmpZip,
                revState.Revision,
                revState.LastSyncedRevision);

            SaveSyncResponse? resp = await _syncService.Client.PushSavesAsync(target.Value.Host, target.Value.Port, gameId, tmpZip);
            string msg = resp is null ? "Saves pushed." : $"Handheld Save Sync: {resp.Status} — {resp.Message}";
            StatusText.Text = msg;
            AppendLog(msg);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Push Saves failed: {ex.Message}";
            AppendLog($"Push Saves failed: {ex.Message}");
        }
        finally
        {
            _busy = false;
            try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
        }
    }

    private async Task PullSavesAsync(ResolvedProjectRecord proj)
    {
        if (_busy || _syncService is null || string.IsNullOrWhiteSpace(proj.Snapshot.PcPortDir)) return;
        (string Host, int Port)? target = ResolveTarget();
        if (target is null)
        {
            StatusText.Text = "Select a discovered handheld or enter its IP first.";
            return;
        }

        _busy = true;
        string tmpZip = Path.Combine(Path.GetTempPath(), $"golem_pull_{Guid.NewGuid():N}.zip");
        try
        {
            string gameId = SyncPathHelper.SlugifyGameId(proj.Snapshot.Title);
            await _syncService.Client.PullSavesAsync(target.Value.Host, target.Value.Port, gameId, tmpZip);

            string portDir = proj.Snapshot.PcPortDir;
            string memcardDir = Path.Combine(portDir, "userdata", "memcard");
            string revStatePath = Path.Combine(portDir, "userdata", "save_revision.json");
            SaveRevisionState localRev = SaveRevisionTracker.RefreshAndGetState(memcardDir, revStatePath, gameId, "Golem");
            SaveSyncResponse resp = await SaveStagingManager.StageAndEvaluateIncomingSaveZipAsync(
                tmpZip,
                memcardDir,
                Path.Combine(portDir, "userdata", "saves_staging"),
                Path.Combine(portDir, "userdata", "saves_backup"),
                gameId,
                proj.Snapshot.Title,
                proj.Snapshot.PlatformId,
                localRev,
                revStatePath,
                "Golem Play");

            StatusText.Text = $"PC Save Pull: {resp.Status} — {resp.Message}";
            AppendLog(StatusText.Text);
            RefreshConflictsUi();
            ProjectsRefreshRequested?.Invoke();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Pull Saves failed: {ex.Message}";
            AppendLog($"Pull Saves failed: {ex.Message}");
        }
        finally
        {
            _busy = false;
            try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
        }
    }

    private void PersistManualTargetIfUsed()
    {
        if (_registry is null) return;
        string host = (ManualHostBox.Text ?? "").Trim();
        int port = int.TryParse(ManualPortBox.Text, out int p) && p > 0 ? p : GolemSyncDefaults.DefaultPlayPort;
        if (string.IsNullOrWhiteSpace(host)) return;
        try
        {
            GolemWorkspaceConfig cfg = _registry.LoadConfig();
            cfg.HandheldSync.ManualTargetHost = host;
            cfg.HandheldSync.ManualTargetPort = port;
            _registry.SaveConfig(cfg);
        }
        catch
        {
        }
    }

    private void OnTargetPeerSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loadingUi) return;
        int idx = TargetPeerCombo.SelectedIndex;
        if (idx >= 0 && idx < _peers.Count)
        {
            ManualHostBox.Text = _peers[idx].HostIp;
            ManualPortBox.Text = _peers[idx].HttpPort.ToString();
        }
    }

    private async void OnRefreshLanClicked(object? sender, RoutedEventArgs e)
    {
        if (_syncService is null) return;
        await _syncService.RefreshDiscoveryAsync();
        RefreshPeersUi();
        StatusText.Text = "Sent LAN discovery ping.";
    }

    private async void OnProbeTargetClicked(object? sender, RoutedEventArgs e)
    {
        if (_syncService is null) return;
        string host = (ManualHostBox.Text ?? "").Trim();
        int port = int.TryParse(ManualPortBox.Text, out int p) && p > 0 ? p : GolemSyncDefaults.DefaultPlayPort;
        if (string.IsNullOrWhiteSpace(host))
        {
            StatusText.Text = "Enter an IP address to probe.";
            return;
        }

        try
        {
            PeerAnnouncement? peer = await _syncService.Client.ProbePeerAsync(host, port);
            if (peer is not null)
            {
                _probedManualPeer = peer;
                PersistManualTargetIfUsed();
                RefreshPeersUi();
                StatusText.Text = $"Connected to {peer.Alias} ({peer.Platform}) at {host}:{port}.";
                AppendLog(StatusText.Text);
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Probe failed: {ex.Message}";
            AppendLog(StatusText.Text);
        }
    }

    private void OnOpenExportFolderClicked(object? sender, RoutedEventArgs e)
    {
        if (_registry is null) return;
        string exportDir = Path.Combine(_registry.GolemRoot, "exports", "GolemPlay-linux-x64");
        string target = Directory.Exists(exportDir) ? exportDir : Path.Combine(_registry.GolemRoot, "exports");
        Directory.CreateDirectory(target);
        try
        {
            Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = target, UseShellExecute = true });
        }
        catch
        {
        }
    }

    private void AppendLog(string message)
    {
        _logSb.AppendLine($"[{DateTime.Now:HH:mm:ss}] {message}");
        LogText.Text = _logSb.ToString();
    }
}
