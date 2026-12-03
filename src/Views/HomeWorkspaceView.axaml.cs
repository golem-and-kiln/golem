using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using DecompObserver.Models;
using DecompObserver.Services;

namespace DecompObserver.Views;

public partial class HomeWorkspaceView : UserControl
{
    private const string TableColumns = "*,112,104,196,216";

    public const string SubTabAll = "all";
    public const string SubTabDecomps = "decomps";
    public const string SubTabPcPorts = "pcports";

    private readonly List<(string PlatformId, GameCanvasSnapshot Snap)> _allProjects = [];
    private readonly List<string> _renderedTitles = [];
    private readonly ToolchainManagerService _toolchain = new();
    private string _subTab = SubTabAll;
    private string _hubRoot = "";
    private Action<string, string, string>? _onGameSelected;
    private Action<string>? _onOpenToolchain;
    private Action? _onOpenWorkspace;
    private Action<GameCanvasSnapshot>? _onReconnectRom;
    private Action<GameCanvasSnapshot>? _onDeleteRom;
    private Action<GameCanvasSnapshot>? _onViewInExplorer;
    private string _missingDepsTargetScope = "shared";
    private (string TargetScope, IReadOnlyList<ToolchainToolDef> Missing)? _cachedMissingDeps;
    private string? _lastMissingDepsSignature;
    private string? _lastRenderSignature;
    private string _sortMode = "alphabet";
    private bool _sortAscending = true;

    public string ActiveSubTab => _subTab;
    public string SortMode => _sortMode;
    public bool SortAscending => _sortAscending;
    public bool IsMissingDepsBannerVisible => MissingDepsBannerBtn.IsVisible;
    public bool IsEmptyStateVisible => EmptyStateBorder.IsVisible;
    public bool IsProjectsTableVisible => ProjectsTableBorder.IsVisible;
    public bool IsCardsViewVisible => CardsScrollViewer.IsVisible;
    public string MissingDepsTargetScope => _missingDepsTargetScope;

    public HomeWorkspaceView()
    {
        InitializeComponent();
    }

    public void Bind(
        IReadOnlyDictionary<string, IReadOnlyList<GameCanvasSnapshot>> gamesByPlatform,
        string? subTab,
        string hubRoot,
        Action<string, string, string> onGameSelected,
        Action<string>? onOpenToolchain = null,
        Action? onOpenWorkspace = null,
        Action<GameCanvasSnapshot>? onReconnectRom = null,
        (string TargetScope, IReadOnlyList<ToolchainToolDef> Missing)? precomputedMissingDeps = null,
        Action<GameCanvasSnapshot>? onDeleteRom = null,
        Action<GameCanvasSnapshot>? onViewInExplorer = null)
    {
        _subTab = NormalizeSubTab(subTab);
        _hubRoot = hubRoot;
        _onGameSelected = onGameSelected;
        _onOpenToolchain = onOpenToolchain;
        _onOpenWorkspace = onOpenWorkspace;
        _onReconnectRom = onReconnectRom;
        _onDeleteRom = onDeleteRom;
        _onViewInExplorer = onViewInExplorer;
        _cachedMissingDeps = precomputedMissingDeps;
        _allProjects.Clear();

        foreach (string plat in new[] { PlatformIds.N64, PlatformIds.Pc, PlatformIds.Ps1, PlatformIds.Ps2 })
        {
            if (!gamesByPlatform.TryGetValue(plat, out var list)) continue;
            foreach (GameCanvasSnapshot snap in list)
            {
                _allProjects.Add((plat, snap));
            }
        }

        RenderActiveSubTab();
    }

    public static string NormalizeSubTab(string? raw)
        => (raw ?? "").Trim().ToLowerInvariant() switch
        {
            "decomps" or "projects:decomps" => SubTabDecomps,
            "pcports" or "pc_ports" or "ports" or "projects:pcports" => SubTabPcPorts,
            _ => SubTabAll
        };

    public static bool IsDecompComplete(GameCanvasSnapshot snap)
        => GetDecompReadyInfo(snap).Percent >= 99.95;

    public static bool IsDecompStarted(GameCanvasSnapshot snap)
        => !IsDecompComplete(snap)
            && (GetDecompReadyInfo(snap).Percent > 0.0 || GetCleanCInfo(snap).Percent > 0.0);

    public static bool IsPcPortComplete(string platId, GameCanvasSnapshot snap)
    {
        var info = GetPcPortInfo(platId, snap);
        return !info.IsNativePc && info.Percent >= 99.95;
    }

    public static bool IsPcPortStarted(string platId, GameCanvasSnapshot snap)
    {
        var info = GetPcPortInfo(platId, snap);
        return !info.IsNativePc && info.Percent > 0.0 && info.Percent < 99.95;
    }

    public void SetSortMode(string mode, bool? ascending = null)
    {
        string norm = NormalizeSortMode(mode);
        _sortMode = norm;
        _sortAscending = ascending ?? GetDefaultAscendingForMode(norm);
        RenderActiveSubTab();
    }

    public void ToggleSortMode(string mode)
    {
        string norm = NormalizeSortMode(mode);

        if (string.Equals(_sortMode, norm, StringComparison.OrdinalIgnoreCase))
        {
            _sortAscending = !_sortAscending;
        }
        else
        {
            _sortMode = norm;
            _sortAscending = GetDefaultAscendingForMode(norm);
        }

        RenderActiveSubTab();
    }

    public IReadOnlyList<string> GetRenderedTitles() => _renderedTitles;

    private void OnHeaderSortClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string mode })
        {
            ToggleSortMode(mode);
        }
    }

    private static string NormalizeSortMode(string? mode)
    {
        string norm = (mode ?? "").Trim().ToLowerInvariant();
        return norm switch
        {
            "alphabet" or "name" or "project" or "title" => "alphabet",
            "console" or "platform" => "console",
            "size" => "size",
            "completion" or "decomp" or "decomp_ready" => "completion",
            "port" or "pcport" or "pc_port" or "pc_ported" => "port",
            _ => "alphabet"
        };
    }

    private static bool GetDefaultAscendingForMode(string norm)
        => norm is "alphabet" or "console";

    private void UpdateSortHeaderVisuals()
    {
        IBrush activeText = ParseBrush("#F8FAFC", "#F8FAFC");
        IBrush idleText = ParseBrush("#8E9AB0", "#8E9AB0");
        IBrush activeAccent = ParseBrush("#3B82F6", "#3B82F6");
        string arrow = _sortAscending ? "↑" : "↓";

        void ApplyHeader(string mode, TextBlock labelTb, TextBlock arrowTb, Border accentBorder)
        {
            bool active = string.Equals(_sortMode, mode, StringComparison.OrdinalIgnoreCase);
            labelTb.Foreground = active ? activeText : idleText;
            arrowTb.Text = active ? arrow : "";
            accentBorder.Background = active ? activeAccent : Brushes.Transparent;
        }

        ApplyHeader("alphabet", HeaderSortProjectText, HeaderSortProjectArrow, HeaderSortProjectAccent);
        ApplyHeader("console", HeaderSortConsoleText, HeaderSortConsoleArrow, HeaderSortConsoleAccent);
        ApplyHeader("size", HeaderSortSizeText, HeaderSortSizeArrow, HeaderSortSizeAccent);
        ApplyHeader("completion", HeaderSortDecompText, HeaderSortDecompArrow, HeaderSortDecompAccent);
        ApplyHeader("port", HeaderSortPortText, HeaderSortPortArrow, HeaderSortPortAccent);
    }

    private void RenderActiveSubTab()
    {
        UpdateMissingDependenciesBanner();

        string renderSig = BuildRenderSignature();
        if (string.Equals(renderSig, _lastRenderSignature, StringComparison.Ordinal))
        {
            return;
        }
        _lastRenderSignature = renderSig;

        if (_subTab == SubTabDecomps)
        {
            RenderDecompsCardView();
            return;
        }
        if (_subTab == SubTabPcPorts)
        {
            RenderPcPortsCardView();
            return;
        }

        CardsScrollViewer.IsVisible = false;
        RenderProjectRows();
    }

    private string BuildRenderSignature()
    {
        var sb = new System.Text.StringBuilder(1024);
        sb.Append(_subTab).Append('|');
        if (_subTab == SubTabAll)
        {
            sb.Append(_sortMode).Append('|').Append(_sortAscending ? '1' : '0').Append('|');
        }

        sb.Append(_allProjects.Count);
        foreach ((string platId, GameCanvasSnapshot snap) in _allProjects)
        {
            (double decompPct, string decompVal, string decompHex) = GetDecompReadyInfo(snap);
            (double cleanPct, string cleanVal, string cleanHex) = GetCleanCInfo(snap);
            (bool isNativePc, _, double portPct, string portVal, string portHex, string? portMeta) = GetPcPortInfo(platId, snap);
            long sizeBytes = GetSizeBytes(snap);

            sb.Append('\n')
              .Append(platId).Append('|')
              .Append(snap.Title).Append('|')
              .Append(snap.IsRomDisconnected ? '1' : '0').Append('|')
              .Append(sizeBytes).Append('|')
              .Append(decompPct.ToString("0.###")).Append('|').Append(decompVal).Append('|').Append(decompHex).Append('|')
              .Append(cleanPct.ToString("0.###")).Append('|').Append(cleanVal).Append('|').Append(cleanHex).Append('|')
              .Append(isNativePc ? '1' : '0').Append('|')
              .Append(portPct.ToString("0.###")).Append('|').Append(portVal).Append('|').Append(portHex).Append('|')
              .Append(portMeta ?? "").Append('|')
              .Append(snap.StatusBadge);
        }
        return sb.ToString();
    }

    private void RenderProjectRows()
    {
        UpdateSortHeaderVisuals();
        ProjectsRowsPanel.Children.Clear();
        _renderedTitles.Clear();

        List<(string PlatformId, GameCanvasSnapshot Snap)> filtered = SortProjects(_allProjects).ToList();
        foreach (var item in filtered)
        {
            _renderedTitles.Add(item.Snap.Title);
        }

        if (filtered.Count == 0)
        {
            EmptyStateTitleText.Text = "No games connected yet";
            EmptyStateBorder.IsVisible = true;
            ProjectsTableBorder.IsVisible = false;
            CardsScrollViewer.IsVisible = false;
            return;
        }

        EmptyStateBorder.IsVisible = false;
        CardsScrollViewer.IsVisible = false;
        ProjectsTableBorder.IsVisible = true;

        IBrush cellDividerBrush = ParseBrush("#1E2230", "#1E2230");
        IBrush rowDividerBrush = ParseBrush("#1D202C", "#1D202C");
        IBrush titleBrush = ParseBrush("#F8FAFC", "#F8FAFC");
        IBrush sizeBrush = ParseBrush("#CBD5E1", "#CBD5E1");
        IBrush mutedBrush = ParseBrush("#64748B", "#64748B");
        IBrush emptyDashBrush = ParseBrush("#475569", "#475569");

        for (int i = 0; i < filtered.Count; i++)
        {
            (string platId, GameCanvasSnapshot snap) = filtered[i];
            string capturedPlat = platId;
            string capturedTitle = snap.Title;

            string platLabel = platId.ToUpperInvariant();
            string platHex = platId switch
            {
                PlatformIds.N64 => "#EF4444",
                PlatformIds.Ps2 => "#3B82F6",
                PlatformIds.Ps1 => "#A855F7",
                PlatformIds.Pc => "#22C55E",
                _ => "#94A3B8"
            };
            string platBadgeBgHex = platId switch
            {
                PlatformIds.N64 => "#DC2626",
                PlatformIds.Ps2 => "#2563EB",
                PlatformIds.Ps1 => "#9333EA",
                PlatformIds.Pc => "#16A34A",
                _ => "#475569"
            };

            long sizeBytes = GetSizeBytes(snap);
            (double cleanPct, string cleanVal, string cleanHex) = GetDecompReadyInfo(snap);
            (bool isNativePc, _, double portPct, string portVal, string resolvedPortHex, string? portMeta) =
                GetPcPortInfo(platId, snap);

            var rowGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions(TableColumns),
                MinHeight = 46
            };

            // Col 0: Project (platform accent bar + game title)
            var projectInner = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                VerticalAlignment = VerticalAlignment.Center
            };
            var accentStrip = new Border
            {
                Width = 3,
                Height = 20,
                CornerRadius = new CornerRadius(1.5),
                Background = ParseBrush(snap.IsRomDisconnected ? "#DC2626" : platHex, "#3B82F6"),
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            var titleTb = new TextBlock
            {
                Text = snap.Title,
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                Foreground = titleBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                MaxLines = 1,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(accentStrip, 0);
            Grid.SetColumn(titleTb, 1);
            projectInner.Children.Add(accentStrip);
            projectInner.Children.Add(titleTb);

            var projectCell = new Border
            {
                BorderBrush = cellDividerBrush,
                BorderThickness = new Thickness(0, 0, 1, 0),
                Padding = new Thickness(14, 8, 12, 8),
                Child = projectInner
            };
            Grid.SetColumn(projectCell, 0);
            rowGrid.Children.Add(projectCell);

            // Col 1: Console pill
            var consolePill = new Border
            {
                Background = ParseBrush(platBadgeBgHex, "#2563EB"),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(9, 2.5),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = platLabel,
                    FontSize = 10.5,
                    FontWeight = FontWeight.ExtraBold,
                    Foreground = ParseBrush("#FFFFFF", "#FFFFFF"),
                    LetterSpacing = 0.4
                }
            };
            var consoleCell = new Border
            {
                BorderBrush = cellDividerBrush,
                BorderThickness = new Thickness(0, 0, 1, 0),
                Padding = new Thickness(10, 8),
                Child = consolePill
            };
            Grid.SetColumn(consoleCell, 1);
            rowGrid.Children.Add(consoleCell);

            // Col 2: Size
            var sizeTb = new TextBlock
            {
                Text = sizeBytes > 0 ? FormatBytes(sizeBytes) : "—",
                FontSize = 12,
                FontWeight = FontWeight.Medium,
                Foreground = sizeBytes > 0 ? sizeBrush : emptyDashBrush,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            var sizeCell = new Border
            {
                BorderBrush = cellDividerBrush,
                BorderThickness = new Thickness(0, 0, 1, 0),
                Padding = new Thickness(12, 8),
                Child = sizeTb
            };
            Grid.SetColumn(sizeCell, 2);
            rowGrid.Children.Add(sizeCell);

            if (snap.IsRomDisconnected)
            {
                var discText = new TextBlock
                {
                    Text = "Disconnected",
                    FontSize = 11.5,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = ParseBrush("#FCA5A5", "#FCA5A5"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 10, 0)
                };

                var reconnectBtn = new Button
                {
                    Classes = { "secondaryPillBtn" },
                    Content = "Reconnect?",
                    Background = ParseBrush("#36200D", "#36200D"),
                    BorderBrush = ParseBrush("#D97706", "#D97706"),
                    Foreground = ParseBrush("#FCD34D", "#FCD34D"),
                    MinHeight = 26,
                    Padding = new Thickness(10, 2),
                    FontSize = 11,
                    FontWeight = FontWeight.Bold,
                    VerticalAlignment = VerticalAlignment.Center
                };
                GameCanvasSnapshot capturedSnap = snap;
                reconnectBtn.Click += (_, ev) =>
                {
                    ev.Handled = true;
                    _onReconnectRom?.Invoke(capturedSnap);
                };

                var discRow = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(discText, 0);
                Grid.SetColumn(reconnectBtn, 1);
                discRow.Children.Add(discText);
                discRow.Children.Add(reconnectBtn);

                var discCell = new Border
                {
                    Padding = new Thickness(12, 6),
                    Child = discRow
                };
                Grid.SetColumn(discCell, 3);
                Grid.SetColumnSpan(discCell, 2);
                rowGrid.Children.Add(discCell);
            }
            else
            {
                // Col 3: Decomp Ready
                Control decompContent = BuildProgressSegment(cleanPct, cleanVal, cleanHex, null);
                var decompCell = new Border
                {
                    BorderBrush = cellDividerBrush,
                    BorderThickness = new Thickness(0, 0, 1, 0),
                    Padding = new Thickness(12, 8),
                    Child = decompContent
                };
                Grid.SetColumn(decompCell, 3);
                rowGrid.Children.Add(decompCell);

                // Col 4: PC Ported
                Control portContent = isNativePc
                    ? new Border
                    {
                        Background = ParseBrush("#0F2419", "#0F2419"),
                        BorderBrush = ParseBrush("#166534", "#166534"),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(5),
                        Padding = new Thickness(9, 3),
                        HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock
                        {
                            Text = "Native PC",
                            FontSize = 11,
                            FontWeight = FontWeight.SemiBold,
                            Foreground = ParseBrush("#4ADE80", "#4ADE80")
                        }
                    }
                    : BuildProgressSegment(portPct, portVal, resolvedPortHex, portMeta);

                var portCellBtn = new Button
                {
                    Classes = { "projectPortCellBtn" },
                    Content = portContent
                };
                ToolTip.SetTip(portCellBtn, isNativePc
                    ? $"Open {snap.Title} ({platLabel}) in PC Mod / Port"
                    : $"Open {snap.Title} ({platLabel}) in PC Port");
                portCellBtn.Click += (_, ev) =>
                {
                    ev.Handled = true;
                    _onGameSelected?.Invoke(capturedPlat, capturedTitle, MainWindow.ViewPcPort);
                };
                Grid.SetColumn(portCellBtn, 4);
                rowGrid.Children.Add(portCellBtn);
            }

            var rowSurface = new Border
            {
                Classes = { "projectRowSurface" },
                BorderBrush = rowDividerBrush,
                BorderThickness = i == filtered.Count - 1 ? new Thickness(0) : new Thickness(0, 0, 0, 1),
                Child = rowGrid
            };
            if (snap.IsRomDisconnected)
            {
                rowSurface.Classes.Add("disconnected");
            }
            else if (i % 2 == 1)
            {
                rowSurface.Classes.Add("alt");
            }

            var btn = new Button
            {
                Classes = { "projectRowBtn" },
                Content = rowSurface,
                ContextMenu = BuildProjectContextMenu(platId, snap)
            };
            ToolTip.SetTip(btn, $"Open {snap.Title} ({platLabel}) Decomp");
            btn.Click += (_, _) => _onGameSelected?.Invoke(capturedPlat, capturedTitle, MainWindow.ViewObserver);
            ProjectsRowsPanel.Children.Add(btn);
        }
    }

    private void RenderDecompsCardView()
    {
        ProjectsTableBorder.IsVisible = false;
        EmptyStateBorder.IsVisible = false;
        CardsScrollViewer.IsVisible = true;
        CardsSectionsPanel.Children.Clear();
        _renderedTitles.Clear();

        List<(string PlatformId, GameCanvasSnapshot Snap)> completed = _allProjects
            .Where(x => IsDecompComplete(x.Snap))
            .OrderBy(x => x.Snap.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        List<(string PlatformId, GameCanvasSnapshot Snap)> started = _allProjects
            .Where(x => IsDecompStarted(x.Snap))
            .OrderByDescending(x => Math.Max(GetDecompReadyInfo(x.Snap).Percent, GetCleanCInfo(x.Snap).Percent))
            .ThenBy(x => x.Snap.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var x in completed) _renderedTitles.Add(x.Snap.Title);
        foreach (var x in started) _renderedTitles.Add(x.Snap.Title);

        CardsSectionsPanel.Children.Add(BuildCardSection(
            "100% Complete",
            "#10B981",
            completed.Select(x => BuildDecompCard(x.PlatformId, x.Snap, isComplete: true)),
            "No 100% Decomp Ready projects yet."));

        CardsSectionsPanel.Children.Add(BuildCardSection(
            "In Progress",
            "#38BDF8",
            started.Select(x => BuildDecompCard(x.PlatformId, x.Snap, isComplete: false)),
            "No started decomps in progress."));
    }

    private void RenderPcPortsCardView()
    {
        ProjectsTableBorder.IsVisible = false;
        EmptyStateBorder.IsVisible = false;
        CardsScrollViewer.IsVisible = true;
        CardsSectionsPanel.Children.Clear();
        _renderedTitles.Clear();

        List<(string PlatformId, GameCanvasSnapshot Snap)> completed = _allProjects
            .Where(x => IsPcPortComplete(x.PlatformId, x.Snap))
            .OrderBy(x => x.Snap.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        List<(string PlatformId, GameCanvasSnapshot Snap)> started = _allProjects
            .Where(x => IsPcPortStarted(x.PlatformId, x.Snap))
            .OrderByDescending(x => GetPcPortInfo(x.PlatformId, x.Snap).Percent)
            .ThenBy(x => x.Snap.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var x in completed) _renderedTitles.Add(x.Snap.Title);
        foreach (var x in started) _renderedTitles.Add(x.Snap.Title);

        CardsSectionsPanel.Children.Add(BuildCardSection(
            "100% Complete",
            "#10B981",
            completed.Select(x => BuildPcPortCard(x.PlatformId, x.Snap, isComplete: true)),
            "No 100% complete PC ports yet."));

        CardsSectionsPanel.Children.Add(BuildCardSection(
            "In Progress",
            "#3B82F6",
            started.Select(x => BuildPcPortCard(x.PlatformId, x.Snap, isComplete: false)),
            "No started PC ports in progress."));
    }

    private static StackPanel BuildCardSection(
        string title,
        string dotHex,
        IEnumerable<Control> cards,
        string emptyText)
    {
        var section = new StackPanel { Spacing = 10 };

        var headerLeft = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        headerLeft.Children.Add(new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = ParseBrush(dotHex, "#10B981"),
            VerticalAlignment = VerticalAlignment.Center
        });
        headerLeft.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 14.5,
            FontWeight = FontWeight.Bold,
            Foreground = ParseBrush("#F8FAFC", "#F8FAFC"),
            VerticalAlignment = VerticalAlignment.Center
        });

        section.Children.Add(headerLeft);

        var wrap = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 2, 0, 0)
        };
        int added = 0;
        foreach (Control card in cards)
        {
            wrap.Children.Add(card);
            added++;
        }

        if (added == 0)
        {
            section.Children.Add(new Border
            {
                Background = ParseBrush("#11131B", "#11131B"),
                BorderBrush = ParseBrush("#202432", "#202432"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(16, 14),
                Child = new TextBlock
                {
                    Text = emptyText,
                    FontSize = 12,
                    Foreground = ParseBrush("#64748B", "#64748B")
                }
            });
        }
        else
        {
            section.Children.Add(wrap);
        }

        return section;
    }

    private Control BuildDecompCard(string platId, GameCanvasSnapshot snap, bool isComplete)
    {
        (double readyPct, _, _) = GetDecompReadyInfo(snap);
        (double cleanPct, _, _) = GetCleanCInfo(snap);

        bool pendingExport = !isComplete && cleanPct >= 99.95;
        string accentHex = isComplete ? "#10B981" : (pendingExport ? "#F59E0B" : "#38BDF8");
        string pillBgHex = isComplete ? "#0B291E" : (pendingExport ? "#2B1E0A" : "#0F2233");
        string pillBorderHex = isComplete ? "#065F46" : (pendingExport ? "#B45309" : "#1D4E78");
        string pillFgHex = isComplete ? "#34D399" : (pendingExport ? "#FBBF24" : "#38BDF8");
        string pillText = isComplete ? "100% Ready" : (pendingExport ? "Pending Export" : $"Clean C {cleanPct:0.0}%");

        double barPct = isComplete ? 100.0 : (cleanPct > 0.0 ? cleanPct : readyPct);

        return BuildProjectCard(
            platId,
            snap,
            accentHex,
            pillBgHex,
            pillBorderHex,
            pillFgHex,
            pillText,
            detailLine: null,
            barPct,
            isComplete ? "completed-decomp" : "inprogress",
            MainWindow.ViewObserver);
    }

    private Control BuildPcPortCard(string platId, GameCanvasSnapshot snap, bool isComplete)
    {
        (_, _, double portPct, _, _, _) = GetPcPortInfo(platId, snap);
        int wired = snap.PortReport?.WiredCount ?? 0;
        int total = snap.PortReport?.TotalCount ?? 12;
        bool hasExe = !string.IsNullOrWhiteSpace(snap.PortReport?.ExePath) && File.Exists(snap.PortReport.ExePath);

        string accentHex = isComplete ? "#10B981" : "#3B82F6";
        string pillBgHex = isComplete ? "#0B291E" : "#13213D";
        string pillBorderHex = isComplete ? "#065F46" : "#1E40AF";
        string pillFgHex = isComplete ? "#34D399" : "#60A5FA";
        string pillText = isComplete ? "100%" : $"{portPct:0.0}%";

        string detailLine = isComplete
            ? (hasExe ? $"{wired}/{total} capabilities wired · Executable ready" : $"{wired}/{total} capabilities wired")
            : $"{wired} of {total} capabilities wired";

        return BuildProjectCard(
            platId,
            snap,
            accentHex,
            pillBgHex,
            pillBorderHex,
            pillFgHex,
            pillText,
            detailLine,
            isComplete ? 100.0 : portPct,
            isComplete ? "completed-port" : "inprogress",
            MainWindow.ViewPcPort);
    }

    private Button BuildProjectCard(
        string platId,
        GameCanvasSnapshot snap,
        string topAccentHex,
        string pillBgHex,
        string pillBorderHex,
        string pillFgHex,
        string statusPillText,
        string? detailLine,
        double progressPct,
        string surfaceClass,
        string targetView)
    {
        (string platLabel, _, string platBadgeBgHex) = GetPlatformColors(platId);
        long sizeBytes = GetSizeBytes(snap);

        var cardGrid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto") };

        var topStrip = new Border
        {
            Height = 3,
            Background = ParseBrush(snap.IsRomDisconnected ? "#DC2626" : topAccentHex, "#3B82F6")
        };
        Grid.SetRow(topStrip, 0);
        cardGrid.Children.Add(topStrip);

        var body = new StackPanel
        {
            Spacing = 10,
            Margin = new Thickness(14, 12, 14, 12)
        };

        // Top row: console badge + size on left, status pill on right
        var metaRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto") };
        var consolePill = new Border
        {
            Background = ParseBrush(platBadgeBgHex, "#2563EB"),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = platLabel,
                FontSize = 10,
                FontWeight = FontWeight.ExtraBold,
                Foreground = ParseBrush("#FFFFFF", "#FFFFFF"),
                LetterSpacing = 0.4
            }
        };
        Grid.SetColumn(consolePill, 0);
        metaRow.Children.Add(consolePill);

        if (sizeBytes > 0)
        {
            var sizeTb = new TextBlock
            {
                Text = FormatBytes(sizeBytes),
                FontSize = 11,
                FontWeight = FontWeight.Medium,
                Foreground = ParseBrush("#64748B", "#64748B"),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(sizeTb, 1);
            metaRow.Children.Add(sizeTb);
        }

        var statusPill = new Border
        {
            Background = ParseBrush(pillBgHex, "#13213D"),
            BorderBrush = ParseBrush(pillBorderHex, "#1E40AF"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = statusPillText,
                FontSize = 10.5,
                FontWeight = FontWeight.Bold,
                Foreground = ParseBrush(pillFgHex, "#60A5FA")
            }
        };
        Grid.SetColumn(statusPill, 3);
        metaRow.Children.Add(statusPill);
        body.Children.Add(metaRow);

        // Title + optional detail
        var titleBlock = new StackPanel { Spacing = 3 };
        titleBlock.Children.Add(new TextBlock
        {
            Text = snap.Title,
            FontSize = 14,
            FontWeight = FontWeight.Bold,
            Foreground = ParseBrush("#F8FAFC", "#F8FAFC"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            MaxLines = 1
        });
        if (!string.IsNullOrWhiteSpace(detailLine))
        {
            titleBlock.Children.Add(new TextBlock
            {
                Text = detailLine,
                FontSize = 11.5,
                Foreground = ParseBrush("#94A3B8", "#94A3B8"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                MaxLines = 1
            });
        }
        body.Children.Add(titleBlock);

        // Progress bar
        body.Children.Add(BuildCardProgressBar(progressPct, topAccentHex));

        // Disconnected status pill and actions (when ROM is disconnected)
        if (snap.IsRomDisconnected)
        {
            var discPill = new Border
            {
                Background = ParseBrush("#3B1219", "#3B1219"),
                BorderBrush = ParseBrush("#EF4444", "#EF4444"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 1),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "Disconnected",
                    FontSize = 10,
                    FontWeight = FontWeight.Bold,
                    Foreground = ParseBrush("#FCA5A5", "#FCA5A5")
                }
            };

            GameCanvasSnapshot capturedCardSnap = snap;
            var cardReconnectBtn = new Button
            {
                Classes = { "secondaryPillBtn" },
                Content = "Reconnect?",
                Background = ParseBrush("#36200D", "#36200D"),
                BorderBrush = ParseBrush("#D97706", "#D97706"),
                Foreground = ParseBrush("#FCD34D", "#FCD34D"),
                MinHeight = 22,
                Padding = new Thickness(8, 1),
                FontSize = 10,
                FontWeight = FontWeight.Bold,
                VerticalAlignment = VerticalAlignment.Center
            };
            cardReconnectBtn.Click += (_, ev) =>
            {
                ev.Handled = true;
                _onReconnectRom?.Invoke(capturedCardSnap);
            };

            var cardDiscRow = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(discPill, 0);
            Grid.SetColumn(cardReconnectBtn, 1);
            cardDiscRow.Children.Add(discPill);
            cardDiscRow.Children.Add(cardReconnectBtn);
            body.Children.Add(cardDiscRow);
        }

        Grid.SetRow(body, 1);
        cardGrid.Children.Add(body);

        var surface = new Border
        {
            Classes = { "projectCardSurface", surfaceClass },
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            ClipToBounds = true,
            Child = cardGrid
        };

        var btn = new Button
        {
            Classes = { "projectCardBtn" },
            Width = 296,
            Margin = new Thickness(0, 0, 12, 12),
            Content = surface,
            ContextMenu = BuildProjectContextMenu(platId, snap)
        };
        ToolTip.SetTip(btn, $"Open {snap.Title} ({platLabel})");
        string capturedPlat = platId;
        string capturedTitle = snap.Title;
        string capturedView = targetView;
        btn.Click += (_, _) => _onGameSelected?.Invoke(capturedPlat, capturedTitle, capturedView);
        return btn;
    }

    private ContextMenu BuildProjectContextMenu(string platId, GameCanvasSnapshot snap)
    {
        string capturedPlat = platId;
        string capturedTitle = snap.Title;
        GameCanvasSnapshot capturedSnap = snap;

        var decompItem = new MenuItem { Header = "Decomp Status" };
        decompItem.Click += (_, _) => _onGameSelected?.Invoke(capturedPlat, capturedTitle, MainWindow.ViewObserver);

        var pcPortItem = new MenuItem { Header = "PC Port Status" };
        pcPortItem.Click += (_, _) => _onGameSelected?.Invoke(capturedPlat, capturedTitle, MainWindow.ViewPcPort);

        var explorerItem = new MenuItem { Header = "View in Explorer" };
        explorerItem.Click += (_, _) => _onViewInExplorer?.Invoke(capturedSnap);

        var deleteItem = new MenuItem
        {
            Header = "Delete",
            Foreground = ParseBrush("#F87171", "#F87171")
        };
        deleteItem.Click += (_, _) => _onDeleteRom?.Invoke(capturedSnap);

        return new ContextMenu
        {
            ItemsSource = new object[]
            {
                decompItem,
                pcPortItem,
                explorerItem,
                new Separator(),
                deleteItem
            }
        };
    }

    private static Border BuildCardProgressBar(double percent, string accentHex)
    {
        var track = new Border
        {
            Height = 5,
            CornerRadius = new CornerRadius(2.5),
            Background = ParseBrush("#1A1E2B", "#1A1E2B"),
            ClipToBounds = true
        };
        if (percent <= 0.0) return track;

        IBrush fillBrush = ParseBrush(accentHex, "#38BDF8");
        double visualPct = Math.Max(Math.Clamp(percent, 0.0, 100.0), 4.0);
        if (visualPct >= 100.0)
        {
            track.Child = new Border
            {
                Background = fillBrush,
                CornerRadius = new CornerRadius(2.5)
            };
        }
        else
        {
            var fillGrid = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition(visualPct, GridUnitType.Star),
                    new ColumnDefinition(Math.Max(0.001, 100.0 - visualPct), GridUnitType.Star)
                }
            };
            var fillBar = new Border
            {
                Background = fillBrush,
                CornerRadius = new CornerRadius(2.5)
            };
            Grid.SetColumn(fillBar, 0);
            fillGrid.Children.Add(fillBar);
            track.Child = fillGrid;
        }
        return track;
    }

    private static (string Label, string AccentHex, string BadgeBgHex) GetPlatformColors(string platId)
        => platId switch
        {
            PlatformIds.N64 => ("N64", "#EF4444", "#DC2626"),
            PlatformIds.Ps2 => ("PS2", "#3B82F6", "#2563EB"),
            PlatformIds.Ps1 => ("PS1", "#A855F7", "#9333EA"),
            PlatformIds.Pc => ("PC", "#22C55E", "#16A34A"),
            _ => (platId.ToUpperInvariant(), "#94A3B8", "#475569")
        };

    private void UpdateMissingDependenciesBanner()
    {
        (string targetScope, IReadOnlyList<ToolchainToolDef> missing) =
            _cachedMissingDeps ?? _toolchain.GetMissingRequiredForPlatform(null, _hubRoot);
        _cachedMissingDeps ??= (targetScope, missing);

        string sig = missing.Count == 0
            ? "none"
            : $"{targetScope}|{string.Join(",", missing.Select(t => t.Id))}";
        if (string.Equals(sig, _lastMissingDepsSignature, StringComparison.Ordinal))
        {
            return;
        }
        _lastMissingDepsSignature = sig;

        if (missing.Count == 0)
        {
            MissingDepsBannerBtn.IsVisible = false;
            return;
        }

        _missingDepsTargetScope = targetScope;
        MissingDepsTitleText.Text = "You're missing dependencies for one or more systems — click here to visit your toolchain now";
        MissingDepsCtaText.Text = "Open Toolchain →";

        string preview = string.Join(", ", missing.Take(3).Select(t => t.Name));
        if (missing.Count > 3)
        {
            preview += $" (+{missing.Count - 3} more)";
        }
        MissingDepsDetailText.Text = $"Missing: {preview}";
        MissingDepsBannerBtn.IsVisible = true;
    }

    private void OnMissingDepsBannerClicked(object? sender, RoutedEventArgs e)
        => _onOpenToolchain?.Invoke(_missingDepsTargetScope);

    private void OnEmptyConnectGamesClicked(object? sender, RoutedEventArgs e)
        => _onOpenWorkspace?.Invoke();

    private void OnEmptyOpenToolchainClicked(object? sender, RoutedEventArgs e)
        => _onOpenToolchain?.Invoke("shared");

    private IEnumerable<(string PlatformId, GameCanvasSnapshot Snap)> SortProjects(
        IEnumerable<(string PlatformId, GameCanvasSnapshot Snap)> source)
    {
        return (_sortMode, _sortAscending) switch
        {
            ("alphabet", true) => source.OrderBy(x => x.Snap.Title, StringComparer.OrdinalIgnoreCase),
            ("alphabet", false) => source.OrderByDescending(x => x.Snap.Title, StringComparer.OrdinalIgnoreCase),

            ("console", true) => source
                .OrderBy(x => x.PlatformId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.Snap.Title, StringComparer.OrdinalIgnoreCase),
            ("console", false) => source
                .OrderByDescending(x => x.PlatformId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(x => x.Snap.Title, StringComparer.OrdinalIgnoreCase),

            ("size", true) => source
                .OrderBy(x => GetSizeBytes(x.Snap))
                .ThenBy(x => x.Snap.Title, StringComparer.OrdinalIgnoreCase),
            ("size", false) => source
                .OrderByDescending(x => GetSizeBytes(x.Snap))
                .ThenBy(x => x.Snap.Title, StringComparer.OrdinalIgnoreCase),

            ("completion", true) => source
                .OrderBy(x => GetDecompReadyInfo(x.Snap).Percent)
                .ThenBy(x => x.Snap.Title, StringComparer.OrdinalIgnoreCase),
            ("completion", false) => source
                .OrderByDescending(x => GetDecompReadyInfo(x.Snap).Percent)
                .ThenBy(x => x.Snap.Title, StringComparer.OrdinalIgnoreCase),

            ("port", true) => source
                .OrderBy(x => GetPcPortInfo(x.PlatformId, x.Snap).SortKey)
                .ThenBy(x => GetDecompReadyInfo(x.Snap).Percent)
                .ThenBy(x => x.Snap.Title, StringComparer.OrdinalIgnoreCase),
            ("port", false) => source
                .OrderByDescending(x => GetPcPortInfo(x.PlatformId, x.Snap).SortKey)
                .ThenByDescending(x => GetDecompReadyInfo(x.Snap).Percent)
                .ThenBy(x => x.Snap.Title, StringComparer.OrdinalIgnoreCase),

            _ => source.OrderBy(x => x.Snap.Title, StringComparer.OrdinalIgnoreCase)
        };
    }

    private static (double Percent, string ValueText, string AccentHex) GetCleanCInfo(GameCanvasSnapshot snap)
    {
        double decompPct = GetCompletionPct(snap, out string decompVal);
        PipelineStep? cleanStep = snap.PipelineSteps.FirstOrDefault(s => string.Equals(s.DetailKind, "clean_c", StringComparison.OrdinalIgnoreCase));

        double cleanPct = cleanStep?.Percent ?? decompPct;
        string cleanVal = !string.IsNullOrWhiteSpace(cleanStep?.Value) ? cleanStep.Value : decompVal;
        if (string.IsNullOrWhiteSpace(cleanVal))
        {
            cleanVal = $"{cleanPct:0.0}%";
        }
        string cleanHex = !string.IsNullOrWhiteSpace(cleanStep?.AccentHex) ? cleanStep.AccentHex : snap.PrimaryPctHex;
        return (cleanPct, cleanVal, cleanHex);
    }

    private static (double Percent, string ValueText, string AccentHex) GetDecompReadyInfo(GameCanvasSnapshot snap)
    {
        double decompPct = GetCompletionPct(snap, out string decompVal);
        PipelineStep? cleanStep = snap.PipelineSteps.FirstOrDefault(s => string.Equals(s.DetailKind, "publish", StringComparison.OrdinalIgnoreCase))
            ?? snap.PipelineSteps.FirstOrDefault(s => string.Equals(s.DetailKind, "clean_c", StringComparison.OrdinalIgnoreCase));

        double cleanPct = cleanStep?.Percent ?? decompPct;
        string cleanVal = !string.IsNullOrWhiteSpace(cleanStep?.Value) ? cleanStep.Value : decompVal;
        if (string.IsNullOrWhiteSpace(cleanVal))
        {
            cleanVal = $"{cleanPct:0.0}%";
        }
        string cleanHex = !string.IsNullOrWhiteSpace(cleanStep?.AccentHex) ? cleanStep.AccentHex : snap.PrimaryPctHex;
        return (cleanPct, cleanVal, cleanHex);
    }

    private static (bool IsNativePc, double SortKey, double Percent, string ValueText, string AccentHex, string? MetaText)
        GetPcPortInfo(string platId, GameCanvasSnapshot snap)
    {
        if (string.Equals(platId, PlatformIds.Pc, StringComparison.OrdinalIgnoreCase))
        {
            return (true, -1.0, 0.0, "Native PC", "#22C55E", null);
        }

        PipelineStep? portStep = snap.PipelineSteps.FirstOrDefault(s => string.Equals(s.DetailKind, "port", StringComparison.OrdinalIgnoreCase));
        int portWired = snap.PortReport?.WiredCount ?? 0;
        int portTotal = snap.PortReport?.TotalCount ?? 0;
        double portFallbackPct = snap.PortReport?.PortPercent ?? 0.0;
        double portPct = portStep?.Percent ?? portFallbackPct;
        string portVal = !string.IsNullOrWhiteSpace(portStep?.Value) ? portStep.Value : $"{portFallbackPct:0.0}%";
        string resolvedPortHex = portPct > 0.0 && (string.IsNullOrWhiteSpace(portStep?.AccentHex)
            || string.Equals(portStep.AccentHex, "#64748B", StringComparison.OrdinalIgnoreCase))
            ? "#3B82F6"
            : (!string.IsNullOrWhiteSpace(portStep?.AccentHex) ? portStep.AccentHex : "#64748B");
        string? portMeta = portWired > 0 && portTotal > 0 ? $"{portWired}/{portTotal}" : null;

        return (false, portPct, portPct, portVal, resolvedPortHex, portMeta);
    }

    private static double GetCompletionPct(GameCanvasSnapshot snap, out string label)
    {
        MetricCard? decompCard = snap.HeroCards.FirstOrDefault(c => c.Title.Contains("Decomp", StringComparison.OrdinalIgnoreCase));
        label = decompCard?.Value ?? snap.PrimaryPctLabel;
        return decompCard?.Percent ?? 0.0;
    }

    private static long GetSizeBytes(GameCanvasSnapshot snap)
    {
        if (snap.TotalCodeBytes > 0) return snap.TotalCodeBytes;
        return snap.Units.Where(u => !string.Equals(u.Category, "recomp", StringComparison.OrdinalIgnoreCase)).Sum(u => u.SizeBytes);
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024L * 1024L) return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
        if (bytes >= 1024L * 1024L) return $"{bytes / (1024.0 * 1024.0):F1} MB";
        if (bytes >= 1024L) return $"{bytes / 1024.0:F0} KB";
        return $"{bytes} B";
    }

    private static Grid BuildProgressSegment(
        double percent,
        string valueText,
        string accentHex,
        string? rightMeta)
    {
        bool isActive = percent > 0.0;
        IBrush mutedBrush = ParseBrush("#64748B", "#64748B");
        IBrush accentBrush = ParseBrush(accentHex, "#38BDF8");
        string valueTextHex = string.Equals(accentHex, "#3B82F6", StringComparison.OrdinalIgnoreCase)
            ? "#60A5FA"
            : accentHex;
        IBrush valueBrush = isActive ? ParseBrush(valueTextHex, "#38BDF8") : mutedBrush;

        var leftStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            MinWidth = 58,
            VerticalAlignment = VerticalAlignment.Center
        };
        leftStack.Children.Add(new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = isActive ? accentBrush : mutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        });
        leftStack.Children.Add(new TextBlock
        {
            Text = valueText,
            FontSize = 12.5,
            FontWeight = FontWeight.Bold,
            Foreground = valueBrush,
            VerticalAlignment = VerticalAlignment.Center
        });

        var trackBorder = new Border
        {
            Height = 5,
            CornerRadius = new CornerRadius(2.5),
            Background = ParseBrush("#1A1E2B", "#1A1E2B"),
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, string.IsNullOrWhiteSpace(rightMeta) ? 0 : 8, 0)
        };
        if (isActive)
        {
            double clamped = Math.Clamp(percent, 0.0, 100.0);
            double visualPct = Math.Max(clamped, 4.0);
            if (visualPct >= 100.0)
            {
                trackBorder.Child = new Border
                {
                    Background = accentBrush,
                    CornerRadius = new CornerRadius(2.5)
                };
            }
            else
            {
                var fillGrid = new Grid
                {
                    ColumnDefinitions =
                    {
                        new ColumnDefinition(visualPct, GridUnitType.Star),
                        new ColumnDefinition(Math.Max(0.001, 100.0 - visualPct), GridUnitType.Star)
                    }
                };
                var fillBar = new Border
                {
                    Background = accentBrush,
                    CornerRadius = new CornerRadius(2.5)
                };
                Grid.SetColumn(fillBar, 0);
                fillGrid.Children.Add(fillBar);
                trackBorder.Child = fillGrid;
            }
        }

        var segGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(leftStack, 0);
        Grid.SetColumn(trackBorder, 1);
        segGrid.Children.Add(leftStack);
        segGrid.Children.Add(trackBorder);

        if (!string.IsNullOrWhiteSpace(rightMeta))
        {
            var metaTb = new TextBlock
            {
                Text = rightMeta,
                FontSize = 10.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = mutedBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(metaTb, 2);
            segGrid.Children.Add(metaTb);
        }

        return segGrid;
    }

    private static IBrush ParseBrush(string hex, string fallback)
    {
        try { return new SolidColorBrush(Color.Parse(hex)); }
        catch { return new SolidColorBrush(Color.Parse(fallback)); }
    }
}
