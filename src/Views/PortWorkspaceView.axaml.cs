using System.Diagnostics;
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

    private GameCanvasSnapshot? _snapshot;
    private PortBoilerplateReport _report = new();
    private bool _loadingUi = true;
    private readonly DispatcherTimer _autoSaveTimer;
    private readonly DispatcherTimer _savedBadgeClearTimer;

    public event Action? SettingsSaved;

    public PortWorkspaceView()
    {
        InitializeComponent();

        _autoSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _autoSaveTimer.Tick += (_, _) =>
        {
            _autoSaveTimer.Stop();
            SaveSettingsToDisk();
        };

        _savedBadgeClearTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1600) };
        _savedBadgeClearTimer.Tick += (_, _) =>
        {
            _savedBadgeClearTimer.Stop();
            AutoSaveStatusText.Text = "";
        };

        PopulateStaticComboOptions();
        PopulatePadMappingTable();
    }

    public void SelectTab(int index)
    {
        if (MainTabs.ItemCount <= 0) return;
        MainTabs.SelectedIndex = Math.Clamp(index, 0, MainTabs.ItemCount - 1);
    }

    public void Bind(GameCanvasSnapshot? snapshot)
    {
        _autoSaveTimer.Stop();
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
            PortPctBadgeText.Text = "0.0% PORT";
            WiringSummaryValue.Text = "Select a game from the top selector";
            WiringRowsPanel.Children.Clear();
            CategoryPctWrap.Children.Clear();
            LaunchPortBtn.IsEnabled = false;
            HybridPrepBanner.IsVisible = false;
            if (PcDeployPanel is not null) PcDeployPanel.IsVisible = false;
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

        BindReportHeaderAndWiring();
        UpdatePcDeployPanel();
        LoadSettingsJsonIntoUi();
        PopulatePadMappingTable();
        PopulateMemoryCardInfo();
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
        bool isN64 = string.Equals(_snapshot?.PlatformId, PlatformIds.N64, StringComparison.OrdinalIgnoreCase);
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
        if (HeaderBadgeText is not null && HeaderBadgeBorder is not null)
        {
            HeaderBadgeText.Text = isPc ? "PC MOD / PORT" : "PC PORT";
            HeaderBadgeBorder.Background = ParseBrush(isPc ? "#16A34A" : "#1D4ED8");
        }

        HeaderTitleText.Text = _snapshot!.Title;

        double pct = _report.PortPercent;
        IBrush pctBrush = pct >= 90 ? ParseBrush("#10B981") : pct >= 50 ? ParseBrush("#38BDF8") : ParseBrush("#F59E0B");
        PortPctBadgeBorder.BorderBrush = pctBrush;
        PortPctBadgeText.Foreground = pctBrush;
        PortPctBadgeText.Text = $"{pct:0.0}% PORT";

        WiringSummaryValue.Text = $"{pct:0.0}% ({_report.WiredCount} of {_report.TotalCount} hooks wired)";
        WiringSummaryValue.Foreground = pctBrush;
        WiringBarHost.Children.Clear();
        WiringBarHost.Children.Add(BuildProgressBar(pct, pctBrush, 7));

        bool hasExe = !string.IsNullOrEmpty(_report.ExePath) && File.Exists(_report.ExePath);
        LaunchPortBtn.IsEnabled = hasExe;
        LaunchPortBtn.Opacity = hasExe ? 1.0 : 0.45;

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

        CategoryPctWrap.Children.Clear();
        foreach (IGrouping<string, PortCapabilityItem> grp in _report.Capabilities.GroupBy(c => c.Category))
        {
            int done = grp.Count(c => c.IsWired);
            int tot = grp.Count();
            double gp = tot > 0 ? 100.0 * done / tot : 0.0;
            bool full = done == tot && tot > 0;
            CategoryPctWrap.Children.Add(new Border
            {
                Background = ParseBrush(full ? "#064E3B" : "#161821"),
                BorderBrush = ParseBrush(full ? "#059669" : "#252834"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(10, 4),
                Margin = new Thickness(0, 0, 6, 4),
                Child = new TextBlock
                {
                    Text = $"{grp.Key}: {gp:0.0}% ({done}/{tot})",
                    FontSize = 11,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = ParseBrush(full ? "#6EE7B7" : "#CBD5E1")
                }
            });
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
        }
        catch
        {
        }
        finally
        {
            _loadingUi = false;
            UpdateSliderLabels();
        }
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

        bool isN64 = string.Equals(_snapshot?.PlatformId, PlatformIds.N64, StringComparison.OrdinalIgnoreCase);
        double maxKb = isN64 ? 128.0 : 8000.0;
        double usedKb = totalBytes / 1024.0;
        double usedPct = Math.Clamp(100.0 * usedKb / maxKb, 0.0, 100.0);
        McSummaryTitle.Text = isN64
            ? "N64 EEPROM & Controller Pak (userdata/memcard)"
            : "8 MB Folder Memory Card (userdata/memcard)";
        McSummaryDetail.Text = hasMc
            ? (isN64
                ? $"{usedPct:0.0}% allocated ({usedKb:0.0} KB / EEPROM + Controller Pak)"
                : $"{usedPct:0.0}% allocated ({usedKb:0.0} KB / 8,000 KB PS2 card)")
            : "Memcard folder not initialized yet (launches create userdata/memcard automatically)";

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

    private void SaveSettingsToDisk()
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

            var opts = new JsonSerializerOptions { WriteIndented = true };
            File.WriteAllText(path, root.ToJsonString(opts) + "\n");

            AutoSaveStatusText.Text = "Saved";
            _savedBadgeClearTimer.Stop();
            _savedBadgeClearTimer.Start();
            SettingsSaved?.Invoke();
        }
        catch
        {
        }
    }

    private void OnLaunchPortClicked(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_report.ExePath) || !File.Exists(_report.ExePath)) return;
        _autoSaveTimer.Stop();
        SaveSettingsToDisk();
        string workDir = !string.IsNullOrWhiteSpace(_snapshot?.PcInstallDir) && Directory.Exists(_snapshot.PcInstallDir)
            ? _snapshot.PcInstallDir
            : Path.GetDirectoryName(_report.ExePath)!;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _report.ExePath,
                WorkingDirectory = workDir,
                UseShellExecute = true
            });
        }
        catch { }
    }

    private void UpdatePcDeployPanel()
    {
        if (PcDeployPanel is null) return;
        bool isPc = string.Equals(_snapshot?.PlatformId, PlatformIds.Pc, StringComparison.OrdinalIgnoreCase);
        PcDeployPanel.IsVisible = isPc;
        if (!isPc || _snapshot is null) return;

        string? installDir = _snapshot.PcInstallDir;
        string? portDir = _report.PortDir ?? _snapshot.PcPortDir;
        PcDeployStatus status = PcGameDeployService.GetDeployStatus(installDir, portDir);

        PcInstallDirText.Text = !string.IsNullOrWhiteSpace(installDir)
            ? $"Install Folder: {installDir}"
            : "Install Folder: (not linked — link via Workspace > + Link PC Game)";

        if (status.IsDeployed)
        {
            PcDeployStatusBadgeText.Text = status.BackedUpFileCount > 0
                ? $"DEPLOYED · {status.DeployedFileCount} files ({status.BackedUpFileCount} backed up)"
                : $"DEPLOYED · {status.DeployedFileCount} files";
            PcDeployStatusBadgeBorder.Background = ParseBrush("#064E3B");
            PcDeployStatusBadgeBorder.BorderBrush = ParseBrush("#10B981");
            PcDeployStatusBadgeText.Foreground = ParseBrush("#6EE7B7");
        }
        else
        {
            PcDeployStatusBadgeText.Text = status.InstallDirExists ? "VANILLA (NOT DEPLOYED)" : "INSTALL MISSING";
            PcDeployStatusBadgeBorder.Background = ParseBrush(status.InstallDirExists ? "#161821" : "#241217");
            PcDeployStatusBadgeBorder.BorderBrush = ParseBrush(status.InstallDirExists ? "#2C303D" : "#DC2626");
            PcDeployStatusBadgeText.Foreground = ParseBrush(status.InstallDirExists ? "#CBD5E1" : "#FCA5A5");
        }

        string stageLabel = status.StageFileCount > 0
            ? $"{status.StageFileCount} deployable file(s) ready ({ToolchainManagerService.FormatBytes(status.StageTotalBytes)}) from '{Path.GetFileName(status.StageDir ?? "out")}/'"
            : "No built files staged yet — build clean outputs into pc port/<Game>/out/ or stage files in deploy/.";
        PcStageSummaryText.Text = stageLabel;

        PcDeployBtn.IsEnabled = status.InstallDirExists && status.StageFileCount > 0;
        PcDeployBtn.Opacity = PcDeployBtn.IsEnabled ? 1.0 : 0.45;

        PcRestoreVanillaBtn.IsEnabled = status.InstallDirExists && status.IsDeployed;
        PcRestoreVanillaBtn.Opacity = PcRestoreVanillaBtn.IsEnabled ? 1.0 : 0.45;

        PcExportReleaseBtn.IsEnabled = !string.IsNullOrWhiteSpace(portDir) && status.StageFileCount > 0;
        PcExportReleaseBtn.Opacity = PcExportReleaseBtn.IsEnabled ? 1.0 : 0.45;

        bool canLaunch = !string.IsNullOrEmpty(_report.ExePath) && File.Exists(_report.ExePath);
        PcLaunchVanillaBtn.IsEnabled = canLaunch;
        PcLaunchVanillaBtn.Opacity = canLaunch ? 1.0 : 0.45;
        PcLaunchVanillaBtn.Content = status.IsDeployed ? "Launch Modded Game" : "Launch Vanilla Game";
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

    private static SolidColorBrush ParseBrush(string hex) => new(Color.Parse(hex));
}
