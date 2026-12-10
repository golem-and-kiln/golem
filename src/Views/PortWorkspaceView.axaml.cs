using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DecompObserver.Models;
using DecompObserver.Services;
using Golem.Sync;

namespace DecompObserver.Views;

public partial class PortWorkspaceView : UserControl
{
    private sealed record ResPreset(string Label4x3, string Label16x9, int W4x3, int H4x3, int W16x9, int H16x9);

    private static readonly ResPreset[] ResolutionTiers =
    [
        new("Desktop Native (Default)", "Desktop Native (Default)", 0, 0, 0, 0),
        new("320 x 240 (240p)",      "426 x 240 (240p)",      320, 240, 426, 240),
        new("640 x 480 (480p)",      "854 x 480 (480p)",      640, 480, 854, 480),
        new("960 x 720 (720p)",      "1280 x 720 (720p)",     960, 720, 1280, 720),
        new("1200 x 900 (900p)",     "1600 x 900 (900p)",     1200, 900, 1600, 900),
        new("1440 x 1080 (1080p)",   "1920 x 1080 (1080p)",   1440, 1080, 1920, 1080),
        new("1920 x 1440 (1440p)",   "2560 x 1440 (1440p)",   1920, 1440, 2560, 1440),
        new("2880 x 2160 (4K)",      "3840 x 2160 (4K)",      2880, 2160, 3840, 2160)
    ];

    private const int CustomResIndex = 8;

    private static readonly (string Ps2, string Xbox)[] StandardPadMappings =
    [
        ("Cross (✕)", "A"),
        ("Circle (◯)", "B"),
        ("Square (□)", "X"),
        ("Triangle (△)", "Y"),
        ("L1 / R1", "LB / RB"),
        ("L2 / R2", "LT / RT"),
        ("L3 / R3", "Left / Right Stick Click"),
        ("Select / Start", "View / Menu"),
        ("D-Pad", "D-Pad"),
        ("Left / Right Stick", "Left / Right Stick")
    ];

    private static (string N64, string Xbox)[] BuildN64PadMappings(bool swapZAndL, bool swapStickAndDpad) =>
    [
        ("A", "A"),
        ("B", "X"),
        ("C-Buttons (Analog)", "Right Stick"),
        ("C-Right / C-Left", "B / Y"),
        ("C-Up / C-Down", "LB / RB"),
        ("Z Trigger", swapZAndL ? "Select / Back (swapped)" : "LT"),
        ("R Trigger", "RT"),
        ("L Trigger", swapZAndL ? "LT (swapped)" : "Select / Back"),
        ("Start", "Start"),
        ("D-Pad", swapStickAndDpad ? "Left Stick (swapped)" : "D-Pad"),
        ("Analog Stick", swapStickAndDpad ? "D-Pad (swapped)" : "Left Stick")
    ];

    private sealed record GameSpecificEditor(
        string? Section,
        string Key,
        JsonValueKind OriginalKind,
        bool IsInteger,
        Func<JsonNode?> ReadNode);

    private static readonly HashSet<string> BaselineSettingKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "version",
        "rom_path",
        "display.api",
        "display.display_mode",
        "display.fullscreen",
        "display.widescreen",
        "display.render_width",
        "display.render_height",
        "display.window_width",
        "display.window_height",
        "display.internal_scale",
        "display.native_scale",
        "display.vsync",
        "display.frame_rate",
        "display.native_msaa",
        "display.scaling",
        "display.sharpen",
        "audio.volume",
        "audio.mute",
        "controls.input_api",
        "controls.rumble",
        "controls.deadzone",
        "controls.swap_z_and_l",
        "controls.swap_left_stick_and_dpad",
        "quicksave.save_key",
        "quicksave.load_key",
        "quicksave.slots"
    };

    private static readonly HashSet<string> UpperAcronyms = new(StringComparer.OrdinalIgnoreCase)
    {
        "hud", "fov", "rt", "aa", "msaa", "lod", "2d", "3d", "fps", "x", "y", "z", "n64", "ps2", "ps1", "api"
    };

    private GameCanvasSnapshot? _snapshot;
    private PortBoilerplateReport _report = new();
    private bool _loadingUi = true;
    private int _loadUiGen;
    private bool _isPortReadyToLaunch;
    private readonly List<GameSpecificEditor> _gameSpecificEditors = [];
    private readonly DispatcherTimer _autoSaveTimer;
    private readonly DispatcherTimer _pcLaunchSaveTimer;
    private readonly DispatcherTimer _savedBadgeClearTimer;

    public event Action? SettingsSaved;
    public event Action<GameCanvasSnapshot>? OpenModdedRequested;
    public event Action<GameCanvasSnapshot>? GeneratePromptRequested;
    public event Action<GameCanvasSnapshot>? PushToHandheldRequested;

    public string PortBadgeText => PortPctBadgeText?.Text ?? "";
    public bool IsPcInGameControlsVisible => PcInGameControlsPanel?.IsVisible ?? false;
    public bool CanLaunchPort => LaunchPortBtn?.IsEnabled ?? false;
    public bool IsMainTabsVisible => MainTabs?.IsVisible ?? false;
    public bool IsPcDeployPanelVisible => PcDeployPanel?.IsVisible ?? false;
    public string ActiveSettingsJsonPath => _report.SettingsJsonPath ?? "";
    public int GameSpecificSettingsCount => _gameSpecificEditors.Count;
    public bool IsAutoSavePending => _autoSaveTimer.IsEnabled || _pcLaunchSaveTimer.IsEnabled;
    public bool HasLogTab => LogTabItem is not null;
    public string PortLogMeta => PortLogMetaText?.Text ?? "";

    public PortWorkspaceView()
    {
        InitializeComponent();

        _autoSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _autoSaveTimer.Tick += (_, _) =>
        {
            _autoSaveTimer.Stop();
            SaveSettingsToDisk();
        };

        _pcLaunchSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _pcLaunchSaveTimer.Tick += (_, _) =>
        {
            _pcLaunchSaveTimer.Stop();
            SavePcLaunchConfig(notify: false);
        };

        _savedBadgeClearTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1600) };
        _savedBadgeClearTimer.Tick += (_, _) =>
        {
            _savedBadgeClearTimer.Stop();
            AutoSaveStatusText.Text = "";
        };

        PopulateStaticComboOptions();
        PopulatePadMappingTable();
        PortLogService.LogUpdated += OnPortLogFileUpdated;
    }

    public void SelectTab(int index)
    {
        if (MainTabs.ItemCount <= 0) return;
        MainTabs.SelectedIndex = Math.Clamp(index, 0, MainTabs.ItemCount - 1);
    }

    public void Bind(GameCanvasSnapshot? snapshot)
    {
        _autoSaveTimer.Stop();
        _pcLaunchSaveTimer.Stop();
        _savedBadgeClearTimer.Stop();
        AutoSaveStatusText.Text = "";

        _snapshot = snapshot;
        if (snapshot is null)
        {
            _report = new PortBoilerplateReport
            {
                GameTitle = "None",
                PortName = "None",
                TotalCount = PortBoilerplateAuditor.Ps2StandardCapabilityCount
            };
            HeaderTitleText.Text = "No game selected";
            PortPctBadgeText.Text = "PC PORT";
            if (ModdedPillBtn is not null) ModdedPillBtn.IsVisible = false;
            WiringSummaryValue.Text = "Select a game from the top selector";
            WiringRowsPanel.Children.Clear();
            LaunchPortBtn.IsEnabled = false;
            HybridPrepBanner.IsVisible = false;
            if (PortVersionBadgeBorder is not null) PortVersionBadgeBorder.IsVisible = false;
            PopulatePortLog();
            if (PcDeployPanel is not null) PcDeployPanel.IsVisible = false;
            if (BannersPanel is not null) BannersPanel.IsVisible = false;
            if (MainTabs is not null) MainTabs.IsVisible = true;
            return;
        }

        _report = snapshot.PortReport ?? new PortBoilerplateReport
        {
            GameTitle = snapshot.Title,
            PlatformLabel = snapshot.PlatformId.ToUpperInvariant(),
            PortName = "None",
            WiredCount = 0,
            TotalCount = PortBoilerplateAuditor.Ps2StandardCapabilityCount
        };

        bool isPc = string.Equals(snapshot.PlatformId, PlatformIds.Pc, StringComparison.OrdinalIgnoreCase);
        if (MainTabs is not null) MainTabs.IsVisible = !isPc;

        BindReportHeaderAndWiring();
        LoadPortVersionUi();
        UpdatePcDeployPanel();
        RefreshPerGameScopeBars();
        if (!isPc)
        {
            if (!string.IsNullOrEmpty(_report.PortDir)
                && Directory.Exists(_report.PortDir)
                && !string.IsNullOrEmpty(ResolveLaunchableExePath(snapshot, _report)))
            {
                ModWorkspaceService.EnsurePortModsDirectory(_report.PortDir);
            }
            LoadSettingsJsonIntoUi();
            PopulatePadMappingTable();
            PopulateMemoryCardInfo();
            PopulatePortLog();
        }
    }

    private void PopulateStaticComboOptions()
    {
        _loadingUi = true;
        GraphicsApiCombo.ItemsSource = new[]
        {
            "Auto (Best Available)",
            "Vulkan (Recommended)",
            "Direct3D 12"
        };
        DisplayModeCombo.ItemsSource = new[]
        {
            "Windowed",
            "Borderless Windowed",
            "Fullscreen"
        };
        RebuildResolutionOptions(widescreen: false, preserveIndex: 0);
        FpsCombo.ItemsSource = new[] { "Native", "30", "60", "120", "240" };
        MsaaCombo.ItemsSource = new[] { "Off (1x)", "2x", "4x", "8x" };
        ScalingCombo.ItemsSource = new[] { "Sharp (Nearest)", "Smooth (Bilinear)" };
        InputApiCombo.ItemsSource = new[]
        {
            "Auto (XInput + DirectInput)",
            "XInput (Xbox / Standard)",
            "DirectInput (Legacy / Generic)"
        };
        _loadingUi = false;
    }

    private void PopulatePadMappingTable()
    {
        bool isPc = string.Equals(_snapshot?.PlatformId, PlatformIds.Pc, StringComparison.OrdinalIgnoreCase);
        bool isN64 = string.Equals(_snapshot?.PlatformId, PlatformIds.N64, StringComparison.OrdinalIgnoreCase);

        if (ControlsTabItem is not null)
        {
            ControlsTabItem.Header = "Controls";
        }
        if (ConsoleControlsGrid is not null)
        {
            ConsoleControlsGrid.IsVisible = !isPc;
        }
        if (PcInGameControlsPanel is not null)
        {
            PcInGameControlsPanel.IsVisible = isPc;
        }

        if (isPc)
        {
            if (GraphicsApiPanel is not null) GraphicsApiPanel.IsVisible = false;
            if (N64ControlsPanel is not null) N64ControlsPanel.IsVisible = false;
            PopulatePcLaunchConfigUi();
            UpdatePcLaunchStatusTexts();
            PadMappingRowsPanel.Children.Clear();
            return;
        }

        bool swapZAndL = SwapZAndLCheck?.IsChecked == true;
        bool swapStickDpad = SwapLeftStickDpadCheck?.IsChecked == true;
        (string LeftCol, string RightCol)[] rows = isN64
            ? BuildN64PadMappings(swapZAndL, swapStickDpad)
            : StandardPadMappings;

        if (GraphicsApiPanel is not null)
        {
            GraphicsApiPanel.IsVisible = isN64;
        }
        if (N64ControlsPanel is not null)
        {
            N64ControlsPanel.IsVisible = isN64;
        }
        if (PadMappingTitleText is not null)
        {
            PadMappingTitleText.Text = isN64
                ? "N64 ↔ XBOX / GAMEPAD MAPPING (DEFAULT PROFILE)"
                : "STANDARD PS2 ↔ XBOX / GAMEPAD MAPPING";
        }
        if (ControlsHintText is not null)
        {
            ControlsHintText.Text = isN64
                ? "Profile 'default': A→A, X→B, Right Stick & duplicates (B=C-Right, Y=C-Left, LB=C-Up, RB=C-Down), LT→Z, RT→R, Select→L. Use F1 in-game for settings, F5/F9 for quick save/load, and F8 for fast-forward."
                : "PS2 controller inputs map 1:1 to Xbox and standard PC gamepads automatically. Press F1 in-game for the quick menu, F5/F9 for quick save/load, and F8 to toggle fast-forward.";
        }

        PadMappingRowsPanel.Children.Clear();
        var headerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        var hLeft = new TextBlock
        {
            Text = isN64 ? "N64 Controller" : "PS2 DualShock 2",
            FontSize = 10,
            FontWeight = FontWeight.Bold,
            Foreground = ParseBrush("#64748B")
        };
        var hRight = new TextBlock
        {
            Text = "Xbox / Standard Pad",
            FontSize = 10,
            FontWeight = FontWeight.Bold,
            Foreground = ParseBrush("#64748B")
        };
        Grid.SetColumn(hLeft, 0);
        Grid.SetColumn(hRight, 1);
        headerGrid.Children.Add(hLeft);
        headerGrid.Children.Add(hRight);
        PadMappingRowsPanel.Children.Add(new Border
        {
            BorderBrush = ParseBrush("#252834"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(2, 0, 2, 6),
            Margin = new Thickness(0, 0, 0, 2),
            Child = headerGrid
        });

        var rowLine = ParseBrush("#1B202C");
        for (int i = 0; i < rows.Length; i++)
        {
            (string consoleBtn, string xbox) = rows[i];
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
            var tbLeft = new TextBlock
            {
                Text = consoleBtn,
                FontSize = 11.5,
                Foreground = ParseBrush("#CBD5E1"),
                VerticalAlignment = VerticalAlignment.Center
            };
            var tbXbox = new TextBlock
            {
                Text = xbox,
                FontSize = 11.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = ParseBrush("#93C5FD"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(tbLeft, 0);
            Grid.SetColumn(tbXbox, 1);
            row.Children.Add(tbLeft);
            row.Children.Add(tbXbox);

            PadMappingRowsPanel.Children.Add(new Border
            {
                BorderBrush = i < rows.Length - 1 ? rowLine : Brushes.Transparent,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(2, 5),
                Child = row
            });
        }
    }

    private void RebuildResolutionOptions(bool widescreen, int preserveIndex)
    {
        var items = new List<string>(ResolutionTiers.Length + 1);
        foreach (ResPreset p in ResolutionTiers)
        {
            items.Add(widescreen ? p.Label16x9 : p.Label4x3);
        }
        items.Add("Custom");
        RenderResCombo.ItemsSource = items;
        RenderResCombo.SelectedIndex = Math.Clamp(preserveIndex, 0, CustomResIndex);
        UpdateCustomResVisibility();
    }

    private void UpdateCustomResVisibility()
    {
        CustomResPanel.IsVisible = RenderResCombo.SelectedIndex == CustomResIndex;
    }

    private void OnWidescreenToggled(object? sender, RoutedEventArgs e)
    {
        if (_loadingUi) return;
        int currentIdx = RenderResCombo.SelectedIndex;
        bool wide = WidescreenCheck.IsChecked == true;
        _loadingUi = true;
        RebuildResolutionOptions(wide, currentIdx < 0 ? 0 : currentIdx);
        _loadingUi = false;
        SaveSettingsToDisk();
    }

    private void OnRenderResChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (CustomResPanel is null) return;
        UpdateCustomResVisibility();
        if (!_loadingUi) SaveSettingsToDisk();
    }

    private void OnComboAutoSave(object? sender, SelectionChangedEventArgs e)
    {
        if (!_loadingUi) SaveSettingsToDisk();
    }

    private void OnToggleAutoSave(object? sender, RoutedEventArgs e)
    {
        if (!_loadingUi) SaveSettingsToDisk();
    }

    private void OnN64ControlToggleChanged(object? sender, RoutedEventArgs e)
    {
        if (!_loadingUi)
        {
            PopulatePadMappingTable();
            SaveSettingsToDisk();
        }
    }

    private void OnCustomResTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (!_loadingUi) ScheduleAutoSave();
    }

    private void ScheduleAutoSave()
    {
        _autoSaveTimer.Stop();
        _autoSaveTimer.Start();
    }

    private void BindReportHeaderAndWiring()
    {
        bool isPc = string.Equals(_snapshot?.PlatformId, PlatformIds.Pc, StringComparison.OrdinalIgnoreCase);
        string? exePath = ResolveLaunchableExePath(_snapshot, _report);
        bool hasExe = exePath is not null;

        if (HeaderBadgeText is not null && HeaderBadgeBorder is not null)
        {
            HeaderBadgeText.Text = isPc ? "NATIVE PC" : "PC PORT";
            HeaderBadgeBorder.Background = ParseBrush(isPc ? "#16A34A" : "#1D4ED8");
        }

        HeaderTitleText.Text = _snapshot!.Title;

        if (isPc)
        {
            _isPortReadyToLaunch = true;
            PortPctBadgeBorder.Background = ParseBrush("#0B291E");
            PortPctBadgeBorder.BorderBrush = ParseBrush("#10B981");
            PortPctBadgeText.Foreground = ParseBrush("#6EE7B7");
            PortPctBadgeText.Text = "VANILLA";

            LaunchPortBtn.Content = "Launch Vanilla";
            LaunchPortBtn.Background = ParseBrush("#065F46");
            LaunchPortBtn.BorderBrush = ParseBrush("#10B981");
            LaunchPortBtn.Foreground = ParseBrush("#6EE7B7");
            LaunchPortBtn.IsEnabled = hasExe;
            LaunchPortBtn.Opacity = hasExe ? 1.0 : 0.45;
            if (ModdedPillBtn is not null)
            {
                ModdedPillBtn.IsVisible = true;
                ToolTip.SetTip(ModdedPillBtn, "Open Modded workspace for this game");
            }

            WiringSummaryLabel.Text = "VANILLA PC LAUNCHER";
            WiringSummaryValue.Text = hasExe
                ? $"{Path.GetFileName(exePath)} · Ready to launch"
                : "Executable not found";
            WiringSummaryValue.Foreground = hasExe ? ParseBrush("#4ADE80") : ParseBrush("#F59E0B");
            WiringBarHost.Children.Clear();
            WiringBarHost.Children.Add(BuildProgressBar(hasExe ? 100.0 : 0.0, ParseBrush(hasExe ? "#22C55E" : "#F59E0B"), 7));

            HybridPrepBanner.IsVisible = false;
            return;
        }
        else
        {
            double pct = _report.PortPercent;
            _isPortReadyToLaunch = pct >= 99.95 && hasExe;
            PortPctBadgeBorder.Background = ParseBrush("#0B291E");
            PortPctBadgeBorder.BorderBrush = ParseBrush("#10B981");
            PortPctBadgeText.Foreground = ParseBrush("#6EE7B7");
            PortPctBadgeText.Text = _isPortReadyToLaunch ? "READY" : $"{pct:0}%";

            if (_isPortReadyToLaunch)
            {
                LaunchPortBtn.Content = "Launch Port";
                LaunchPortBtn.Background = ParseBrush("#065F46");
                LaunchPortBtn.BorderBrush = ParseBrush("#10B981");
                LaunchPortBtn.Foreground = ParseBrush("#6EE7B7");
            }
            else
            {
                LaunchPortBtn.Content = "Generate Prompt";
                LaunchPortBtn.Background = ParseBrush("#1D4ED8");
                LaunchPortBtn.BorderBrush = ParseBrush("#3B82F6");
                LaunchPortBtn.Foreground = ParseBrush("#FFFFFF");
            }
            LaunchPortBtn.IsEnabled = true;
            LaunchPortBtn.Opacity = 1.0;

            if (ModdedPillBtn is not null && ModsLayerBadgeBorder is not null && ModsLayerBadgeText is not null)
            {
                ModdedPillBtn.IsVisible = true;
                ModsLayerBadgeText.Text = "MODS";
                ModsLayerBadgeBorder.Background = ParseBrush("#241738");
                ModsLayerBadgeBorder.BorderBrush = ParseBrush("#A855F7");
                ModsLayerBadgeText.Foreground = ParseBrush("#D8B4FE");

                var tipLines = new List<string>
                {
                    "Click to open the Mods workspace and manage tracked mods for this PC port."
                };
                if (_report.GameplayModNames.Count > 0)
                {
                    tipLines.Add($"Siloed Mods ({_report.GameplayModCount}, A→Z):");
                    tipLines.AddRange(_report.GameplayModNames.Select(m => $"• {m}"));
                }
                ToolTip.SetTip(ModdedPillBtn, string.Join("\n", tipLines));
            }

            IBrush pctBrush = pct >= 90 ? ParseBrush("#10B981") : pct >= 50 ? ParseBrush("#38BDF8") : ParseBrush("#F59E0B");
            WiringSummaryLabel.Text = "PC PORT CODEBASE WIRING";
            WiringSummaryValue.Text = $"{pct:0.0}% ({_report.WiredCount} of {_report.TotalCount} hooks wired)";
            WiringSummaryValue.Foreground = pctBrush;
            WiringBarHost.Children.Clear();
            WiringBarHost.Children.Add(BuildProgressBar(pct, pctBrush, 7));
        }

        bool noNativePort = _report.PortName == "None" && !isPc;
        HybridPrepBanner.IsVisible = noNativePort;
        if (noNativePort)
        {
            MetricCard? portCard = _snapshot.HeroCards.LastOrDefault();
            string prepStatus = portCard is not null
                ? $"{portCard.Title}: {portCard.Value} — {portCard.Subtitle} ({portCard.SecondarySubtitle})"
                : "No PC port repository initialized yet — finish Clean C (Stage 3) and Oracle Verify (Stage 4) before starting the native PC port.";
            HybridPrepDetail.Text = prepStatus;
        }

        WiringRowsPanel.Children.Clear();
        if (_report.Capabilities.Count == 0)
        {
            WiringRowsPanel.Children.Add(new TextBlock
            {
                Text = "No native PC port hooks audited yet for this platform/title.",
                FontSize = 12,
                Foreground = ParseBrush("#94A3B8"),
                Margin = new Thickness(6, 12)
            });
            return;
        }

        var rowLine = ParseBrush("#1E222D");
        var altBg = ParseBrush("#101219");
        for (int i = 0; i < _report.Capabilities.Count; i++)
        {
            PortCapabilityItem item = _report.Capabilities[i];
            var rowGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("84,248,*,88") };

            var tbCat = new TextBlock { Text = item.Category, FontSize = 10.5, Foreground = ParseBrush("#64748B"), VerticalAlignment = VerticalAlignment.Center };
            var tbName = new TextBlock { Text = item.Name, FontSize = 11.5, FontWeight = FontWeight.SemiBold, Foreground = ParseBrush("#E2E8F0"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0) };
            var tbDetail = new TextBlock { Text = item.IsWired ? item.Detail : item.NeedsWhat, FontSize = 11, Foreground = ParseBrush(item.IsWired ? "#94A3B8" : "#FCD34D"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0) };
            var pill = new Border
            {
                Background = ParseBrush(item.IsWired ? "#064E3B" : "#271A0C"),
                BorderBrush = ParseBrush(item.IsWired ? "#059669" : "#B45309"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(7, 2),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = item.IsWired ? "Wired" : "Needs Hook",
                    FontSize = 10,
                    FontWeight = FontWeight.Bold,
                    Foreground = ParseBrush(item.IsWired ? "#6EE7B7" : "#FCD34D")
                }
            };

            Grid.SetColumn(tbCat, 0);
            Grid.SetColumn(tbName, 1);
            Grid.SetColumn(tbDetail, 2);
            Grid.SetColumn(pill, 3);
            rowGrid.Children.Add(tbCat);
            rowGrid.Children.Add(tbName);
            rowGrid.Children.Add(tbDetail);
            rowGrid.Children.Add(pill);

            WiringRowsPanel.Children.Add(new Border
            {
                Background = i % 2 == 1 ? altBg : Brushes.Transparent,
                BorderBrush = rowLine,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(6, 5),
                Child = rowGrid
            });
        }
    }

    private void LoadSettingsJsonIntoUi()
    {
        int gen = ++_loadUiGen;
        _loadingUi = true;
        try
        {
            string? path = _report.SettingsJsonPath;
            bool exists = !string.IsNullOrEmpty(path) && File.Exists(path);

            JsonObject root = exists
                ? (JsonNode.Parse(File.ReadAllText(path!)) as JsonObject ?? new JsonObject())
                : new JsonObject();
            JsonObject disp = root["display"] as JsonObject ?? new JsonObject();
            JsonObject audio = root["audio"] as JsonObject ?? new JsonObject();
            JsonObject ctrl = root["controls"] as JsonObject ?? new JsonObject();

            string apiVal = GetStr(disp, "api", "vulkan").ToLowerInvariant();
            GraphicsApiCombo.SelectedItem = apiVal switch
            {
                "auto" => "Auto (Best Available)",
                "d3d12" => "Direct3D 12",
                _ => "Vulkan (Recommended)"
            };

            string dispMode = GetStr(disp, "display_mode", "");
            if (string.IsNullOrEmpty(dispMode))
            {
                dispMode = disp["fullscreen"] is not null
                    ? (GetBool(disp, "fullscreen", true) ? "borderless" : "windowed")
                    : "borderless";
            }
            DisplayModeCombo.SelectedItem = dispMode.ToLowerInvariant() switch
            {
                "borderless" => "Borderless Windowed",
                "fullscreen" => "Fullscreen",
                _ => "Windowed"
            };

            bool widescreen = GetBool(disp, "widescreen", false);
            WidescreenCheck.IsChecked = widescreen;

            int rw = disp["render_width"] is not null ? GetInt(disp, "render_width", 0) : GetInt(disp, "window_width", 0);
            int rh = disp["render_height"] is not null ? GetInt(disp, "render_height", 0) : GetInt(disp, "window_height", 0);

            int matchedIdx = MatchResolutionPresetIndex(rw, rh, widescreen);
            RebuildResolutionOptions(widescreen, matchedIdx);
            if (matchedIdx == CustomResIndex)
            {
                CustomWidthBox.Text = rw > 0 ? rw.ToString() : "";
                CustomHeightBox.Text = rh > 0 ? rh.ToString() : "";
            }
            else
            {
                CustomWidthBox.Text = "";
                CustomHeightBox.Text = "";
            }

            VsyncCheck.IsChecked = GetBool(disp, "vsync", true);

            string fpsRaw = GetNodeAsString(disp["frame_rate"], "native").ToLowerInvariant();
            FpsCombo.SelectedItem = fpsRaw switch
            {
                "30" or "60" or "120" or "240" => fpsRaw,
                _ => "Native"
            };

            int msaa = GetInt(disp, "native_msaa", 1);
            MsaaCombo.SelectedItem = msaa switch
            {
                2 => "2x",
                4 => "4x",
                8 => "8x",
                _ => "Off (1x)"
            };

            string scaling = GetStr(disp, "scaling", "smooth").ToLowerInvariant();
            ScalingCombo.SelectedItem = scaling == "sharp" ? "Sharp (Nearest)" : "Smooth (Bilinear)";

            SharpenSlider.Value = Math.Clamp(GetDouble(disp, "sharpen", 0.0) * 100.0, 0.0, 100.0);

            VolumeSlider.Value = Math.Clamp(GetInt(audio, "volume", 100), 0, 100);
            MuteCheck.IsChecked = GetBool(audio, "mute", false);

            string inputApi = GetStr(ctrl, "input_api", "auto").ToLowerInvariant();
            InputApiCombo.SelectedItem = inputApi switch
            {
                "xinput" => "XInput (Xbox / Standard)",
                "dinput" => "DirectInput (Legacy / Generic)",
                _ => "Auto (XInput + DirectInput)"
            };
            RumbleCheck.IsChecked = GetBool(ctrl, "rumble", true);
            DeadzoneSlider.Value = Math.Clamp(GetDouble(ctrl, "deadzone", 0.15) * 100.0, 0.0, 40.0);
            SwapZAndLCheck.IsChecked = GetBool(ctrl, "swap_z_and_l", false);
            SwapLeftStickDpadCheck.IsChecked = GetBool(ctrl, "swap_left_stick_and_dpad", false);

            PopulateGameSpecificSettings(root);
        }
        catch
        {
        }
        finally
        {
            UpdateSliderLabels();
            Dispatcher.UIThread.Post(() =>
            {
                if (_loadUiGen == gen)
                {
                    _loadingUi = false;
                }
            }, DispatcherPriority.Background);
        }
    }

    private void RefreshPerGameScopeBars()
    {
        if (DisplayPerGameBarHost is null || ControlsPerGameBarHost is null || GameSettingsPerGameBarHost is null)
        {
            return;
        }

        bool isPc = string.Equals(_snapshot?.PlatformId, PlatformIds.Pc, StringComparison.OrdinalIgnoreCase);
        if (_snapshot is null || isPc)
        {
            DisplayPerGameBarHost.Content = null;
            DisplayPerGameBarHost.IsVisible = false;
            ControlsPerGameBarHost.Content = null;
            ControlsPerGameBarHost.IsVisible = false;
            GameSettingsPerGameBarHost.Content = null;
            GameSettingsPerGameBarHost.IsVisible = false;
            return;
        }

        DisplayPerGameBarHost.IsVisible = true;
        DisplayPerGameBarHost.Content = BuildPerGameScopeBar(includeResetDefaults: true);
        ControlsPerGameBarHost.IsVisible = true;
        ControlsPerGameBarHost.Content = BuildPerGameScopeBar(includeResetDefaults: true);
        GameSettingsPerGameBarHost.IsVisible = true;
        GameSettingsPerGameBarHost.Content = BuildPerGameScopeBar(includeResetDefaults: false);
    }

    private Border BuildPerGameScopeBar(bool includeResetDefaults)
    {
        string gameTitle = _snapshot?.Title ?? "Unknown";
        string? settingsPath = _report.SettingsJsonPath;
        bool hasPortDir = !string.IsNullOrEmpty(_report.PortDir) && Directory.Exists(_report.PortDir);
        bool hasFile = !string.IsNullOrEmpty(settingsPath) && File.Exists(settingsPath);

        var leftRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0)
        };
        leftRow.Children.Add(new Border
        {
            Background = ParseBrush("#064E3B"),
            BorderBrush = ParseBrush("#10B981"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "PER-GAME",
                FontSize = 9.5,
                FontWeight = FontWeight.ExtraBold,
                LetterSpacing = 0.5,
                Foreground = ParseBrush("#6EE7B7")
            }
        });
        leftRow.Children.Add(new TextBlock
        {
            Text = $"Exclusive to {gameTitle}",
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = ParseBrush("#F8FAFC"),
            VerticalAlignment = VerticalAlignment.Center
        });
        leftRow.Children.Add(new TextBlock
        {
            Text = hasPortDir ? "userdata/settings.json" : "Port folder not created yet",
            FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
            FontSize = 11,
            Foreground = ParseBrush(hasPortDir ? "#64748B" : "#F59E0B"),
            VerticalAlignment = VerticalAlignment.Center
        });
        if (!string.IsNullOrEmpty(settingsPath))
        {
            ToolTip.SetTip(leftRow, settingsPath);
        }

        var rightRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center
        };

        var openJsonBtn = new Button
        {
            Classes = { "secondaryPillBtn" },
            Content = "Open settings.json",
            MinHeight = 27,
            Padding = new Thickness(10, 3),
            FontSize = 11,
            IsEnabled = hasPortDir,
            Opacity = hasPortDir ? 1.0 : 0.45
        };
        openJsonBtn.Click += (_, _) =>
        {
            try
            {
                if (hasFile && !string.IsNullOrEmpty(settingsPath))
                {
                    Process.Start(new ProcessStartInfo { FileName = settingsPath, UseShellExecute = true });
                }
                else if (hasPortDir)
                {
                    Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = _report.PortDir, UseShellExecute = true });
                }
            }
            catch { }
        };
        rightRow.Children.Add(openJsonBtn);

        if (includeResetDefaults)
        {
            var resetBtn = new Button
            {
                Classes = { "secondaryPillBtn" },
                Content = "Reset Defaults",
                MinHeight = 27,
                Padding = new Thickness(10, 3),
                FontSize = 11,
                IsEnabled = hasPortDir,
                Opacity = hasPortDir ? 1.0 : 0.45
            };
            resetBtn.Click += (_, _) => ResetBaselineDefaultsForActiveGame();
            rightRow.Children.Add(resetBtn);
        }

        var saveBtn = new Button
        {
            Classes = { "primaryPillBtn" },
            Background = ParseBrush("#065F46"),
            BorderBrush = ParseBrush("#10B981"),
            Foreground = ParseBrush("#6EE7B7"),
            Content = "Save",
            MinHeight = 27,
            Padding = new Thickness(12, 3),
            FontSize = 11,
            IsEnabled = hasPortDir,
            Opacity = hasPortDir ? 1.0 : 0.45
        };
        saveBtn.Click += (_, _) =>
        {
            _autoSaveTimer.Stop();
            SaveSettingsToDisk(explicitSave: true);
        };
        rightRow.Children.Add(saveBtn);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(leftRow, 0);
        Grid.SetColumn(rightRow, 1);
        grid.Children.Add(leftRow);
        grid.Children.Add(rightRow);

        return new Border
        {
            Background = ParseBrush("#0D1017"),
            BorderBrush = ParseBrush("#1E293B"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 7),
            Child = grid
        };
    }

    private void PopulateGameSpecificSettings(JsonObject root)
    {
        _gameSpecificEditors.Clear();
        if (GameSettingsRowsPanel is null || GameSettingsTabItem is null) return;
        GameSettingsRowsPanel.Children.Clear();

        var groups = new List<(string GroupTitle, string? Section, List<(string Key, JsonValue Val)> Entries)>();

        var rootScalars = new List<(string Key, JsonValue Val)>();
        foreach (KeyValuePair<string, JsonNode?> kv in root)
        {
            if (kv.Value is JsonValue scalar && !BaselineSettingKeys.Contains(kv.Key))
            {
                rootScalars.Add((kv.Key, scalar));
            }
        }
        if (rootScalars.Count > 0)
        {
            groups.Add(("GENERAL", null, rootScalars));
        }

        foreach (KeyValuePair<string, JsonNode?> kv in root)
        {
            if (kv.Value is not JsonObject subObj) continue;
            string secName = kv.Key;
            var secScalars = new List<(string Key, JsonValue Val)>();
            foreach (KeyValuePair<string, JsonNode?> subKv in subObj)
            {
                if (subKv.Value is not JsonValue scalar) continue;
                string qualified = $"{secName}.{subKv.Key}";
                if (BaselineSettingKeys.Contains(qualified)) continue;
                secScalars.Add((subKv.Key, scalar));
            }
            if (secScalars.Count > 0)
            {
                string title = secName.ToLowerInvariant() switch
                {
                    "display" => "DISPLAY (GAME-SPECIFIC)",
                    "controls" => "CONTROLS (GAME-SPECIFIC)",
                    _ => secName.ToUpperInvariant()
                };
                groups.Add((title, secName, secScalars));
            }
        }

        int totalCount = groups.Sum(g => g.Entries.Count);
        GameSettingsTabItem.Header = "Advanced";

        if (totalCount == 0)
        {
            string gameTitle = _snapshot?.Title ?? "this game";
            GameSettingsRowsPanel.Children.Add(new Border
            {
                Background = ParseBrush("#0D1017"),
                BorderBrush = ParseBrush("#252834"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(14, 12),
                Child = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = $"No extra game-specific settings in {gameTitle}",
                            FontSize = 12.5,
                            FontWeight = FontWeight.Bold,
                            Foreground = ParseBrush("#F8FAFC")
                        },
                        new TextBlock
                        {
                            Text = "All baseline Display, Audio, and Controls options save exclusively to this game's own userdata/settings.json. Any extra game-specific keys added to settings.json will appear here automatically.",
                            FontSize = 11.5,
                            Foreground = ParseBrush("#94A3B8"),
                            TextWrapping = TextWrapping.Wrap
                        }
                    }
                }
            });
            return;
        }

        foreach ((string groupTitle, string? section, List<(string Key, JsonValue Val)> entries) in groups)
        {
            var cardStack = new StackPanel { Spacing = 8 };
            cardStack.Children.Add(new TextBlock
            {
                Text = groupTitle,
                FontSize = 10,
                FontWeight = FontWeight.Bold,
                Foreground = ParseBrush("#64748B"),
                LetterSpacing = 0.5
            });

            foreach ((string key, JsonValue val) in entries)
            {
                cardStack.Children.Add(BuildGameSpecificRow(section, key, val));
            }

            GameSettingsRowsPanel.Children.Add(new Border
            {
                Background = ParseBrush("#0D1017"),
                BorderBrush = ParseBrush("#252834"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 10),
                Child = cardStack
            });
        }
    }

    private Control BuildGameSpecificRow(string? section, string key, JsonValue val)
    {
        JsonValueKind kind = val.GetValueKind();
        string rawText = val.ToString();
        bool isInteger = kind == JsonValueKind.Number
            && val.TryGetValue(out long _)
            && !rawText.Contains('.', StringComparison.Ordinal);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("240,*"),
            VerticalAlignment = VerticalAlignment.Center
        };

        var labelStack = new StackPanel
        {
            Spacing = 1,
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        labelStack.Children.Add(new TextBlock
        {
            Text = FormatSettingLabel(key),
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = ParseBrush("#E2E8F0")
        });
        labelStack.Children.Add(new TextBlock
        {
            Text = string.IsNullOrEmpty(section) ? key : $"{section}.{key}",
            FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
            FontSize = 10,
            Foreground = ParseBrush("#64748B")
        });
        Grid.SetColumn(labelStack, 0);
        grid.Children.Add(labelStack);

        Func<JsonNode?> reader;
        if (kind is JsonValueKind.True or JsonValueKind.False)
        {
            bool initial = kind == JsonValueKind.True;
            var cb = new CheckBox
            {
                IsChecked = initial,
                Content = initial ? "Enabled" : "Disabled",
                Foreground = ParseBrush("#E2E8F0"),
                VerticalAlignment = VerticalAlignment.Center
            };
            cb.IsCheckedChanged += (_, _) =>
            {
                cb.Content = cb.IsChecked == true ? "Enabled" : "Disabled";
                if (!_loadingUi) SaveSettingsToDisk();
            };
            reader = () => JsonValue.Create(cb.IsChecked == true);
            Grid.SetColumn(cb, 1);
            grid.Children.Add(cb);
        }
        else if (kind == JsonValueKind.Number)
        {
            string formattedNum = isInteger && val.TryGetValue(out long lv)
                ? lv.ToString(CultureInfo.InvariantCulture)
                : (val.TryGetValue(out double dv) ? dv.ToString("0.####", CultureInfo.InvariantCulture) : rawText);
            var numBox = new TextBox
            {
                Text = formattedNum,
                Width = 150,
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = ParseBrush("#13151D"),
                Foreground = ParseBrush("#F8FAFC"),
                BorderBrush = ParseBrush("#272A35"),
                CornerRadius = new CornerRadius(5),
                FontSize = 12,
                Padding = new Thickness(8, 5),
                MinHeight = 29
            };
            string lastText = formattedNum;
            numBox.TextChanged += (_, _) =>
            {
                string cur = numBox.Text ?? "";
                if (string.Equals(cur, lastText, StringComparison.Ordinal)) return;
                lastText = cur;
                if (!_loadingUi) ScheduleAutoSave();
            };
            reader = () =>
            {
                string txt = (numBox.Text ?? "").Trim();
                if (isInteger && long.TryParse(txt, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsedInt))
                {
                    return JsonValue.Create(parsedInt);
                }
                if (double.TryParse(txt, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedDouble))
                {
                    return JsonValue.Create(parsedDouble);
                }
                return null;
            };
            Grid.SetColumn(numBox, 1);
            grid.Children.Add(numBox);
        }
        else
        {
            string strVal = val.TryGetValue(out string? s) && s is not null ? s : rawText.Trim('"');
            var tb = new TextBox
            {
                Text = strVal,
                Width = 260,
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = ParseBrush("#13151D"),
                Foreground = ParseBrush("#F8FAFC"),
                BorderBrush = ParseBrush("#272A35"),
                CornerRadius = new CornerRadius(5),
                FontSize = 12,
                Padding = new Thickness(8, 5),
                MinHeight = 29
            };
            string lastText = strVal;
            tb.TextChanged += (_, _) =>
            {
                string cur = tb.Text ?? "";
                if (string.Equals(cur, lastText, StringComparison.Ordinal)) return;
                lastText = cur;
                if (!_loadingUi) ScheduleAutoSave();
            };
            reader = () => JsonValue.Create(tb.Text ?? "");
            Grid.SetColumn(tb, 1);
            grid.Children.Add(tb);
        }

        _gameSpecificEditors.Add(new GameSpecificEditor(section, key, kind, isInteger, reader));
        return grid;
    }

    private static string FormatSettingLabel(string key)
    {
        string[] parts = (key ?? "")
            .Split('_', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return key ?? "";
        for (int i = 0; i < parts.Length; i++)
        {
            string p = parts[i];
            if (UpperAcronyms.Contains(p))
            {
                parts[i] = p.ToUpperInvariant();
            }
            else
            {
                parts[i] = char.ToUpperInvariant(p[0]) + (p.Length > 1 ? p[1..] : "");
            }
        }
        return string.Join(" ", parts);
    }

    private void ResetBaselineDefaultsForActiveGame()
    {
        if (_snapshot is null) return;
        bool isN64 = string.Equals(_snapshot.PlatformId, PlatformIds.N64, StringComparison.OrdinalIgnoreCase);

        int gen = ++_loadUiGen;
        _loadingUi = true;
        try
        {
            if (isN64)
            {
                GraphicsApiCombo.SelectedItem = "Vulkan (Recommended)";
            }
            DisplayModeCombo.SelectedItem = "Borderless Windowed";
            WidescreenCheck.IsChecked = true;
            RebuildResolutionOptions(widescreen: true, preserveIndex: 0);
            CustomWidthBox.Text = "";
            CustomHeightBox.Text = "";
            VsyncCheck.IsChecked = true;
            FpsCombo.SelectedItem = isN64 ? "60" : "Native";
            MsaaCombo.SelectedItem = "Off (1x)";
            ScalingCombo.SelectedItem = "Smooth (Bilinear)";
            SharpenSlider.Value = 0;
            VolumeSlider.Value = 100;
            MuteCheck.IsChecked = false;
            InputApiCombo.SelectedItem = "Auto (XInput + DirectInput)";
            RumbleCheck.IsChecked = true;
            DeadzoneSlider.Value = 15;
            SwapZAndLCheck.IsChecked = false;
            SwapLeftStickDpadCheck.IsChecked = false;
            UpdateSliderLabels();
        }
        finally
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_loadUiGen == gen)
                {
                    _loadingUi = false;
                }
            }, DispatcherPriority.Background);
        }

        if (isN64)
        {
            PopulatePadMappingTable();
        }
        SaveSettingsToDisk(explicitSave: true);
    }

    private static int MatchResolutionPresetIndex(int w, int h, bool widescreen)
    {
        if (w <= 0 && h <= 0) return 0;
        for (int i = 1; i < ResolutionTiers.Length; i++)
        {
            ResPreset p = ResolutionTiers[i];
            int pw = widescreen ? p.W16x9 : p.W4x3;
            int ph = widescreen ? p.H16x9 : p.H4x3;
            if (w == pw && h == ph) return i;
        }
        return CustomResIndex;
    }

    private void PopulateMemoryCardInfo()
    {
        McEntriesPanel.Children.Clear();
        string? mcDir = _report.MemcardDir;
        bool hasMc = !string.IsNullOrEmpty(mcDir) && Directory.Exists(mcDir);
        OpenMcFolderBtn.IsEnabled = hasMc;
        OpenMcFolderBtn.Opacity = hasMc ? 1.0 : 0.45;

        long totalBytes = 0;
        var rows = new List<string>();
        if (hasMc)
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(mcDir!).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                string name = Path.GetFileName(entry);
                if (name.StartsWith("_pcsx2_", StringComparison.OrdinalIgnoreCase)) continue;
                if (Directory.Exists(entry))
                {
                    long dirBytes = Directory.EnumerateFiles(entry, "*", SearchOption.AllDirectories).Sum(SafeLen);
                    int files = Directory.EnumerateFiles(entry, "*", SearchOption.AllDirectories).Count();
                    totalBytes += dirBytes;
                    rows.Add($"[DIR ]  {name,-26}  {files,2} files   {dirBytes / 1024.0:0.0} KB");
                }
                else
                {
                    long len = SafeLen(entry);
                    totalBytes += len;
                    rows.Add($"[FILE]  {name,-26}            {len / 1024.0:0.0} KB");
                }
            }
        }

        bool isPc = string.Equals(_snapshot?.PlatformId, PlatformIds.Pc, StringComparison.OrdinalIgnoreCase);
        bool isN64 = string.Equals(_snapshot?.PlatformId, PlatformIds.N64, StringComparison.OrdinalIgnoreCase);
        double maxKb = isN64 ? 128.0 : 8000.0;
        double usedKb = totalBytes / 1024.0;
        double usedPct = Math.Clamp(100.0 * usedKb / maxKb, 0.0, 100.0);
        if (isPc)
        {
            McSummaryTitle.Text = "PC Game Saves (Managed In-Game)";
            McSummaryDetail.Text = "Native PC titles manage save files in their own save or portable User Data folder.";
        }
        else
        {
            McSummaryTitle.Text = isN64
                ? "N64 EEPROM & Controller Pak (userdata/memcard)"
                : "8 MB Folder Memory Card (userdata/memcard)";
            McSummaryDetail.Text = hasMc
                ? (isN64
                    ? $"{usedPct:0.0}% allocated ({usedKb:0.0} KB / EEPROM + Controller Pak)"
                    : $"{usedPct:0.0}% allocated ({usedKb:0.0} KB / 8,000 KB PS2 card)")
                : "Memcard folder not initialized yet (launches create userdata/memcard automatically)";
        }

        McBarHost.Children.Clear();
        McBarHost.Children.Add(BuildProgressBar(usedPct, ParseBrush("#10B981"), 6));

        QuickSaveStatusText.Text = ResolveQuickSaveStatus(_report.PortDir);

        if (rows.Count == 0)
        {
            McEntriesPanel.Children.Add(new TextBlock { Text = "No save data present on virtual card yet.", FontSize = 11.5, Foreground = ParseBrush("#64748B") });
        }
        else
        {
            var mono = new FontFamily("Cascadia Mono, Consolas, monospace");
            foreach (string line in rows)
            {
                McEntriesPanel.Children.Add(new TextBlock { Text = line, FontFamily = mono, FontSize = 11.5, Foreground = ParseBrush("#E2E8F0") });
            }
        }
    }

    private static string ResolveQuickSaveStatus(string? portDir)
    {
        if (string.IsNullOrEmpty(portDir)) return "Slot 1: Empty";
        DateTime? newest = null;
        foreach (string sub in new[] { "quicksaves", "savestates", "states" })
        {
            string dir = Path.Combine(portDir, "userdata", sub);
            if (!Directory.Exists(dir)) continue;
            try
            {
                foreach (string f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    DateTime wt = File.GetLastWriteTime(f);
                    if (newest is null || wt > newest.Value) newest = wt;
                }
            }
            catch { }
        }
        return newest.HasValue ? $"Slot 1: Saved ({newest.Value:yyyy-MM-dd HH:mm})" : "Slot 1: Empty";
    }

    private string? ResolveActivePortLogPath()
        => !string.IsNullOrWhiteSpace(_report.PortLogPath)
            ? _report.PortLogPath
            : PortLogService.ResolveLogPath(_report.PortDir ?? _snapshot?.PcPortDir);

    private void OnPortLogFileUpdated(string updatedPath)
    {
        Dispatcher.UIThread.Post(() =>
        {
            string? activePath = ResolveActivePortLogPath();
            if (string.IsNullOrWhiteSpace(activePath)) return;
            try
            {
                if (string.Equals(Path.GetFullPath(activePath), Path.GetFullPath(updatedPath), StringComparison.OrdinalIgnoreCase))
                {
                    PopulatePortLog();
                }
            }
            catch { }
        }, DispatcherPriority.Background);
    }

    private void OnMainTabSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(MainTabs?.SelectedItem, LogTabItem))
        {
            PopulatePortLog();
        }
    }

    private void PopulatePortLog()
    {
        if (PortLogViewerBox is null || PortLogMetaText is null || PortLogEmptyText is null)
        {
            return;
        }

        string? logPath = ResolveActivePortLogPath();
        if (string.IsNullOrWhiteSpace(logPath))
        {
            PortLogMetaText.Text = "0 B · Port folder not created yet";
            PortLogViewerBox.Text = "";
            PortLogEmptyText.IsVisible = true;
            if (OpenPortLogBtn is not null) OpenPortLogBtn.IsEnabled = false;
            if (ResetPortLogBtn is not null) ResetPortLogBtn.IsEnabled = false;
            return;
        }

        PortLogSnapshot snap = PortLogService.ReadLog(logPath);
        if (!snap.Exists || snap.SizeBytes == 0)
        {
            PortLogMetaText.Text = snap.Exists
                ? $"0 B · Cleared ({snap.LastModifiedLocal})"
                : "0 B · Empty (no sessions recorded yet)";
            PortLogViewerBox.Text = "";
            PortLogEmptyText.IsVisible = true;
            if (OpenPortLogBtn is not null) OpenPortLogBtn.IsEnabled = snap.Exists;
            if (ResetPortLogBtn is not null) ResetPortLogBtn.IsEnabled = false;
            return;
        }

        string truncNote = snap.Truncated ? " · Showing latest 256 KB" : "";
        PortLogMetaText.Text = $"{snap.SizeLabel} · {snap.LineCount:N0} line(s) · Updated {snap.LastModifiedLocal}{truncNote}";
        PortLogViewerBox.Text = snap.Content;
        PortLogEmptyText.IsVisible = string.IsNullOrWhiteSpace(snap.Content);
        if (OpenPortLogBtn is not null) OpenPortLogBtn.IsEnabled = true;
        if (ResetPortLogBtn is not null) ResetPortLogBtn.IsEnabled = true;
    }

    private void OnRefreshPortLogClicked(object? sender, RoutedEventArgs e)
        => PopulatePortLog();

    private void OnOpenPortLogFileClicked(object? sender, RoutedEventArgs e)
    {
        string? logPath = ResolveActivePortLogPath();
        if (string.IsNullOrWhiteSpace(logPath) || !File.Exists(logPath))
        {
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo { FileName = logPath, UseShellExecute = true });
        }
        catch { }
    }

    private void OnResetPortLogClicked(object? sender, RoutedEventArgs e)
    {
        string? logPath = ResolveActivePortLogPath();
        if (string.IsNullOrWhiteSpace(logPath))
        {
            return;
        }
        PortLogService.ResetLog(logPath);
        PopulatePortLog();
        if (AutoSaveStatusText is not null)
        {
            AutoSaveStatusText.Text = "Log cleared";
            _savedBadgeClearTimer.Stop();
            _savedBadgeClearTimer.Start();
        }
    }

    private void OnSliderLabelUpdate(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_loadingUi)
        {
            UpdateSliderLabels();
            ScheduleAutoSave();
        }
    }

    private void UpdateSliderLabels()
    {
        if (SharpenValueText is null || VolumeValueText is null || DeadzoneValueText is null) return;
        SharpenValueText.Text = $"{SharpenSlider.Value / 100.0:0.00}";
        VolumeValueText.Text = $"{VolumeSlider.Value:0}%";
        DeadzoneValueText.Text = $"{DeadzoneSlider.Value:0}%";
    }

    private void SaveSettingsToDisk(bool explicitSave = false)
    {
        string? path = _report.SettingsJsonPath;
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(_report.PortDir) || !Directory.Exists(_report.PortDir))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            JsonObject root = File.Exists(path)
                ? (JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject())
                : new JsonObject { ["version"] = 8 };

            JsonObject disp = root["display"] as JsonObject ?? new JsonObject();
            JsonObject audio = root["audio"] as JsonObject ?? new JsonObject();
            JsonObject ctrl = root["controls"] as JsonObject ?? new JsonObject();
            JsonObject qs = root["quicksave"] as JsonObject ?? new JsonObject();
            root["display"] = disp;
            root["audio"] = audio;
            root["controls"] = ctrl;
            root["quicksave"] = qs;

            string modeVal = (DisplayModeCombo.SelectedItem?.ToString()) switch
            {
                "Borderless Windowed" => "borderless",
                "Fullscreen" => "fullscreen",
                _ => "windowed"
            };
            disp["display_mode"] = modeVal;
            disp["fullscreen"] = modeVal != "windowed";

            bool wide = WidescreenCheck.IsChecked == true;
            disp["widescreen"] = wide;

            int resIdx = RenderResCombo.SelectedIndex;
            int rw = 0;
            int rh = 0;
            if (resIdx > 0 && resIdx < ResolutionTiers.Length)
            {
                ResPreset p = ResolutionTiers[resIdx];
                rw = wide ? p.W16x9 : p.W4x3;
                rh = wide ? p.H16x9 : p.H4x3;
            }
            else if (resIdx == CustomResIndex)
            {
                if (int.TryParse(CustomWidthBox.Text?.Trim(), out int cw) && cw > 0) rw = cw;
                if (int.TryParse(CustomHeightBox.Text?.Trim(), out int ch) && ch > 0) rh = ch;
            }
            disp["render_width"] = rw;
            disp["render_height"] = rh;
            if (modeVal == "borderless")
            {
                disp["window_width"] = 0;
                disp["window_height"] = 0;
            }
            else
            {
                disp["window_width"] = rw;
                disp["window_height"] = rh;
            }
            if (string.Equals(_snapshot?.PlatformId, PlatformIds.N64, StringComparison.OrdinalIgnoreCase))
            {
                disp["api"] = (GraphicsApiCombo.SelectedItem?.ToString()) switch
                {
                    "Auto (Best Available)" => "auto",
                    "Direct3D 12" => "d3d12",
                    _ => "vulkan"
                };
                disp["internal_scale"] = rh > 0 ? Math.Clamp((rh + 120) / 240, 1, 4) : 4;
            }
            else
            {
                disp["native_scale"] = rh > 0 ? Math.Clamp((rh + 224) / 448, 1, 4) : 1;
            }
            disp["vsync"] = VsyncCheck.IsChecked == true;

            string fpsSel = FpsCombo.SelectedItem?.ToString() ?? "Native";
            disp["frame_rate"] = int.TryParse(fpsSel, out int fpsInt) ? fpsInt : "native";

            int msaaInt = (MsaaCombo.SelectedItem?.ToString()) switch
            {
                "2x" => 2,
                "4x" => 4,
                "8x" => 8,
                _ => 1
            };
            disp["native_msaa"] = msaaInt;

            disp["scaling"] = (ScalingCombo.SelectedItem?.ToString()) == "Sharp (Nearest)" ? "sharp" : "smooth";
            disp["sharpen"] = Math.Round(SharpenSlider.Value / 100.0, 2);

            audio["volume"] = (int)Math.Round(VolumeSlider.Value);
            audio["mute"] = MuteCheck.IsChecked == true;

            ctrl["input_api"] = (InputApiCombo.SelectedItem?.ToString()) switch
            {
                "XInput (Xbox / Standard)" => "xinput",
                "DirectInput (Legacy / Generic)" => "dinput",
                _ => "auto"
            };
            ctrl["rumble"] = RumbleCheck.IsChecked == true;
            ctrl["deadzone"] = Math.Round(DeadzoneSlider.Value / 100.0, 2);
            if (string.Equals(_snapshot?.PlatformId, PlatformIds.N64, StringComparison.OrdinalIgnoreCase))
            {
                if (ctrl["profile"] is null) ctrl["profile"] = "default";
                ctrl["swap_z_and_l"] = SwapZAndLCheck.IsChecked == true;
                ctrl["swap_left_stick_and_dpad"] = SwapLeftStickDpadCheck.IsChecked == true;
            }

            if (qs["save_key"] is null) qs["save_key"] = "F5";
            if (qs["load_key"] is null) qs["load_key"] = "F9";
            if (qs["slots"] is null) qs["slots"] = 1;

            foreach (GameSpecificEditor editor in _gameSpecificEditors)
            {
                JsonNode? nextNode = editor.ReadNode();
                if (nextNode is null) continue;
                if (string.IsNullOrEmpty(editor.Section))
                {
                    root[editor.Key] = nextNode;
                }
                else
                {
                    JsonObject targetSec = root[editor.Section] as JsonObject ?? new JsonObject();
                    root[editor.Section] = targetSec;
                    targetSec[editor.Key] = nextNode;
                }
            }

            var opts = new JsonSerializerOptions { WriteIndented = true };
            string nextJson = root.ToJsonString(opts) + "\n";
            string? prevJson = null;
            try
            {
                if (File.Exists(path))
                {
                    prevJson = File.ReadAllText(path);
                }
            }
            catch
            {
            }
            if (!explicitSave && string.Equals(prevJson, nextJson, StringComparison.Ordinal))
            {
                return;
            }
            File.WriteAllText(path, nextJson);

            AutoSaveStatusText.Text = explicitSave && _snapshot is not null
                ? $"Saved to {_snapshot.Title} ✓"
                : "Saved";
            _savedBadgeClearTimer.Stop();
            _savedBadgeClearTimer.Start();
            SettingsSaved?.Invoke();
        }
        catch
        {
        }
    }

    private void PopulatePcLaunchConfigUi()
    {
        if (PcLaunchExeCombo is null || PcLaunchArgsBox is null) return;
        bool prevLoading = _loadingUi;
        int gen = _loadUiGen;
        _loadingUi = true;
        try
        {
            string? installDir = _snapshot?.PcInstallDir;
            string? semanticDir = _snapshot?.SemanticDir ?? _snapshot?.GameDir;
            PcIntakeManifest? intake = !string.IsNullOrWhiteSpace(semanticDir)
                ? PcGameDeployService.TryReadIntakeManifest(semanticDir)
                : null;

            var candidates = new List<string>();
            void AddCandidate(string? relOrPath)
            {
                if (string.IsNullOrWhiteSpace(relOrPath)) return;
                string rel = relOrPath.Trim();
                if (!string.IsNullOrWhiteSpace(installDir) && Path.IsPathRooted(rel))
                {
                    try
                    {
                        string relative = Path.GetRelativePath(installDir, rel);
                        if (!relative.StartsWith("..", StringComparison.Ordinal))
                        {
                            rel = relative;
                        }
                    }
                    catch { }
                }
                rel = rel.Replace('\\', '/');
                if (!candidates.Contains(rel, StringComparer.OrdinalIgnoreCase))
                {
                    candidates.Add(rel);
                }
            }

            if (!string.IsNullOrWhiteSpace(installDir) && Directory.Exists(installDir))
            {
                try
                {
                    PcGameScanResult scan = PcGameDeployService.ScanPcGameFolder(installDir);
                    foreach (PcBinaryCandidate c in scan.CandidateExes)
                    {
                        AddCandidate(c.RelativePath);
                    }
                }
                catch { }
            }

            string? resolvedFull = ResolveLaunchableExePath(_snapshot, _report);
            AddCandidate(intake?.LaunchExeRelative);
            AddCandidate(resolvedFull);
            AddCandidate(intake?.MainExeRelative);

            PcLaunchExeCombo.ItemsSource = candidates;
            string? activeTarget = !string.IsNullOrWhiteSpace(intake?.LaunchExeRelative)
                ? intake.LaunchExeRelative.Replace('\\', '/')
                : (!string.IsNullOrWhiteSpace(resolvedFull) && !string.IsNullOrWhiteSpace(installDir)
                    ? Path.GetRelativePath(installDir, resolvedFull).Replace('\\', '/')
                    : intake?.MainExeRelative?.Replace('\\', '/'));

            int selIdx = -1;
            if (!string.IsNullOrWhiteSpace(activeTarget))
            {
                selIdx = candidates.FindIndex(c => string.Equals(c, activeTarget, StringComparison.OrdinalIgnoreCase));
            }
            if (selIdx < 0 && candidates.Count > 0) selIdx = 0;
            PcLaunchExeCombo.SelectedIndex = selIdx;
            PcLaunchArgsBox.Text = intake?.LaunchArgs ?? _report.LaunchArgs ?? "";
        }
        finally
        {
            if (!prevLoading)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (_loadUiGen == gen)
                    {
                        _loadingUi = false;
                    }
                }, DispatcherPriority.Background);
            }
        }
    }

    private void UpdatePcLaunchStatusTexts()
    {
        string? exePath = ResolveLaunchableExePath(_snapshot, _report);
        bool hasExe = exePath is not null;

        if (PcControlsExePathText is not null)
        {
            PcControlsExePathText.Text = hasExe
                ? $"Executable: {exePath}"
                : "Executable: (not found — link or reconnect this PC game)";
        }
        if (PcControlsLaunchBtn is not null)
        {
            PcControlsLaunchBtn.IsEnabled = hasExe;
            PcControlsLaunchBtn.Opacity = hasExe ? 1.0 : 0.45;
        }
        if (LaunchPortBtn is not null)
        {
            LaunchPortBtn.IsEnabled = hasExe;
            LaunchPortBtn.Opacity = hasExe ? 1.0 : 0.45;
        }
        if (PcLaunchVanillaBtn is not null)
        {
            PcLaunchVanillaBtn.IsEnabled = hasExe;
            PcLaunchVanillaBtn.Opacity = hasExe ? 1.0 : 0.45;
        }
        if (WiringSummaryValue is not null)
        {
            WiringSummaryValue.Text = hasExe
                ? $"In-Game Controls · {Path.GetFileName(exePath)} ready"
                : "In-Game Controls · Executable not found";
            WiringSummaryValue.Foreground = ParseBrush(hasExe ? "#4ADE80" : "#F59E0B");
        }
        if (WiringBarHost is not null)
        {
            WiringBarHost.Children.Clear();
            WiringBarHost.Children.Add(BuildProgressBar(hasExe ? 100.0 : 0.0, ParseBrush(hasExe ? "#22C55E" : "#F59E0B"), 7));
        }
    }

    private void SavePcLaunchConfig(bool notify)
    {
        if (_snapshot is null || !string.Equals(_snapshot.PlatformId, PlatformIds.Pc, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string? selectedRel = PcLaunchExeCombo?.SelectedItem?.ToString()?.Trim();
        string? args = string.IsNullOrWhiteSpace(PcLaunchArgsBox?.Text) ? null : PcLaunchArgsBox.Text.Trim();

        _report.LaunchArgs = args;
        if (_snapshot.PortReport is not null && !ReferenceEquals(_snapshot.PortReport, _report))
        {
            _snapshot.PortReport.LaunchArgs = args;
        }

        if (!string.IsNullOrWhiteSpace(selectedRel))
        {
            string normalized = selectedRel.Replace('/', Path.DirectorySeparatorChar);
            string fullExe = Path.IsPathRooted(normalized)
                ? Path.GetFullPath(normalized)
                : (!string.IsNullOrWhiteSpace(_snapshot.PcInstallDir)
                    ? Path.GetFullPath(Path.Combine(_snapshot.PcInstallDir, normalized))
                    : "");
            if (!string.IsNullOrWhiteSpace(fullExe) && File.Exists(fullExe))
            {
                _report.ExePath = fullExe;
                if (_snapshot.PortReport is not null && !ReferenceEquals(_snapshot.PortReport, _report))
                {
                    _snapshot.PortReport.ExePath = fullExe;
                }
            }
        }

        string? semanticDir = _snapshot.SemanticDir ?? _snapshot.GameDir;
        if (!string.IsNullOrWhiteSpace(semanticDir))
        {
            PcGameDeployService.SaveLaunchConfig(semanticDir, selectedRel, args);
        }

        UpdatePcLaunchStatusTexts();
        AutoSaveStatusText.Text = "Saved";
        _savedBadgeClearTimer.Stop();
        _savedBadgeClearTimer.Start();

        if (notify)
        {
            SettingsSaved?.Invoke();
        }
    }

    private void OnPcLaunchConfigChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_loadingUi)
        {
            _pcLaunchSaveTimer.Stop();
            SavePcLaunchConfig(notify: true);
        }
    }

    private void OnPcLaunchArgsTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (!_loadingUi)
        {
            _pcLaunchSaveTimer.Stop();
            _pcLaunchSaveTimer.Start();
        }
    }

    private static string? ResolveLaunchArgs(GameCanvasSnapshot? snap, PortBoilerplateReport? report)
        => !string.IsNullOrWhiteSpace(report?.LaunchArgs)
            ? report.LaunchArgs
            : (!string.IsNullOrWhiteSpace(snap?.PortReport?.LaunchArgs) ? snap.PortReport.LaunchArgs : null);

    public static string? ResolveLaunchableExePath(GameCanvasSnapshot? snap, PortBoilerplateReport? report = null)
    {
        if (!string.IsNullOrWhiteSpace(report?.ExePath) && File.Exists(report.ExePath))
        {
            return report.ExePath;
        }
        if (!string.IsNullOrWhiteSpace(snap?.PortReport?.ExePath) && File.Exists(snap.PortReport.ExePath))
        {
            return snap.PortReport.ExePath;
        }
        if (snap is not null
            && string.Equals(snap.PlatformId, PlatformIds.Pc, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(snap.RomFilePath)
            && snap.RomFilePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            && File.Exists(snap.RomFilePath))
        {
            return snap.RomFilePath;
        }
        if (snap is not null
            && string.Equals(snap.PlatformId, PlatformIds.Pc, StringComparison.OrdinalIgnoreCase))
        {
            string? semanticDir = snap.SemanticDir ?? snap.GameDir;
            if (!string.IsNullOrWhiteSpace(semanticDir))
            {
                string? intakeExe = PcGameDeployService.ResolveLaunchExecutable(
                    PcGameDeployService.TryReadIntakeManifest(semanticDir));
                if (intakeExe is not null)
                {
                    return intakeExe;
                }
            }

            string? vanillaDir = PcGameDeployService.ResolveEffectiveVanillaDir(snap.PcInstallDir);
            if (!string.IsNullOrWhiteSpace(vanillaDir)
                && Directory.Exists(vanillaDir)
                && !string.IsNullOrWhiteSpace(snap.RomFilePath)
                && snap.RomFilePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                string cand = Path.Combine(vanillaDir, Path.GetFileName(snap.RomFilePath));
                if (File.Exists(cand))
                {
                    return cand;
                }
            }
        }
        return null;
    }

    public static bool TryLaunchGameExecutable(GameCanvasSnapshot? snap, PortBoilerplateReport? report = null)
    {
        string? exePath = ResolveLaunchableExePath(snap, report);
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return false;
        }

        string? launchArgs = ResolveLaunchArgs(snap, report);
        string workDir = Path.GetDirectoryName(exePath) ?? snap?.PcInstallDir ?? "";
        bool isPc = string.Equals(snap?.PlatformId, PlatformIds.Pc, StringComparison.OrdinalIgnoreCase);
        string? logPath = isPc
            ? null
            : (report?.PortLogPath ?? PortLogService.ResolveLogPath(report?.PortDir ?? snap?.PcPortDir));
        string title = !string.IsNullOrWhiteSpace(snap?.Title)
            ? snap.Title
            : Path.GetFileNameWithoutExtension(exePath);

        return PortLogService.LaunchWithLogging(exePath, launchArgs ?? "", workDir, title, logPath);
    }

    public void ShowActionFeedback(string message)
    {
        if (AutoSaveStatusText is null) return;
        AutoSaveStatusText.Text = message;
        _savedBadgeClearTimer.Stop();
        _savedBadgeClearTimer.Start();
    }

    private void OnModdedPillClicked(object? sender, RoutedEventArgs e)
    {
        if (_snapshot is not null)
        {
            OpenModdedRequested?.Invoke(_snapshot);
        }
    }

    private void OnPushToHandheldClicked(object? sender, RoutedEventArgs e)
    {
        if (_snapshot is not null)
        {
            PushToHandheldRequested?.Invoke(_snapshot);
        }
    }

    private void OnLaunchPortClicked(object? sender, RoutedEventArgs e)
    {
        bool isPc = string.Equals(_snapshot?.PlatformId, PlatformIds.Pc, StringComparison.OrdinalIgnoreCase);
        if (!isPc && !_isPortReadyToLaunch && _snapshot is not null)
        {
            GeneratePromptRequested?.Invoke(_snapshot);
            return;
        }

        _autoSaveTimer.Stop();
        _pcLaunchSaveTimer.Stop();
        if (!isPc && !string.IsNullOrEmpty(_report.PortDir) && Directory.Exists(_report.PortDir))
        {
            SaveSettingsToDisk();
        }
        if (ResolveLaunchableExePath(_snapshot, _report) is null) return;
        TryLaunchGameExecutable(_snapshot, _report);
    }

    private void UpdatePcDeployPanel()
    {
        if (PcDeployPanel is not null)
        {
            PcDeployPanel.IsVisible = false;
        }
        if (BannersPanel is not null)
        {
            BannersPanel.IsVisible = (PcDeployPanel?.IsVisible == true) || (HybridPrepBanner?.IsVisible == true);
        }
    }

    private void ShowPcDeployStatus(string message, bool isError)
    {
        if (PcDeployActionStatusText is null) return;
        PcDeployActionStatusText.Text = message;
        PcDeployActionStatusText.Foreground = ParseBrush(isError ? "#FCA5A5" : "#6EE7B7");
        PcDeployActionStatusText.IsVisible = true;
    }

    private void OnPcDeployClicked(object? sender, RoutedEventArgs e)
    {
        if (_snapshot is null) return;
        string? installDir = _snapshot.PcInstallDir;
        string? portDir = _report.PortDir ?? _snapshot.PcPortDir;
        if (string.IsNullOrWhiteSpace(installDir) || string.IsNullOrWhiteSpace(portDir))
        {
            ShowPcDeployStatus("Missing linked PC install directory or pc port/ directory.", isError: true);
            return;
        }

        PcDeployResult res = PcGameDeployService.DeployToGameFolder(_snapshot.Title, installDir, portDir);
        ShowPcDeployStatus(res.Message, !res.Success);
        UpdatePcDeployPanel();
        SettingsSaved?.Invoke();
    }

    private void OnPcRestoreVanillaClicked(object? sender, RoutedEventArgs e)
    {
        if (_snapshot is null || string.IsNullOrWhiteSpace(_snapshot.PcInstallDir))
        {
            ShowPcDeployStatus("Missing linked PC install directory.", isError: true);
            return;
        }

        PcDeployResult res = PcGameDeployService.RestoreVanilla(_snapshot.PcInstallDir);
        ShowPcDeployStatus(res.Message, !res.Success);
        UpdatePcDeployPanel();
        SettingsSaved?.Invoke();
    }

    private void OnPcExportReleaseClicked(object? sender, RoutedEventArgs e)
    {
        if (_snapshot is null) return;
        string? portDir = _report.PortDir ?? _snapshot.PcPortDir;
        if (string.IsNullOrWhiteSpace(portDir))
        {
            ShowPcDeployStatus("Missing pc port/ directory.", isError: true);
            return;
        }

        PcDeployResult res = PcGameDeployService.ExportCleanReleaseZip(_snapshot.Title, portDir);
        ShowPcDeployStatus(res.Message, !res.Success);
        if (res.Success && !string.IsNullOrWhiteSpace(res.OutputPath) && File.Exists(res.OutputPath))
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{res.OutputPath}\"",
                    UseShellExecute = true
                });
            }
            catch { }
        }
    }

    private void OnPcLaunchVanillaClicked(object? sender, RoutedEventArgs e)
        => OnLaunchPortClicked(sender, e);

    private void OnOpenMemcardClicked(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_report.MemcardDir) || !Directory.Exists(_report.MemcardDir)) return;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = _report.MemcardDir,
                UseShellExecute = true
            });
        }
        catch { }
    }

    private static Border BuildProgressBar(double pct, IBrush fill, double height)
    {
        double clamped = Math.Clamp(pct, 0.0, 100.0);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions($"{clamped:0.##}*,{Math.Max(0, 100.0 - clamped):0.##}*") };
        if (clamped > 0.0)
        {
            var bar = new Border { Background = fill, CornerRadius = new CornerRadius(height / 2.0) };
            Grid.SetColumn(bar, 0);
            grid.Children.Add(bar);
        }
        return new Border
        {
            Background = ParseBrush("#252834"),
            CornerRadius = new CornerRadius(height / 2.0),
            Height = height,
            ClipToBounds = true,
            Child = grid
        };
    }

    private static int GetInt(JsonObject obj, string key, int fallback)
    {
        if (obj[key] is JsonValue val && val.TryGetValue(out int n)) return n;
        if (obj[key] is JsonValue dv && dv.TryGetValue(out double d)) return (int)Math.Round(d);
        return fallback;
    }

    private static double GetDouble(JsonObject obj, string key, double fallback)
    {
        if (obj[key] is JsonValue val && val.TryGetValue(out double d)) return d;
        return fallback;
    }

    private static bool GetBool(JsonObject obj, string key, bool fallback)
        => obj[key] is JsonValue val && val.TryGetValue(out bool b) ? b : fallback;

    private static string GetStr(JsonObject obj, string key, string fallback)
        => obj[key] is JsonValue val && val.TryGetValue(out string? s) && s is not null ? s : fallback;

    private static string GetNodeAsString(JsonNode? node, string fallback)
    {
        if (node is null) return fallback;
        string s = node.ToString();
        return string.IsNullOrEmpty(s) ? fallback : s.Trim('"');
    }

    private static long SafeLen(string path)
    {
        try { return new FileInfo(path).Length; } catch { return 0; }
    }

    private void LoadPortVersionUi()
    {
        string? portDir = !string.IsNullOrWhiteSpace(_snapshot?.PcPortDir)
            ? _snapshot.PcPortDir
            : _report.PortDir;
        bool hasPort = !string.IsNullOrWhiteSpace(portDir) && Directory.Exists(portDir);

        if (PortVersionBadgeBorder is not null)
        {
            PortVersionBadgeBorder.IsVisible = hasPort;
        }
        if (!hasPort)
        {
            if (PortVersionBox is not null) PortVersionBox.Text = PortVersionService.DefaultVersion;
            if (PortVersionNotesBox is not null) PortVersionNotesBox.Text = "";
            if (PortVersionStatusText is not null) PortVersionStatusText.Text = "";
            return;
        }

        PortVersionInfo info = PortVersionService.LoadOrDefault(portDir);
        if (PortVersionBadgeText is not null)
        {
            PortVersionBadgeText.Text = PortVersionService.FormatDisplay(info.Version);
        }
        if (PortVersionBox is not null) PortVersionBox.Text = info.Version;
        if (PortVersionNotesBox is not null) PortVersionNotesBox.Text = info.Notes;
        if (PortVersionStatusText is not null)
        {
            PortVersionStatusText.Text = !string.IsNullOrWhiteSpace(info.UpdatedUtc)
                ? $"Saved in port_version.json ({info.UpdatedUtc})"
                : $"Default label ({PortVersionService.FormatDisplay(info.Version)})";
        }
    }

    private void OnBumpPatchClicked(object? sender, RoutedEventArgs e) => BumpAndSavePortVersion("patch");
    private void OnBumpMinorClicked(object? sender, RoutedEventArgs e) => BumpAndSavePortVersion("minor");
    private void OnBumpMajorClicked(object? sender, RoutedEventArgs e) => BumpAndSavePortVersion("major");

    private void BumpAndSavePortVersion(string part)
    {
        if (PortVersionBox is null) return;
        PortVersionBox.Text = PortVersionService.Bump(PortVersionBox.Text, part);
        SavePortVersionFromUi();
    }

    private void OnSavePortVersionClicked(object? sender, RoutedEventArgs e) => SavePortVersionFromUi();

    private void SavePortVersionFromUi()
    {
        string? portDir = !string.IsNullOrWhiteSpace(_snapshot?.PcPortDir)
            ? _snapshot.PcPortDir
            : _report.PortDir;
        if (string.IsNullOrWhiteSpace(portDir) || !Directory.Exists(portDir))
        {
            if (PortVersionStatusText is not null) PortVersionStatusText.Text = "No PC port folder found.";
            return;
        }

        var info = new PortVersionInfo
        {
            Version = PortVersionService.Normalize(PortVersionBox?.Text),
            Notes = (PortVersionNotesBox?.Text ?? "").Trim()
        };
        PortVersionService.Save(portDir, info);

        if (PortVersionBox is not null) PortVersionBox.Text = info.Version;
        if (PortVersionBadgeText is not null) PortVersionBadgeText.Text = PortVersionService.FormatDisplay(info.Version);
        if (PortVersionBadgeBorder is not null) PortVersionBadgeBorder.IsVisible = true;
        if (PortVersionStatusText is not null) PortVersionStatusText.Text = $"Saved {PortVersionService.FormatDisplay(info.Version)} to port_version.json.";
        SettingsSaved?.Invoke();
    }

    private static SolidColorBrush ParseBrush(string hex) => new(Color.Parse(hex));
}
