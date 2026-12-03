using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DecompObserver.Models;
using DecompObserver.Services;

namespace DecompObserver.Views;

public partial class SettingsWorkspaceView : UserControl
{
    private sealed class ActiveToolJob
    {
        public CancellationTokenSource Cts { get; } = new();
        public ToolchainProgress Progress { get; set; } = new(0, "Starting...", IsIndeterminate: true);
        public bool IsCancelling { get; set; }
        public DateTime LastUiUpdateUtc { get; set; } = DateTime.MinValue;
        public ProgressBar? ProgressBarControl { get; set; }
        public TextBlock? StatusTextControl { get; set; }
        public Button? CancelButtonControl { get; set; }
    }

    private readonly Dictionary<string, ActiveToolJob> _toolJobs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _toolErrorNotes = new(StringComparer.OrdinalIgnoreCase);

    public const string ScopeAgents = "agents";

    private ToolchainManagerService _toolchain = new();
    private WorkspaceRegistryService _workspaceRegistry = new();
    private string _hubRoot = "";
    private string _activeScopeId = "shared";
    private GameCanvasSnapshot? _activeSnapshot;
    private bool _bulkRunning;

    public event Action? ToolchainChanged;

    public string ActiveScopeId => _activeScopeId;
    public bool IsAgentsPanelVisible => AgentsPanel.IsVisible;
    public bool IsToolchainCardsPanelVisible => ToolchainCardsPanel.IsVisible;
    public int AgentDocsCardCount => AgentDocsListPanel.Children.Count;
    public int AgentPromptsCardCount => AgentPromptsListPanel.Children.Count;

    public SettingsWorkspaceView()
    {
        InitializeComponent();
    }

    public void Bind(string hubRoot, WorkspaceRegistryService? workspaceRegistry = null)
    {
        _hubRoot = hubRoot;
        _workspaceRegistry = workspaceRegistry ?? new WorkspaceRegistryService();
        _toolchain = new ToolchainManagerService();
        RenderToolchainSection();
    }

    public void SetActiveGameSnapshot(GameCanvasSnapshot? snapshot)
    {
        _activeSnapshot = snapshot;
        if (AgentsPanel.IsVisible)
        {
            RenderAgentsPanel();
        }
    }

    public void RefreshToolchainStatus()
    {
        RenderToolchainSection();
    }

    public void SelectScope(string scopeId)
    {
        if (string.Equals(scopeId, ScopeAgents, StringComparison.OrdinalIgnoreCase))
        {
            _activeScopeId = ScopeAgents;
            RenderToolchainSection();
            return;
        }

        if (_toolchain.Scopes.Any(s => string.Equals(s.Id, scopeId, StringComparison.OrdinalIgnoreCase)))
        {
            _activeScopeId = scopeId.ToLowerInvariant();
            RenderToolchainSection();
        }
    }

    public void UpdateSyncStatus(string syncStatusText)
    {
        if (!string.IsNullOrWhiteSpace(syncStatusText))
        {
            SettingsSyncStatusText.Text = syncStatusText;
        }
    }

    private void OnOpenToolchainRootClicked(object? sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_toolchain.ToolchainRoot);
        OpenFolderInExplorer(_toolchain.ToolchainRoot);
    }

    private async void OnDownloadScopeAllClicked(object? sender, RoutedEventArgs e)
    {
        ToolchainScopeInfo scopeInfo = _toolchain.Scopes.FirstOrDefault(s =>
            string.Equals(s.Id, _activeScopeId, StringComparison.OrdinalIgnoreCase)) ?? _toolchain.Scopes[0];

        if (_bulkRunning)
        {
            ShowInfoModal("Downloads In Progress", "A bulk toolchain operation is already running. Watch each card for live progress.");
            return;
        }

        IReadOnlyList<ToolchainToolDef> scopeTools = _toolchain.GetToolsForScope(scopeInfo.Id);
        var autoTools = scopeTools
            .Where(t => t.InstallKind is ToolchainInstallKind.GitHubRelease
                or ToolchainInstallKind.DirectUrl
                or ToolchainInstallKind.PipPackageGroup)
            .Select(t => (Tool: t, Scan: _toolchain.InspectTool(t, _hubRoot)))
            .ToList();

        var missingAuto = autoTools
            .Where(x => x.Scan.Status == ToolchainStatus.NotInstalled)
            .Select(x => x.Tool)
            .ToList();
        var updatableAuto = autoTools
            .Where(x => _toolchain.HasCachedUpdateAvailable(x.Tool, x.Scan))
            .Select(x => x.Tool)
            .ToList();

        var toProcess = missingAuto.Concat(updatableAuto).ToList();
        if (toProcess.Count == 0)
        {
            ShowInfoModal("Up to Date", $"All {scopeInfo.Label} tools are already installed and up to date.");
            return;
        }

        await RunBulkInstallAsync(toProcess, isUpdate: missingAuto.Count == 0);
    }

    private async void OnCheckLatestClicked(object? sender, RoutedEventArgs e)
    {
        if (_bulkRunning)
        {
            ShowInfoModal("Downloads In Progress", "Wait for active downloads to finish before checking for updates.");
            return;
        }

        using var cts = new CancellationTokenSource();
        var progressBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Value = 5,
            IsIndeterminate = true,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = ParseBrush("#1A1E2B", "#1A1E2B"),
            Foreground = ParseBrush("#38BDF8", "#38BDF8")
        };
        var statusText = new TextBlock
        {
            Text = "Contacting upstream releases...",
            FontSize = 11.5,
            Foreground = ParseBrush("#38BDF8", "#38BDF8"),
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        ModalDialogBorder.MaxWidth = 560;
        ModalTitleText.Text = "Checking for Latest Versions";
        ModalMessageText.Text = "Querying upstream GitHub releases and runtime APIs across all toolchain scopes...";
        ModalBodyPanel.Children.Clear();
        ModalBodyPanel.Children.Add(progressBar);
        ModalBodyPanel.Children.Add(statusText);
        ModalBodyScroll.MaxHeight = 260;
        ModalBodyScroll.IsVisible = true;
        ModalButtonsPanel.Children.Clear();

        var cancelBtn = new Button { Classes = { "secondaryPillBtn" }, Content = "Cancel" };
        cancelBtn.Click += (_, _) =>
        {
            cancelBtn.IsEnabled = false;
            cancelBtn.Content = "Cancelling...";
            try { cts.Cancel(); } catch { }
        };
        ModalButtonsPanel.Children.Add(cancelBtn);
        ModalOverlay.IsVisible = true;

        var progress = new Progress<ToolchainProgress>(p =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                progressBar.IsIndeterminate = p.IsIndeterminate;
                progressBar.Value = Math.Clamp(p.Percent, 0, 100);
                statusText.Text = p.Message;
            });
        });

        ToolchainCheckResult result;
        try
        {
            result = await _toolchain.CheckForLatestVersionsAsync(_hubRoot, progress, cts.Token);
        }
        catch (OperationCanceledException)
        {
            CloseModal();
            return;
        }
        catch (Exception ex)
        {
            CloseModal();
            ShowInfoModal("Version Check Failed", ex.Message);
            return;
        }

        CloseModal();
        RenderToolchainSection();

        if (result.Updates.Count == 0)
        {
            string msg = result.ErrorCount == 0
                ? $"Checked {result.CheckedCount} upstream tool(s). Everything installed in Golem's toolchain is already up to date."
                : $"Checked {result.CheckedCount} upstream tool(s) ({result.ErrorCount} failed: {result.LastError}). No updates found for installed tools.";
            ShowInfoModal("Up to Date", msg);
            return;
        }

        ShowUpdateConfirmModal(result.Updates);
    }

    private void RenderToolchainSection()
    {
        RenderScopeTabs();

        if (string.Equals(_activeScopeId, ScopeAgents, StringComparison.OrdinalIgnoreCase))
        {
            ToolchainScopeActionsGrid.IsVisible = false;
            ToolchainCardsPanel.IsVisible = false;
            ToolchainCardsPanel.Children.Clear();
            AgentsPanel.IsVisible = true;

            RenderAgentsPanel();
            return;
        }

        AgentsPanel.IsVisible = false;
        ToolchainScopeActionsGrid.IsVisible = true;
        ToolchainCardsPanel.IsVisible = true;

        ToolchainScopeInfo scopeInfo = _toolchain.Scopes.FirstOrDefault(s =>
            string.Equals(s.Id, _activeScopeId, StringComparison.OrdinalIgnoreCase)) ?? _toolchain.Scopes[0];

        IReadOnlyList<ToolchainToolDef> tools = _toolchain.GetToolsForScope(scopeInfo.Id);
        var inspected = tools
            .Select(t => (Tool: t, Scan: _toolchain.InspectTool(t, _hubRoot)))
            .ToList();

        long totalEstBytes = tools.Sum(t => t.EstimatedInstalledBytes);
        long installedBytes = _toolchain.GetScopeDiskUsageBytes(scopeInfo.Id);
        if (string.Equals(scopeInfo.Id, "shared", StringComparison.OrdinalIgnoreCase))
        {
            ToolchainScopeSpaceText.Text =
                $"Required for every platform · Estimated space: ~{ToolchainManagerService.FormatBytes(totalEstBytes)}" +
                (installedBytes > 0 ? $" · {ToolchainManagerService.FormatBytes(installedBytes)} installed" : "");
        }
        else
        {
            ToolchainScopeSpaceText.Text =
                $"{scopeInfo.Label} estimated space: ~{ToolchainManagerService.FormatBytes(totalEstBytes)}" +
                (installedBytes > 0 ? $" · {ToolchainManagerService.FormatBytes(installedBytes)} installed" : "");
        }
        int missingAutoCount = inspected.Count(x =>
            x.Tool.InstallKind is ToolchainInstallKind.GitHubRelease or ToolchainInstallKind.DirectUrl or ToolchainInstallKind.PipPackageGroup
            && x.Scan.Status == ToolchainStatus.NotInstalled);
        int updatableAutoCount = inspected.Count(x =>
            x.Tool.InstallKind is ToolchainInstallKind.GitHubRelease or ToolchainInstallKind.DirectUrl or ToolchainInstallKind.PipPackageGroup
            && _toolchain.HasCachedUpdateAvailable(x.Tool, x.Scan));
        DownloadScopeAllBtn.Content = (missingAutoCount == 0 && updatableAutoCount > 0)
            ? $"Update {scopeInfo.Label} ({updatableAutoCount})"
            : (missingAutoCount > 0 && updatableAutoCount > 0)
                ? $"Install & Update {scopeInfo.Label}"
                : $"Download All {scopeInfo.Label}";

        var notInstalledTools = inspected
            .Where(x => x.Scan.Status == ToolchainStatus.NotInstalled)
            .ToList();
        var installedTools = inspected
            .Where(x => x.Scan.Status != ToolchainStatus.NotInstalled)
            .ToList();

        ToolchainCardsPanel.Children.Clear();
        if (notInstalledTools.Count > 0)
        {
            ToolchainCardsPanel.Children.Add(MakeSectionHeader("NOT INSTALLED", notInstalledTools.Count, "#F59E0B"));
            foreach ((ToolchainToolDef tool, ToolchainScanResult scan) in notInstalledTools)
            {
                ToolchainCardsPanel.Children.Add(BuildToolCard(tool, scan));
            }
        }

        if (notInstalledTools.Count > 0 && installedTools.Count > 0)
        {
            ToolchainCardsPanel.Children.Add(new Border
            {
                Height = 1,
                Background = ParseBrush("#222634", "#222634"),
                Margin = new Thickness(0, 6, 0, 4)
            });
        }

        if (installedTools.Count > 0)
        {
            ToolchainCardsPanel.Children.Add(MakeSectionHeader("INSTALLED", installedTools.Count, "#34D399"));
            foreach ((ToolchainToolDef tool, ToolchainScanResult scan) in installedTools)
            {
                ToolchainCardsPanel.Children.Add(BuildToolCard(tool, scan));
            }
        }
    }

    private void RenderScopeTabs()
    {
        ToolchainScopeTabsPanel.Children.Clear();
        foreach (ToolchainScopeInfo scope in _toolchain.Scopes)
        {
            bool active = string.Equals(scope.Id, _activeScopeId, StringComparison.OrdinalIgnoreCase);
            (int ready, int total) = _toolchain.GetScopeCounts(scope.Id, _hubRoot);
            int notInstalled = Math.Max(0, total - ready);
            IBrush accent = ParseBrush(scope.AccentHex, "#3B82F6");

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(new TextBlock
            {
                Text = scope.Label,
                FontSize = 11.5,
                FontWeight = FontWeight.Bold,
                Foreground = active ? ParseBrush("#FFFFFF", "#FFFFFF") : ParseBrush("#CBD5E1", "#CBD5E1"),
                VerticalAlignment = VerticalAlignment.Center
            });
            if (notInstalled > 0)
            {
                row.Children.Add(new Border
                {
                    Background = ParseBrush("#2A1F0D", "#2A1F0D"),
                    BorderBrush = ParseBrush("#B45309", "#B45309"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(6, 1),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = notInstalled.ToString(),
                        FontSize = 10,
                        FontWeight = FontWeight.Bold,
                        Foreground = ParseBrush("#FCD34D", "#FCD34D"),
                        VerticalAlignment = VerticalAlignment.Center
                    }
                });
            }

            var btn = new Button
            {
                Classes = { "platformTabBtn" },
                Background = active ? ParseBrush("#1E2230", "#1E2230") : ParseBrush("#0D0F14", "#0D0F14"),
                BorderBrush = active ? accent : ParseBrush("#222634", "#222634"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 6),
                Content = row
            };
            string capturedScope = scope.Id;
            btn.Click += (_, _) => SelectScope(capturedScope);
            ToolchainScopeTabsPanel.Children.Add(btn);
        }

        bool agentsActive = string.Equals(_activeScopeId, ScopeAgents, StringComparison.OrdinalIgnoreCase);
        var agentsTabBtn = new Button
        {
            Classes = { "platformTabBtn" },
            Background = agentsActive ? ParseBrush("#1E2230", "#1E2230") : ParseBrush("#0D0F14", "#0D0F14"),
            BorderBrush = agentsActive ? ParseBrush("#10B981", "#10B981") : ParseBrush("#222634", "#222634"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 6),
            Content = new TextBlock
            {
                Text = "Agents",
                FontSize = 11.5,
                FontWeight = FontWeight.Bold,
                Foreground = agentsActive ? ParseBrush("#FFFFFF", "#FFFFFF") : ParseBrush("#CBD5E1", "#CBD5E1"),
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        agentsTabBtn.Click += (_, _) => SelectScope(ScopeAgents);
        ToolchainScopeTabsPanel.Children.Add(agentsTabBtn);
    }

    private Border BuildToolCard(ToolchainToolDef tool, ToolchainScanResult scan)
    {
        bool hasActiveJob = _toolJobs.TryGetValue(tool.Id, out ActiveToolJob? activeJob);
        bool hasErrNote = _toolErrorNotes.TryGetValue(tool.Id, out string? errNote);

        var leftCol = new StackPanel
        {
            Spacing = 4,
            Margin = new Thickness(0, 0, 14, 0),
            VerticalAlignment = VerticalAlignment.Center
        };

        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center
        };
        titleRow.Children.Add(new TextBlock
        {
            Text = tool.Name,
            FontSize = 13.5,
            FontWeight = FontWeight.Bold,
            Foreground = ParseBrush("#F8FAFC", "#F8FAFC"),
            VerticalAlignment = VerticalAlignment.Center
        });
        if (scan.Status == ToolchainStatus.DetectedExternal)
        {
            titleRow.Children.Add(MakeChip("External", "#0F223A", "#0284C7", "#7DD3FC"));
        }
        leftCol.Children.Add(titleRow);

        var descBlock = new TextBlock
        {
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };
        descBlock.Inlines!.Add(new Run(tool.Description)
        {
            Foreground = ParseBrush("#94A3B8", "#94A3B8")
        });

        ToolchainLatestInfo? cachedLatest = _toolchain.TryGetCachedLatestInfo(tool.Id);
        bool hasUpdate = _toolchain.HasCachedUpdateAvailable(tool, scan);
        if (hasUpdate && cachedLatest is not null)
        {
            string oldVer = string.IsNullOrWhiteSpace(scan.VersionLabel) ? "unknown" : scan.VersionLabel;
            descBlock.Inlines.Add(new Run($"  ·  Update available: {oldVer} → {cachedLatest.LatestVersion}")
            {
                Foreground = ParseBrush("#38BDF8", "#38BDF8"),
                FontWeight = FontWeight.SemiBold
            });
        }
        else if (scan.Status == ToolchainStatus.Installed && !string.IsNullOrWhiteSpace(scan.VersionLabel))
        {
            descBlock.Inlines.Add(new Run($"  ·  Installed ({scan.VersionLabel})")
            {
                Foreground = ParseBrush("#64748B", "#64748B")
            });
        }
        else if (scan.Status == ToolchainStatus.NotInstalled && cachedLatest is not null && !string.IsNullOrWhiteSpace(cachedLatest.LatestVersion))
        {
            descBlock.Inlines.Add(new Run($"  ·  Latest: {cachedLatest.LatestVersion}")
            {
                Foreground = ParseBrush("#64748B", "#64748B")
            });
        }
        else if (scan.Status == ToolchainStatus.DetectedExternal && !string.IsNullOrWhiteSpace(scan.ResolvedPath))
        {
            descBlock.Inlines.Add(new Run($"  ·  Linked: {scan.ResolvedPath}")
            {
                Foreground = ParseBrush("#38BDF8", "#38BDF8")
            });
        }
        leftCol.Children.Add(descBlock);

        // Inline loading bar & status text
        if (hasActiveJob && activeJob is not null)
        {
            var progressStack = new StackPanel
            {
                Spacing = 4,
                Margin = new Thickness(0, 4, 0, 0)
            };
            var progressBar = new ProgressBar
            {
                Minimum = 0,
                Maximum = 100,
                Value = Math.Clamp(activeJob.Progress.Percent, 0, 100),
                IsIndeterminate = activeJob.Progress.IsIndeterminate,
                Height = 5,
                CornerRadius = new CornerRadius(3),
                Background = ParseBrush("#1A1E2B", "#1A1E2B"),
                Foreground = ParseBrush("#38BDF8", "#38BDF8")
            };
            var statusText = new TextBlock
            {
                Text = activeJob.IsCancelling ? "Cancelling..." : activeJob.Progress.Message,
                FontSize = 11.5,
                Foreground = ParseBrush(activeJob.IsCancelling ? "#FCA5A5" : "#38BDF8", "#38BDF8"),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            activeJob.ProgressBarControl = progressBar;
            activeJob.StatusTextControl = statusText;

            progressStack.Children.Add(progressBar);
            progressStack.Children.Add(statusText);
            leftCol.Children.Add(progressStack);
        }
        else if (hasErrNote && !string.IsNullOrWhiteSpace(errNote))
        {
            leftCol.Children.Add(new TextBlock
            {
                Text = errNote,
                FontSize = 11.5,
                Foreground = ParseBrush("#F87171", "#F87171"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            });
        }

        // Right-column actions
        Control rightActions = BuildToolActionControls(tool, scan, activeJob);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto")
        };
        Grid.SetColumn(leftCol, 0);
        Grid.SetColumn(rightActions, 1);
        grid.Children.Add(leftCol);
        grid.Children.Add(rightActions);

        var card = new Border
        {
            Background = ParseBrush("#0D0F14", "#0D0F14"),
            BorderBrush = ParseBrush("#1E2230", "#1E2230"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 11),
            Child = grid
        };
        if (!string.IsNullOrWhiteSpace(scan.ResolvedPath))
        {
            ToolTip.SetTip(card, scan.ResolvedPath);
        }

        return card;
    }

    private Control BuildToolActionControls(ToolchainToolDef tool, ToolchainScanResult scan, ActiveToolJob? activeJob)
    {
        bool isRunning = activeJob is not null;
        if (tool.InstallKind == ToolchainInstallKind.Bundled)
        {
            return new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { MakeChip("Built-in", "#0B2018", "#059669", "#6EE7B7") }
            };
        }

        var actionRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (isRunning && activeJob is not null)
        {
            Button cancelBtn = MakeCompactButton(activeJob.IsCancelling ? "Cancelling..." : "Cancel", isPrimary: false, isDanger: true);
            cancelBtn.IsEnabled = !activeJob.IsCancelling;
            cancelBtn.Click += (_, _) => CancelToolJob(tool.Id);
            activeJob.CancelButtonControl = cancelBtn;
            actionRow.Children.Add(cancelBtn);
            return actionRow;
        }

        if (scan.Status == ToolchainStatus.Installed)
        {
            bool hasUpdate = _toolchain.HasCachedUpdateAvailable(tool, scan);
            Button reinstallBtn = MakeCompactButton(hasUpdate ? "Update" : "Reinstall", isPrimary: hasUpdate);
            reinstallBtn.Click += async (_, _) => await RunToolInstallJobAsync(
                tool,
                (prog, ct) => _toolchain.DownloadAndInstallAsync(tool, _hubRoot, prog, ct));
            actionRow.Children.Add(reinstallBtn);

            Button removeBtn = MakeCompactButton("Remove", isPrimary: false, isDanger: true);
            removeBtn.Click += (_, _) =>
            {
                try
                {
                    _toolchain.RemoveInstalledTool(tool);
                    _toolErrorNotes.Remove(tool.Id);
                    RenderToolchainSection();
                    ToolchainChanged?.Invoke();
                }
                catch (Exception ex)
                {
                    _toolErrorNotes[tool.Id] = ex.Message;
                    RenderToolchainSection();
                }
            };
            actionRow.Children.Add(removeBtn);
        }
        else if (scan.Status == ToolchainStatus.DetectedExternal)
        {
            Button changeLinkBtn = MakeCompactButton("Change Link", isPrimary: false);
            changeLinkBtn.Click += (_, _) => ShowLinkToolModal(tool, scan.ResolvedPath);
            actionRow.Children.Add(changeLinkBtn);

            Button unlinkBtn = MakeCompactButton("Unlink", isPrimary: false, isDanger: true);
            unlinkBtn.Click += (_, _) =>
            {
                _toolchain.UnlinkExternalTool(tool);
                _toolErrorNotes.Remove(tool.Id);
                RenderToolchainSection();
                ToolchainChanged?.Invoke();
            };
            actionRow.Children.Add(unlinkBtn);

            Button dlBtn = MakeCompactButton("Download", isPrimary: false);
            dlBtn.Click += async (_, _) => await RunToolInstallJobAsync(
                tool,
                (prog, ct) => _toolchain.DownloadAndInstallAsync(tool, _hubRoot, prog, ct));
            actionRow.Children.Add(dlBtn);
        }
        else
        {
            Button linkBtn = MakeCompactButton("Link Existing", isPrimary: false);
            linkBtn.Click += (_, _) => ShowLinkToolModal(tool, null);
            actionRow.Children.Add(linkBtn);

            Button dlBtn = MakeCompactButton("Download", isPrimary: true);
            dlBtn.Click += async (_, _) => await RunToolInstallJobAsync(
                tool,
                (prog, ct) => _toolchain.DownloadAndInstallAsync(tool, _hubRoot, prog, ct));
            actionRow.Children.Add(dlBtn);
        }

        return actionRow;
    }

    private async Task RunBulkInstallAsync(IReadOnlyList<ToolchainToolDef> queue, bool isUpdate)
    {
        if (_bulkRunning || queue.Count == 0) return;

        _bulkRunning = true;
        DownloadScopeAllBtn.IsEnabled = false;
        CheckLatestBtn.IsEnabled = false;

        var preQueuedJobs = new Dictionary<string, ActiveToolJob>(StringComparer.OrdinalIgnoreCase);
        foreach (ToolchainToolDef tool in queue)
        {
            if (_toolJobs.ContainsKey(tool.Id)) continue;
            var job = new ActiveToolJob
            {
                Progress = new ToolchainProgress(0, isUpdate ? "Queued for update..." : "Queued...", IsIndeterminate: true)
            };
            _toolJobs[tool.Id] = job;
            _toolErrorNotes.Remove(tool.Id);
            preQueuedJobs[tool.Id] = job;
        }

        if (!queue.Any(t => string.Equals(t.Scope, _activeScopeId, StringComparison.OrdinalIgnoreCase)))
        {
            _activeScopeId = queue[0].Scope;
        }
        RenderToolchainSection();

        int succeeded = 0;
        int cancelled = 0;
        int failed = 0;

        try
        {
            foreach (ToolchainToolDef tool in queue)
            {
                if (!preQueuedJobs.TryGetValue(tool.Id, out ActiveToolJob? job))
                {
                    continue;
                }

                if (job.IsCancelling || job.Cts.IsCancellationRequested)
                {
                    _toolJobs.Remove(tool.Id);
                    _toolErrorNotes[tool.Id] = "Cancelled.";
                    job.Cts.Dispose();
                    cancelled++;
                    RenderToolchainSection();
                    continue;
                }

                (bool ok, bool wasCancelled) = await ExecuteToolJobAsync(
                    tool,
                    job,
                    (prog, ct) => _toolchain.DownloadAndInstallAsync(tool, _hubRoot, prog, ct));
                if (ok) succeeded++;
                else if (wasCancelled) cancelled++;
                else failed++;
            }
        }
        finally
        {
            _bulkRunning = false;
            DownloadScopeAllBtn.IsEnabled = true;
            CheckLatestBtn.IsEnabled = true;
            RenderToolchainSection();
        }

        string noun = isUpdate ? "updated" : "installed";
        string summary = failed == 0 && cancelled == 0
            ? $"Successfully {noun} {succeeded} tool(s)."
            : $"Completed: {succeeded} {noun}, {cancelled} cancelled, {failed} failed (check individual cards for details).";
        ShowInfoModal("Downloads Finished!", summary);
    }

    private Task<bool> RunToolInstallJobAsync(
        ToolchainToolDef tool,
        Func<IProgress<ToolchainProgress>, CancellationToken, Task<ToolchainScanResult>> work)
    {
        if (_toolJobs.ContainsKey(tool.Id)) return Task.FromResult(false);

        var job = new ActiveToolJob();
        _toolJobs[tool.Id] = job;
        _toolErrorNotes.Remove(tool.Id);
        RenderToolchainSection();

        return RunWrappedJobAsync(tool, job, work);
    }

    private async Task<bool> RunWrappedJobAsync(
        ToolchainToolDef tool,
        ActiveToolJob job,
        Func<IProgress<ToolchainProgress>, CancellationToken, Task<ToolchainScanResult>> work)
    {
        (bool ok, _) = await ExecuteToolJobAsync(tool, job, work);
        return ok;
    }

    private async Task<(bool Succeeded, bool Cancelled)> ExecuteToolJobAsync(
        ToolchainToolDef tool,
        ActiveToolJob job,
        Func<IProgress<ToolchainProgress>, CancellationToken, Task<ToolchainScanResult>> work)
    {
        var progress = new Progress<ToolchainProgress>(p =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_toolJobs.TryGetValue(tool.Id, out ActiveToolJob? current))
                {
                    return;
                }

                bool modeChanged = current.Progress.IsIndeterminate != p.IsIndeterminate;
                current.Progress = p;

                DateTime now = DateTime.UtcNow;
                if (!modeChanged && p.Percent < 99.5 && (now - current.LastUiUpdateUtc).TotalMilliseconds < 50)
                {
                    return;
                }
                current.LastUiUpdateUtc = now;

                if (current.ProgressBarControl is not null)
                {
                    current.ProgressBarControl.IsIndeterminate = p.IsIndeterminate;
                    current.ProgressBarControl.Value = Math.Clamp(p.Percent, 0, 100);
                }
                if (current.StatusTextControl is not null && !current.IsCancelling)
                {
                    current.StatusTextControl.Text = p.Message;
                }
            });
        });

        try
        {
            await work(progress, job.Cts.Token);
            _toolJobs.Remove(tool.Id);
            RenderToolchainSection();
            ToolchainChanged?.Invoke();
            return (true, false);
        }
        catch (OperationCanceledException)
        {
            _toolJobs.Remove(tool.Id);
            _toolErrorNotes[tool.Id] = "Cancelled.";
            RenderToolchainSection();
            return (false, true);
        }
        catch (Exception ex)
        {
            _toolJobs.Remove(tool.Id);
            _toolErrorNotes[tool.Id] = ex.Message;
            RenderToolchainSection();
            return (false, false);
        }
        finally
        {
            job.Cts.Dispose();
        }
    }

    private void ShowUpdateConfirmModal(IReadOnlyList<ToolchainUpdateCandidate> updates)
    {
        ModalDialogBorder.MaxWidth = 560;
        ModalBodyScroll.MaxHeight = 260;
        long totalEst = updates.Sum(u => u.EstimatedBytes);
        ModalTitleText.Text = "Updates Available";
        ModalMessageText.Text =
            $"Newer upstream releases were found for {updates.Count} installed tool(s). " +
            $"Updating will replace those existing copies in toolchain/ (~{ToolchainManagerService.FormatBytes(totalEst)} on disk). " +
            "Do you want to update them now?";

        ModalBodyPanel.Children.Clear();
        foreach (ToolchainUpdateCandidate upd in updates)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var nameTb = new TextBlock
            {
                Text = upd.Tool.Name,
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                Foreground = ParseBrush("#F8FAFC", "#F8FAFC"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            var verRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center
            };
            verRow.Children.Add(new TextBlock
            {
                Text = upd.CurrentVersion,
                FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
                FontSize = 11,
                Foreground = ParseBrush("#94A3B8", "#94A3B8"),
                VerticalAlignment = VerticalAlignment.Center
            });
            verRow.Children.Add(new TextBlock
            {
                Text = "→",
                FontSize = 11,
                Foreground = ParseBrush("#64748B", "#64748B"),
                VerticalAlignment = VerticalAlignment.Center
            });
            verRow.Children.Add(new TextBlock
            {
                Text = upd.LatestVersion,
                FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
                FontSize = 11,
                FontWeight = FontWeight.Bold,
                Foreground = ParseBrush("#38BDF8", "#38BDF8"),
                VerticalAlignment = VerticalAlignment.Center
            });

            Grid.SetColumn(nameTb, 0);
            Grid.SetColumn(verRow, 1);
            row.Children.Add(nameTb);
            row.Children.Add(verRow);

            ModalBodyPanel.Children.Add(new Border
            {
                Background = ParseBrush("#0D0F14", "#0D0F14"),
                BorderBrush = ParseBrush("#1E2230", "#1E2230"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(11, 8),
                Child = row
            });
        }

        ModalBodyScroll.IsVisible = true;
        ModalButtonsPanel.Children.Clear();

        var noBtn = new Button { Classes = { "secondaryPillBtn" }, Content = "No" };
        noBtn.Click += (_, _) => CloseModal();

        var yesBtn = new Button { Classes = { "primaryPillBtn" }, Content = "Yes, Update" };
        yesBtn.Click += async (_, _) =>
        {
            CloseModal();
            await RunBulkInstallAsync(updates.Select(u => u.Tool).ToList(), isUpdate: true);
        };

        ModalButtonsPanel.Children.Add(noBtn);
        ModalButtonsPanel.Children.Add(yesBtn);
        ModalOverlay.IsVisible = true;
    }

    private void ShowInfoModal(string title, string message)
    {
        ModalDialogBorder.MaxWidth = 560;
        ModalBodyScroll.MaxHeight = 260;
        ModalTitleText.Text = title;
        ModalMessageText.Text = message;
        ModalBodyPanel.Children.Clear();
        ModalBodyScroll.IsVisible = false;
        ModalButtonsPanel.Children.Clear();

        var okBtn = new Button { Classes = { "primaryPillBtn" }, Content = "OK" };
        okBtn.Click += (_, _) => CloseModal();
        ModalButtonsPanel.Children.Add(okBtn);
        ModalOverlay.IsVisible = true;
    }

    private void CloseModal()
    {
        ModalOverlay.IsVisible = false;
        ModalDialogBorder.MaxWidth = 560;
        ModalBodyScroll.MaxHeight = 260;
        ModalBodyPanel.Children.Clear();
        ModalButtonsPanel.Children.Clear();
    }

    private void ShowLinkToolModal(ToolchainToolDef tool, string? currentPath)
    {
        ModalDialogBorder.MaxWidth = 560;
        ModalBodyScroll.MaxHeight = 260;
        ModalTitleText.Text = $"Link External · {tool.Name}";
        ModalMessageText.Text = "Point Golem to an existing installation folder or executable on your machine. Golem will track this path without copying files.";
        ModalBodyPanel.Children.Clear();
        ModalButtonsPanel.Children.Clear();

        var pathBox = new TextBox
        {
            Text = currentPath ?? "",
            Watermark = "Path to existing tool folder or executable...",
            Background = ParseBrush("#0D0F14", "#0D0F14"),
            Foreground = ParseBrush("#F8FAFC", "#F8FAFC"),
            BorderBrush = ParseBrush("#272A35", "#272A35"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(9, 6),
            FontSize = 12,
            MinHeight = 32
        };

        var pickRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,6,Auto,6,Auto") };
        Grid.SetColumn(pathBox, 0);
        pickRow.Children.Add(pathBox);

        Button folderBtn = MakeCompactButton("Folder...", isPrimary: false);
        folderBtn.Click += async (_, _) =>
        {
            TopLevel? top = TopLevel.GetTopLevel(this);
            if (top?.StorageProvider is null) return;
            IReadOnlyList<IStorageFolder> picked = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = $"Select {tool.Name} Folder",
                AllowMultiple = false
            });
            string? local = picked.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(local)) pathBox.Text = local;
        };
        Grid.SetColumn(folderBtn, 2);
        pickRow.Children.Add(folderBtn);

        Button fileBtn = MakeCompactButton("File...", isPrimary: false);
        fileBtn.Click += async (_, _) =>
        {
            TopLevel? top = TopLevel.GetTopLevel(this);
            if (top?.StorageProvider is null) return;
            IReadOnlyList<IStorageFile> picked = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = $"Select {tool.Name} Executable or Archive",
                AllowMultiple = false
            });
            string? local = picked.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(local)) pathBox.Text = local;
        };
        Grid.SetColumn(fileBtn, 4);
        pickRow.Children.Add(fileBtn);

        ModalBodyPanel.Children.Add(pickRow);

        var errText = new TextBlock
        {
            IsVisible = false,
            FontSize = 11.5,
            Foreground = ParseBrush("#FCA5A5", "#FCA5A5"),
            TextWrapping = TextWrapping.Wrap
        };
        ModalBodyPanel.Children.Add(errText);

        if (tool.ExpectedMarkerFiles.Length > 0)
        {
            ModalBodyPanel.Children.Add(new TextBlock
            {
                Text = $"Expected executable/marker: {string.Join(", ", tool.ExpectedMarkerFiles)}",
                FontSize = 11,
                Foreground = ParseBrush("#64748B", "#64748B"),
                TextWrapping = TextWrapping.Wrap
            });
        }

        ModalBodyScroll.IsVisible = true;

        var cancelBtn = new Button { Classes = { "secondaryPillBtn" }, Content = "Cancel" };
        cancelBtn.Click += (_, _) => CloseModal();

        var saveBtn = new Button { Classes = { "primaryPillBtn" }, Content = "Save Link" };
        saveBtn.Click += (_, _) =>
        {
            try
            {
                _toolchain.LinkExternalTool(tool, pathBox.Text ?? "", _hubRoot);
                _toolErrorNotes.Remove(tool.Id);
                CloseModal();
                RenderToolchainSection();
                ShowBanner($"Linked {tool.Name} to external path: {pathBox.Text?.Trim()}", isError: false);
                ToolchainChanged?.Invoke();
            }
            catch (Exception ex)
            {
                errText.Text = ex.Message;
                errText.IsVisible = true;
            }
        };

        ModalButtonsPanel.Children.Add(cancelBtn);
        ModalButtonsPanel.Children.Add(saveBtn);
        ModalOverlay.IsVisible = true;
    }

    private void CancelToolJob(string toolId)
    {
        if (_toolJobs.TryGetValue(toolId, out ActiveToolJob? job))
        {
            job.IsCancelling = true;
            if (job.CancelButtonControl is not null)
            {
                job.CancelButtonControl.Content = "Cancelling...";
                job.CancelButtonControl.IsEnabled = false;
            }
            if (job.StatusTextControl is not null)
            {
                job.StatusTextControl.Text = "Cancelling...";
                job.StatusTextControl.Foreground = ParseBrush("#FCA5A5", "#FCA5A5");
            }
            try { job.Cts.Cancel(); } catch { }
        }
    }

    private void ShowBanner(string message, bool isError)
    {
        ToolchainBannerText.Text = message;
        ToolchainBannerBorder.Background = isError ? ParseBrush("#241217", "#241217") : ParseBrush("#0F1D2E", "#0F1D2E");
        ToolchainBannerBorder.BorderBrush = isError ? ParseBrush("#DC2626", "#DC2626") : ParseBrush("#2563EB", "#2563EB");
        ToolchainBannerBorder.IsVisible = true;
    }

    private void HideBanner()
    {
        ToolchainBannerBorder.IsVisible = false;
        ToolchainBannerText.Text = "";
    }

    private static StackPanel MakeSectionHeader(string title, int count, string accentHex)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(2, 2, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        row.Children.Add(new TextBlock
        {
            Text = $"{title} · {count}",
            FontSize = 10.5,
            FontWeight = FontWeight.Bold,
            LetterSpacing = 0.8,
            Foreground = ParseBrush(accentHex, "#94A3B8"),
            VerticalAlignment = VerticalAlignment.Center
        });
        return row;
    }

    private static Border MakeChip(string text, string bgHex, string bdHex, string fgHex) => new()
    {
        Background = ParseBrush(bgHex, "#161821"),
        BorderBrush = ParseBrush(bdHex, "#272A35"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(6, 1.5),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = text,
            FontSize = 9.5,
            FontWeight = FontWeight.Bold,
            Foreground = ParseBrush(fgHex, "#CBD5E1")
        }
    };

    private static Button MakeCompactButton(string text, bool isPrimary, bool isDanger = false)
    {
        var btn = new Button
        {
            Classes = { isPrimary ? "primaryPillBtn" : "secondaryPillBtn" },
            Content = text,
            MinHeight = 27,
            Padding = new Thickness(10, 3),
            FontSize = 11
        };
        if (isDanger)
        {
            btn.Background = ParseBrush("#241217", "#241217");
            btn.BorderBrush = ParseBrush("#991B1B", "#991B1B");
            btn.Foreground = ParseBrush("#FCA5A5", "#FCA5A5");
        }
        return btn;
    }

    private sealed record AgentDocEntry(
        string Name,
        string Badge,
        string BadgeBgHex,
        string BadgeBorderHex,
        string BadgeFgHex,
        string Description,
        string FullPath,
        bool IsDirectory = false);

    private sealed record AgentPromptEntry(
        string Title,
        string Description,
        string SourceSubtitle,
        string SourceRelativePath,
        Func<string> BuildPrompt);

    private void RenderAgentsPanel()
    {
        string golemRoot = !string.IsNullOrWhiteSpace(_workspaceRegistry.GolemRoot)
            ? _workspaceRegistry.GolemRoot
            : (!string.IsNullOrWhiteSpace(_hubRoot) ? _hubRoot : AppContext.BaseDirectory);
        string agentDocsDir = Path.Combine(golemRoot, "agent_docs");
        string extrasDir = Path.Combine(agentDocsDir, "extras");

        var docItems = new List<AgentDocEntry>
        {
            new(
                "AGENTS.md",
                "Standing Rules",
                "#2A1F0D", "#B45309", "#FCD34D",
                "Auto-loaded workspace boundaries, anti-cheat rules, and verification gates.",
                Path.Combine(golemRoot, "AGENTS.md")),
            new(
                "FOR_AGENTS.md",
                "Entrypoint Router",
                "#0B2018", "#059669", "#6EE7B7",
                "Agent entrypoint with Golden Rules and topic guide links.",
                _workspaceRegistry.ForAgentsPath),
            new(
                "golem_context.json",
                "Live Auto-Synced",
                "#0F223A", "#0284C7", "#7DD3FC",
                "Auto-synced JSON snapshot of paths, tools, and project progress.",
                _workspaceRegistry.ContextFilePath),
            new(
                "agent_docs/SEMANTIC_WORKFLOW.md",
                "Decomp Guide",
                "#0B2018", "#059669", "#6EE7B7",
                "Stages 0–5 clean C99 decompilation and telemetry rules.",
                Path.Combine(agentDocsDir, "SEMANTIC_WORKFLOW.md")),
            new(
                "agent_docs/PC_PORT_WORKFLOW.md",
                "PC Port Guide",
                "#172038", "#2563EB", "#93C5FD",
                "Native Windows PC port standards, safeguards, and deploy rules.",
                Path.Combine(agentDocsDir, "PC_PORT_WORKFLOW.md")),
            new(
                "agent_docs/TOOLCHAIN_REFERENCE.md",
                "Tools Catalog",
                "#1F1936", "#7C3AED", "#C4B5FD",
                "Catalog of every managed and bundled tool across platforms.",
                Path.Combine(agentDocsDir, "TOOLCHAIN_REFERENCE.md")),
            new(
                "agent_docs/CLI_AND_SYNC.md",
                "CLI Reference",
                "#1E2230", "#475569", "#CBD5E1",
                "Headless CLI commands, GUI summoning, and context schema.",
                Path.Combine(agentDocsDir, "CLI_AND_SYNC.md")),
            new(
                "agent_docs/extras/",
                "Deep-Dive Codex",
                "#261835", "#9333EA", "#D8B4FE",
                "Optional PS2 playbooks and PC/PS1 hardware codexes.",
                extrasDir,
                IsDirectory: true)
        };

        AgentDocsHeaderText.Text = $"AGENT DOCS & LIVE CONTEXT · {docItems.Count}";
        AgentDocsListPanel.Children.Clear();
        foreach (AgentDocEntry doc in docItems)
        {
            AgentDocsListPanel.Children.Add(BuildAgentDocCard(doc));
        }

        GameCanvasSnapshot previewSnap = GetPreviewSnapshot();
        string effectiveHubRoot = !string.IsNullOrWhiteSpace(_hubRoot) ? _hubRoot : golemRoot;

        AgentPromptsHeaderText.Text = "PROMPT GENERATORS & LOGIC · 4";
        AgentPromptsSubtitleText.Text = _activeSnapshot is not null
            ? $"Preview targets \"{_activeSnapshot.Title}\" ({_activeSnapshot.PlatformId.ToUpperInvariant()})."
            : "Preview uses a sample game.";

        var promptItems = new List<AgentPromptEntry>
        {
            new(
                "Generate Decomp Prompt",
                "Autonomous Stages 0–5 zero-cheat decomp mission with verify gates.",
                "FullRunPromptService.BuildDecompPrompt() · src/Services/FullRunPromptService.cs",
                Path.Combine("src", "Services", "FullRunPromptService.cs"),
                () => FullRunPromptService.BuildDecompPrompt(previewSnap, effectiveHubRoot, _toolchain, null)),
            new(
                "Generate PC Port Prompt",
                "Autonomous PC port build with 30-second live smoke-test loop.",
                "FullRunPromptService.BuildPcPortPrompt() · src/Services/FullRunPromptService.cs",
                Path.Combine("src", "Services", "FullRunPromptService.cs"),
                () => FullRunPromptService.BuildPcPortPrompt(previewSnap, effectiveHubRoot, _toolchain, null)),
            new(
                "Copy AI Handoff",
                "General workspace handshake with paths and standing rules.",
                "WorkspaceRegistryService.BuildAiHandoffPrompt() · src/Services/WorkspaceRegistryService.cs",
                Path.Combine("src", "Services", "WorkspaceRegistryService.cs"),
                () => _workspaceRegistry.BuildAiHandoffPrompt(effectiveHubRoot)),
            new(
                "Copy LLM Prompt (Bug Reports)",
                "Bundles selected F12 bug reports and unpacked files for triage.",
                "PortBugReportService.BuildPromptForSelectedReports() · src/Services/PortBugReportService.cs",
                Path.Combine("src", "Services", "PortBugReportService.cs"),
                () => BuildBugReportPreviewPrompt(previewSnap, effectiveHubRoot))
        };

        AgentPromptsListPanel.Children.Clear();
        foreach (AgentPromptEntry prompt in promptItems)
        {
            AgentPromptsListPanel.Children.Add(BuildAgentPromptCard(prompt, golemRoot));
        }
    }

    private Border BuildAgentDocCard(AgentDocEntry doc)
    {
        bool exists = doc.IsDirectory ? Directory.Exists(doc.FullPath) : File.Exists(doc.FullPath);

        var leftCol = new StackPanel
        {
            Spacing = 2,
            Margin = new Thickness(0, 0, 14, 0),
            VerticalAlignment = VerticalAlignment.Center
        };

        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center
        };
        titleRow.Children.Add(new TextBlock
        {
            Text = doc.Name,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
            FontSize = 12.5,
            FontWeight = FontWeight.Bold,
            Foreground = ParseBrush("#F8FAFC", "#F8FAFC"),
            VerticalAlignment = VerticalAlignment.Center
        });
        titleRow.Children.Add(MakeChip(doc.Badge, doc.BadgeBgHex, doc.BadgeBorderHex, doc.BadgeFgHex));

        if (doc.IsDirectory && exists)
        {
            int fileCount = 0;
            try
            {
                fileCount = Directory.EnumerateFiles(doc.FullPath, "*", SearchOption.AllDirectories).Count();
            }
            catch { }
            titleRow.Children.Add(MakeChip($"{fileCount} files", "#161821", "#272A35", "#94A3B8"));
        }
        else if (!exists)
        {
            titleRow.Children.Add(MakeChip("Missing", "#2A1F0D", "#B45309", "#FCD34D"));
        }

        leftCol.Children.Add(titleRow);
        leftCol.Children.Add(new TextBlock
        {
            Text = doc.Description,
            FontSize = 11.5,
            Foreground = ParseBrush("#94A3B8", "#94A3B8"),
            TextWrapping = TextWrapping.Wrap
        });

        Button openBtn = MakeCompactButton("Open", isPrimary: false);
        openBtn.IsEnabled = exists;
        openBtn.VerticalAlignment = VerticalAlignment.Center;
        openBtn.Click += (_, _) => OpenFileOrFolder(doc.FullPath, doc.IsDirectory);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(leftCol, 0);
        Grid.SetColumn(openBtn, 1);
        grid.Children.Add(leftCol);
        grid.Children.Add(openBtn);

        var card = new Border
        {
            Background = ParseBrush("#0D0F14", "#0D0F14"),
            BorderBrush = ParseBrush("#1E2230", "#1E2230"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 9),
            Child = grid
        };
        ToolTip.SetTip(card, doc.FullPath);
        return card;
    }

    private Border BuildAgentPromptCard(AgentPromptEntry prompt, string golemRoot)
    {
        string sourceFull = Path.Combine(golemRoot, prompt.SourceRelativePath);
        bool sourceExists = File.Exists(sourceFull);

        var leftCol = new StackPanel
        {
            Spacing = 2,
            Margin = new Thickness(0, 0, 14, 0),
            VerticalAlignment = VerticalAlignment.Center
        };

        leftCol.Children.Add(new TextBlock
        {
            Text = prompt.Title,
            FontSize = 13,
            FontWeight = FontWeight.Bold,
            Foreground = ParseBrush("#F8FAFC", "#F8FAFC")
        });

        leftCol.Children.Add(new TextBlock
        {
            Text = prompt.Description,
            FontSize = 11.5,
            Foreground = ParseBrush("#94A3B8", "#94A3B8"),
            TextWrapping = TextWrapping.Wrap
        });

        var actionRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };

        Button previewBtn = MakeCompactButton("Preview Prompt", isPrimary: true);
        previewBtn.Click += (_, _) =>
        {
            try
            {
                string rendered = prompt.BuildPrompt();
                ShowPromptPreviewModal(prompt.Title, prompt.SourceSubtitle, rendered, sourceExists ? sourceFull : null);
            }
            catch (Exception ex)
            {
                ShowInfoModal("Prompt Preview Failed", ex.Message);
            }
        };
        actionRow.Children.Add(previewBtn);

        if (sourceExists)
        {
            Button srcBtn = MakeCompactButton("Open Source", isPrimary: false);
            srcBtn.Click += (_, _) => OpenFileOrFolder(sourceFull, isDirectory: false);
            actionRow.Children.Add(srcBtn);
        }

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(leftCol, 0);
        Grid.SetColumn(actionRow, 1);
        grid.Children.Add(leftCol);
        grid.Children.Add(actionRow);

        var card = new Border
        {
            Background = ParseBrush("#0D0F14", "#0D0F14"),
            BorderBrush = ParseBrush("#1E2230", "#1E2230"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 9),
            Child = grid
        };
        if (sourceExists)
        {
            ToolTip.SetTip(card, sourceFull);
        }
        return card;
    }

    private GameCanvasSnapshot GetPreviewSnapshot()
    {
        if (_activeSnapshot is not null)
        {
            return _activeSnapshot;
        }

        string effectiveHub = !string.IsNullOrWhiteSpace(_hubRoot) ? _hubRoot : _workspaceRegistry.GolemRoot;
        return new GameCanvasSnapshot
        {
            PlatformId = PlatformIds.Ps2,
            Title = "Sample Game",
            RomFilePath = Path.Combine(effectiveHub, "roms", "ps2", "Sample Game.iso"),
            SemanticDir = Path.Combine(effectiveHub, "semantic", "Sample Game"),
            PcPortDir = Path.Combine(effectiveHub, "pc port", "Sample Game"),
            PrimaryPctLabel = "0.0%",
            SecondaryPctLabel = "0.0%"
        };
    }

    private static string BuildBugReportPreviewPrompt(GameCanvasSnapshot snap, string effectiveHubRoot)
    {
        string portDir = !string.IsNullOrWhiteSpace(snap.PcPortDir)
            ? snap.PcPortDir
            : Path.Combine(effectiveHubRoot, "pc port", snap.Title);
        string semDir = !string.IsNullOrWhiteSpace(snap.SemanticDir)
            ? snap.SemanticDir
            : Path.Combine(effectiveHubRoot, "semantic", snap.Title);

        List<PortBugReportItem> existingReports = PortBugReportService.ScanAndUnpackReports(portDir, snap.Title);
        PortBugReportItem? first = existingReports.FirstOrDefault(r => r.Status is "open" or "pinned")
            ?? existingReports.FirstOrDefault();

        if (first is not null)
        {
            return PortBugReportService.BuildPromptForSelectedReports([first]);
        }

        var sampleReport = new PortBugReportItem
        {
            Id = "golem_br-sample_game-00001",
            GameTitle = snap.Title,
            Platform = snap.PlatformId,
            PcPortDir = portDir,
            SemanticDir = semDir,
            Timestamp = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss"),
            VBlank = "1234",
            SystemSummary = "Windows x64 · Borderless 1920x1080 · VSync ON",
            PlayerNote = "(Example F12 player report note)",
            UnpackedDir = Path.Combine(portDir, "userdata", "reports", "unpacked", "golem_br-sample_game-00001"),
            Files = ["note.txt", "system.txt", "settings.json", "state.json", "screenshot.jpg", "audio_last20s.wav"]
        };
        return PortBugReportService.BuildPromptForSelectedReports([sampleReport]);
    }

    private void ShowPromptPreviewModal(string title, string subtitle, string promptText, string? sourceFilePath)
    {
        ModalDialogBorder.MaxWidth = 780;
        ModalBodyScroll.MaxHeight = 420;
        ModalTitleText.Text = title;
        ModalMessageText.Text = subtitle;

        ModalBodyPanel.Children.Clear();
        ModalBodyPanel.Children.Add(new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
            FontSize = 11,
            Background = ParseBrush("#0D0F14", "#0D0F14"),
            Foreground = ParseBrush("#E2E8F0", "#E2E8F0"),
            BorderBrush = ParseBrush("#1E2230", "#1E2230"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8),
            Text = promptText
        });
        ModalBodyScroll.IsVisible = true;

        ModalButtonsPanel.Children.Clear();
        if (!string.IsNullOrWhiteSpace(sourceFilePath) && File.Exists(sourceFilePath))
        {
            Button openSrcBtn = MakeCompactButton("Open Source", isPrimary: false);
            openSrcBtn.Click += (_, _) => OpenFileOrFolder(sourceFilePath, isDirectory: false);
            ModalButtonsPanel.Children.Add(openSrcBtn);
        }

        Button copyBtn = MakeCompactButton("Copy Prompt", isPrimary: true);
        copyBtn.Click += async (_, _) =>
        {
            TopLevel? top = TopLevel.GetTopLevel(this);
            if (top?.Clipboard is not null)
            {
                await top.Clipboard.SetTextAsync(promptText);
                ShowBanner($"Copied \"{title}\" prompt to clipboard.", isError: false);
            }
            CloseModal();
        };
        ModalButtonsPanel.Children.Add(copyBtn);

        Button closeBtn = MakeCompactButton("Close", isPrimary: false);
        closeBtn.Click += (_, _) => CloseModal();
        ModalButtonsPanel.Children.Add(closeBtn);

        ModalOverlay.IsVisible = true;
    }

    private static void OpenFolderInExplorer(string dir)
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

    private void OpenFileOrFolder(string path, bool isDirectory)
    {
        if (isDirectory)
        {
            if (Directory.Exists(path))
            {
                OpenFolderInExplorer(path);
                return;
            }
        }
        else if (File.Exists(path))
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
                return;
            }
            catch { }
        }
        OpenFolderInExplorer(_workspaceRegistry.GolemRoot);
    }

    private void OnOpenAgentDocsFolderClicked(object? sender, RoutedEventArgs e)
    {
        string docsDir = Path.Combine(_workspaceRegistry.GolemRoot, "agent_docs");
        OpenFolderInExplorer(Directory.Exists(docsDir) ? docsDir : _workspaceRegistry.GolemRoot);
    }

    private async void OnCopyAiHandoffClicked(object? sender, RoutedEventArgs e)
    {
        string prompt = _workspaceRegistry.BuildAiHandoffPrompt(_hubRoot);
        TopLevel? top = TopLevel.GetTopLevel(this);
        if (top?.Clipboard is not null)
        {
            await top.Clipboard.SetTextAsync(prompt);
            ShowBanner("Copied AI Handoff prompt to clipboard (references FOR_AGENTS.md and golem_context.json).", isError: false);
        }
        else
        {
            ShowBanner($"AI context is ready at {_workspaceRegistry.ContextFilePath}", isError: false);
        }
    }

    private void OnOpenGolemFolderClicked(object? sender, RoutedEventArgs e)
        => OpenFolderInExplorer(_workspaceRegistry.GolemRoot);

    private static IBrush ParseBrush(string hex, string fallback)
    {
        try { return new SolidColorBrush(Color.Parse(hex)); }
        catch { return new SolidColorBrush(Color.Parse(fallback)); }
    }
}
