using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DecompObserver.Models;
using DecompObserver.Services;

namespace DecompObserver.Views;

public partial class LibraryHomeWorkspaceView : UserControl
{
    private const double CardWidth = 172;
    private const double CoverWidth = 170;
    private const double CoverHeight = 255; // Exact 2:3 aspect ratio

    private List<UnifiedGameEntry> _catalog = [];
    private List<string> _renderedTitles = [];
    private GameMetadataService? _metadataService;
    private string _searchQuery = "";
    private string _sortMode = "status";
    private bool _sortAscending = true;
    private string _missingDepsTargetScope = "shared";
    private string? _lastRenderSignature;
    private CancellationTokenSource? _coverLoadCts;
    private bool _synchronousImageDecode;
    private readonly List<(string Path, Image Img, Control Fallback)> _pendingCoverDecodes = [];

    public event Action<UnifiedGameEntry, string>? GameOpened;
    public event Action<string>? OpenToolchainRequested;
    public event Action? ConnectGameRequested;
    public event Action<UnifiedGameEntry>? ScrapeSingleRequested;
    public event Action<UnifiedGameEntry, string>? CustomCoverUploaded;
    public event Action<UnifiedGameEntry>? OpenLocationRequested;
    public event Action<UnifiedGameEntry, bool>? SetFinishedRequested;

    public int TotalCatalogCount => _catalog.Count;
    public int RenderedCardCount => GameCardsWrapPanel?.Children.Count ?? 0;
    public bool IsEmptyStateVisible => EmptyStateBorder?.IsVisible == true;
    public string ActiveSortMode => _sortMode;
    public bool IsSortAscending => _sortAscending;
    public IReadOnlyList<string> GetRenderedTitles() => _renderedTitles;

    public LibraryHomeWorkspaceView()
    {
        InitializeComponent();
        UpdateSortButtonVisuals();
    }

    public void Bind(
        IReadOnlyList<UnifiedGameEntry> catalog,
        GameMetadataService metadataService,
        (string TargetScope, IReadOnlyList<ToolchainToolDef> Missing)? precomputedMissingDeps = null,
        bool downloadToolsAsNeeded = true,
        bool forceRebuild = false,
        bool synchronousImageDecode = false)
    {
        _catalog = catalog.ToList();
        _metadataService = metadataService;
        _synchronousImageDecode = synchronousImageDecode;

        UpdateMissingDepsBanner(precomputedMissingDeps, downloadToolsAsNeeded);
        UpdateSortButtonVisuals();

        string sig = BuildRenderSignature();
        if (!forceRebuild && string.Equals(sig, _lastRenderSignature, StringComparison.Ordinal))
        {
            return;
        }
        _lastRenderSignature = sig;
        RenderCards();
    }

    public void ForceRefreshCards()
    {
        _lastRenderSignature = null;
        RenderCards();
    }

    public void SetSearchQuery(string? query)
    {
        _searchQuery = query ?? "";
        if (SearchBox is not null && !string.Equals(SearchBox.Text, _searchQuery, StringComparison.Ordinal))
        {
            SearchBox.Text = _searchQuery;
        }
        _lastRenderSignature = null;
        RenderCards();
    }

    public void SetSortMode(string sortMode, bool? ascending = null)
    {
        string norm = NormalizeSortMode(sortMode);
        _sortMode = norm;
        _sortAscending = ascending ?? GetDefaultAscendingForMode(norm);
        UpdateSortButtonVisuals();
        _lastRenderSignature = null;
        RenderCards();
    }

    public void ToggleSortMode(string sortMode)
    {
        string norm = NormalizeSortMode(sortMode);
        if (string.Equals(_sortMode, norm, StringComparison.OrdinalIgnoreCase))
        {
            _sortAscending = !_sortAscending;
        }
        else
        {
            _sortMode = norm;
            _sortAscending = GetDefaultAscendingForMode(norm);
        }

        UpdateSortButtonVisuals();
        _lastRenderSignature = null;
        RenderCards();
    }

    private string BuildRenderSignature()
    {
        var sb = new System.Text.StringBuilder(512);
        sb.Append(_searchQuery).Append('|').Append(_sortMode).Append('|').Append(_sortAscending ? '1' : '0').Append('|').Append(_catalog.Count);
        foreach (UnifiedGameEntry g in _catalog)
        {
            long coverTicks = g.HasCoverImage && !string.IsNullOrWhiteSpace(g.CoverImagePath)
                ? File.GetLastWriteTimeUtc(g.CoverImagePath).Ticks
                : 0;
            sb.Append(';').Append(g.GameKey)
              .Append('|').Append(g.DisplayTitle)
              .Append('|').Append(g.Platform)
              .Append('|').Append(coverTicks)
              .Append('|').Append(g.DecompPercent.ToString("0.0", CultureInfo.InvariantCulture))
              .Append('|').Append(g.PcPortPercent.ToString("0.0", CultureInfo.InvariantCulture))
              .Append('|').Append(g.Mods.Count)
              .Append('|').Append(g.IsRomDisconnected ? '1' : '0')
              .Append('|').Append(g.HasSourceLeakReference ? '1' : '0')
              .Append('|').Append(g.HasByteMatchReference ? '1' : '0')
              .Append('|').Append(g.IsPublishedOnGitHub ? '1' : '0')
              .Append('|').Append(g.IsPlayableOnGitHub ? '1' : '0')
              .Append('|').Append(g.PublishedRepo?.RepoName ?? "")
              .Append('|').Append(g.ExternalPcPortName ?? "");
        }
        return sb.ToString();
    }

    private void UpdateMissingDepsBanner(
        (string TargetScope, IReadOnlyList<ToolchainToolDef> Missing)? precomputedMissingDeps,
        bool downloadToolsAsNeeded)
    {
        if (MissingDepsBannerBtn is null) return;
        if (downloadToolsAsNeeded || precomputedMissingDeps is null || precomputedMissingDeps.Value.Missing.Count == 0)
        {
            MissingDepsBannerBtn.IsVisible = false;
            return;
        }

        _missingDepsTargetScope = precomputedMissingDeps.Value.TargetScope;
        IReadOnlyList<ToolchainToolDef> missing = precomputedMissingDeps.Value.Missing;
        string names = string.Join(", ", missing.Take(4).Select(t => t.Name));
        if (missing.Count > 4) names += $" (+{missing.Count - 4} more)";
        MissingDepsDetailText.Text = $"Missing {missing.Count} tool(s): {names}";
        MissingDepsBannerBtn.IsVisible = true;
    }

    private static string NormalizeSortMode(string? mode)
    {
        string norm = (mode ?? "").Trim().ToLowerInvariant();
        return norm switch
        {
            "title" or "alphabet" or "name" => "title",
            "console" or "platform" => "console",
            "decomp" or "completion" => "decomp",
            "port" or "pcport" or "pc_port" => "port",
            "status" or "working" or "finished" or "progress" => "status",
            _ => "title"
        };
    }

    private static bool GetDefaultAscendingForMode(string norm)
        => norm is "title" or "console" or "status";

    private void UpdateSortButtonVisuals()
    {
        if (SortTitleBtn is null) return;

        IBrush activeBg = ParseBrush("#1E293B", "#1E293B");
        IBrush activeBorder = ParseBrush("#3B82F6", "#3B82F6");
        IBrush activeLabel = ParseBrush("#F8FAFC", "#F8FAFC");
        IBrush activeArrow = ParseBrush("#60A5FA", "#60A5FA");

        IBrush idleBg = ParseBrush("#13151D", "#13151D");
        IBrush idleBorder = ParseBrush("#252834", "#252834");
        IBrush idleLabel = ParseBrush("#94A3B8", "#94A3B8");
        IBrush idleArrow = ParseBrush("#475569", "#475569");

        string dirArrow = _sortAscending ? "↑" : "↓";

        void ApplyButton(string mode, Button btn, TextBlock labelTb, TextBlock arrowTb, string? activeLabelOverride = null, string? idleLabelOverride = null, string? activeArrowOverride = null)
        {
            bool active = string.Equals(_sortMode, mode, StringComparison.OrdinalIgnoreCase);
            btn.Background = active ? activeBg : idleBg;
            btn.BorderBrush = active ? activeBorder : idleBorder;
            if (active && activeLabelOverride is not null)
            {
                labelTb.Text = activeLabelOverride;
            }
            else if (!active && idleLabelOverride is not null)
            {
                labelTb.Text = idleLabelOverride;
            }
            labelTb.Foreground = active ? activeLabel : idleLabel;
            arrowTb.Text = active ? (activeArrowOverride ?? dirArrow) : "↕";
            arrowTb.Foreground = active ? activeArrow : idleArrow;
            arrowTb.FontWeight = active ? FontWeight.Bold : FontWeight.SemiBold;
        }

        ApplyButton("title", SortTitleBtn, SortTitleText, SortTitleArrow);
        ApplyButton("console", SortConsoleBtn, SortConsoleText, SortConsoleArrow);
        ApplyButton("decomp", SortDecompBtn, SortDecompText, SortDecompArrow);
        ApplyButton("port", SortPortBtn, SortPortText, SortPortArrow);
        if (SortStatusBtn is not null && SortStatusText is not null && SortStatusArrow is not null)
        {
            ApplyButton(
                "status",
                SortStatusBtn,
                SortStatusText,
                SortStatusArrow,
                activeLabelOverride: _sortAscending ? "Working" : "Finished",
                idleLabelOverride: "Status",
                activeArrowOverride: "↓");
        }
    }

    private void RenderCards()
    {
        if (GameCardsWrapPanel is null || EmptyStateBorder is null || LibraryGridScroll is null) return;
        _coverLoadCts?.Cancel();
        _coverLoadCts?.Dispose();
        _coverLoadCts = new CancellationTokenSource();
        CancellationToken coverCt = _coverLoadCts.Token;
        _pendingCoverDecodes.Clear();
        GameCardsWrapPanel.Children.Clear();
        _renderedTitles.Clear();

        if (_catalog.Count == 0)
        {
            EmptyStateBorder.IsVisible = true;
            LibraryGridScroll.IsVisible = false;
            LibraryCountText.Text = "0 games";
            return;
        }

        EmptyStateBorder.IsVisible = false;
        LibraryGridScroll.IsVisible = true;

        IEnumerable<UnifiedGameEntry> filtered = _catalog;
        if (!string.IsNullOrWhiteSpace(_searchQuery))
        {
            string q = _searchQuery.Trim();
            filtered = filtered.Where(g =>
                g.DisplayTitle.Contains(q, StringComparison.OrdinalIgnoreCase)
                || g.RawTitle.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (g.Metadata?.Developer?.Contains(q, StringComparison.OrdinalIgnoreCase) == true)
                || (g.Metadata?.Genre?.Contains(q, StringComparison.OrdinalIgnoreCase) == true));
        }

        List<UnifiedGameEntry> sorted = SortEntries(filtered).ToList();
        _renderedTitles = sorted.Select(g => g.DisplayTitle).ToList();
        LibraryCountText.Text = sorted.Count == _catalog.Count
            ? $"{sorted.Count} game{(sorted.Count == 1 ? "" : "s")}"
            : $"{sorted.Count} of {_catalog.Count} games";

        if (sorted.Count == 0)
        {
            GameCardsWrapPanel.Children.Add(new Border
            {
                Background = ParseBrush("#13151D", "#13151D"),
                BorderBrush = ParseBrush("#252834", "#252834"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(22, 18),
                Margin = new Thickness(0, 12, 0, 0),
                Child = new TextBlock
                {
                    Text = "No games match the current search.",
                    FontSize = 13,
                    Foreground = ParseBrush("#94A3B8", "#94A3B8")
                }
            });
            return;
        }

        foreach (UnifiedGameEntry entry in sorted)
        {
            GameCardsWrapPanel.Children.Add(BuildGameCard(entry));
        }

        if (_pendingCoverDecodes.Count > 0 && _metadataService is not null)
        {
            var batch = _pendingCoverDecodes.ToList();
            _pendingCoverDecodes.Clear();
            _ = LoadPendingCoversAsync(batch, _metadataService, coverCt);
        }
    }

    private static async Task LoadPendingCoversAsync(
        List<(string Path, Image Img, Control Fallback)> items,
        GameMetadataService metadataService,
        CancellationToken ct)
    {
        try
        {
            await Parallel.ForEachAsync(
                items,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = 4,
                    CancellationToken = ct
                },
                async (item, token) =>
                {
                    if (token.IsCancellationRequested) return;
                    Bitmap? bmp = await metadataService.LoadCachedBitmapAsync(item.Path, decodeWidth: 340, token).ConfigureAwait(false);
                    if (bmp is null || token.IsCancellationRequested) return;

                    Dispatcher.UIThread.Post(() =>
                    {
                        if (token.IsCancellationRequested) return;
                        item.Img.Source = bmp;
                        item.Img.IsVisible = true;
                        item.Fallback.IsVisible = false;
                    }, DispatcherPriority.Background);
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    private IEnumerable<UnifiedGameEntry> SortEntries(IEnumerable<UnifiedGameEntry> source)
        => _sortMode switch
        {
            "console" => _sortAscending
                ? source.OrderBy(g => g.Platform, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(g => g.DisplayTitle, StringComparer.OrdinalIgnoreCase)
                : source.OrderByDescending(g => g.Platform, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(g => g.DisplayTitle, StringComparer.OrdinalIgnoreCase),
            "decomp" => _sortAscending
                ? source.OrderBy(g => g.DecompPercent)
                    .ThenBy(g => g.DisplayTitle, StringComparer.OrdinalIgnoreCase)
                : source.OrderByDescending(g => g.DecompPercent)
                    .ThenBy(g => g.DisplayTitle, StringComparer.OrdinalIgnoreCase),
            "port" => _sortAscending
                ? source.OrderBy(g => g.PcPortPercent)
                    .ThenBy(g => g.DisplayTitle, StringComparer.OrdinalIgnoreCase)
                : source.OrderByDescending(g => g.PcPortPercent)
                    .ThenBy(g => g.DisplayTitle, StringComparer.OrdinalIgnoreCase),
            "status" => source
                .OrderBy(g => GetStatusSortRank(g.WorkStatus, workingFirst: _sortAscending))
                .ThenByDescending(g => g.DecompPercent + g.PcPortPercent)
                .ThenBy(g => g.DisplayTitle, StringComparer.OrdinalIgnoreCase),
            _ => _sortAscending
                ? source.OrderBy(g => g.DisplayTitle, StringComparer.OrdinalIgnoreCase)
                : source.OrderByDescending(g => g.DisplayTitle, StringComparer.OrdinalIgnoreCase)
        };

    private static int GetStatusSortRank(GameWorkStatus status, bool workingFirst)
        => status switch
        {
            GameWorkStatus.Untouched => 2,
            GameWorkStatus.Working => workingFirst ? 0 : 1,
            GameWorkStatus.Finished => workingFirst ? 1 : 0,
            _ => 2
        };

    private Control BuildGameCard(UnifiedGameEntry entry)
    {
        string accentHex = GameLibraryService.GetPlatformAccentHex(entry.Platform);

        Control coverVisual = BuildCoverVisual(entry, accentHex);

        var titleText = new TextBlock
        {
            Text = entry.DisplayTitle,
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = ParseBrush("#F8FAFC", "#F8FAFC"),
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            LineHeight = 16,
            MinHeight = 32
        };

        var decompSlot = new Grid
        {
            Width = 150.0,
            Height = 11.0,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        if (entry.HasSourceLeakReference)
        {
            decompSlot.Children.Add(new TextBlock
            {
                Text = "source leak",
                FontSize = 9,
                FontWeight = FontWeight.Light,
                LetterSpacing = 0.8,
                LineHeight = 11,
                Foreground = ParseBrush("#64B89A", "#64B89A"),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            ToolTip.SetTip(decompSlot, $"Source Leak Reference: {entry.SourceLeakReference!.Title}");
        }
        else if (entry.HasByteMatchReference && entry.Snapshot is null)
        {
            decompSlot.Children.Add(new TextBlock
            {
                Text = "byte-match",
                FontSize = 9,
                FontWeight = FontWeight.Light,
                LetterSpacing = 0.8,
                LineHeight = 11,
                Foreground = ParseBrush("#64B89A", "#64B89A"),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            ToolTip.SetTip(decompSlot, $"Byte-Match Reference: {entry.ByteMatchReference!.Title}");
        }
        else
        {
            Border decompBar = BuildProgressBar(entry.DecompPercent, "#10B981", $"Decomp: {entry.DecompPercent:0.0}%");
            decompBar.VerticalAlignment = VerticalAlignment.Center;
            decompSlot.Children.Add(decompBar);
        }

        var pcPortSlot = new Grid
        {
            Width = 150.0,
            Height = 11.0,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        if (entry.IsNativePc)
        {
            pcPortSlot.Children.Add(new TextBlock
            {
                Text = "native",
                FontSize = 9,
                FontWeight = FontWeight.Light,
                LetterSpacing = 0.8,
                LineHeight = 11,
                Foreground = ParseBrush("#7899C2", "#7899C2"),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            ToolTip.SetTip(pcPortSlot, "Native PC");
        }
        else if (entry.Snapshot is null && entry.HasExternalPcPort)
        {
            string portLabel = entry.ExternalPcPortName!.Trim().ToLowerInvariant();
            pcPortSlot.Children.Add(new TextBlock
            {
                Text = portLabel,
                FontSize = 9,
                FontWeight = FontWeight.Light,
                LetterSpacing = 0.8,
                LineHeight = 11,
                Foreground = ParseBrush("#7899C2", "#7899C2"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            ToolTip.SetTip(pcPortSlot, $"PC Port: {entry.ExternalPcPortName}");
        }
        else
        {
            Border pcPortBar = BuildProgressBar(entry.PcPortPercent, "#3B82F6", $"PC Port: {entry.PcPortPercent:0.0}%");
            pcPortBar.VerticalAlignment = VerticalAlignment.Center;
            pcPortSlot.Children.Add(pcPortBar);
        }

        var barsPanel = new StackPanel
        {
            Spacing = 2,
            Margin = new Thickness(0, 2, 0, 0),
            Children =
            {
                decompSlot,
                pcPortSlot
            }
        };

        var footerChildren = new StackPanel
        {
            Spacing = 6,
            Margin = new Thickness(10, 9, 10, 10),
            Children = { titleText, barsPanel }
        };

        var cardContent = new StackPanel
        {
            Spacing = 0,
            Children =
            {
                coverVisual,
                footerChildren
            }
        };

        var surface = new Border
        {
            Classes = { "gameCoverSurface" },
            Margin = new Thickness(1),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(9),
            ClipToBounds = true,
            Child = cardContent
        };

        var frame = new Border
        {
            Classes = { "gameCoverFrame" },
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            IsHitTestVisible = false
        };

        if (entry.IsRomDisconnected)
        {
            surface.Classes.Add("disconnected");
            frame.Classes.Add("disconnected");
        }

        var btn = new Button
        {
            Classes = { "gameCoverCardBtn" },
            Width = CardWidth,
            Margin = new Thickness(0, 0, 14, 16),
            Content = new Panel { Children = { surface, frame } },
            ContextMenu = BuildCardContextMenu(entry)
        };
        ToolTip.SetTip(btn, BuildCardTooltip(entry));
        btn.Click += (_, _) => GameOpened?.Invoke(entry, GameDetailWorkspaceView.TabInfo);
        return btn;
    }

    private Control BuildCoverVisual(UnifiedGameEntry entry, string accentHex)
    {
        var container = new Grid
        {
            Width = CoverWidth,
            Height = CoverHeight,
            ClipToBounds = true,
            Background = ParseBrush("#0D1018", "#0D1018")
        };

        Bitmap? bmp = null;
        if (entry.HasCoverImage && _metadataService is not null)
        {
            bmp = _synchronousImageDecode
                ? _metadataService.LoadCachedBitmap(entry.CoverImagePath, decodeWidth: 340)
                : _metadataService.TryGetMemoryCachedBitmap(entry.CoverImagePath, decodeWidth: 340);
        }

        if (bmp is not null)
        {
            var img = new Image
            {
                Source = bmp,
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapInterpolationMode(img, BitmapInterpolationMode.HighQuality);
            container.Children.Add(img);
        }
        else
        {
            Color accentColor = Color.TryParse(accentHex, out Color parsed) ? parsed : Color.Parse("#38BDF8");
            var grad = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(65, accentColor.R, accentColor.G, accentColor.B), 0),
                    new GradientStop(Color.Parse("#121521"), 0.55),
                    new GradientStop(Color.Parse("#0B0D14"), 1.0)
                }
            };

            string initials = BuildMonogram(entry.DisplayTitle);
            var fallbackGrid = new Grid
            {
                Background = grad,
                Children =
                {
                    new StackPanel
                    {
                        VerticalAlignment = VerticalAlignment.Center,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(14, 24, 14, 14),
                        Spacing = 8,
                        Children =
                        {
                            new Border
                            {
                                Width = 52,
                                Height = 52,
                                CornerRadius = new CornerRadius(12),
                                Background = new SolidColorBrush(Color.FromArgb(40, accentColor.R, accentColor.G, accentColor.B)),
                                BorderBrush = new SolidColorBrush(Color.FromArgb(110, accentColor.R, accentColor.G, accentColor.B)),
                                BorderThickness = new Thickness(1),
                                HorizontalAlignment = HorizontalAlignment.Center,
                                Child = new TextBlock
                                {
                                    Text = initials,
                                    FontSize = 18,
                                    FontWeight = FontWeight.ExtraBold,
                                    Foreground = ParseBrush("#E2E8F0", "#E2E8F0"),
                                    HorizontalAlignment = HorizontalAlignment.Center,
                                    VerticalAlignment = VerticalAlignment.Center
                                }
                            },
                            new TextBlock
                            {
                                Text = entry.DisplayTitle,
                                FontSize = 12,
                                FontWeight = FontWeight.Bold,
                                Foreground = ParseBrush("#CBD5E1", "#CBD5E1"),
                                TextAlignment = TextAlignment.Center,
                                TextWrapping = TextWrapping.Wrap,
                                MaxLines = 3,
                                TextTrimming = TextTrimming.CharacterEllipsis
                            }
                        }
                    }
                }
            };
            container.Children.Add(fallbackGrid);

            if (entry.HasCoverImage
                && !string.IsNullOrWhiteSpace(entry.CoverImagePath)
                && _metadataService is not null
                && !_synchronousImageDecode)
            {
                var asyncImg = new Image
                {
                    IsVisible = false,
                    Stretch = Stretch.UniformToFill,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                RenderOptions.SetBitmapInterpolationMode(asyncImg, BitmapInterpolationMode.HighQuality);
                container.Children.Add(asyncImg);
                _pendingCoverDecodes.Add((entry.CoverImagePath, asyncImg, fallbackGrid));
            }
        }

        if (entry.IsPublishedOnGitHub)
        {
            bool playable = entry.IsPlayableOnGitHub;
            var starPath = new Avalonia.Controls.Shapes.Path
            {
                Name = "PublishedStarIcon",
                Width = 18,
                Height = 18,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                StrokeJoin = PenLineJoin.Round,
                Fill = playable ? ParseBrush("#FACC15", "#FACC15") : Brushes.Transparent,
                Stroke = playable ? ParseBrush("#FEF08A", "#FEF08A") : ParseBrush("#FACC15", "#FACC15"),
                StrokeThickness = playable ? 1.2 : 2.0,
                Data = Geometry.Parse("M 12,2 L 15.09,8.26 L 22,9.27 L 17,14.14 L 18.18,21.02 L 12,17.77 L 5.82,21.02 L 7,14.14 L 2,9.27 L 8.91,8.26 Z"),
                Effect = new DropShadowEffect
                {
                    BlurRadius = 5,
                    Opacity = 0.9,
                    Color = Colors.Black,
                    OffsetX = 0,
                    OffsetY = 1
                }
            };

            var starBadge = new Grid
            {
                Name = "PublishedStarBadge",
                Tag = playable ? "solid-gold-star" : "hollow-gold-star",
                Width = 20,
                Height = 20,
                Margin = new Thickness(7, 7, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Background = Brushes.Transparent,
                Children = { starPath }
            };
            ToolTip.SetTip(
                starBadge,
                playable
                    ? $"Finished · Published on GitHub\n{entry.PublishedRepo!.RepoUrl}\nRight-click card or open Info to mark Working"
                    : $"Working · Published on GitHub\n{entry.PublishedRepo!.RepoUrl}\nRight-click card or open Info to declare Finished");
            container.Children.Add(starBadge);
        }

        if (entry.IsRomDisconnected)
        {
            var discPill = new Border
            {
                Background = ParseBrush("#DC7F1D1D", "#DC7F1D1D"),
                BorderBrush = ParseBrush("#EF4444", "#EF4444"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 2),
                Margin = new Thickness(0, 8, 8, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock
                {
                    Text = "MISSING",
                    FontSize = 9,
                    FontWeight = FontWeight.ExtraBold,
                    Foreground = ParseBrush("#FEE2E2", "#FEE2E2")
                }
            };
            container.Children.Add(discPill);
        }

        return container;
    }

    private ContextMenu BuildCardContextMenu(UnifiedGameEntry entry)
    {
        var menu = new ContextMenu();

        MenuItem MakeNavItem(string header, string tab)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => GameOpened?.Invoke(entry, tab);
            return mi;
        }

        menu.Items.Add(MakeNavItem("Open Info", GameDetailWorkspaceView.TabInfo));
        menu.Items.Add(MakeNavItem("Open Decomp", GameDetailWorkspaceView.TabDecomp));
        menu.Items.Add(MakeNavItem("Open PC Port", GameDetailWorkspaceView.TabPcPort));
        menu.Items.Add(MakeNavItem("Open Mods", GameDetailWorkspaceView.TabMods));
        menu.Items.Add(new Separator());

        if (entry.IsPublishedOnGitHub)
        {
            bool targetFinished = !entry.IsPlayableOnGitHub;
            var statusToggleItem = new MenuItem
            {
                Header = entry.IsPlayableOnGitHub ? "☆ Mark as Working" : "★ Declare Finished"
            };
            statusToggleItem.Click += (_, _) => SetFinishedRequested?.Invoke(entry, targetFinished);
            menu.Items.Add(statusToggleItem);
            menu.Items.Add(new Separator());
        }

        var scrapeItem = new MenuItem { Header = "Scrape Art & Info" };
        scrapeItem.Click += (_, _) => ScrapeSingleRequested?.Invoke(entry);
        menu.Items.Add(scrapeItem);

        var uploadItem = new MenuItem { Header = "Upload Custom Cover…" };
        uploadItem.Click += (_, _) => _ = UploadCustomCoverInteractiveAsync(entry);
        menu.Items.Add(uploadItem);

        if (entry.Snapshot is not null || entry.Mods.Count > 0 || entry.CommunityPort is not null)
        {
            var openLocItem = new MenuItem { Header = "Open Folder in Explorer" };
            openLocItem.Click += (_, _) => OpenLocationRequested?.Invoke(entry);
            menu.Items.Add(openLocItem);
        }

        return menu;
    }

    private async Task UploadCustomCoverInteractiveAsync(UnifiedGameEntry entry)
    {
        try
        {
            TopLevel? top = TopLevel.GetTopLevel(this);
            if (top?.StorageProvider is null) return;

            IReadOnlyList<IStorageFile> picked = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = $"Choose Cover Image for {entry.DisplayTitle} (2:3 recommended)",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Image Files") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp"] }
                ]
            });
            if (picked.Count == 0) return;

            string? path = picked[0].TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path))
            {
                CustomCoverUploaded?.Invoke(entry, path);
            }
        }
        catch
        {
        }
    }

    private static Border BuildProgressBar(double percent, string fillHex, string tooltip)
    {
        const double barWidth = 150.0;
        double clamped = Math.Clamp(percent, 0.0, 100.0);
        double fillWidth = clamped <= 0.0 ? 0.0 : Math.Clamp(barWidth * (clamped / 100.0), 3.0, barWidth);

        var track = new Border
        {
            Width = barWidth,
            Height = 4.5,
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = ParseBrush("#1E2332", "#1E2332"),
            CornerRadius = new CornerRadius(2.25),
            ClipToBounds = true,
            Child = new Border
            {
                Width = fillWidth,
                Height = 4.5,
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = ParseBrush(fillHex, fillHex),
                CornerRadius = new CornerRadius(2.25)
            }
        };
        ToolTip.SetTip(track, tooltip);
        return track;
    }

    private static string BuildCardTooltip(UnifiedGameEntry entry)
    {
        var parts = new List<string> { entry.DisplayTitle };
        if (!string.IsNullOrWhiteSpace(entry.Metadata?.Developer))
        {
            parts.Add($"Developer: {entry.Metadata.Developer}");
        }
        if (!string.IsNullOrWhiteSpace(entry.Metadata?.ReleaseYear))
        {
            parts.Add($"Year: {entry.Metadata.ReleaseYear}");
        }
        if (entry.HasSourceLeakReference)
        {
            parts.Add($"Source Leak: {entry.SourceLeakReference!.Title}");
        }
        else if (entry.HasByteMatchReference && entry.Snapshot is null)
        {
            parts.Add($"Decomp: Byte-Match ({entry.ByteMatchReference!.Title})");
        }
        else if (entry.HasDecomp)
        {
            parts.Add($"Decomp: {entry.DecompPercent:0.0}%");
        }
        if (entry.HasPcPort)
        {
            if (entry.IsNativePc)
            {
                parts.Add("Native PC");
            }
            else if (entry.Snapshot is null && entry.HasExternalPcPort)
            {
                parts.Add($"PC Port: {entry.ExternalPcPortName}");
            }
            else
            {
                parts.Add($"PC Port: {entry.PcPortPercent:0.0}%");
            }
        }
        if (entry.HasMods)
        {
            parts.Add($"Mods: {entry.Mods.Count}");
        }
        if (entry.IsPublishedOnGitHub)
        {
            string pubStatus = entry.IsPlayableOnGitHub ? "Finished ★" : "Working ☆";
            parts.Add($"GitHub: sheeshfr-mods/{entry.PublishedRepo!.RepoName} ({pubStatus})");
            parts.Add($"Unified Folder: Published/{entry.PublishedRepo.RepoName}");
        }
        return string.Join("\n", parts);
    }

    private static string BuildMonogram(string title)
    {
        string clean = SteamGridDbService.CleanTitleForSearch(title);
        if (string.IsNullOrWhiteSpace(clean)) clean = title;
        if (string.IsNullOrWhiteSpace(clean)) return "G";
        string[] words = clean.Split([' ', '-', ':', '_'], StringSplitOptions.RemoveEmptyEntries)
            .Select(w => new string(w.Where(char.IsLetterOrDigit).ToArray()))
            .Where(w => w.Length > 0)
            .ToArray();
        if (words.Length == 0) return "G";
        if (words.Length == 1)
        {
            return words[0].Length >= 2
                ? words[0][..2].ToUpperInvariant()
                : words[0].ToUpperInvariant();
        }
        return string.Concat(words.Take(2).Select(w => char.ToUpperInvariant(w[0])));
    }

    private void OnSearchTextChanged(object? sender, TextChangedEventArgs e)
    {
        _searchQuery = SearchBox?.Text ?? "";
        _lastRenderSignature = null;
        RenderCards();
    }

    private void OnSortButtonClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string mode })
        {
            ToggleSortMode(mode);
        }
    }

    private void OnMissingDepsBannerClicked(object? sender, RoutedEventArgs e)
        => OpenToolchainRequested?.Invoke(_missingDepsTargetScope);

    private void OnEmptyConnectGamesClicked(object? sender, RoutedEventArgs e)
        => ConnectGameRequested?.Invoke();

    private void OnEmptyOpenToolchainClicked(object? sender, RoutedEventArgs e)
        => OpenToolchainRequested?.Invoke("shared");

    private static IBrush ParseBrush(string hex, string fallback)
    {
        try { return new SolidColorBrush(Color.Parse(hex)); }
        catch { return new SolidColorBrush(Color.Parse(fallback)); }
    }
}
