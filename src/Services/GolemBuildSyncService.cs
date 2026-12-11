using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using DecompObserver.Models;
using Golem.Sync;

namespace DecompObserver.Services;

public sealed class GolemBuildSyncService : IDisposable
{
    private readonly WorkspaceRegistryService _registry;
    private readonly GameMetadataService _metadataService;
    private readonly GolemSyncClient _client;
    private readonly GolemSyncServer _server;
    private readonly LanDiscoveryService _discovery;
    private readonly object _projectsLock = new();
    private readonly object _catalogLock = new();
    private readonly CancellationTokenSource _reverseCts = new();
    private readonly SemaphoreSlim _reverseWake = new(0, 1);
    private readonly ConcurrentDictionary<string, (string CatalogSig, DateTime LastPushUtc)> _peerCatalogState = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _peerArtSent = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _handledRequestIds = new(StringComparer.OrdinalIgnoreCase);
    private List<ResolvedProjectRecord> _projects = [];
    private List<UnifiedGameEntry> _unifiedGames = [];
    private List<CatalogGameItem>? _cachedCatalog;
    private DateTime _cachedCatalogUtc;
    private Task? _reverseLoopTask;
    private bool _started;
    private bool _disposed;

    public event Action? PeersChanged;
    public event Action<string>? ActivityLog;
    public event Action<BugBundleUploadResult>? BugBundleReceived;
    public event Action<SaveSyncResponse>? SaveSynced;

    public bool IsServerRunning => _server.IsRunning;
    public string? ServerError => _server.LastError;
    public int ListenPort => _server.ListenPort;
    public GolemSyncClient Client => _client;

    public GolemBuildSyncService(WorkspaceRegistryService registry, GameMetadataService metadataService)
    {
        _registry = registry;
        _metadataService = metadataService;
        HandheldSyncSettings cfg = _registry.LoadConfigReadOnly().HandheldSync ?? new HandheldSyncSettings();
        int listenPort = cfg.ListenPort > 0 ? cfg.ListenPort : GolemSyncDefaults.DefaultBuildPort;

        _client = new GolemSyncClient();
        _server = GolemSyncServer.CreateBuildServer(
            listenPort,
            BuildAnnouncement,
            ResolveSaveLocation,
            HandleIncomingBugBundleAsync,
            BuildCatalog,
            ResolveArtworkPath,
            BuildRcZipForDownloadAsync,
            ResolveRomForDownload,
            ResolvePlayUpdateManifest,
            ResolvePlayUpdatePackage);

        _discovery = new LanDiscoveryService(BuildAnnouncement);

        _discovery.PeersChanged += () =>
        {
            SignalReverseSyncWake();
            PeersChanged?.Invoke();
        };
        _server.ActivityLog += msg => ActivityLog?.Invoke(msg);
        _server.SaveSynced += resp => SaveSynced?.Invoke(resp);
        _server.BugBundleReceived += res => BugBundleReceived?.Invoke(res);
    }

    private void SignalReverseSyncWake()
    {
        if (_disposed) return;
        try
        {
            if (_reverseWake.CurrentCount == 0)
            {
                _reverseWake.Release();
            }
        }
        catch
        {
        }
    }

    public void UpdateProjects(List<ResolvedProjectRecord> projects, List<UnifiedGameEntry>? unifiedGames = null)
    {
        lock (_projectsLock)
        {
            _projects = projects.ToList();
            if (unifiedGames is not null)
            {
                _unifiedGames = unifiedGames.ToList();
            }
        }
        lock (_catalogLock)
        {
            _cachedCatalog = null;
        }
        _ = Task.Run(() =>
        {
            try
            {
                BuildCatalog();
            }
            catch
            {
            }
            SignalReverseSyncWake();
        });
    }

    public async Task StartAsync()
    {
        if (_started || _disposed) return;
        _started = true;

        HandheldSyncSettings cfg = _registry.LoadConfigReadOnly().HandheldSync ?? new HandheldSyncSettings();
        if (cfg.EnableLanReceiver)
        {
            await _server.StartAsync().ConfigureAwait(false);
        }
        _discovery.Start();
        _reverseLoopTask ??= Task.Run(() => ReverseSyncLoopAsync(_reverseCts.Token));
        SignalReverseSyncWake();
    }

    public IReadOnlyList<PeerAnnouncement> GetPlayPeers()
        => _discovery.GetPeers()
            .Where(p => string.Equals(p.Role, "play", StringComparison.OrdinalIgnoreCase))
            .ToList();

    public Task RefreshDiscoveryAsync() => _discovery.SendImmediateAnnounceAsync(requestReplies: true);

    public string GetDeviceAlias()
    {
        HandheldSyncSettings cfg = _registry.LoadConfigReadOnly().HandheldSync ?? new HandheldSyncSettings();
        return string.IsNullOrWhiteSpace(cfg.DeviceAlias) ? Environment.MachineName : cfg.DeviceAlias.Trim();
    }

    private PeerAnnouncement BuildAnnouncement() => new()
    {
        Alias = GetDeviceAlias(),
        Role = "build",
        HttpPort = _server.ListenPort,
        DeveloperMode = false
    };

    public ResolvedProjectRecord? FindProjectByIdOrTitle(string? gameId, string? gameTitle = null)
    {
        lock (_projectsLock)
        {
            if (!string.IsNullOrWhiteSpace(gameId))
            {
                ResolvedProjectRecord? bySlug = _projects.FirstOrDefault(p =>
                    string.Equals(SyncPathHelper.SlugifyGameId(p.Snapshot.Title), gameId, StringComparison.OrdinalIgnoreCase));
                if (bySlug is not null) return bySlug;
            }
            if (!string.IsNullOrWhiteSpace(gameTitle))
            {
                ResolvedProjectRecord? byTitle = _projects.FirstOrDefault(p =>
                    string.Equals(p.Snapshot.Title, gameTitle, StringComparison.OrdinalIgnoreCase));
                if (byTitle is not null) return byTitle;
            }
            return null;
        }
    }

    public UnifiedGameEntry? FindUnifiedByIdOrTitle(string? gameId, string? gameTitle = null)
    {
        lock (_projectsLock)
        {
            if (!string.IsNullOrWhiteSpace(gameId))
            {
                UnifiedGameEntry? bySlug = _unifiedGames.FirstOrDefault(g =>
                    string.Equals(SyncPathHelper.SlugifyGameId(g.RawTitle), gameId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(SyncPathHelper.SlugifyGameId(g.DisplayTitle), gameId, StringComparison.OrdinalIgnoreCase));
                if (bySlug is not null) return bySlug;
            }
            if (!string.IsNullOrWhiteSpace(gameTitle))
            {
                UnifiedGameEntry? byTitle = _unifiedGames.FirstOrDefault(g =>
                    string.Equals(g.RawTitle, gameTitle, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(g.DisplayTitle, gameTitle, StringComparison.OrdinalIgnoreCase));
                if (byTitle is not null) return byTitle;
            }
            return null;
        }
    }

    public GameMetadataPayload? BuildMetadataPayload(UnifiedGameEntry? entry, ResolvedProjectRecord? proj)
    {
        GameMetadataRecord? rec = entry?.Metadata;
        if (rec is null)
        {
            string title = proj?.Snapshot.Title ?? entry?.RawTitle ?? "";
            if (!string.IsNullOrWhiteSpace(title))
            {
                rec = _metadataService.Get(GameLibraryService.BuildGameKey(title));
            }
        }

        string fallbackTitle = proj?.Snapshot.Title ?? entry?.RawTitle ?? "";
        if (rec is null && string.IsNullOrWhiteSpace(fallbackTitle)) return null;

        return new GameMetadataPayload
        {
            DisplayTitle = !string.IsNullOrWhiteSpace(rec?.DisplayTitle) ? rec!.DisplayTitle : fallbackTitle,
            PlatformLabel = !string.IsNullOrWhiteSpace(rec?.PlatformLabel) ? rec!.PlatformLabel : (proj?.Platform ?? entry?.Platform ?? "").ToUpperInvariant(),
            ReleaseDate = rec?.ReleaseDate,
            ReleaseYear = rec?.ReleaseYear,
            Developer = rec?.Developer,
            Publisher = rec?.Publisher,
            Genre = rec?.Genre,
            Summary = rec?.Summary,
            Notes = rec?.Notes,
            WikipediaUrl = rec?.WikipediaUrl
        };
    }

    public (string? CoverPath, string? HeroPath) ResolveArtworkPaths(UnifiedGameEntry? entry, ResolvedProjectRecord? proj)
    {
        string? cover = entry?.CoverImagePath;
        string? hero = entry?.HeroImagePath;
        if ((string.IsNullOrWhiteSpace(cover) || string.IsNullOrWhiteSpace(hero)) && (proj is not null || entry is not null))
        {
            string title = proj?.Snapshot.Title ?? entry?.RawTitle ?? "";
            GameMetadataRecord? rec = _metadataService.Get(GameLibraryService.BuildGameKey(title));
            if (rec is not null)
            {
                cover ??= _metadataService.ResolveMediaPath(rec.CoverFileName);
                hero ??= _metadataService.ResolveMediaPath(rec.HeroFileName);
            }
        }
        return (cover, hero);
    }

    public List<CatalogGameItem> BuildCatalog()
    {
        lock (_catalogLock)
        {
            if (_cachedCatalog is not null && (DateTime.UtcNow - _cachedCatalogUtc) < TimeSpan.FromSeconds(8))
            {
                return _cachedCatalog.ToList();
            }

            List<ResolvedProjectRecord> projCopy;
            List<UnifiedGameEntry> unifiedCopy;
            lock (_projectsLock)
            {
                projCopy = _projects.ToList();
                unifiedCopy = _unifiedGames.ToList();
            }

            var catalog = new List<CatalogGameItem>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (UnifiedGameEntry entry in unifiedCopy)
            {
                try
                {
                    ResolvedProjectRecord? proj = entry.Project ?? FindProjectByIdOrTitle(null, entry.RawTitle);
                    string title = proj?.Snapshot.Title ?? entry.RawTitle;
                    if (string.IsNullOrWhiteSpace(title)) continue;

                    string gameId = SyncPathHelper.SlugifyGameId(title);
                    if (!seenIds.Add(gameId)) continue;

                    string? portDir = proj?.Snapshot.PcPortDir ?? entry.Snapshot?.PcPortDir;
                    PortTargetDiscovery targets = !string.IsNullOrWhiteSpace(portDir)
                        ? ReleaseBundlePacker.DiscoverPortTargets(portDir)
                        : new PortTargetDiscovery();

                    bool isNativePc = entry.IsNativePc;
                    string? nativeExe = isNativePc ? ResolveNativePcExe(proj, entry) : null;
                    bool hasFinishedPort = (entry.PcPortComplete || targets.HasAnyBinary) && targets.HasAnyBinary;
                    bool hasNativePcOption = isNativePc && !string.IsNullOrWhiteSpace(nativeExe);

                    if (!hasFinishedPort && !hasNativePcOption)
                    {
                        continue;
                    }

                    string? romPath = !isNativePc ? (proj?.RomFilePath ?? entry.Snapshot?.RomFilePath) : null;
                    bool hasRom = !string.IsNullOrWhiteSpace(romPath) && File.Exists(romPath);
                    long romSize = hasRom ? new FileInfo(romPath!).Length : 0;

                    (string? coverPath, string? heroPath) = ResolveArtworkPaths(entry, proj);
                    GameMetadataPayload? meta = BuildMetadataPayload(entry, proj);
                    PortVersionInfo portVer = PortVersionService.EnsureAutoVersioned(portDir, targets);
                    string binaryHash = PortVersionService.ComputeBinaryFingerprint(targets);
                    SaveRevisionState saveRev = !string.IsNullOrWhiteSpace(portDir)
                        ? SaveRevisionTracker.RefreshAndGetState(
                            Path.Combine(portDir, "userdata", "memcard"),
                            Path.Combine(portDir, "userdata", "save_revision.json"),
                            gameId,
                            "Golem")
                        : new SaveRevisionState { GameId = gameId };

                    catalog.Add(new CatalogGameItem
                    {
                        GameId = gameId,
                        GameKey = entry.GameKey,
                        Title = title,
                        DisplayTitle = !string.IsNullOrWhiteSpace(meta?.DisplayTitle) ? meta!.DisplayTitle! : title,
                        Platform = entry.Platform,
                        PortVersion = portVer.Version,
                        PortVersionNotes = string.IsNullOrWhiteSpace(portVer.Notes) ? null : portVer.Notes,
                        PortBinaryHash = binaryHash,
                        SaveRevision = saveRev.Revision,
                        SaveCompositeSha256 = saveRev.CompositeSha256,
                        IsNativePc = isNativePc,
                        HasLinuxBinary = !string.IsNullOrWhiteSpace(targets.LinuxExePath),
                        HasWindowsBinary = !string.IsNullOrWhiteSpace(targets.WindowsExePath) || !string.IsNullOrWhiteSpace(nativeExe),
                        HasRom = hasRom,
                        RomFileName = hasRom ? Path.GetFileName(romPath) : null,
                        RomSizeBytes = romSize,
                        ModFolders = targets.ModFolders,
                        HasCoverArt = !string.IsNullOrWhiteSpace(coverPath) && File.Exists(coverPath),
                        HasHeroArt = !string.IsNullOrWhiteSpace(heroPath) && File.Exists(heroPath),
                        Metadata = meta
                    });
                }
                catch (Exception ex)
                {
                    ActivityLog?.Invoke($"Skipped catalog entry '{entry.RawTitle}': {ex.Message}");
                }
            }

            // Also cover any built console project if unified list wasn't built yet
            foreach (ResolvedProjectRecord proj in projCopy)
            {
                try
                {
                    string gameId = SyncPathHelper.SlugifyGameId(proj.Snapshot.Title);
                    if (seenIds.Contains(gameId)) continue;
                    string? portDir = proj.Snapshot.PcPortDir;
                    PortTargetDiscovery targets = !string.IsNullOrWhiteSpace(portDir)
                        ? ReleaseBundlePacker.DiscoverPortTargets(portDir)
                        : new PortTargetDiscovery();
                    if (!targets.HasAnyBinary) continue;

                    seenIds.Add(gameId);
                    bool hasRom = !string.IsNullOrWhiteSpace(proj.RomFilePath) && File.Exists(proj.RomFilePath);
                    (string? coverPath, string? heroPath) = ResolveArtworkPaths(null, proj);
                    GameMetadataPayload? meta = BuildMetadataPayload(null, proj);
                    PortVersionInfo portVer = PortVersionService.EnsureAutoVersioned(portDir, targets);
                    string binaryHash = PortVersionService.ComputeBinaryFingerprint(targets);
                    SaveRevisionState saveRev = !string.IsNullOrWhiteSpace(portDir)
                        ? SaveRevisionTracker.RefreshAndGetState(
                            Path.Combine(portDir, "userdata", "memcard"),
                            Path.Combine(portDir, "userdata", "save_revision.json"),
                            gameId,
                            "Golem")
                        : new SaveRevisionState { GameId = gameId };

                    catalog.Add(new CatalogGameItem
                    {
                        GameId = gameId,
                        GameKey = GameLibraryService.BuildGameKey(proj.Snapshot.Title),
                        Title = proj.Snapshot.Title,
                        DisplayTitle = !string.IsNullOrWhiteSpace(meta?.DisplayTitle) ? meta!.DisplayTitle! : proj.Snapshot.Title,
                        Platform = proj.Snapshot.PlatformId,
                        PortVersion = portVer.Version,
                        PortVersionNotes = string.IsNullOrWhiteSpace(portVer.Notes) ? null : portVer.Notes,
                        PortBinaryHash = binaryHash,
                        SaveRevision = saveRev.Revision,
                        SaveCompositeSha256 = saveRev.CompositeSha256,
                        IsNativePc = string.Equals(proj.Snapshot.PlatformId, "pc", StringComparison.OrdinalIgnoreCase),
                        HasLinuxBinary = !string.IsNullOrWhiteSpace(targets.LinuxExePath),
                        HasWindowsBinary = !string.IsNullOrWhiteSpace(targets.WindowsExePath),
                        HasRom = hasRom,
                        RomFileName = hasRom ? Path.GetFileName(proj.RomFilePath) : null,
                        RomSizeBytes = hasRom ? new FileInfo(proj.RomFilePath!).Length : 0,
                        ModFolders = targets.ModFolders,
                        HasCoverArt = !string.IsNullOrWhiteSpace(coverPath) && File.Exists(coverPath),
                        HasHeroArt = !string.IsNullOrWhiteSpace(heroPath) && File.Exists(heroPath),
                        Metadata = meta
                    });
                }
                catch (Exception ex)
                {
                    ActivityLog?.Invoke($"Skipped project '{proj.Snapshot.Title}': {ex.Message}");
                }
            }

            List<CatalogGameItem> sorted = catalog.OrderBy(c => c.DisplayTitle, StringComparer.OrdinalIgnoreCase).ToList();
            _cachedCatalog = sorted;
            _cachedCatalogUtc = DateTime.UtcNow;
            return sorted.ToList();
        }
    }

    private string? ResolveArtworkPath(string gameId, string kind)
    {
        UnifiedGameEntry? entry = FindUnifiedByIdOrTitle(gameId);
        ResolvedProjectRecord? proj = FindProjectByIdOrTitle(gameId);
        (string? cover, string? hero) = ResolveArtworkPaths(entry, proj);
        return kind.Equals("hero", StringComparison.OrdinalIgnoreCase) ? hero : cover;
    }

    private async Task<string?> BuildRcZipForDownloadAsync(string gameId, CancellationToken ct)
    {
        UnifiedGameEntry? entry = FindUnifiedByIdOrTitle(gameId);
        ResolvedProjectRecord? proj = entry?.Project ?? FindProjectByIdOrTitle(gameId);
        if (proj is null && entry is null) return null;

        string title = proj?.Snapshot.Title ?? entry!.RawTitle;
        string platform = proj?.Snapshot.PlatformId ?? entry!.Platform;
        string? portDir = proj?.Snapshot.PcPortDir ?? entry?.Snapshot?.PcPortDir;
        string? romPath = proj?.RomFilePath ?? entry?.Snapshot?.RomFilePath;
        string? nativeExe = string.Equals(platform, "pc", StringComparison.OrdinalIgnoreCase)
            ? ResolveNativePcExe(proj, entry)
            : null;

        (string? cover, string? hero) = ResolveArtworkPaths(entry, proj);
        GameMetadataPayload? meta = BuildMetadataPayload(entry, proj);
        PortVersionInfo portVer = PortVersionService.LoadOrDefault(portDir);

        string tmpZip = Path.Combine(Path.GetTempPath(), $"golem_dl_{SyncPathHelper.SanitizeSegment(gameId)}_{Guid.NewGuid():N}.zip");
        string version = PortVersionService.FormatDisplay(portVer.Version);

        await ReleaseBundlePacker.PackRcBundleAsync(
            title,
            platform,
            portDir,
            romPath,
            version,
            GetDeviceAlias(),
            tmpZip,
            includeMods: true,
            metadata: meta,
            coverImagePath: cover,
            heroImagePath: hero,
            nativeExePath: nativeExe,
            portVersion: portVer.Version,
            versionNotes: portVer.Notes,
            ct: ct).ConfigureAwait(false);

        return tmpZip;
    }

    private (string Path, string FileName, string Platform, string Sha256)? ResolveRomForDownload(string gameId)
    {
        UnifiedGameEntry? entry = FindUnifiedByIdOrTitle(gameId);
        ResolvedProjectRecord? proj = entry?.Project ?? FindProjectByIdOrTitle(gameId);
        string? romPath = proj?.RomFilePath ?? entry?.Snapshot?.RomFilePath;
        if (string.IsNullOrWhiteSpace(romPath) || !File.Exists(romPath)) return null;

        string platform = proj?.Snapshot.PlatformId ?? entry?.Platform ?? "other";
        string sha = SyncPathHelper.ComputeSha256(romPath);
        return (romPath, Path.GetFileName(romPath), platform, sha);
    }

    private static string? ResolveNativePcExe(ResolvedProjectRecord? proj, UnifiedGameEntry? entry)
    {
        string? romPath = proj?.RomFilePath ?? entry?.Snapshot?.RomFilePath;
        if (!string.IsNullOrWhiteSpace(romPath) && File.Exists(romPath) && romPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return romPath;
        }
        string? installDir = proj?.PcInstallDir ?? entry?.Snapshot?.PcInstallDir;
        if (!string.IsNullOrWhiteSpace(installDir) && Directory.Exists(installDir))
        {
            return Directory.EnumerateFiles(installDir, "*.exe", SearchOption.TopDirectoryOnly).FirstOrDefault();
        }
        return null;
    }

    public List<(ResolvedProjectRecord Project, SaveConflictRecord Conflict)> ListAllPcSaveConflicts()
    {
        var results = new List<(ResolvedProjectRecord, SaveConflictRecord)>();
        List<ResolvedProjectRecord> snapshot;
        lock (_projectsLock)
        {
            snapshot = _projects.ToList();
        }

        foreach (ResolvedProjectRecord proj in snapshot)
        {
            string? portDir = proj.Snapshot.PcPortDir;
            if (string.IsNullOrWhiteSpace(portDir) || !Directory.Exists(portDir)) continue;
            string staging = Path.Combine(portDir, "userdata", "saves_staging");
            foreach (SaveConflictRecord c in SaveStagingManager.ListPendingConflicts(staging))
            {
                results.Add((proj, c));
            }
        }
        return results;
    }

    private SaveLocationInfo? ResolveSaveLocation(string gameId)
    {
        ResolvedProjectRecord? proj = FindProjectByIdOrTitle(gameId);
        string? portDir = proj?.Snapshot.PcPortDir;
        if (proj is null || string.IsNullOrWhiteSpace(portDir))
        {
            return null;
        }

        return new SaveLocationInfo(
            Path.Combine(portDir, "userdata", "memcard"),
            Path.Combine(portDir, "userdata", "saves_staging"),
            Path.Combine(portDir, "userdata", "saves_backup"),
            Path.Combine(portDir, "userdata", "save_revision.json"),
            proj.Snapshot.Title,
            proj.Snapshot.PlatformId);
    }

    private async Task<BugBundleUploadResult> HandleIncomingBugBundleAsync(BugBundleReceiveRequest req, CancellationToken ct)
    {
        ResolvedProjectRecord? proj = FindProjectByIdOrTitle(req.GameId, req.GameTitle);
        string? portDir = proj?.Snapshot.PcPortDir;
        if (proj is null || string.IsNullOrWhiteSpace(portDir))
        {
            string fallbackDir = Path.Combine(_registry.GolemRoot, "pc port", SyncPathHelper.SanitizeSegment(string.IsNullOrWhiteSpace(req.GameTitle) ? req.GameId : req.GameTitle));
            portDir = fallbackDir;
        }

        string reportsDir = Path.Combine(portDir, "userdata", "reports");
        Directory.CreateDirectory(reportsDir);

        string safeName = SyncPathHelper.SanitizeSegment(Path.GetFileName(req.FileName), "golem_br-handheld-00001.zip");
        if (!safeName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            safeName += ".zip";
        }
        string destZip = Path.Combine(reportsDir, safeName);
        if (File.Exists(destZip))
        {
            string stem = Path.GetFileNameWithoutExtension(safeName);
            destZip = Path.Combine(reportsDir, $"{stem}_{DateTime.UtcNow:HHmmss}.zip");
        }

        await using (var fs = new FileStream(destZip, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
        {
            await req.Body.CopyToAsync(fs, ct).ConfigureAwait(false);
        }

        string gameTitle = proj?.Snapshot.Title ?? req.GameTitle;
        List<PortBugReportItem> unpacked = PortBugReportService.ScanAndUnpackReports(portDir, gameTitle);
        PortBugReportItem? newest = unpacked.FirstOrDefault(r => string.Equals(r.ZipPath, destZip, StringComparison.OrdinalIgnoreCase));

        if (newest is not null && Directory.Exists(newest.UnpackedDir))
        {
            string bundledLog = Path.Combine(newest.UnpackedDir, "port.log");
            string? targetLog = PortLogService.ResolveLogPath(portDir);
            if (File.Exists(bundledLog) && !string.IsNullOrWhiteSpace(targetLog))
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(targetLog)!);
                    string header = $"\n[HANDHELD BUG BUNDLE {DateTime.UtcNow:O}] {Path.GetFileName(destZip)}\n";
                    File.AppendAllText(targetLog, header + File.ReadAllText(bundledLog), Encoding.UTF8);
                }
                catch
                {
                }
            }
        }

        return new BugBundleUploadResult
        {
            Accepted = true,
            GameId = req.GameId,
            GameTitle = gameTitle,
            SavedPath = destZip,
            Message = $"Saved & unpacked bug bundle '{Path.GetFileName(destZip)}' for {gameTitle}."
        };
    }

    private PlayUpdateManifest? ResolvePlayUpdateManifest()
    {
        try
        {
            string exportsDir = Path.Combine(_registry.GolemRoot, "exports");
            string manifestPath = Path.Combine(exportsDir, "golem-play-manifest.json");
            if (!File.Exists(manifestPath)) return null;
            return JsonSerializer.Deserialize<PlayUpdateManifest>(File.ReadAllText(manifestPath), GolemSyncDefaults.JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private string? ResolvePlayUpdatePackage(string rid)
    {
        try
        {
            string exportsDir = Path.Combine(_registry.GolemRoot, "exports");
            if (!Directory.Exists(exportsDir)) return null;

            PlayUpdateManifest? manifest = ResolvePlayUpdateManifest();
            bool isWin = string.Equals(rid, "win-x64", StringComparison.OrdinalIgnoreCase);
            bool isLinux = string.Equals(rid, "linux-x64", StringComparison.OrdinalIgnoreCase);
            if (!isWin && !isLinux) return null;

            string? assetName = isWin ? manifest?.WindowsAssetName : manifest?.LinuxAssetName;
            if (!string.IsNullOrWhiteSpace(assetName))
            {
                string exact = Path.Combine(exportsDir, Path.GetFileName(assetName));
                if (File.Exists(exact)) return exact;
            }

            string pattern = isWin ? "GolemPlay-*-win-x64.zip" : "GolemPlay-*-linux-x64.tar.gz";
            return Directory.EnumerateFiles(exportsDir, pattern, SearchOption.TopDirectoryOnly)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private async Task ReverseSyncLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && !_disposed)
        {
            try
            {
                await ReverseSyncTickAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch
            {
            }

            try
            {
                await _reverseWake.WaitAsync(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
            }
        }
    }

    private async Task ReverseSyncTickAsync(CancellationToken ct)
    {
        IReadOnlyList<PeerAnnouncement> playPeers = GetPlayPeers();
        if (playPeers.Count == 0) return;

        List<CatalogGameItem> catalog = BuildCatalog();
        string catalogSig = string.Join("|", catalog.Select(c => $"{c.GameId}:{c.PortVersion}:{c.PortBinaryHash}:{c.SaveRevision}"));
        string alias = GetDeviceAlias();
        string hostIp = LanDiscoveryService.GetPrimaryLocalIp();
        int listenPort = ListenPort;

        foreach (PeerAnnouncement peer in playPeers)
        {
            if (ct.IsCancellationRequested) break;
            if (string.IsNullOrWhiteSpace(peer.HostIp) || peer.HttpPort <= 0) continue;

            string peerKey = string.IsNullOrWhiteSpace(peer.PeerId) ? $"{peer.HostIp}:{peer.HttpPort}" : peer.PeerId;
            bool needPush = !_peerCatalogState.TryGetValue(peerKey, out var state)
                || !string.Equals(state.CatalogSig, catalogSig, StringComparison.Ordinal)
                || (DateTime.UtcNow - state.LastPushUtc) > TimeSpan.FromSeconds(25);

            if (needPush)
            {
                try
                {
                    await _client.PushCatalogAsync(peer.HostIp, peer.HttpPort, new CatalogPushEnvelope
                    {
                        SourceAlias = alias,
                        SourceHost = hostIp,
                        SourcePort = listenPort,
                        Items = catalog
                    }, ct).ConfigureAwait(false);
                    _peerCatalogState[peerKey] = (catalogSig, DateTime.UtcNow);
                    _ = Task.Run(() => PushMissingArtworkToPeerAsync(peer, peerKey, catalog, ct), ct);
                }
                catch
                {
                }
            }

            try
            {
                List<HandheldPendingRequest> pending = await _client.GetPendingRequestsAsync(peer.HostIp, peer.HttpPort, ct).ConfigureAwait(false);
                foreach (HandheldPendingRequest req in pending)
                {
                    if (string.IsNullOrWhiteSpace(req.RequestId)) continue;
                    if (_handledRequestIds.TryAdd(req.RequestId, 0))
                    {
                        _ = Task.Run(() => HandleHandheldRequestAsync(peer, peerKey, req, ct), ct);
                    }
                }
            }
            catch
            {
            }
        }
    }

    private async Task PushMissingArtworkToPeerAsync(PeerAnnouncement peer, string peerKey, List<CatalogGameItem> catalog, CancellationToken ct)
    {
        ConcurrentDictionary<string, byte> sentMap = _peerArtSent.GetOrAdd(peerKey, _ => new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase));
        using var gate = new SemaphoreSlim(2, 2);
        var jobs = new List<Task>();

        foreach (CatalogGameItem item in catalog)
        {
            foreach (string kind in new[] { "cover", "hero" })
            {
                bool hasArt = kind == "cover" ? item.HasCoverArt : item.HasHeroArt;
                if (!hasArt) continue;
                string artKey = $"{item.GameId}:{kind}";
                if (sentMap.ContainsKey(artKey)) continue;

                string? artPath = ResolveArtworkPath(item.GameId, kind);
                if (string.IsNullOrWhiteSpace(artPath) || !File.Exists(artPath)) continue;

                jobs.Add(Task.Run(async () =>
                {
                    await gate.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        await _client.PushArtworkAsync(peer.HostIp, peer.HttpPort, item.GameId, kind, artPath, ct).ConfigureAwait(false);
                        sentMap[artKey] = 0;
                    }
                    catch
                    {
                    }
                    finally
                    {
                        gate.Release();
                    }
                }, ct));
            }
        }

        if (jobs.Count > 0)
        {
            try { await Task.WhenAll(jobs).ConfigureAwait(false); } catch { }
        }
    }

    private async Task HandleHandheldRequestAsync(PeerAnnouncement peer, string peerKey, HandheldPendingRequest req, CancellationToken ct)
    {
        string kind = (req.Kind ?? "").Trim().ToLowerInvariant();
        if (kind == "refresh_catalog")
        {
            try
            {
                List<CatalogGameItem> catalog = BuildCatalog();
                string catalogSig = string.Join("|", catalog.Select(c => $"{c.GameId}:{c.PortVersion}:{c.PortBinaryHash}:{c.SaveRevision}"));
                await _client.PushCatalogAsync(peer.HostIp, peer.HttpPort, new CatalogPushEnvelope
                {
                    SourceAlias = GetDeviceAlias(),
                    SourceHost = LanDiscoveryService.GetPrimaryLocalIp(),
                    SourcePort = ListenPort,
                    Items = catalog
                }, ct).ConfigureAwait(false);
                _peerCatalogState[peerKey] = (catalogSig, DateTime.UtcNow);
                _ = Task.Run(() => PushMissingArtworkToPeerAsync(peer, peerKey, catalog, ct), ct);
            }
            catch
            {
            }
            return;
        }

        if (kind == "install_game")
        {
            string? zipPath = null;
            try
            {
                await _client.SendTransferStatusAsync(peer.HostIp, peer.HttpPort, new HandheldTransferStatusUpdate
                {
                    RequestId = req.RequestId,
                    GameId = req.GameId,
                    Phase = "working",
                    Message = "Preparing download on PC...",
                    Percentage = 5
                }, ct).ConfigureAwait(false);

                var rom = ResolveRomForDownload(req.GameId);
                double rcStart = 5.0;
                double rcSpan = 90.0;
                if (rom is not null && File.Exists(rom.Value.Path))
                {
                    rcStart = 45.0;
                    rcSpan = 50.0;
                    int lastReported = -1;
                    var romProg = new Progress<TransferProgress>(p =>
                    {
                        int pctInt = (int)p.Percentage;
                        if (pctInt != lastReported && (pctInt % 5 == 0 || pctInt >= 99))
                        {
                            lastReported = pctInt;
                            _ = _client.SendTransferStatusAsync(peer.HostIp, peer.HttpPort, new HandheldTransferStatusUpdate
                            {
                                RequestId = req.RequestId,
                                GameId = req.GameId,
                                Phase = "working",
                                Message = $"{p.Operation} ({p.Percentage:0}%)",
                                Percentage = 5.0 + (p.Percentage / 100.0) * 40.0
                            }, ct);
                        }
                    });
                    await _client.PushRomAsync(peer.HostIp, peer.HttpPort, rom.Value.Path, rom.Value.Platform, romProg, req.GameId, ct).ConfigureAwait(false);
                }

                zipPath = await BuildRcZipForDownloadAsync(req.GameId, ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
                {
                    throw new InvalidOperationException($"No build bundle found for '{req.GameId}'.");
                }

                int lastRcPct = -1;
                var rcProg = new Progress<TransferProgress>(p =>
                {
                    int pctInt = (int)p.Percentage;
                    if (pctInt != lastRcPct && (pctInt % 5 == 0 || pctInt >= 99))
                    {
                        lastRcPct = pctInt;
                        _ = _client.SendTransferStatusAsync(peer.HostIp, peer.HttpPort, new HandheldTransferStatusUpdate
                        {
                            RequestId = req.RequestId,
                            GameId = req.GameId,
                            Phase = "working",
                            Message = $"Sending PC port ({p.Percentage:0}%)",
                            Percentage = rcStart + (p.Percentage / 100.0) * rcSpan
                        }, ct);
                    }
                });
                ReleaseManifest? pushed = await _client.PushReleaseAsync(peer.HostIp, peer.HttpPort, zipPath, rcProg, ct).ConfigureAwait(false);
                ActivityLog?.Invoke($"Reverse-pushed {pushed?.GameTitle ?? req.GameId} ({pushed?.Version ?? ""}) to {peer.Alias}.");

                await _client.SendTransferStatusAsync(peer.HostIp, peer.HttpPort, new HandheldTransferStatusUpdate
                {
                    RequestId = req.RequestId,
                    GameId = req.GameId,
                    Phase = "completed",
                    Message = $"Installed {pushed?.GameTitle ?? req.GameId} {pushed?.Version ?? ""}".Trim(),
                    Percentage = 100
                }, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await _client.SendTransferStatusAsync(peer.HostIp, peer.HttpPort, new HandheldTransferStatusUpdate
                {
                    RequestId = req.RequestId,
                    GameId = req.GameId,
                    Phase = "failed",
                    Message = ex.Message,
                    Percentage = 0
                }, ct).ConfigureAwait(false);
            }
            finally
            {
                if (!string.IsNullOrWhiteSpace(zipPath))
                {
                    try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
                }
            }
            return;
        }

        if (kind == "pull_saves")
        {
            string? tmpZip = null;
            try
            {
                SaveLocationInfo? loc = ResolveSaveLocation(req.GameId);
                if (loc is null) throw new InvalidOperationException($"No PC project found for '{req.GameId}'.");
                Directory.CreateDirectory(loc.StagingDir);
                SaveRevisionState revState = SaveRevisionTracker.RefreshAndGetState(loc.MemcardDir, loc.RevisionStatePath, req.GameId, "Golem");
                tmpZip = Path.Combine(loc.StagingDir, $".rev_out_{Guid.NewGuid():N}.zip");
                await SaveStagingManager.CreateSaveZipAsync(
                    loc.MemcardDir,
                    req.GameId,
                    loc.GameTitle,
                    loc.Platform,
                    GetDeviceAlias(),
                    tmpZip,
                    revState.Revision,
                    revState.LastSyncedRevision,
                    ct).ConfigureAwait(false);

                SaveSyncResponse? resp = await _client.PushSavesAsync(peer.HostIp, peer.HttpPort, req.GameId, tmpZip, null, ct).ConfigureAwait(false);
                await _client.SendTransferStatusAsync(peer.HostIp, peer.HttpPort, new HandheldTransferStatusUpdate
                {
                    RequestId = req.RequestId,
                    GameId = req.GameId,
                    Phase = "completed",
                    Message = resp?.Message ?? "Saves pushed to handheld.",
                    Percentage = 100
                }, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await _client.SendTransferStatusAsync(peer.HostIp, peer.HttpPort, new HandheldTransferStatusUpdate
                {
                    RequestId = req.RequestId,
                    GameId = req.GameId,
                    Phase = "failed",
                    Message = ex.Message,
                    Percentage = 0
                }, ct).ConfigureAwait(false);
            }
            finally
            {
                if (!string.IsNullOrWhiteSpace(tmpZip))
                {
                    try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
                }
            }
            return;
        }

        if (kind == "push_saves")
        {
            string? tmpZip = null;
            try
            {
                SaveLocationInfo? loc = ResolveSaveLocation(req.GameId);
                if (loc is null) throw new InvalidOperationException($"No PC project found for '{req.GameId}'.");
                Directory.CreateDirectory(loc.StagingDir);
                tmpZip = Path.Combine(loc.StagingDir, $".rev_in_{Guid.NewGuid():N}.zip");
                await _client.PullSavesAsync(peer.HostIp, peer.HttpPort, req.GameId, tmpZip, ct).ConfigureAwait(false);

                SaveRevisionState localRev = SaveRevisionTracker.RefreshAndGetState(loc.MemcardDir, loc.RevisionStatePath, req.GameId, "Golem");
                SaveSyncResponse response = await SaveStagingManager.StageAndEvaluateIncomingSaveZipAsync(
                    tmpZip,
                    loc.MemcardDir,
                    loc.StagingDir,
                    loc.BackupDir,
                    req.GameId,
                    loc.GameTitle,
                    loc.Platform,
                    localRev,
                    loc.RevisionStatePath,
                    "Golem Play",
                    ct).ConfigureAwait(false);

                ActivityLog?.Invoke($"Pulled saves from {peer.Alias} for {loc.GameTitle}: {response.Status} — {response.Message}");
                SaveSynced?.Invoke(response);

                await _client.SendTransferStatusAsync(peer.HostIp, peer.HttpPort, new HandheldTransferStatusUpdate
                {
                    RequestId = req.RequestId,
                    GameId = req.GameId,
                    Phase = "completed",
                    Message = response.Message,
                    Percentage = 100
                }, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await _client.SendTransferStatusAsync(peer.HostIp, peer.HttpPort, new HandheldTransferStatusUpdate
                {
                    RequestId = req.RequestId,
                    GameId = req.GameId,
                    Phase = "failed",
                    Message = ex.Message,
                    Percentage = 0
                }, ct).ConfigureAwait(false);
            }
            finally
            {
                if (!string.IsNullOrWhiteSpace(tmpZip))
                {
                    try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
                }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _reverseCts.Cancel();
        SignalReverseSyncWake();
        _discovery.Dispose();
        _server.Dispose();
        _client.Dispose();
        _reverseCts.Dispose();
        _reverseWake.Dispose();
    }
}
