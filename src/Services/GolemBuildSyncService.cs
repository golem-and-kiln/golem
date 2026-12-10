using System.Text;
using DecompObserver.Models;
using Golem.Sync;

namespace DecompObserver.Services;

public sealed class GolemBuildSyncService : IDisposable
{
    private readonly WorkspaceRegistryService _registry;
    private readonly GolemSyncClient _client;
    private readonly GolemSyncServer _server;
    private readonly LanDiscoveryService _discovery;
    private readonly object _projectsLock = new();
    private List<ResolvedProjectRecord> _projects = [];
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

    public GolemBuildSyncService(WorkspaceRegistryService registry)
    {
        _registry = registry;
        HandheldSyncSettings cfg = _registry.LoadConfigReadOnly().HandheldSync ?? new HandheldSyncSettings();
        int listenPort = cfg.ListenPort > 0 ? cfg.ListenPort : GolemSyncDefaults.DefaultBuildPort;

        _client = new GolemSyncClient();
        _server = GolemSyncServer.CreateBuildServer(
            listenPort,
            BuildAnnouncement,
            ResolveSaveLocation,
            HandleIncomingBugBundleAsync);

        _discovery = new LanDiscoveryService(BuildAnnouncement);

        _discovery.PeersChanged += () => PeersChanged?.Invoke();
        _server.ActivityLog += msg => ActivityLog?.Invoke(msg);
        _server.SaveSynced += resp => SaveSynced?.Invoke(resp);
        _server.BugBundleReceived += res => BugBundleReceived?.Invoke(res);
    }

    public void UpdateProjects(List<ResolvedProjectRecord> projects)
    {
        lock (_projectsLock)
        {
            _projects = projects.ToList();
        }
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

        // Append note + log info into userdata/port.log if present inside unpacked bundle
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

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _discovery.Dispose();
        _server.Dispose();
        _client.Dispose();
    }
}
