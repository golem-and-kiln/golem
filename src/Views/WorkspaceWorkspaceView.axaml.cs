using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DecompObserver.Models;
using DecompObserver.Platforms;
using DecompObserver.Services;

namespace DecompObserver.Views;

public partial class WorkspaceWorkspaceView : UserControl
{
    private WorkspaceRegistryService _registry = new();
    private string _hubRoot = "";
    private List<ResolvedProjectRecord> _projects = [];
    private CancellationTokenSource? _copyCts;

    public event Action? WorkspaceChanged;
    public event Action<string, string>? OpenGameRequested;

    public WorkspaceWorkspaceView()
    {
        InitializeComponent();
    }

    public void Bind(string hubRoot, WorkspaceRegistryService registry, IReadOnlyList<ResolvedProjectRecord> projects, bool skipIfUnchanged = false)
    {
        _hubRoot = hubRoot;
        _registry = registry;
        _projects = projects.ToList();
    }

    public void OpenReconnectModalForSnapshot(GameCanvasSnapshot snap)
    {
        ResolvedProjectRecord? match = _projects.FirstOrDefault(p =>
            string.Equals(p.Title, snap.Title, StringComparison.OrdinalIgnoreCase)
            && string.Equals(p.Platform, snap.PlatformId, StringComparison.OrdinalIgnoreCase));

        string romId = match?.Id ?? "";
        ShowReconnectRomModal(
            romId,
            snap.Title,
            snap.RomFilePath ?? match?.RomFilePath,
            snap.RomSourceFolder ?? match?.RomSourceFolder);
    }

    public async Task TriggerConnectRomsFolderAsync()
    {
        string? folder = await PickFolderAsync("Select Your ROMs Folder (Read-Only)");
        if (string.IsNullOrWhiteSpace(folder)) return;
        ScanAndPromptRomsFolder(folder);
    }

    public async Task TriggerLinkPcGameAsync()
    {
        string? folder = await PickFolderAsync("Select Installed PC Game Folder (Steam / GOG / Standalone)");
        if (string.IsNullOrWhiteSpace(folder)) return;

        try
        {
            PcGameScanResult scan = PcGameDeployService.ScanPcGameFolder(folder);
            if (scan.CandidateExes.Count == 0)
            {
                ShowNoticeModal(
                    "No Game Executables Found",
                    $"No .exe executables found in '{scan.InstallDir}'. Point Golem at the root install folder of a Windows PC game.");
                return;
            }
            ShowLinkPcGameModal(scan);
        }
        catch (Exception ex)
        {
            ShowNoticeModal("Could Not Scan PC Game Folder", ex.Message);
        }
    }

    private void ShowLinkPcGameModal(PcGameScanResult scan)
    {
        ModalTitleText.Text = "Link Installed PC Game";
        ModalMessageText.Text =
            $"Golem keeps your link pointed at '{scan.InstallDir}' and copies ONLY the checked PE binaries (.exe / game .dlls) into semantic/<Game>/intake/ for read-only analysis. Nothing in your game folder is modified.";

        ModalBodyPanel.Children.Clear();
        ModalButtonsPanel.Children.Clear();

        var titleBox = new TextBox
        {
            Text = scan.SuggestedTitle,
            Watermark = "Game Title",
            FontSize = 12,
            Background = ParseBrush("#0D0F14"),
            Foreground = ParseBrush("#F8FAFC"),
            BorderBrush = ParseBrush("#252834")
        };

        var titleRow = new Grid { ColumnDefinitions = new ColumnDefinitions("110,*") };
        titleRow.Children.Add(new TextBlock
        {
            Text = "Game Title",
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = ParseBrush("#CBD5E1"),
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(titleBox, 1);
        titleRow.Children.Add(titleBox);
        ModalBodyPanel.Children.Add(titleRow);

        var exeCombo = new ComboBox
        {
            Classes = { "gameDropdown" },
            ItemsSource = scan.CandidateExes,
            SelectedItem = scan.RecommendedExe ?? scan.CandidateExes[0],
            HorizontalAlignment = HorizontalAlignment.Stretch,
            FontSize = 11.5
        };
        exeCombo.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<PcBinaryCandidate>((cand, _) =>
            new TextBlock
            {
                Text = cand?.DisplayLabel ?? "",
                FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
                FontSize = 11
            });

        var exeRow = new Grid { ColumnDefinitions = new ColumnDefinitions("110,*") };
        exeRow.Children.Add(new TextBlock
        {
            Text = "Main EXE",
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = ParseBrush("#CBD5E1"),
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(exeCombo, 1);
        exeRow.Children.Add(exeCombo);
        ModalBodyPanel.Children.Add(exeRow);

        var dllSummaryText = new TextBlock
        {
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            Foreground = ParseBrush("#22C55E"),
            VerticalAlignment = VerticalAlignment.Center
        };

        var dllChecks = new List<(PcBinaryCandidate Candidate, CheckBox Check)>();
        var dllStack = new StackPanel { Spacing = 5 };

        void UpdateDllSummary()
        {
            PcBinaryCandidate? mainExe = exeCombo.SelectedItem as PcBinaryCandidate ?? scan.CandidateExes[0];
            int checkedDlls = dllChecks.Count(x => x.Check.IsChecked == true);
            long totalBytes = mainExe.SizeBytes + dllChecks.Where(x => x.Check.IsChecked == true).Sum(x => x.Candidate.SizeBytes);
            dllSummaryText.Text = $"Snapshot: 1 EXE + {checkedDlls} DLL(s) · {ToolchainManagerService.FormatBytes(totalBytes)}";
        }

        void RebuildDllList()
        {
            dllChecks.Clear();
            dllStack.Children.Clear();
            PcBinaryCandidate? mainExe = exeCombo.SelectedItem as PcBinaryCandidate ?? scan.CandidateExes[0];
            List<PcBinaryCandidate> siblingDlls = PcGameDeployService.DiscoverSiblingDlls(scan.InstallDir, mainExe.RelativePath);

            if (siblingDlls.Count == 0)
            {
                dllStack.Children.Add(new TextBlock
                {
                    Text = "No sibling .dll files found beside this executable (single-binary game).",
                    FontSize = 11,
                    Foreground = ParseBrush("#64748B"),
                    Margin = new Thickness(4)
                });
                UpdateDllSummary();
                return;
            }

            foreach (PcBinaryCandidate dll in siblingDlls)
            {
                var chk = new CheckBox
                {
                    IsChecked = dll.SelectedByDefault,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0)
                };
                chk.IsCheckedChanged += (_, _) => UpdateDllSummary();

                var info = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(new TextBlock
                {
                    Text = dll.FileName,
                    FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
                    FontSize = 11,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = ParseBrush("#E2E8F0")
                });
                info.Children.Add(MakeChip(dll.Architecture, "#161821", "#2C303D", "#94A3B8"));
                info.Children.Add(new TextBlock
                {
                    Text = ToolchainManagerService.FormatBytes(dll.SizeBytes),
                    FontSize = 10.5,
                    Foreground = ParseBrush("#64748B"),
                    VerticalAlignment = VerticalAlignment.Center
                });

                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
                Grid.SetColumn(chk, 0);
                Grid.SetColumn(info, 1);
                row.Children.Add(chk);
                row.Children.Add(info);

                dllStack.Children.Add(new Border
                {
                    Background = ParseBrush("#0D0F14"),
                    BorderBrush = ParseBrush("#1E2230"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(9, 5),
                    Child = row
                });

                dllChecks.Add((dll, chk));
            }
            UpdateDllSummary();
        }

        exeCombo.SelectionChanged += (_, _) => RebuildDllList();

        Button checkAllBtn = MakeCompactButton("Check All DLLs", isPrimary: false);
        checkAllBtn.Click += (_, _) =>
        {
            foreach (var x in dllChecks) x.Check.IsChecked = true;
            UpdateDllSummary();
        };
        Button uncheckAllBtn = MakeCompactButton("Uncheck All", isPrimary: false);
        uncheckAllBtn.Click += (_, _) =>
        {
            foreach (var x in dllChecks) x.Check.IsChecked = false;
            UpdateDllSummary();
        };

        var toolbar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,6,Auto,*,Auto") };
        Grid.SetColumn(checkAllBtn, 0);
        Grid.SetColumn(uncheckAllBtn, 2);
        Grid.SetColumn(dllSummaryText, 4);
        toolbar.Children.Add(checkAllBtn);
        toolbar.Children.Add(uncheckAllBtn);
        toolbar.Children.Add(dllSummaryText);
        ModalBodyPanel.Children.Add(toolbar);

        RebuildDllList();

        ModalBodyPanel.Children.Add(new ScrollViewer
        {
            MaxHeight = 230,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = dllStack
        });

        Button cancelBtn = MakeCompactButton("Cancel", isPrimary: false);
        cancelBtn.Click += (_, _) => CloseModal();

        Button linkBtn = MakeCompactButton("Link & Snapshot Binaries", isPrimary: true);
        linkBtn.Background = ParseBrush("#14532D");
        linkBtn.BorderBrush = ParseBrush("#22C55E");
        linkBtn.Foreground = ParseBrush("#DCFCE7");
        linkBtn.Click += (_, _) =>
        {
            PcBinaryCandidate? mainExe = exeCombo.SelectedItem as PcBinaryCandidate ?? scan.CandidateExes[0];
            string gameTitle = string.IsNullOrWhiteSpace(titleBox.Text) ? scan.SuggestedTitle : titleBox.Text.Trim();
            var selectedBins = new List<string> { mainExe.RelativePath };
            selectedBins.AddRange(dllChecks.Where(x => x.Check.IsChecked == true).Select(x => x.Candidate.RelativePath));

            try
            {
                ConnectedRomEntry entry = _registry.ConnectPcGameFolder(
                    scan.InstallDir, gameTitle, mainExe.RelativePath, selectedBins);
                CloseModal();
                WorkspaceChanged?.Invoke();
                OpenGameRequested?.Invoke(PlatformIds.Pc, entry.Title);
            }
            catch (Exception ex)
            {
                ShowNoticeModal("Could Not Link PC Game", ex.Message);
            }
        };

        ModalButtonsPanel.Children.Add(cancelBtn);
        ModalButtonsPanel.Children.Add(linkBtn);
        this.IsVisible = true;
        ModalOverlay.IsVisible = true;
    }

    private void ScanAndPromptRomsFolder(string folder)
    {
        try
        {
            GolemWorkspaceConfig cfg = _registry.LoadConfig();
            RomFolderScanResult scan = WorkspaceRegistryService.ScanRomsFolder(folder, cfg);
            _registry.RememberRomSourceFolder(scan.FolderPath);

            if (scan.Candidates.Count == 0)
            {
                ShowNoticeModal(
                    "No Game ROMs Found",
                    $"No game ROMs (.z64/.v64/.n64/.iso/.chd/.cue/.bin/.img/.mdf) were found in '{scan.FolderPath}' ({scan.IgnoredNonRomCount} non-ROM files ignored).");
                return;
            }

            ShowRomFolderImportModal(scan);
        }
        catch (Exception ex)
        {
            ShowNoticeModal("Could Not Scan ROMs Folder", ex.Message);
        }
    }

    private void ShowRomFolderImportModal(RomFolderScanResult scan)
    {
        ModalTitleText.Text = "Connect ROMs into Golem";
        string ignoredNote = scan.IgnoredNonRomCount > 0
            ? $" ({scan.IgnoredNonRomCount} non-ROM files ignored)"
            : "";
        ModalMessageText.Text =
            $"Found {scan.Candidates.Count} game ROM(s){ignoredNote} in {scan.FolderPath}.\n" +
            "Do you want Golem to make a copy to keep in its console folders (roms/n64, roms/ps1, roms/ps2), or keep them linked in place? Golem never writes to or deletes anything in your ROMs folder.";

        ModalBodyPanel.Children.Clear();
        ModalButtonsPanel.Children.Clear();

        var itemStates = new List<(DiscoveredRomCandidate Candidate, CheckBox Check, ComboBox PlatBox)>();

        var countText = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = ParseBrush("#38BDF8"),
            VerticalAlignment = VerticalAlignment.Center
        };

        void UpdateSummary()
        {
            int checkedCnt = itemStates.Count(x => x.Check.IsChecked == true);
            long checkedBytes = itemStates.Where(x => x.Check.IsChecked == true).Sum(x => x.Candidate.SizeBytes);
            countText.Text = $"{checkedCnt} / {itemStates.Count} checked · {ToolchainManagerService.FormatBytes(checkedBytes)}";
        }

        Button checkAllBtn = MakeCompactButton("Check All", isPrimary: false);
        checkAllBtn.Click += (_, _) =>
        {
            foreach (var it in itemStates) it.Check.IsChecked = true;
            UpdateSummary();
        };

        Button uncheckAllBtn = MakeCompactButton("Uncheck All", isPrimary: false);
        uncheckAllBtn.Click += (_, _) =>
        {
            foreach (var it in itemStates) it.Check.IsChecked = false;
            UpdateSummary();
        };

        var toolbar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,6,Auto,*,Auto") };
        Grid.SetColumn(checkAllBtn, 0);
        Grid.SetColumn(uncheckAllBtn, 2);
        Grid.SetColumn(countText, 4);
        toolbar.Children.Add(checkAllBtn);
        toolbar.Children.Add(uncheckAllBtn);
        toolbar.Children.Add(countText);
        ModalBodyPanel.Children.Add(toolbar);

        var listStack = new StackPanel { Spacing = 6 };
        foreach (DiscoveredRomCandidate cand in scan.Candidates)
        {
            var chk = new CheckBox
            {
                IsChecked = true,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            };
            chk.IsCheckedChanged += (_, _) => UpdateSummary();

            var platBox = new ComboBox
            {
                Classes = { "gameDropdown" },
                ItemsSource = new[] { "N64", "PS1", "PS2" },
                SelectedItem = cand.DetectedPlatform.ToUpperInvariant() switch
                {
                    "N64" => "N64",
                    "PS1" => "PS1",
                    _ => "PS2"
                },
                MinWidth = 76,
                MinHeight = 26,
                Padding = new Thickness(8, 2),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center
            };

            var info = new StackPanel { Spacing = 1, Margin = new Thickness(4, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            var nameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            nameRow.Children.Add(new TextBlock
            {
                Text = cand.RomName,
                FontSize = 12,
                FontWeight = FontWeight.Bold,
                Foreground = ParseBrush("#F8FAFC")
            });
            if (cand.AlreadyConnected)
            {
                nameRow.Children.Add(MakeChip("Connected", "#0B2018", "#059669", "#6EE7B7"));
            }
            if (cand.CompanionFiles.Count > 0)
            {
                nameRow.Children.Add(MakeChip($"+{cand.CompanionFiles.Count} bin", "#161821", "#2C303D", "#94A3B8"));
            }
            info.Children.Add(nameRow);
            info.Children.Add(new TextBlock
            {
                Text = $"{cand.RelativeDisplayPath}  ·  {ToolchainManagerService.FormatBytes(cand.SizeBytes)}",
                FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
                FontSize = 10.5,
                Foreground = ParseBrush("#64748B"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var rowGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            Grid.SetColumn(chk, 0);
            Grid.SetColumn(info, 1);
            Grid.SetColumn(platBox, 2);
            rowGrid.Children.Add(chk);
            rowGrid.Children.Add(info);
            rowGrid.Children.Add(platBox);

            listStack.Children.Add(new Border
            {
                Background = ParseBrush("#0D0F14"),
                BorderBrush = ParseBrush("#1E2230"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(10, 7),
                Child = rowGrid
            });

            itemStates.Add((cand, chk, platBox));
        }

        UpdateSummary();

        var scroll = new ScrollViewer
        {
            MaxHeight = 270,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = listStack
        };
        ModalBodyPanel.Children.Add(scroll);

        var progressPanel = new StackPanel { IsVisible = false, Spacing = 5 };
        var progressBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Value = 0,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = ParseBrush("#1A1E2B"),
            Foreground = ParseBrush("#38BDF8")
        };
        var progressText = new TextBlock
        {
            Text = "",
            FontSize = 11.5,
            Foreground = ParseBrush("#38BDF8"),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        progressPanel.Children.Add(progressBar);
        progressPanel.Children.Add(progressText);
        ModalBodyPanel.Children.Add(progressPanel);

        List<DiscoveredRomCandidate> GetSelectedCandidates()
        {
            var list = new List<DiscoveredRomCandidate>();
            foreach (var (cand, chk, platBox) in itemStates)
            {
                if (chk.IsChecked != true) continue;
                string plat = (platBox.SelectedItem?.ToString() ?? "PS2").ToLowerInvariant();
                list.Add(new DiscoveredRomCandidate
                {
                    RomName = cand.RomName,
                    FileName = cand.FileName,
                    FullPath = cand.FullPath,
                    RelativeDisplayPath = cand.RelativeDisplayPath,
                    DetectedPlatform = plat,
                    SizeBytes = cand.SizeBytes,
                    CompanionFiles = cand.CompanionFiles,
                    AlreadyConnected = cand.AlreadyConnected
                });
            }
            return list;
        }

        var cancelBtn = new Button { Classes = { "secondaryPillBtn" }, Content = "Cancel" };
        var linkBtn = new Button { Classes = { "secondaryPillBtn" }, Content = "Keep in Place (Link)" };
        var copyBtn = new Button { Classes = { "primaryPillBtn" }, Content = "Copy to roms/<console>" };

        cancelBtn.Click += (_, _) =>
        {
            if (_copyCts is not null)
            {
                cancelBtn.IsEnabled = false;
                cancelBtn.Content = "Cancelling...";
                try { _copyCts.Cancel(); } catch { }
            }
            else
            {
                CloseModal();
            }
        };

        linkBtn.Click += (_, _) =>
        {
            List<DiscoveredRomCandidate> selected = GetSelectedCandidates();
            if (selected.Count == 0)
            {
                progressText.Text = "Select at least one ROM first.";
                progressText.Foreground = ParseBrush("#FCA5A5");
                progressPanel.IsVisible = true;
                return;
            }
            List<ConnectedRomEntry> linked = _registry.LinkRomsInPlace(scan.FolderPath, selected);
            CloseModal();
            WorkspaceChanged?.Invoke();
        };

        copyBtn.Click += async (_, _) =>
        {
            List<DiscoveredRomCandidate> selected = GetSelectedCandidates();
            if (selected.Count == 0)
            {
                progressText.Text = "Select at least one ROM first.";
                progressText.Foreground = ParseBrush("#FCA5A5");
                progressPanel.IsVisible = true;
                return;
            }

            linkBtn.IsEnabled = false;
            copyBtn.IsEnabled = false;
            checkAllBtn.IsEnabled = false;
            uncheckAllBtn.IsEnabled = false;
            progressPanel.IsVisible = true;
            progressText.Foreground = ParseBrush("#38BDF8");
            progressText.Text = "Starting copy into Golem/roms/...";

            _copyCts = new CancellationTokenSource();
            var prog = new Progress<RomCopyProgress>(p =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    progressBar.Value = p.OverallPercent;
                    progressText.Text = p.Message;
                });
            });

            try
            {
                List<ConnectedRomEntry> copied = await _registry.CopyRomsIntoGolemAsync(
                    scan.FolderPath, selected, prog, _copyCts.Token);
                CloseModal();
                WorkspaceChanged?.Invoke();
            }
            catch (OperationCanceledException)
            {
                progressText.Text = "Copy cancelled (source ROMs untouched).";
                progressText.Foreground = ParseBrush("#FCD34D");
                linkBtn.IsEnabled = true;
                copyBtn.IsEnabled = true;
                checkAllBtn.IsEnabled = true;
                uncheckAllBtn.IsEnabled = true;
                cancelBtn.IsEnabled = true;
                cancelBtn.Content = "Close";
            }
            catch (Exception ex)
            {
                progressText.Text = $"Copy failed: {ex.Message}";
                progressText.Foreground = ParseBrush("#FCA5A5");
                linkBtn.IsEnabled = true;
                copyBtn.IsEnabled = true;
                checkAllBtn.IsEnabled = true;
                uncheckAllBtn.IsEnabled = true;
                cancelBtn.IsEnabled = true;
                cancelBtn.Content = "Close";
            }
            finally
            {
                _copyCts?.Dispose();
                _copyCts = null;
            }
        };

        ModalButtonsPanel.Children.Add(cancelBtn);
        ModalButtonsPanel.Children.Add(linkBtn);
        ModalButtonsPanel.Children.Add(copyBtn);
        this.IsVisible = true;
        ModalOverlay.IsVisible = true;
    }

    private void ShowReconnectRomModal(string romId, string title, string? lastPath, string? lastFolder)
    {
        ModalTitleText.Text = $"Reconnect · {title}";
        ModalMessageText.Text = "Golem can no longer find this ROM at its last linked location. Point to its new ROMs folder (batch-reconnects all matching ROMs) or pick the ROM file directly.";
        ModalBodyPanel.Children.Clear();
        ModalButtonsPanel.Children.Clear();

        if (!string.IsNullOrWhiteSpace(lastPath))
        {
            ModalBodyPanel.Children.Add(new Border
            {
                Background = ParseBrush("#0D0F14"),
                BorderBrush = ParseBrush("#1E2230"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(11, 8),
                Child = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = "LAST KNOWN LOCATION",
                            FontSize = 9.5,
                            FontWeight = FontWeight.Bold,
                            LetterSpacing = 0.6,
                            Foreground = ParseBrush("#64748B")
                        },
                        new TextBlock
                        {
                            Text = lastPath,
                            FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
                            FontSize = 11,
                            Foreground = ParseBrush("#FCA5A5"),
                            TextWrapping = TextWrapping.Wrap
                        }
                    }
                }
            });
        }

        var statusTb = new TextBlock
        {
            IsVisible = false,
            FontSize = 11.5,
            Foreground = ParseBrush("#FCA5A5"),
            TextWrapping = TextWrapping.Wrap
        };
        ModalBodyPanel.Children.Add(statusTb);

        var cancelBtn = new Button { Classes = { "secondaryPillBtn" }, Content = "Cancel" };
        cancelBtn.Click += (_, _) => CloseModal();

        var pickFolderBtn = new Button { Classes = { "primaryPillBtn" }, Content = "Locate ROMs Folder..." };
        pickFolderBtn.Click += async (_, _) =>
        {
            string? folder = await PickFolderAsync("Locate Moved ROMs Folder", lastFolder);
            if (string.IsNullOrWhiteSpace(folder)) return;
            int count = _registry.ReconnectRomsFromFolder(folder, string.IsNullOrWhiteSpace(romId) ? null : romId);
            if (count == 0 && !string.IsNullOrWhiteSpace(romId))
            {
                statusTb.Text = $"No ROM matching '{title}' was found in {folder}.";
                statusTb.IsVisible = true;
                return;
            }
            CloseModal();
            WorkspaceChanged?.Invoke();
        };

        var pickFileBtn = new Button { Classes = { "secondaryPillBtn" }, Content = "Locate ROM File..." };
        pickFileBtn.IsEnabled = !string.IsNullOrWhiteSpace(romId);
        pickFileBtn.Click += async (_, _) =>
        {
            string? file = await PickFileAsync($"Locate {title} ROM", lastFolder);
            if (string.IsNullOrWhiteSpace(file)) return;
            try
            {
                _registry.ReconnectRomFile(romId, file);
                CloseModal();
                WorkspaceChanged?.Invoke();
            }
            catch (Exception ex)
            {
                statusTb.Text = ex.Message;
                statusTb.IsVisible = true;
            }
        };

        ModalButtonsPanel.Children.Add(cancelBtn);
        ModalButtonsPanel.Children.Add(pickFileBtn);
        ModalButtonsPanel.Children.Add(pickFolderBtn);
        this.IsVisible = true;
        ModalOverlay.IsVisible = true;
    }

    private void ShowNoticeModal(string title, string message)
    {
        ModalTitleText.Text = title;
        ModalMessageText.Text = message;
        ModalBodyPanel.Children.Clear();
        ModalButtonsPanel.Children.Clear();
        var okBtn = new Button { Classes = { "primaryPillBtn" }, Content = "OK" };
        okBtn.Click += (_, _) => CloseModal();
        ModalButtonsPanel.Children.Add(okBtn);
        this.IsVisible = true;
        ModalOverlay.IsVisible = true;
    }

    private async Task<string?> PickFolderAsync(string title, string? startPath = null)
    {
        TopLevel? top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null) return null;

        IStorageFolder? suggested = null;
        if (!string.IsNullOrWhiteSpace(startPath) && Directory.Exists(startPath))
        {
            suggested = await top.StorageProvider.TryGetFolderFromPathAsync(startPath);
        }

        IReadOnlyList<IStorageFolder> picked = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            SuggestedStartLocation = suggested
        });
        return picked.FirstOrDefault()?.TryGetLocalPath();
    }

    private async Task<string?> PickFileAsync(string title, string? startPath = null)
    {
        TopLevel? top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null) return null;

        IStorageFolder? suggested = null;
        if (!string.IsNullOrWhiteSpace(startPath) && Directory.Exists(startPath))
        {
            suggested = await top.StorageProvider.TryGetFolderFromPathAsync(startPath);
        }

        IReadOnlyList<IStorageFile> picked = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            SuggestedStartLocation = suggested
        });
        return picked.FirstOrDefault()?.TryGetLocalPath();
    }

    private void CloseModal()
    {
        ModalOverlay.IsVisible = false;
        this.IsVisible = false;
        ModalBodyPanel.Children.Clear();
        ModalButtonsPanel.Children.Clear();
    }

    private static Border MakeChip(string text, string bgHex, string bdHex, string fgHex) => new()
    {
        Background = ParseBrush(bgHex),
        BorderBrush = ParseBrush(bdHex),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(6, 1.5),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = text,
            FontSize = 9.5,
            FontWeight = FontWeight.Bold,
            Foreground = ParseBrush(fgHex)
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
            btn.Background = ParseBrush("#241217");
            btn.BorderBrush = ParseBrush("#991B1B");
            btn.Foreground = ParseBrush("#FCA5A5");
        }
        return btn;
    }

    private static IBrush ParseBrush(string hex, string fallback = "#38BDF8")
    {
        try { return new SolidColorBrush(Color.Parse(hex)); }
        catch { return new SolidColorBrush(Color.Parse(fallback)); }
    }
}
