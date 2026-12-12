using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DecompObserver.Models;
using Golem.Sync;
using Microsoft.AspNetCore.Http;

namespace DecompObserver.Services;

public sealed record HandheldSendTarget(
    string PeerId,
    string Alias,
    string Host,
    int Port,
    string? AuthToken,
    bool IsOnline,
    bool IsPrimary = false);

public sealed record SaveSendGameResult(
    string GameId,
    string GameTitle,
    SaveSyncStatus? Status,
    bool SkippedEmpty,
    bool Success,
    string Message);

public sealed record BulkSaveSendSummary(
    string TargetAlias,
    int SentCount,
    int IdenticalCount,
    int ConflictCount,
    int SkippedEmptyCount,
    int FailedCount,
    List<SaveSendGameResult> Results,
    string? FirstError);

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
    private readonly ConcurrentDictionary<string, int> _wiredProbeMissCount = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTime> _lastPairedProbeUtc = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (string PcSaveSig, DateTime LastSyncUtc)> _lastPrimarySaveSyncUtc = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _lastAutoSyncedSaveHashByPeerGame = new(StringComparer.OrdinalIgnoreCase);
    private List<ResolvedProjectRecord> _projects = [];
    private List<UnifiedGameEntry> _unifiedGames = [];
    private List<CatalogGameItem>? _cachedCatalog;
    private DateTime _cachedCatalogUtc;
    private Task? _reverseLoopTask;
    private bool _started;
    private bool _disposed;

    public event Action? PeersChanged;
    public event Action? PairingChanged;
    public event Action<string>? DeviceGamesChanged;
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
        string buildPeerId = _registry.EnsureBuildPeerId();
        _ = _registry.GetConnectionPin();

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
            ResolvePlayUpdatePackage,
            ValidateIncomingAuth,
            HandlePairConfirm);

        _discovery = new LanDiscoveryService(BuildAnnouncement, buildPeerId);

        _discovery.PeersChanged += () =>
        {
            SignalReverseSyncWake();
            PeersChanged?.Invoke();
        };
        _discovery.PeerAnnounced += peer =>
        {
            if (string.Equals(peer.Role, "play", StringComparison.OrdinalIgnoreCase))
            {
                string peerKey = string.IsNullOrWhiteSpace(peer.PeerId) ? $"{peer.HostIp}:{peer.HttpPort}" : peer.PeerId;
                _peerCatalogState.TryRemove(peerKey, out _);
                _lastPrimarySaveSyncUtc.TryRemove(peerKey, out _);
                foreach (string key in _lastAutoSyncedSaveHashByPeerGame.Keys.Where(k => k.StartsWith(peerKey + "|", StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    _lastAutoSyncedSaveHashByPeerGame.TryRemove(key, out _);
                }
                SignalReverseSyncWake();
            }
        };
        _server.ActivityLog += msg => ActivityLog?.Invoke(msg);
        _server.SaveSynced += resp => SaveSynced?.Invoke(resp);
        _server.BugBundleReceived += res => BugBundleReceived?.Invoke(res);
        _server.RcBundleDownloaded += gameId =>
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(2000).ConfigureAwait(false);
                    if (!_disposed)
                    {
                        DeviceGamesChanged?.Invoke(gameId);
                    }
                }
                catch
                {
                }
            });
        };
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

    public IReadOnlyList<PeerAnnouncement> GetDirectWiredPlayPeers()
        => GetPlayPeers().Where(p => p.IsDirectWired).ToList();

    public void InjectSyntheticPeerForTest(PeerAnnouncement peer)
        => _discovery.InjectOrRefreshPeer(peer);

    public void RemovePeerById(string peerId)
    {
        _wiredProbeMissCount.TryRemove(peerId, out _);
        _discovery.RemovePeer(peerId);
    }

    public Task RefreshDiscoveryAsync()
    {
        SignalReverseSyncWake();
        return _discovery.SendImmediateAnnounceAsync(requestReplies: true);
    }

    public string GetDeviceAlias()
    {
        HandheldSyncSettings cfg = _registry.LoadConfigReadOnly().HandheldSync ?? new HandheldSyncSettings();
        return string.IsNullOrWhiteSpace(cfg.DeviceAlias) ? Environment.MachineName : cfg.DeviceAlias.Trim();
    }

    public string? GetAuthTokenForPeer(string? peerId)
        => _registry.GetPairedPlayDevice(peerId)?.AuthToken;

    private bool ValidateIncomingAuth(HttpContext ctx)
    {
        System.Net.IPAddress? remoteIp = ctx.Connection.RemoteIpAddress;
        if (LanDiscoveryService.IsLinkLocalIpv4(remoteIp) || LanDiscoveryService.IsOnDirectWiredSubnet(remoteIp))
        {
            return true;
        }
        if (remoteIp is not null)
        {
            string remoteStr = remoteIp.IsIPv4MappedToIPv6 ? remoteIp.MapToIPv4().ToString() : remoteIp.ToString();
            if (GetDirectWiredPlayPeers().Any(p => string.Equals(p.HostIp, remoteStr, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }
        if (!_registry.GetRequireConnectionPin()) return true;
        string? token = ctx.Request.Headers["X-Golem-Pair-Token"].FirstOrDefault();
        return _registry.IsValidPairToken(token);
    }

    public void UnlinkPlayDevice(string peerId)
    {
        if (string.IsNullOrWhiteSpace(peerId)) return;
        _registry.RemovePairedPlayDevice(peerId);
        _peerCatalogState.TryRemove(peerId, out _);
        _lastPrimarySaveSyncUtc.TryRemove(peerId, out _);
        foreach (string key in _lastAutoSyncedSaveHashByPeerGame.Keys.Where(k => k.StartsWith(peerId + "|", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            _lastAutoSyncedSaveHashByPeerGame.TryRemove(key, out _);
        }
        ActivityLog?.Invoke("Unlinked device");
        PairingChanged?.Invoke();
    }

    public bool SetPrimaryPlayDevice(string? peerId)
    {
        bool hasPrimary = _registry.SetPrimaryPlayDevice(peerId);
        _peerCatalogState.Clear();
        _lastPrimarySaveSyncUtc.Clear();
        _lastAutoSyncedSaveHashByPeerGame.Clear();
        PairedPeerRecord? primary = _registry.GetPrimaryPlayDevice();
        ActivityLog?.Invoke(primary is not null
            ? $"Primary: {primary.Alias}"
            : "Primary cleared");
        PairingChanged?.Invoke();
        _ = _discovery.SendImmediateAnnounceAsync(requestReplies: false);
        SignalReverseSyncWake();
        return hasPrimary;
    }

    public static string FormatShortSaveSyncLog(string arrow, string rawTitle, SaveSyncStatus status, string? errorDetail = null)
    {
        string clean = GameLibraryService.CleanDisplayTitle(rawTitle);
        return status switch
        {
            SaveSyncStatus.AutoPromoted => $"Saves synced {arrow} {clean}",
            SaveSyncStatus.Identical => $"Saves up to date: {clean}",
            SaveSyncStatus.ConflictHeld => $"Save conflict: {clean}",
            _ => string.IsNullOrWhiteSpace(errorDetail)
                ? $"Save sync failed: {clean}"
                : $"Save sync failed: {clean} ({errorDetail})"
        };
    }

    public async Task<(bool Success, string Message, PairedPeerRecord? Device)> LinkHandheldByPinAsync(
        string deviceName,
        string pin,
        string? manualHost = null,
        int manualPort = GolemSyncDefaults.DefaultPlayPort,
        CancellationToken ct = default)
    {
        string cleanName = (deviceName ?? "").Trim();
        if (string.IsNullOrWhiteSpace(cleanName))
        {
            return (false, "Enter a device name.", null);
        }

        string cleanPin = new string((pin ?? "").Where(char.IsDigit).ToArray());
        if (cleanPin.Length != 6)
        {
            return (false, "Enter the 6-digit PIN shown on Golem Play.", null);
        }

        string cleanManualHost = (manualHost ?? "").Trim();
        int cleanManualPort = manualPort > 0 ? manualPort : GolemSyncDefaults.DefaultPlayPort;

        if (!GetPlayPeers().Any(p => p.AwaitingPair) && string.IsNullOrWhiteSpace(cleanManualHost))
        {
            await RefreshDiscoveryAsync().ConfigureAwait(false);
            await Task.Delay(400, ct).ConfigureAwait(false);
        }

        var candidates = new List<(string Host, int Port, string PeerId)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        IReadOnlyList<PeerAnnouncement> discovered = GetPlayPeers();
        foreach (PeerAnnouncement peer in discovered.OrderByDescending(p => p.AwaitingPair))
        {
            if (string.IsNullOrWhiteSpace(peer.HostIp) || peer.HttpPort <= 0) continue;
            string key = $"{peer.HostIp}:{peer.HttpPort}";
            if (seen.Add(key))
            {
                candidates.Add((peer.HostIp, peer.HttpPort, peer.PeerId));
            }
        }

        if (!string.IsNullOrWhiteSpace(cleanManualHost))
        {
            string key = $"{cleanManualHost}:{cleanManualPort}";
            if (seen.Add(key))
            {
                candidates.Add((cleanManualHost, cleanManualPort, ""));
            }
        }

        if (candidates.Count == 0)
        {
            return (false, "No Golem Play device found on LAN. Make sure the 6-digit PIN popup is open on Golem Play, or enter its IP.", null);
        }

        string authToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var req = new DeviceLinkRequest
        {
            Pin = cleanPin,
            BuildPeerId = _discovery.PeerId,
            BuildAlias = GetDeviceAlias(),
            BuildHost = LanDiscoveryService.GetPrimaryLocalIp(),
            BuildPort = ListenPort,
            AuthToken = authToken,
            AssignedDeviceName = cleanName
        };

        bool anyRespondedRejected = false;
        string? lastRejectMessage = null;
        string? lastNetworkError = null;

        foreach ((string host, int port, string candPeerId) in candidates)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                DeviceLinkResponse resp = await _client.LinkPlayDeviceAsync(host, port, req, ct).ConfigureAwait(false);
                if (resp.Success)
                {
                    string resolvedPeerId = !string.IsNullOrWhiteSpace(resp.DevicePeerId)
                        ? resp.DevicePeerId.Trim()
                        : (!string.IsNullOrWhiteSpace(candPeerId) ? candPeerId.Trim() : Guid.NewGuid().ToString("N")[..12]);
                    string resolvedHost = !string.IsNullOrWhiteSpace(resp.DeviceHost) ? resp.DeviceHost.Trim() : host;
                    int resolvedPort = resp.DevicePort > 0 ? resp.DevicePort : port;

                    PairedPeerRecord record = _registry.AddOrUpdatePairedPlayDevice(resolvedPeerId, cleanName, resolvedHost, resolvedPort, authToken);
                    _peerCatalogState.TryRemove(resolvedPeerId, out _);
                    ActivityLog?.Invoke($"Linked {cleanName}");
                    PairingChanged?.Invoke();
                    SignalReverseSyncWake();
                    return (true, $"Linked '{cleanName}' ({resolvedHost}:{resolvedPort}).", record);
                }

                anyRespondedRejected = true;
                if (!string.IsNullOrWhiteSpace(resp.Message))
                {
                    lastRejectMessage = resp.Message;
                }
            }
            catch (Exception ex)
            {
                lastNetworkError = ex.Message;
            }
        }

        if (anyRespondedRejected)
        {
            return (false, lastRejectMessage ?? "Incorrect 6-digit PIN — check the PIN displayed on Golem Play.", null);
        }

        return (false, $"Could not reach Golem Play on LAN ({lastNetworkError ?? "no response"}).", null);
    }

    private PairConfirmResponse HandlePairConfirm(PairConfirmRequest req)
    {
        string cleanPin = new string((req.Pin ?? "").Where(char.IsDigit).ToArray());
        if (_registry.GetRequireConnectionPin())
        {
            string expectedPin = _registry.GetConnectionPin();
            if (!string.Equals(cleanPin, expectedPin, StringComparison.Ordinal))
            {
                return new PairConfirmResponse
                {
                    Success = false,
                    Message = "Incorrect 6-digit connection PIN."
                };
            }
        }

        string peerId = string.IsNullOrWhiteSpace(req.PeerId) ? Guid.NewGuid().ToString("N")[..12] : req.PeerId.Trim();
        string alias = string.IsNullOrWhiteSpace(req.Alias) ? "Golem Play" : req.Alias.Trim();
        PairedPeerRecord record = _registry.AddOrUpdatePairedPlayDevice(peerId, alias, req.HostIp);
        _peerCatalogState.TryRemove(peerId, out _);

        string buildAlias = GetDeviceAlias();
        ActivityLog?.Invoke($"Paired {record.Alias}");
        PairingChanged?.Invoke();
        SignalReverseSyncWake();

        return new PairConfirmResponse
        {
            Success = true,
            Message = $"Paired with {buildAlias}.",
            BuildPeerId = _discovery.PeerId,
            BuildAlias = buildAlias,
            BuildHost = LanDiscoveryService.GetPrimaryLocalIp(),
            BuildPort = ListenPort,
            AuthToken = record.AuthToken
        };
    }

    private PeerAnnouncement BuildAnnouncement() => new()
    {
        Alias = GetDeviceAlias(),
        Role = "build",
        HttpPort = _server.ListenPort,
        DeveloperMode = false,
        RequiresPin = _registry.GetRequireConnectionPin(),
        PrimaryPlayPeerId = _registry.GetPrimaryPlayDevice()?.PeerId ?? ""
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
            DisplayTitle = !string.IsNullOrWhiteSpace(rec?.DisplayTitle) ? rec!.DisplayTitle : GameLibraryService.CleanDisplayTitle(fallbackTitle),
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
                        DisplayTitle = !string.IsNullOrWhiteSpace(meta?.DisplayTitle) ? meta!.DisplayTitle! : GameLibraryService.CleanDisplayTitle(title),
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
                        DisplayTitle = !string.IsNullOrWhiteSpace(meta?.DisplayTitle) ? meta!.DisplayTitle! : GameLibraryService.CleanDisplayTitle(proj.Snapshot.Title),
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

    private async Task ProbeWiredNeighborsAsync(CancellationToken ct)
    {
        List<string> candidates = LanDiscoveryService.GetWiredNeighborIps();
        var candidateSet = new HashSet<string>(candidates, StringComparer.OrdinalIgnoreCase);

        foreach (PeerAnnouncement existingWired in GetDirectWiredPlayPeers())
        {
            if (!string.IsNullOrWhiteSpace(existingWired.HostIp) && !candidateSet.Contains(existingWired.HostIp))
            {
                candidateSet.Add(existingWired.HostIp);
                candidates.Add(existingWired.HostIp);
            }
        }

        if (candidates.Count == 0) return;

        var probedSuccessIps = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        await Task.WhenAll(candidates.Select(async ip =>
        {
            if (ct.IsCancellationRequested) return;
            try
            {
                using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                probeCts.CancelAfter(TimeSpan.FromMilliseconds(1000));
                PeerAnnouncement? info = await _client.ProbePeerAsync(ip, GolemSyncDefaults.DefaultPlayPort, probeCts.Token).ConfigureAwait(false);
                if (info is not null && string.Equals(info.Role, "play", StringComparison.OrdinalIgnoreCase))
                {
                    info.HostIp = ip;
                    if (info.HttpPort <= 0) info.HttpPort = GolemSyncDefaults.DefaultPlayPort;
                    info.Transport = "wired";
                    info.LastSeenUtc = DateTime.UtcNow;
                    _wiredProbeMissCount.TryRemove(info.PeerId, out _);
                    probedSuccessIps[ip] = 0;
                    _discovery.InjectOrRefreshPeer(info);
                }
            }
            catch
            {
            }
        })).ConfigureAwait(false);

        foreach (PeerAnnouncement existingWired in GetDirectWiredPlayPeers())
        {
            if (probedSuccessIps.ContainsKey(existingWired.HostIp)) continue;
            int misses = _wiredProbeMissCount.AddOrUpdate(existingWired.PeerId, 1, (_, prev) => prev + 1);
            if (misses >= 2)
            {
                _wiredProbeMissCount.TryRemove(existingWired.PeerId, out _);
                _discovery.RemovePeer(existingWired.PeerId);
            }
        }
    }

    private async Task ProbeOfflinePairedDevicesAsync(CancellationToken ct)
    {
        IReadOnlyList<PairedPeerRecord> pairedDevices = _registry.GetPairedPlayDevices();
        if (pairedDevices.Count == 0) return;

        var livePeerIds = new HashSet<string>(
            _discovery.GetPeers().Select(p => p.PeerId).Where(id => !string.IsNullOrWhiteSpace(id)),
            StringComparer.OrdinalIgnoreCase);

        DateTime now = DateTime.UtcNow;
        var probes = new List<(string Ip, int Port)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (PairedPeerRecord dev in pairedDevices)
        {
            if (string.IsNullOrWhiteSpace(dev.LastIp) || livePeerIds.Contains(dev.PeerId)) continue;
            string ip = dev.LastIp.Trim();
            int port = dev.LastPort > 0 ? dev.LastPort : GolemSyncDefaults.DefaultPlayPort;
            string key = $"{ip}:{port}";
            if (!seen.Add(key)) continue;
            if (_lastPairedProbeUtc.TryGetValue(key, out DateTime lastProbe) && (now - lastProbe) < TimeSpan.FromSeconds(4))
            {
                continue;
            }
            _lastPairedProbeUtc[key] = now;
            probes.Add((ip, port));
        }

        if (probes.Count == 0) return;

        await Task.WhenAll(probes.Select(async target =>
        {
            if (ct.IsCancellationRequested) return;
            try
            {
                using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                probeCts.CancelAfter(TimeSpan.FromMilliseconds(800));
                PeerAnnouncement? info = await _client.ProbePeerAsync(target.Ip, target.Port, probeCts.Token).ConfigureAwait(false);
                if (info is not null && string.Equals(info.Role, "play", StringComparison.OrdinalIgnoreCase))
                {
                    info.HostIp = target.Ip;
                    if (info.HttpPort <= 0) info.HttpPort = target.Port;
                    if (string.IsNullOrWhiteSpace(info.Transport)) info.Transport = LanDiscoveryService.IsLinkLocalIpv4(target.Ip) ? "wired" : "lan";
                    info.LastSeenUtc = DateTime.UtcNow;
                    _discovery.InjectOrRefreshPeer(info);
                }
            }
            catch
            {
            }
        })).ConfigureAwait(false);
    }

    private async Task ReverseSyncTickAsync(CancellationToken ct)
    {
        await Task.WhenAll(
            ProbeWiredNeighborsAsync(ct),
            ProbeOfflinePairedDevicesAsync(ct)).ConfigureAwait(false);

        IReadOnlyList<PeerAnnouncement> playPeers = GetPlayPeers();
        if (playPeers.Count == 0) return;

        List<CatalogGameItem> catalog = BuildCatalog();
        string catalogSig = string.Join("|", catalog.Select(c => $"{c.GameId}:{c.PortVersion}:{c.PortBinaryHash}:{c.SaveRevision}"));
        string alias = GetDeviceAlias();
        int listenPort = ListenPort;

        bool requirePin = _registry.GetRequireConnectionPin();
        foreach (PeerAnnouncement peer in playPeers)
        {
            if (ct.IsCancellationRequested) break;
            if (string.IsNullOrWhiteSpace(peer.HostIp) || peer.HttpPort <= 0) continue;

            string peerKey = string.IsNullOrWhiteSpace(peer.PeerId) ? $"{peer.HostIp}:{peer.HttpPort}" : peer.PeerId;
            PairedPeerRecord? paired = _registry.GetPairedPlayDevice(peer.PeerId);
            bool isWiredPeer = peer.IsDirectWired;
            bool isAuthorized = isWiredPeer || !requirePin || paired is not null;
            string? peerToken = paired?.AuthToken;
            string localHost = LanDiscoveryService.GetLocalIpForPeer(peer.HostIp);
            string transport = isWiredPeer ? "wired" : "lan";

            if (isAuthorized)
            {
                bool needPush = !_peerCatalogState.TryGetValue(peerKey, out var state)
                    || !string.Equals(state.CatalogSig, catalogSig, StringComparison.Ordinal)
                    || (DateTime.UtcNow - state.LastPushUtc) > TimeSpan.FromSeconds(12);

                if (needPush)
                {
                    try
                    {
                        await _client.PushCatalogAsync(peer.HostIp, peer.HttpPort, new CatalogPushEnvelope
                        {
                            SourceAlias = alias,
                            SourceHost = localHost,
                            SourcePort = listenPort,
                            SourceTransport = transport,
                            IsPrimaryDevice = paired?.IsPrimary == true,
                            Items = catalog
                        }, ct, peerToken).ConfigureAwait(false);
                        _peerCatalogState[peerKey] = (catalogSig, DateTime.UtcNow);
                        _ = Task.Run(() => PushMissingArtworkToPeerAsync(peer, peerKey, catalog, peerToken, ct), ct);
                    }
                    catch
                    {
                    }
                }
            }

            if (paired?.IsPrimary == true)
            {
                await AutoSyncPrimarySavesAsync(peer, paired, peerKey, catalog, ct).ConfigureAwait(false);
            }

            try
            {
                List<HandheldPendingRequest> pending = await _client.GetPendingRequestsAsync(peer.HostIp, peer.HttpPort, ct).ConfigureAwait(false);
                foreach (HandheldPendingRequest req in pending)
                {
                    if (string.IsNullOrWhiteSpace(req.RequestId)) continue;
                    if (_handledRequestIds.TryAdd(req.RequestId, 0))
                    {
                        if (string.Equals(req.Kind, "pair_confirm", StringComparison.OrdinalIgnoreCase))
                        {
                            _ = Task.Run(async () =>
                            {
                                PairConfirmResponse resp = HandlePairConfirm(new PairConfirmRequest
                                {
                                    PeerId = string.IsNullOrWhiteSpace(req.PeerId) ? peer.PeerId : req.PeerId,
                                    Alias = string.IsNullOrWhiteSpace(req.PeerAlias) ? peer.Alias : req.PeerAlias,
                                    Pin = req.Pin,
                                    HostIp = peer.HostIp,
                                    HttpPort = peer.HttpPort
                                });
                                await _client.SendPairResultAsync(peer.HostIp, peer.HttpPort, resp, ct).ConfigureAwait(false);
                            }, ct);
                        }
                        else if (isAuthorized)
                        {
                            _ = Task.Run(() => HandleHandheldRequestAsync(peer, peerKey, req, peerToken, ct), ct);
                        }
                    }
                }
            }
            catch
            {
            }
        }
    }

    private async Task PushMissingArtworkToPeerAsync(PeerAnnouncement peer, string peerKey, List<CatalogGameItem> catalog, string? peerToken, CancellationToken ct)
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
                        await _client.PushArtworkAsync(peer.HostIp, peer.HttpPort, item.GameId, kind, artPath, ct, peerToken).ConfigureAwait(false);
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

    private async Task HandleHandheldRequestAsync(PeerAnnouncement peer, string peerKey, HandheldPendingRequest req, string? peerToken, CancellationToken ct)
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
                    SourceHost = LanDiscoveryService.GetLocalIpForPeer(peer.HostIp),
                    SourcePort = ListenPort,
                    SourceTransport = peer.IsDirectWired ? "wired" : "lan",
                    Items = catalog
                }, ct, peerToken).ConfigureAwait(false);
                _peerCatalogState[peerKey] = (catalogSig, DateTime.UtcNow);
                _ = Task.Run(() => PushMissingArtworkToPeerAsync(peer, peerKey, catalog, peerToken, ct), ct);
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
                }, ct, peerToken).ConfigureAwait(false);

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
                            }, ct, peerToken);
                        }
                    });
                    await _client.PushRomAsync(peer.HostIp, peer.HttpPort, rom.Value.Path, rom.Value.Platform, romProg, req.GameId, ct, peerToken).ConfigureAwait(false);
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
                        }, ct, peerToken);
                    }
                });
                ReleaseManifest? pushed = await _client.PushReleaseAsync(peer.HostIp, peer.HttpPort, zipPath, rcProg, ct, peerToken).ConfigureAwait(false);
                string sentTitle = GameLibraryService.CleanDisplayTitle(pushed?.GameTitle ?? req.GameId);
                string sentVer = pushed?.Version ?? "";
                ActivityLog?.Invoke(string.IsNullOrWhiteSpace(sentVer) ? $"Sent {sentTitle}" : $"Sent {sentTitle} ({sentVer})");
                DeviceGamesChanged?.Invoke(req.GameId);

                await _client.SendTransferStatusAsync(peer.HostIp, peer.HttpPort, new HandheldTransferStatusUpdate
                {
                    RequestId = req.RequestId,
                    GameId = req.GameId,
                    Phase = "completed",
                    Message = $"Installed {pushed?.GameTitle ?? req.GameId} {pushed?.Version ?? ""}".Trim(),
                    Percentage = 100
                }, ct, peerToken).ConfigureAwait(false);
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
                }, ct, peerToken).ConfigureAwait(false);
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

                SaveSyncResponse? resp = await _client.PushSavesAsync(peer.HostIp, peer.HttpPort, req.GameId, tmpZip, null, ct, peerToken).ConfigureAwait(false);
                await _client.SendTransferStatusAsync(peer.HostIp, peer.HttpPort, new HandheldTransferStatusUpdate
                {
                    RequestId = req.RequestId,
                    GameId = req.GameId,
                    Phase = "completed",
                    Message = resp?.Message ?? "Saves pushed to handheld.",
                    Percentage = 100
                }, ct, peerToken).ConfigureAwait(false);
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
                }, ct, peerToken).ConfigureAwait(false);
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
                await _client.PullSavesAsync(peer.HostIp, peer.HttpPort, req.GameId, tmpZip, ct, peerToken).ConfigureAwait(false);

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

                ActivityLog?.Invoke(FormatShortSaveSyncLog("←", loc.GameTitle, response.Status, response.Message));
                SaveSynced?.Invoke(response);

                await _client.SendTransferStatusAsync(peer.HostIp, peer.HttpPort, new HandheldTransferStatusUpdate
                {
                    RequestId = req.RequestId,
                    GameId = req.GameId,
                    Phase = "completed",
                    Message = response.Message,
                    Percentage = 100
                }, ct, peerToken).ConfigureAwait(false);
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
                }, ct, peerToken).ConfigureAwait(false);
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

        if (kind == "push_bug_bundle")
        {
            string? tmpZip = null;
            try
            {
                string fileName = Path.GetFileName((req.FileName ?? "").Trim());
                if (string.IsNullOrWhiteSpace(fileName))
                {
                    throw new InvalidOperationException("Missing bug bundle file name.");
                }

                string stagingDir = Path.Combine(Path.GetTempPath(), $"golem_br_pull_{Guid.NewGuid():N}");
                Directory.CreateDirectory(stagingDir);
                tmpZip = Path.Combine(stagingDir, fileName);
                await _client.PullBugBundleAsync(peer.HostIp, peer.HttpPort, req.GameId, fileName, tmpZip, ct, peerToken).ConfigureAwait(false);

                BugBundleUploadResult res;
                await using (var fs = new FileStream(tmpZip, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true))
                {
                    res = await HandleIncomingBugBundleAsync(
                        new BugBundleReceiveRequest(req.GameId, req.GameTitle, fileName, fs),
                        ct).ConfigureAwait(false);
                }

                ActivityLog?.Invoke($"Bug report: {GameLibraryService.CleanDisplayTitle(res.GameTitle)}");
                BugBundleReceived?.Invoke(res);

                await _client.SendTransferStatusAsync(peer.HostIp, peer.HttpPort, new HandheldTransferStatusUpdate
                {
                    RequestId = req.RequestId,
                    GameId = req.GameId,
                    Phase = "completed",
                    Message = res.Message,
                    Percentage = 100
                }, ct, peerToken).ConfigureAwait(false);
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
                }, ct, peerToken).ConfigureAwait(false);
            }
            finally
            {
                if (!string.IsNullOrWhiteSpace(tmpZip))
                {
                    string? parent = Path.GetDirectoryName(tmpZip);
                    try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
                    try { if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent)) Directory.Delete(parent, true); } catch { }
                }
            }
        }
    }

    public List<HandheldSendTarget> GetAvailableSendTargets()
    {
        IReadOnlyList<PeerAnnouncement> livePeers = GetPlayPeers();
        IReadOnlyList<PairedPeerRecord> paired = _registry.GetPairedPlayDevices();
        var targets = new List<HandheldSendTarget>();
        var seenPeerIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (PairedPeerRecord p in paired)
        {
            PeerAnnouncement? live = livePeers.FirstOrDefault(lp =>
                (!string.IsNullOrWhiteSpace(p.PeerId) && string.Equals(lp.PeerId, p.PeerId, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(p.LastIp) && string.Equals(lp.HostIp, p.LastIp, StringComparison.OrdinalIgnoreCase)));

            string host = live is not null && !string.IsNullOrWhiteSpace(live.HostIp)
                ? live.HostIp.Trim()
                : (p.LastIp ?? "").Trim();
            int port = live is not null && live.HttpPort > 0
                ? live.HttpPort
                : (p.LastPort > 0 ? p.LastPort : GolemSyncDefaults.DefaultPlayPort);
            if (string.IsNullOrWhiteSpace(host)) continue;

            string peerId = !string.IsNullOrWhiteSpace(p.PeerId) ? p.PeerId : (live?.PeerId ?? host);
            string alias = !string.IsNullOrWhiteSpace(p.Alias) ? p.Alias : (live?.Alias ?? host);
            seenPeerIds.Add(peerId);
            targets.Add(new HandheldSendTarget(peerId, alias, host, port, p.AuthToken, live is not null, p.IsPrimary));
        }

        if (!_registry.GetRequireConnectionPin())
        {
            foreach (PeerAnnouncement lp in livePeers)
            {
                string peerId = !string.IsNullOrWhiteSpace(lp.PeerId) ? lp.PeerId : lp.HostIp;
                if (seenPeerIds.Contains(peerId) || string.IsNullOrWhiteSpace(lp.HostIp)) continue;
                int port = lp.HttpPort > 0 ? lp.HttpPort : GolemSyncDefaults.DefaultPlayPort;
                targets.Add(new HandheldSendTarget(peerId, lp.Alias, lp.HostIp.Trim(), port, null, true, false));
            }
        }

        return targets
            .OrderByDescending(t => t.IsPrimary)
            .ThenByDescending(t => t.IsOnline)
            .ThenBy(t => t.Alias, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private async Task AutoSyncPrimarySavesAsync(
        PeerAnnouncement peer,
        PairedPeerRecord paired,
        string peerKey,
        List<CatalogGameItem> catalog,
        CancellationToken ct)
    {
        string pcSaveSig = string.Join("|", catalog.Select(c => $"{c.GameId}:{c.SaveRevision}:{c.SaveCompositeSha256}"));
        if (_lastPrimarySaveSyncUtc.TryGetValue(peerKey, out var prev)
            && string.Equals(prev.PcSaveSig, pcSaveSig, StringComparison.Ordinal)
            && (DateTime.UtcNow - prev.LastSyncUtc) < TimeSpan.FromSeconds(15))
        {
            return;
        }

        _lastPrimarySaveSyncUtc[peerKey] = (pcSaveSig, DateTime.UtcNow);
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
            List<InstalledGameState> remoteGames = await _client.GetRemoteGamesAsync(
                peer.HostIp,
                peer.HttpPort,
                timeoutCts.Token,
                paired.AuthToken).ConfigureAwait(false);
            if (remoteGames.Count == 0) return;

            var target = new HandheldSendTarget(
                paired.PeerId,
                string.IsNullOrWhiteSpace(paired.Alias) ? peer.Alias : paired.Alias,
                peer.HostIp,
                peer.HttpPort,
                paired.AuthToken,
                true,
                IsPrimary: true);

            foreach (InstalledGameState remoteGame in remoteGames)
            {
                if (ct.IsCancellationRequested || remoteGame.PendingConflictCount > 0) continue;

                ResolvedProjectRecord? proj = FindProjectByIdOrTitle(remoteGame.GameId, remoteGame.GameTitle);
                if (proj is null || string.IsNullOrWhiteSpace(proj.Snapshot.PcPortDir)) continue;

                string portDir = proj.Snapshot.PcPortDir;
                string memcardDir = Path.Combine(portDir, "userdata", "memcard");
                string stagingDir = Path.Combine(portDir, "userdata", "saves_staging");
                string backupDir = Path.Combine(portDir, "userdata", "saves_backup");
                string revStatePath = Path.Combine(portDir, "userdata", "save_revision.json");

                if (SaveStagingManager.ListPendingConflicts(stagingDir).Count > 0) continue;

                string gameId = SyncPathHelper.SlugifyGameId(proj.Snapshot.Title);
                SaveRevisionState pcRev = SaveRevisionTracker.RefreshAndGetState(memcardDir, revStatePath, gameId, "Golem");
                bool hasPcFiles = HasLocalSaveFiles(portDir);
                bool hasHhFiles = !string.IsNullOrEmpty(remoteGame.SaveCompositeSha256) || remoteGame.SaveRevision > 0;
                if (!hasPcFiles && !hasHhFiles) continue;
                if (hasPcFiles && !string.IsNullOrEmpty(remoteGame.SaveCompositeSha256)
                    && string.Equals(pcRev.CompositeSha256, remoteGame.SaveCompositeSha256, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                bool pcDirty = pcRev.Revision > pcRev.LastSyncedRevision;
                bool hhDirty = remoteGame.SaveRevision > remoteGame.SaveLastSyncedRevision;
                string syncKey = $"{peer.PeerId}|{gameId}";

                if ((hasPcFiles && !hasHhFiles)
                    || (hasPcFiles && hasHhFiles && !hhDirty && (pcDirty || pcRev.Revision > remoteGame.SaveRevision)))
                {
                    if (!hhDirty
                        && !string.IsNullOrEmpty(pcRev.CompositeSha256)
                        && _lastAutoSyncedSaveHashByPeerGame.TryGetValue(syncKey, out string? lastHash)
                        && string.Equals(lastHash, pcRev.CompositeSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    SaveSendGameResult sendRes = await SendSavesToTargetAsync(proj, target, ct, isAutoSync: true).ConfigureAwait(false);
                    if (sendRes.Success && !string.IsNullOrEmpty(pcRev.CompositeSha256))
                    {
                        _lastAutoSyncedSaveHashByPeerGame[syncKey] = pcRev.CompositeSha256;
                    }
                    continue;
                }

                if (hasHhFiles)
                {
                    Directory.CreateDirectory(stagingDir);
                    string tmpZip = Path.Combine(stagingDir, $".auto_in_{Guid.NewGuid():N}.zip");
                    try
                    {
                        await _client.PullSavesAsync(peer.HostIp, peer.HttpPort, remoteGame.GameId, tmpZip, ct, paired.AuthToken).ConfigureAwait(false);
                        SaveSyncResponse resp = await SaveStagingManager.StageAndEvaluateIncomingSaveZipAsync(
                            tmpZip,
                            memcardDir,
                            stagingDir,
                            backupDir,
                            gameId,
                            proj.Snapshot.Title,
                            proj.Snapshot.PlatformId,
                            pcRev,
                            revStatePath,
                            string.IsNullOrWhiteSpace(paired.Alias) ? peer.Alias : paired.Alias,
                            ct).ConfigureAwait(false);
                        if (resp.Status == SaveSyncStatus.AutoPromoted)
                        {
                            SaveRevisionState updatedRev = SaveRevisionTracker.RefreshAndGetState(memcardDir, revStatePath, gameId, "Golem");
                            if (!string.IsNullOrEmpty(updatedRev.CompositeSha256))
                            {
                                _lastAutoSyncedSaveHashByPeerGame[syncKey] = updatedRev.CompositeSha256;
                            }
                        }
                        if (resp.Status is SaveSyncStatus.AutoPromoted or SaveSyncStatus.ConflictHeld)
                        {
                            ActivityLog?.Invoke(FormatShortSaveSyncLog("←", proj.Snapshot.Title, resp.Status, resp.Message));
                            SaveSynced?.Invoke(resp);
                        }
                    }
                    finally
                    {
                        try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
                    }
                }
            }
        }
        catch
        {
        }
    }

    public bool HasLocalSaveFiles(string? portDir)
    {
        if (string.IsNullOrWhiteSpace(portDir)) return false;
        string memcardDir = Path.Combine(portDir, "userdata", "memcard");
        if (!Directory.Exists(memcardDir)) return false;
        try
        {
            return Directory.EnumerateFiles(memcardDir, "*", SearchOption.AllDirectories).Any();
        }
        catch
        {
            return false;
        }
    }

    public async Task<SaveSendGameResult> SendSavesToTargetAsync(
        ResolvedProjectRecord proj,
        HandheldSendTarget target,
        CancellationToken ct = default,
        bool isAutoSync = false)
    {
        string gameId = SyncPathHelper.SlugifyGameId(proj.Snapshot.Title);
        string title = proj.Snapshot.Title;
        string? portDir = proj.Snapshot.PcPortDir;
        if (string.IsNullOrWhiteSpace(portDir) || !HasLocalSaveFiles(portDir))
        {
            return new SaveSendGameResult(gameId, title, null, SkippedEmpty: true, Success: false, $"No saves: {GameLibraryService.CleanDisplayTitle(title)}");
        }

        string tmpZip = Path.Combine(Path.GetTempPath(), $"golem_saves_{Guid.NewGuid():N}.zip");
        try
        {
            string memcardDir = Path.Combine(portDir, "userdata", "memcard");
            string revStatePath = Path.Combine(portDir, "userdata", "save_revision.json");
            SaveRevisionState revState = SaveRevisionTracker.RefreshAndGetState(memcardDir, revStatePath, gameId, "Golem");
            await SaveStagingManager.CreateSaveZipAsync(
                memcardDir,
                gameId,
                title,
                proj.Snapshot.PlatformId,
                GetDeviceAlias(),
                tmpZip,
                revState.Revision,
                revState.LastSyncedRevision,
                ct).ConfigureAwait(false);

            SaveSyncResponse? resp = await _client.PushSavesAsync(
                target.Host,
                target.Port,
                gameId,
                tmpZip,
                ct: ct,
                authToken: target.AuthToken).ConfigureAwait(false);

            SaveSyncStatus status = resp?.Status ?? SaveSyncStatus.AutoPromoted;
            string msg = resp?.Message ?? "Saves sent.";
            bool ok = status is SaveSyncStatus.AutoPromoted or SaveSyncStatus.Identical;
            if (ok)
            {
                SaveRevisionTracker.RecordSyncedState(memcardDir, revStatePath, gameId, revState.Revision, target.Alias);
            }
            if (!isAutoSync || status != SaveSyncStatus.Identical)
            {
                ActivityLog?.Invoke(FormatShortSaveSyncLog("→", title, status, msg));
            }
            return new SaveSendGameResult(gameId, title, status, SkippedEmpty: false, Success: ok, msg);
        }
        catch (Exception ex)
        {
            ActivityLog?.Invoke($"Save sync failed: {GameLibraryService.CleanDisplayTitle(title)}");
            return new SaveSendGameResult(gameId, title, null, SkippedEmpty: false, Success: false, ex.Message);
        }
        finally
        {
            try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
        }
    }

    public async Task<BulkSaveSendSummary> SendAllSavesToTargetAsync(
        IReadOnlyList<ResolvedProjectRecord> projects,
        HandheldSendTarget target,
        IProgress<(int Current, int Total, string Message)>? progress = null,
        CancellationToken ct = default)
    {
        var candidates = new List<ResolvedProjectRecord>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int skippedEmpty = 0;

        foreach (ResolvedProjectRecord proj in projects)
        {
            string gameId = SyncPathHelper.SlugifyGameId(proj.Snapshot.Title);
            if (!seen.Add(gameId)) continue;
            if (!HasLocalSaveFiles(proj.Snapshot.PcPortDir))
            {
                skippedEmpty++;
                continue;
            }
            candidates.Add(proj);
        }

        var results = new List<SaveSendGameResult>();
        int sent = 0;
        int identical = 0;
        int conflict = 0;
        int failed = 0;
        string? firstError = null;

        for (int i = 0; i < candidates.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            ResolvedProjectRecord proj = candidates[i];
            progress?.Report((i + 1, candidates.Count, $"Sending {proj.Snapshot.Title} saves to {target.Alias} ({i + 1}/{candidates.Count})..."));
            SaveSendGameResult res = await SendSavesToTargetAsync(proj, target, ct).ConfigureAwait(false);
            results.Add(res);

            if (res.SkippedEmpty)
            {
                skippedEmpty++;
            }
            else if (res.Success)
            {
                if (res.Status == SaveSyncStatus.Identical) identical++;
                else sent++;
            }
            else if (res.Status == SaveSyncStatus.ConflictHeld)
            {
                conflict++;
            }
            else
            {
                failed++;
                firstError ??= res.Message;
            }
        }

        return new BulkSaveSendSummary(target.Alias, sent, identical, conflict, skippedEmpty, failed, results, firstError);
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
