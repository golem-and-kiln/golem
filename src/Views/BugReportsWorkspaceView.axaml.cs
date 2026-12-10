using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DecompObserver.Models;
using DecompObserver.Services;

namespace DecompObserver.Views;

public partial class BugReportsWorkspaceView : UserControl
{
    private List<ResolvedProjectRecord> _projects = [];
    private List<PortBugReportItem> _allReports = [];
    private List<PortBugReportItem> _visibleReports = [];
    private readonly HashSet<string> _selectedReportKeys = new(StringComparer.OrdinalIgnoreCase);
    private string? _selectedReportKey;
    private string? _selectionAnchorKey;
    private bool _noteExpanded;
    private bool _canExpandNote;
    private bool _updatingUi;
    private string? _lastReportsSignature;
    private Bitmap? _loadedScreenshotBitmap;
    private readonly DispatcherTimer _toastClearTimer;

    public int OpenReportCount { get; private set; }
    public event Action? ReportsChanged;
    public event Action<string, string>? OpenGameRequested;

    public BugReportsWorkspaceView()
    {
        InitializeComponent();

        _toastClearTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1800) };
        _toastClearTimer.Tick += (_, _) =>
        {
            _toastClearTimer.Stop();
            StatusToastText.Text = "";
        };

        _updatingUi = true;
        GameFilterCombo.ItemsSource = new[] { "All Games" };
        GameFilterCombo.SelectedIndex = 0;
        _updatingUi = false;
    }

    public void UpdateOpenCountOnly(IReadOnlyList<PortBugReportItem> preScannedReports)
    {
        OpenReportCount = preScannedReports.Count(r => r.Status is "open" or "pinned");
    }

    public void Bind(
        IReadOnlyList<ResolvedProjectRecord> projects,
        IReadOnlyList<PortBugReportItem>? preScannedReports = null,
        bool skipIfUnchanged = false)
    {
        _projects = projects.ToList();
        RefreshAll(preserveSelection: true, preScannedReports: preScannedReports, skipIfUnchanged: skipIfUnchanged);
    }

    private void RefreshAll(
        bool preserveSelection,
        IReadOnlyList<PortBugReportItem>? preScannedReports = null,
        bool skipIfUnchanged = false)
    {
        List<PortBugReportItem> scanned = preScannedReports?.ToList() ?? PortBugReportService.ScanAllProjects(_projects);
        string sig = BuildReportsSignature(scanned);
        if (skipIfUnchanged && string.Equals(sig, _lastReportsSignature, StringComparison.Ordinal))
        {
            OpenReportCount = scanned.Count(r => r.Status is "open" or "pinned");
            return;
        }
        _lastReportsSignature = sig;

        _updatingUi = true;
        try
        {
            _allReports = scanned;
            OpenReportCount = _allReports.Count(r => r.Status is "open" or "pinned");

            string prevGameFilter = GameFilterCombo.SelectedItem?.ToString() ?? "All Games";
            var gameOptions = new List<string> { "All Games" };
            gameOptions.AddRange(_allReports
                .Select(r => r.GameTitle)
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(t => t, StringComparer.OrdinalIgnoreCase));

            GameFilterCombo.ItemsSource = gameOptions;
            int restoredIdx = gameOptions.FindIndex(g => string.Equals(g, prevGameFilter, StringComparison.OrdinalIgnoreCase));
            GameFilterCombo.SelectedIndex = restoredIdx >= 0 ? restoredIdx : 0;

            ApplyFiltersAndRender(preserveSelection);
        }
        finally
        {
            _updatingUi = false;
        }
    }

    private static string BuildReportsSignature(IReadOnlyList<PortBugReportItem> reports)
    {
        var sb = new System.Text.StringBuilder(256);
        sb.Append(reports.Count);
        foreach (PortBugReportItem r in reports)
        {
            sb.Append('\n')
              .Append(r.Id).Append('|')
              .Append(r.Status).Append('|')
              .Append(r.GameTitle).Append('|')
              .Append(r.Platform).Append('|')
              .Append(r.Timestamp).Append('|')
              .Append(r.VBlank).Append('|')
              .Append(r.ZipSizeBytes).Append('|')
              .Append(r.IsAutonomous ? '1' : '0').Append('|')
              .Append(r.RequiresUserInspection ? '1' : '0').Append('|')
              .Append(r.InspectionReason).Append('|')
              .Append(r.Files.Count);
        }
        return sb.ToString();
    }

    private void ApplyFiltersAndRender(bool preserveSelection)
    {
        string gameFilter = GameFilterCombo.SelectedItem?.ToString() ?? "All Games";

        IEnumerable<PortBugReportItem> query = _allReports;
        if (!string.Equals(gameFilter, "All Games", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(r => string.Equals(r.GameTitle, gameFilter, StringComparison.OrdinalIgnoreCase));
        }

        List<PortBugReportItem> visible = query.ToList();
        _visibleReports = visible;

        var visibleKeys = new HashSet<string>(visible.Select(KeyOf), StringComparer.OrdinalIgnoreCase);
        string? oldKey = _selectedReportKey;

        if (preserveSelection)
        {
            _selectedReportKeys.RemoveWhere(k => !visibleKeys.Contains(k));
        }
        else
        {
            _selectedReportKeys.Clear();
        }

        if (_selectedReportKeys.Count == 0 && visible.Count > 0)
        {
            string firstKey = KeyOf(visible[0]);
            _selectedReportKeys.Add(firstKey);
            _selectedReportKey = firstKey;
            _selectionAnchorKey = firstKey;
        }
        else if (_selectedReportKeys.Count > 0)
        {
            if (string.IsNullOrEmpty(_selectedReportKey) || !_selectedReportKeys.Contains(_selectedReportKey))
            {
                PortBugReportItem? firstSelected = visible.FirstOrDefault(r => _selectedReportKeys.Contains(KeyOf(r)));
                _selectedReportKey = firstSelected is not null ? KeyOf(firstSelected) : null;
            }
            if (string.IsNullOrEmpty(_selectionAnchorKey) || !visibleKeys.Contains(_selectionAnchorKey))
            {
                _selectionAnchorKey = _selectedReportKey;
            }
        }
        else
        {
            _selectedReportKey = null;
            _selectionAnchorKey = null;
        }

        if (!string.Equals(oldKey, _selectedReportKey, StringComparison.OrdinalIgnoreCase))
        {
            _noteExpanded = false;
        }

        BugListPanel.Children.Clear();
        foreach (PortBugReportItem item in visible)
        {
            BugListPanel.Children.Add(BuildBugListRow(item));
        }

        RenderSelectedBugReport(visible);
    }

    private Border BuildBugListRow(PortBugReportItem item)
    {
        string itemKey = KeyOf(item);
        bool selected = _selectedReportKeys.Contains(itemKey);
        bool isPrimary = string.Equals(itemKey, _selectedReportKey, StringComparison.OrdinalIgnoreCase);
        bool multiSelected = selected && _selectedReportKeys.Count > 1;
        bool isPinned = string.Equals(item.Status, "pinned", StringComparison.OrdinalIgnoreCase);
        bool isArchived = string.Equals(item.Status, "archived", StringComparison.OrdinalIgnoreCase);
        bool isAutoInspect = item.IsAutonomous
            && item.RequiresUserInspection
            && !string.IsNullOrWhiteSpace(item.InspectionReason);

        string cardBg = isArchived
            ? (selected ? "#141821" : "#0A0C12")
            : (selected ? "#1A2234" : "#0D1017");
        string cardBorder = selected
            ? (isPrimary ? "#60A5FA" : "#3B82F6")
            : (isPinned ? "#B45309" : (isArchived ? "#1B1E28" : (isAutoInspect ? "#92400E" : "#252834")));

        var card = new Border
        {
            Background = ParseBrush(cardBg),
            BorderBrush = ParseBrush(cardBorder),
            BorderThickness = new Thickness(selected ? 1.5 : 1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8),
            Opacity = isArchived ? 0.55 : 1.0,
            Cursor = new Cursor(StandardCursorType.Hand)
        };

        var stack = new StackPanel { Spacing = 5 };

        // Row 0: Game + Platform pill, optional Pinned/Archived pill (never "Open"), VBlank / multi-check
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };

        string gameTag = string.IsNullOrWhiteSpace(item.GameTitle) ? "Unknown" : item.GameTitle;
        string platTag = string.IsNullOrWhiteSpace(item.Platform) ? "" : $" · {item.Platform.ToUpperInvariant()}";
        var gameBadge = new Border
        {
            Background = ParseBrush(isArchived ? "#182232" : "#1E3A5F"),
            BorderBrush = ParseBrush(isArchived ? "#334155" : "#2563EB"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1),
            Child = new TextBlock
            {
                Text = gameTag + platTag,
                FontSize = 9.5,
                FontWeight = FontWeight.Bold,
                Foreground = ParseBrush(isArchived ? "#94A3B8" : "#DBEAFE")
            }
        };
        Grid.SetColumn(gameBadge, 0);
        top.Children.Add(gameBadge);

        if (isPinned || isArchived)
        {
            string stateColor = isPinned ? "#F59E0B" : "#64748B";
            var stateBadge = new Border
            {
                Background = ParseBrush("#161B26"),
                BorderBrush = ParseBrush(stateColor),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1),
                Margin = new Thickness(6, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = new TextBlock
                {
                    Text = isPinned ? "Pinned" : "Archived",
                    FontSize = 9.5,
                    FontWeight = FontWeight.Bold,
                    Foreground = ParseBrush(stateColor)
                }
            };
            Grid.SetColumn(stateBadge, 1);
            top.Children.Add(stateBadge);
        }

        var rightMeta = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (multiSelected)
        {
            rightMeta.Children.Add(new Border
            {
                Background = ParseBrush("#1D4ED8"),
                BorderBrush = ParseBrush("#60A5FA"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(4, 0),
                Child = new TextBlock
                {
                    Text = "✓",
                    FontSize = 9,
                    FontWeight = FontWeight.Bold,
                    Foreground = ParseBrush("#EFF6FF")
                }
            });
        }
        rightMeta.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(item.VBlank) ? "" : $"vb {item.VBlank}",
            FontSize = 9.5,
            Foreground = ParseBrush("#64748B"),
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(rightMeta, 2);
        top.Children.Add(rightMeta);
        stack.Children.Add(top);

        // Row 1: Timestamp (+ optional Needs Inspection pill for autonomous review reports)
        if (isAutoInspect)
        {
            var tsRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var tsText = new TextBlock
            {
                Text = item.Timestamp,
                FontSize = 10,
                Foreground = ParseBrush(isArchived ? "#64748B" : "#94A3B8"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(tsText, 0);
            tsRow.Children.Add(tsText);

            var inspectPill = new Border
            {
                Background = ParseBrush("#451A03"),
                BorderBrush = ParseBrush("#F59E0B"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1),
                Child = new TextBlock
                {
                    Text = "Needs Inspection",
                    FontSize = 9,
                    FontWeight = FontWeight.Bold,
                    Foreground = ParseBrush("#FDE68A")
                }
            };
            Grid.SetColumn(inspectPill, 1);
            tsRow.Children.Add(inspectPill);
            stack.Children.Add(tsRow);

            stack.Children.Add(new TextBlock
            {
                Text = $"Why: {item.InspectionReason.Trim()}",
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                Foreground = ParseBrush(isArchived ? "#B45309" : "#FDE68A"),
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        else
        {
            stack.Children.Add(new TextBlock
            {
                Text = item.Timestamp,
                FontSize = 10,
                Foreground = ParseBrush(isArchived ? "#64748B" : "#94A3B8"),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        // Row 2: 2-line note preview
        stack.Children.Add(new TextBlock
        {
            Text = item.NotePreview,
            FontSize = 11.5,
            Foreground = ParseBrush(isArchived ? "#94A3B8" : "#E2E8F0"),
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        // Right-click context menu: supports single item or multi-selected batch
        List<PortBugReportItem> targets = multiSelected
            ? _visibleReports.Where(r => _selectedReportKeys.Contains(KeyOf(r))).ToList()
            : [item];
        string countSuffix = targets.Count > 1 ? $" ({targets.Count})" : "";

        bool allTargetsPinned = targets.All(t => string.Equals(t.Status, "pinned", StringComparison.OrdinalIgnoreCase));
        var pinItem = new MenuItem { Header = (allTargetsPinned ? "Unpin" : "Pin") + countSuffix };
        pinItem.Click += (_, _) =>
        {
            string next = allTargetsPinned ? "open" : "pinned";
            foreach (PortBugReportItem t in targets)
            {
                PortBugReportService.SetStatus(t.PcPortDir, t.Id, next);
            }
            RefreshAll(preserveSelection: true);
            ShowToast(allTargetsPinned
                ? (targets.Count > 1 ? $"Unpinned {targets.Count} tickets" : "Unpinned ticket")
                : (targets.Count > 1 ? $"Pinned {targets.Count} tickets to top" : "Pinned ticket to top"));
            ReportsChanged?.Invoke();
        };

        bool allTargetsArchived = targets.All(t => string.Equals(t.Status, "archived", StringComparison.OrdinalIgnoreCase));
        var archiveItem = new MenuItem { Header = (allTargetsArchived ? "Unarchive" : "Archive") + countSuffix };
        archiveItem.Click += (_, _) =>
        {
            string next = allTargetsArchived ? "open" : "archived";
            foreach (PortBugReportItem t in targets)
            {
                PortBugReportService.SetStatus(t.PcPortDir, t.Id, next);
            }
            RefreshAll(preserveSelection: true);
            ShowToast(allTargetsArchived
                ? (targets.Count > 1 ? $"Unarchived {targets.Count} tickets" : "Unarchived ticket")
                : (targets.Count > 1 ? $"Archived {targets.Count} tickets" : "Archived ticket"));
            ReportsChanged?.Invoke();
        };

        var deleteItem = new MenuItem
        {
            Header = "Delete" + countSuffix,
            Foreground = ParseBrush("#F87171")
        };
        deleteItem.Click += async (_, _) => await ConfirmAndDeleteReportsAsync(targets);

        card.ContextMenu = new ContextMenu
        {
            ItemsSource = new object[] { pinItem, archiveItem, new Separator(), deleteItem }
        };

        card.Child = stack;
        card.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(card).Properties.IsLeftButtonPressed)
            {
                return;
            }
            HandleTicketLeftClick(itemKey, e.KeyModifiers);
        };
        return card;
    }

    private void HandleTicketLeftClick(string clickedKey, KeyModifiers modifiers)
    {
        bool hasShift = modifiers.HasFlag(KeyModifiers.Shift);
        bool hasCtrl = modifiers.HasFlag(KeyModifiers.Control) || modifiers.HasFlag(KeyModifiers.Meta);
        string? prevPrimary = _selectedReportKey;

        if (hasShift)
        {
            int clickedIdx = _visibleReports.FindIndex(r => string.Equals(KeyOf(r), clickedKey, StringComparison.OrdinalIgnoreCase));
            string? anchor = !string.IsNullOrEmpty(_selectionAnchorKey) ? _selectionAnchorKey : _selectedReportKey;
            int anchorIdx = string.IsNullOrEmpty(anchor)
                ? -1
                : _visibleReports.FindIndex(r => string.Equals(KeyOf(r), anchor, StringComparison.OrdinalIgnoreCase));
            if (anchorIdx < 0) anchorIdx = clickedIdx;

            if (!hasCtrl)
            {
                _selectedReportKeys.Clear();
            }
            if (clickedIdx >= 0 && anchorIdx >= 0)
            {
                int lo = Math.Min(anchorIdx, clickedIdx);
                int hi = Math.Max(anchorIdx, clickedIdx);
                for (int i = lo; i <= hi; i++)
                {
                    _selectedReportKeys.Add(KeyOf(_visibleReports[i]));
                }
            }
            else
            {
                _selectedReportKeys.Add(clickedKey);
            }
            _selectedReportKey = clickedKey;
            if (string.IsNullOrEmpty(_selectionAnchorKey))
            {
                _selectionAnchorKey = clickedKey;
            }
        }
        else if (hasCtrl)
        {
            if (_selectedReportKeys.Contains(clickedKey))
            {
                if (_selectedReportKeys.Count > 1)
                {
                    _selectedReportKeys.Remove(clickedKey);
                    if (string.Equals(_selectedReportKey, clickedKey, StringComparison.OrdinalIgnoreCase))
                    {
                        PortBugReportItem? fallback = _visibleReports.LastOrDefault(r => _selectedReportKeys.Contains(KeyOf(r)));
                        _selectedReportKey = fallback is not null ? KeyOf(fallback) : null;
                    }
                }
            }
            else
            {
                _selectedReportKeys.Add(clickedKey);
                _selectedReportKey = clickedKey;
                _selectionAnchorKey = clickedKey;
            }
        }
        else
        {
            _selectedReportKeys.Clear();
            _selectedReportKeys.Add(clickedKey);
            _selectedReportKey = clickedKey;
            _selectionAnchorKey = clickedKey;
        }

        if (!string.Equals(prevPrimary, _selectedReportKey, StringComparison.OrdinalIgnoreCase))
        {
            _noteExpanded = false;
        }

        _updatingUi = true;
        try
        {
            ApplyFiltersAndRender(preserveSelection: true);
        }
        finally
        {
            _updatingUi = false;
        }
    }

    private PortBugReportItem? GetSelectedReport() => string.IsNullOrWhiteSpace(_selectedReportKey)
        ? null
        : _allReports.FirstOrDefault(r => string.Equals(KeyOf(r), _selectedReportKey, StringComparison.OrdinalIgnoreCase));

    private void RenderSelectedBugReport(IReadOnlyList<PortBugReportItem> visible)
    {
        ClearLoadedScreenshot();
        PortBugReportItem? item = string.IsNullOrWhiteSpace(_selectedReportKey)
            ? null
            : visible.FirstOrDefault(r => string.Equals(KeyOf(r), _selectedReportKey, StringComparison.OrdinalIgnoreCase));

        if (item is null)
        {
            BugDetailPanel.IsVisible = false;
            BugEmptyDetailText.IsVisible = true;
            return;
        }

        BugEmptyDetailText.IsVisible = false;
        BugDetailPanel.IsVisible = true;

        int selectedCount = visible.Count(r => _selectedReportKeys.Contains(KeyOf(r)));
        CopyPromptBtn.Content = selectedCount > 1
            ? $"Copy LLM Prompt ({selectedCount} Selected)"
            : "Copy LLM Prompt";

        DetailGameText.Text = string.IsNullOrWhiteSpace(item.GameTitle)
            ? "UNKNOWN"
            : $"{item.GameTitle}{(string.IsNullOrWhiteSpace(item.Platform) ? "" : $" · {item.Platform.ToUpperInvariant()}")}";
        BugDetailIdText.Text = item.Id;

        bool showInspection = item.IsAutonomous
            && item.RequiresUserInspection
            && !string.IsNullOrWhiteSpace(item.InspectionReason);
        BugInspectionCard.IsVisible = showInspection;
        BugInspectionReasonText.Text = showInspection ? item.InspectionReason.Trim() : "";
        BugNoteSectionTitle.Text = item.IsAutonomous ? "AUTONOMOUS REPORT NOTE" : "PLAYER NOTE";

        string note = string.IsNullOrWhiteSpace(item.PlayerNote) ? "(No note recorded)" : item.PlayerNote.Trim();
        int lineCount = note.Replace("\r\n", "\n").Split('\n').Length;
        _canExpandNote = lineCount > 3 || note.Length > 180;
        if (!_canExpandNote) _noteExpanded = false;

        BugNoteCollapsedText.Text = note;
        BugNoteExpandedBox.Text = note;
        ApplyNoteCollapseState();

        if (!string.IsNullOrWhiteSpace(item.ScreenshotPath) && File.Exists(item.ScreenshotPath))
        {
            try
            {
                using FileStream fs = File.OpenRead(item.ScreenshotPath);
                var ms = new MemoryStream();
                fs.CopyTo(ms);
                ms.Position = 0;
                _loadedScreenshotBitmap = new Bitmap(ms);
                BugScreenshotImage.Source = _loadedScreenshotBitmap;
                BugScreenshotCard.IsVisible = true;
            }
            catch
            {
                BugScreenshotCard.IsVisible = false;
            }
        }
        else
        {
            BugScreenshotCard.IsVisible = false;
        }

        BugSystemPanel.Children.Clear();
        if (item.SystemEntries.Count == 0)
        {
            BugSystemPanel.Children.Add(new TextBlock
            {
                Text = "(No system captured)",
                FontSize = 11.5,
                Foreground = ParseBrush("#64748B")
            });
        }
        else
        {
            foreach ((string label, string val) in item.SystemEntries)
            {
                BugSystemPanel.Children.Add(BuildInfoRow(label, val));
            }
        }

        BugCapturePanel.Children.Clear();
        if (item.CaptureEntries.Count == 0)
        {
            BugCapturePanel.Children.Add(new TextBlock
            {
                Text = "(No capture metadata)",
                FontSize = 11.5,
                Foreground = ParseBrush("#64748B")
            });
        }
        else
        {
            foreach ((string label, string val) in item.CaptureEntries)
            {
                BugCapturePanel.Children.Add(BuildInfoRow(label, val));
            }
        }

        BugFilesWrap.Children.Clear();
        foreach (string file in item.Files)
        {
            string fullFilePath = Path.Combine(item.UnpackedDir, file);
            string dirPart = Path.GetDirectoryName(file)?.Replace('\\', '/') ?? "";
            string nameOnly = Path.GetFileNameWithoutExtension(file);
            string chipLabel = string.IsNullOrEmpty(dirPart) ? nameOnly : $"{dirPart}/{nameOnly}";
            var chipBtn = new Button
            {
                Background = ParseBrush("#13151D"),
                BorderBrush = ParseBrush("#252834"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 3),
                Margin = new Thickness(0, 0, 6, 6),
                Content = new TextBlock
                {
                    Text = chipLabel,
                    FontSize = 10.5,
                    Foreground = ParseBrush("#93C5FD")
                }
            };
            ToolTip.SetTip(chipBtn, $"Open {chipLabel}");
            chipBtn.Click += (_, _) =>
            {
                if (File.Exists(fullFilePath)) OpenShellTarget(fullFilePath);
            };
            BugFilesWrap.Children.Add(chipBtn);
        }
    }

    private void ApplyNoteCollapseState()
    {
        ToggleNoteExpandBtn.IsVisible = _canExpandNote;
        ToggleNoteExpandBtn.Content = _noteExpanded ? "Show less ▴" : "Show more ▾";
        BugNoteCollapsedText.IsVisible = !_noteExpanded;
        BugNoteExpandedBox.IsVisible = _noteExpanded;
    }

    private void OnToggleNoteExpandClicked(object? sender, RoutedEventArgs e)
    {
        _noteExpanded = !_noteExpanded;
        ApplyNoteCollapseState();
    }

    private static Grid BuildInfoRow(string label, string value)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("115,*") };
        var k = new TextBlock
        {
            Text = label,
            FontSize = 11.5,
            Foreground = ParseBrush("#94A3B8"),
            VerticalAlignment = VerticalAlignment.Center
        };
        var v = new TextBlock
        {
            Text = value,
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = ParseBrush("#E2E8F0"),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(k, 0);
        Grid.SetColumn(v, 1);
        row.Children.Add(k);
        row.Children.Add(v);
        return row;
    }

    private void ClearLoadedScreenshot()
    {
        if (BugScreenshotImage is not null)
        {
            BugScreenshotImage.Source = null;
        }
        _loadedScreenshotBitmap?.Dispose();
        _loadedScreenshotBitmap = null;
    }

    private void OnFilterChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_updatingUi) return;
        _updatingUi = true;
        try
        {
            ApplyFiltersAndRender(preserveSelection: true);
        }
        finally
        {
            _updatingUi = false;
        }
    }

    private void OnGoToGameClicked(object? sender, RoutedEventArgs e)
    {
        PortBugReportItem? item = GetSelectedReport();
        if (item is null || string.IsNullOrWhiteSpace(item.GameTitle)) return;
        OpenGameRequested?.Invoke(item.Platform, item.GameTitle);
    }

    private async void OnCopyBugPromptClicked(object? sender, RoutedEventArgs e)
    {
        List<PortBugReportItem> selected = _visibleReports
            .Where(r => _selectedReportKeys.Contains(KeyOf(r)))
            .ToList();
        if (selected.Count == 0)
        {
            PortBugReportItem? fallback = GetSelectedReport();
            if (fallback is not null) selected.Add(fallback);
        }
        if (selected.Count == 0) return;

        string prompt = PortBugReportService.BuildPromptForSelectedReports(selected);
        string copiedToast = selected.Count > 1
            ? $"Copied bundled LLM prompt ({selected.Count} tickets)!"
            : "Copied LLM prompt!";
        if (!await CopyPromptTextAsync(prompt, copiedToast))
        {
            return;
        }

        string heading = selected.Count > 1 ? $"Delete {selected.Count} bug reports?" : "Delete bug report?";
        string msg = selected.Count > 1
            ? $"Prompt copied. Delete these {selected.Count} bug reports now?"
            : "Prompt copied. Delete this bug report now?";
        string confirmBtn = selected.Count > 1 ? $"Delete ({selected.Count})" : "Delete";

        bool confirmDelete = await ShowConfirmDialogAsync(heading, heading, msg, "Keep", confirmBtn);
        if (confirmDelete)
        {
            ClearLoadedScreenshot();
            int failedCount = 0;
            foreach (PortBugReportItem t in selected)
            {
                if (!PortBugReportService.DeleteReport(t))
                {
                    failedCount++;
                }
            }
            _selectedReportKeys.Clear();
            RefreshAll(preserveSelection: false);
            if (failedCount > 0)
            {
                ShowToast($"Copied prompt, but could not delete {failedCount} report(s)");
            }
            else
            {
                ShowToast(selected.Count > 1
                    ? $"Copied prompt & deleted {selected.Count} reports"
                    : "Copied prompt & deleted report");
            }
            ReportsChanged?.Invoke();
        }
    }

    private async Task ConfirmAndDeleteReportsAsync(IReadOnlyList<PortBugReportItem> targets)
    {
        if (targets.Count == 0) return;
        string heading = targets.Count > 1 ? $"Delete {targets.Count} Tickets?" : "Delete Ticket?";
        string msg = targets.Count > 1
            ? $"Are you sure you want to delete {targets.Count} selected tickets from Golem and permanently remove their data from disk?"
            : $"Are you sure you want to delete ticket \"{targets[0].Id}\" from Golem and permanently remove its data from disk?";
        string confirmBtn = targets.Count > 1 ? $"Yes, Delete All ({targets.Count})" : "Yes, Delete";

        bool confirmDelete = await ShowConfirmDialogAsync("Delete Ticket?", heading, msg, "Cancel", confirmBtn);
        if (!confirmDelete)
        {
            return;
        }

        ClearLoadedScreenshot();
        int failedCount = 0;
        foreach (PortBugReportItem t in targets)
        {
            if (!PortBugReportService.DeleteReport(t))
            {
                failedCount++;
            }
        }
        _selectedReportKeys.Clear();
        RefreshAll(preserveSelection: false);
        if (failedCount > 0)
        {
            ShowToast($"Could not fully delete {failedCount} ticket(s) — close any open report files and retry");
        }
        else
        {
            ShowToast(targets.Count > 1 ? $"Deleted {targets.Count} tickets" : "Deleted ticket");
        }
        ReportsChanged?.Invoke();
    }

    private async Task<bool> CopyPromptTextAsync(string prompt, string? toastMsg = null)
    {
        try
        {
            TopLevel? top = TopLevel.GetTopLevel(this);
            if (top?.Clipboard is not null)
            {
                await top.Clipboard.SetTextAsync(prompt);
                ShowToast(toastMsg ?? "Copied LLM prompt!");
                return true;
            }
        }
        catch
        {
        }
        return false;
    }

    private async Task<bool> ShowConfirmDialogAsync(
        string windowTitle,
        string heading,
        string message,
        string cancelText,
        string confirmText)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return false;
        }

        bool result = false;
        var dlg = new Window
        {
            Title = windowTitle,
            Width = 380,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = ParseBrush("#0F1117"),
            SystemDecorations = SystemDecorations.BorderOnly
        };

        var keepBtn = new Button
        {
            Content = cancelText,
            Background = ParseBrush("#1E222D"),
            BorderBrush = ParseBrush("#334155"),
            BorderThickness = new Thickness(1),
            Foreground = ParseBrush("#E2E8F0"),
            Padding = new Thickness(14, 7),
            CornerRadius = new CornerRadius(5)
        };
        var deleteBtn = new Button
        {
            Content = confirmText,
            Background = ParseBrush("#7F1D1D"),
            BorderBrush = ParseBrush("#EF4444"),
            BorderThickness = new Thickness(1),
            Foreground = ParseBrush("#FEE2E2"),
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
                    Foreground = ParseBrush("#F8FAFC")
                },
                new TextBlock
                {
                    Text = message,
                    FontSize = 12,
                    Foreground = ParseBrush("#CBD5E1"),
                    TextWrapping = TextWrapping.Wrap,
                    LineHeight = 18
                },
                buttons
            }
        };

        dlg.Content = new Border
        {
            Background = ParseBrush("#13151D"),
            BorderBrush = ParseBrush("#252834"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(18, 16),
            Child = body
        };

        try
        {
            await dlg.ShowDialog<bool>(owner);
        }
        catch
        {
            return false;
        }
        return result;
    }

    private void ShowToast(string msg)
    {
        StatusToastText.Text = msg;
        _toastClearTimer.Stop();
        _toastClearTimer.Start();
    }

    private void OnOpenReportsFolderClicked(object? sender, RoutedEventArgs e)
    {
        string? portDir = GetSelectedReport()?.PcPortDir;
        if (string.IsNullOrWhiteSpace(portDir))
        {
            string gameFilter = GameFilterCombo.SelectedItem?.ToString() ?? "All Games";
            if (!string.Equals(gameFilter, "All Games", StringComparison.OrdinalIgnoreCase))
            {
                ResolvedProjectRecord? proj = _projects.FirstOrDefault(p =>
                    string.Equals(p.Title, gameFilter, StringComparison.OrdinalIgnoreCase));
                portDir = !string.IsNullOrWhiteSpace(proj?.PcPortDir) ? proj.PcPortDir : proj?.Slots.Port;
            }
            if (string.IsNullOrWhiteSpace(portDir) && _allReports.Count > 0)
            {
                portDir = _allReports[0].PcPortDir;
            }
            if (string.IsNullOrWhiteSpace(portDir))
            {
                ResolvedProjectRecord? anyPort = _projects.FirstOrDefault(p =>
                    !string.IsNullOrWhiteSpace(!string.IsNullOrWhiteSpace(p.PcPortDir) ? p.PcPortDir : p.Slots.Port));
                portDir = !string.IsNullOrWhiteSpace(anyPort?.PcPortDir) ? anyPort.PcPortDir : anyPort?.Slots.Port;
            }
        }
        if (string.IsNullOrWhiteSpace(portDir)) return;
        string dir = Path.Combine(portDir, "userdata", "reports");
        Directory.CreateDirectory(dir);
        OpenShellTarget(dir);
    }

    private void OnOpenScreenshotClicked(object? sender, RoutedEventArgs e)
    {
        PortBugReportItem? item = GetSelectedReport();
        if (item is null || string.IsNullOrWhiteSpace(item.ScreenshotPath) || !File.Exists(item.ScreenshotPath)) return;
        OpenShellTarget(item.ScreenshotPath);
    }

    private static string KeyOf(PortBugReportItem item) => $"{item.PcPortDir}::{item.Id}";

    private static void OpenShellTarget(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = target,
                UseShellExecute = true
            });
        }
        catch
        {
        }
    }

    private static SolidColorBrush ParseBrush(string hex) => new(Color.Parse(hex));
}
