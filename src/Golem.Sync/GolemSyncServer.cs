using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging;

namespace Golem.Sync;

public sealed record SaveLocationInfo(string MemcardDir, string StagingDir, string BackupDir, string GameTitle, string Platform);

public sealed record BugBundleReceiveRequest(string GameId, string GameTitle, string FileName, Stream Body);

public sealed class GolemSyncServer : IAsyncDisposable, IDisposable
{
    private readonly string _role;
    private readonly int _port;
    private readonly Func<PeerAnnouncement> _infoFactory;
    private readonly HandheldStorageManager? _playStorage;
    private readonly Func<string, SaveLocationInfo?>? _buildSaveResolver;
    private readonly Func<BugBundleReceiveRequest, CancellationToken, Task<BugBundleUploadResult>>? _buildBugHandler;
    private WebApplication? _app;
    private bool _disposed;

    public int ListenPort => _port;
    public bool IsRunning { get; private set; }
    public string? LastError { get; private set; }

    public event Action<string>? ActivityLog;
    public event Action? LibraryChanged;
    public event Action<SaveSyncResponse>? SaveSynced;
    public event Action<BugBundleUploadResult>? BugBundleReceived;

    public static GolemSyncServer CreatePlayServer(
        int port,
        Func<PeerAnnouncement> infoFactory,
        HandheldStorageManager playStorage)
        => new("play", port, infoFactory, playStorage, null, null);

    public static GolemSyncServer CreateBuildServer(
        int port,
        Func<PeerAnnouncement> infoFactory,
        Func<string, SaveLocationInfo?> buildSaveResolver,
        Func<BugBundleReceiveRequest, CancellationToken, Task<BugBundleUploadResult>> buildBugHandler)
        => new("build", port, infoFactory, null, buildSaveResolver, buildBugHandler);

    private GolemSyncServer(
        string role,
        int port,
        Func<PeerAnnouncement> infoFactory,
        HandheldStorageManager? playStorage,
        Func<string, SaveLocationInfo?>? buildSaveResolver,
        Func<BugBundleReceiveRequest, CancellationToken, Task<BugBundleUploadResult>>? buildBugHandler)
    {
        _role = role;
        _port = port;
        _infoFactory = infoFactory;
        _playStorage = playStorage;
        _buildSaveResolver = buildSaveResolver;
        _buildBugHandler = buildBugHandler;
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        if (IsRunning || _disposed) return;

        try
        {
            WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(options =>
            {
                options.Limits.MaxRequestBodySize = null;
                options.Limits.MinRequestBodyDataRate = null;
                options.Limits.MinResponseDataRate = null;
                options.Listen(IPAddress.Any, _port);
            });

            WebApplication app = builder.Build();
            ConfigureRoutes(app);
            await app.StartAsync(ct).ConfigureAwait(false);
            _app = app;
            IsRunning = true;
            LastError = null;
            ActivityLog?.Invoke($"HTTP listener started ({_role}) on port {_port}.");
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            ActivityLog?.Invoke($"HTTP listener failed on port {_port}: {ex.Message}");
        }
    }

    private void ConfigureRoutes(WebApplication app)
    {
        app.MapGet("/api/info", () =>
        {
            PeerAnnouncement info = _infoFactory();
            info.Protocol = GolemSyncDefaults.ProtocolId;
            info.Role = _role;
            info.HttpPort = _port;
            if (string.IsNullOrWhiteSpace(info.HostIp))
            {
                info.HostIp = LanDiscoveryService.GetPrimaryLocalIp();
            }
            info.Platform = OperatingSystem.IsLinux() ? "linux-x64" : OperatingSystem.IsWindows() ? "win-x64" : "other";
            info.LastSeenUtc = DateTime.UtcNow;
            return Results.Json(info, GolemSyncDefaults.JsonOptions);
        });

        if (_role == "play" && _playStorage is not null)
        {
            ConfigurePlayRoutes(app, _playStorage);
        }
        else if (_role == "build")
        {
            ConfigureBuildRoutes(app);
        }
    }

    private void ConfigurePlayRoutes(WebApplication app, HandheldStorageManager storage)
    {
        app.MapGet("/api/games", () =>
        {
            List<InstalledGameState> games = storage.GetInstalledGames();
            return Results.Json(games, GolemSyncDefaults.JsonOptions);
        });

        app.MapPost("/api/roms/check", async (HttpRequest req, CancellationToken ct) =>
        {
            RomCheckRequest? check = await JsonSerializer.DeserializeAsync<RomCheckRequest>(req.Body, GolemSyncDefaults.JsonOptions, ct).ConfigureAwait(false);
            if (check is null)
            {
                return Results.BadRequest(new { error = "Invalid JSON payload." });
            }
            RomCheckResponse res = storage.CheckRom(check);
            return Results.Json(res, GolemSyncDefaults.JsonOptions);
        });

        app.MapPost("/api/roms", async (HttpContext ctx, CancellationToken ct) =>
        {
            DisableRequestBodyLimit(ctx);
            string fileName = WebUtility.UrlDecode(ctx.Request.Headers["X-Golem-Filename"].FirstOrDefault() ?? "");
            string sha256 = ctx.Request.Headers["X-Golem-Sha256"].FirstOrDefault() ?? "";
            string platform = ctx.Request.Headers["X-Golem-Platform"].FirstOrDefault() ?? "other";

            if (string.IsNullOrWhiteSpace(fileName))
            {
                return Results.BadRequest(new { error = "Missing X-Golem-Filename header." });
            }

            ActivityLog?.Invoke($"Receiving ROM '{fileName}' ({platform})...");
            RomVaultEntry entry = await storage.ReceiveRomStreamAsync(ctx.Request.Body, platform, fileName, sha256, ct).ConfigureAwait(false);
            ActivityLog?.Invoke($"Stored ROM '{entry.FileName}' ({SyncPathHelper.FormatBytes(entry.SizeBytes)}).");
            LibraryChanged?.Invoke();
            return Results.Json(entry, GolemSyncDefaults.JsonOptions);
        });

        app.MapPost("/api/releases", async (HttpContext ctx, CancellationToken ct) =>
        {
            DisableRequestBodyLimit(ctx);
            ActivityLog?.Invoke("Receiving RC release bundle...");
            ReleaseManifest manifest = await storage.ReceiveReleaseZipAsync(ctx.Request.Body, ct).ConfigureAwait(false);
            ActivityLog?.Invoke($"Installed {manifest.GameTitle} ({manifest.Version}).");
            LibraryChanged?.Invoke();
            return Results.Json(manifest, GolemSyncDefaults.JsonOptions);
        });

        app.MapPost("/api/saves/{gameId}", async (HttpContext ctx, string gameId, CancellationToken ct) =>
        {
            DisableRequestBodyLimit(ctx);
            string safeId = SyncPathHelper.SanitizeSegment(gameId);
            string tmpZip = Path.Combine(storage.SavesStagingDir, $".incoming_{Guid.NewGuid():N}.zip");
            try
            {
                await using (var fs = new FileStream(tmpZip, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                {
                    await ctx.Request.Body.CopyToAsync(fs, ct).ConfigureAwait(false);
                }

                SaveSyncResponse response = await SaveStagingManager.StageAndEvaluateIncomingSaveZipAsync(
                    tmpZip,
                    storage.GetGameMemcardDir(safeId),
                    storage.GetGameStagingDir(safeId),
                    storage.GetGameBackupDir(safeId),
                    safeId,
                    ct: ct).ConfigureAwait(false);

                ActivityLog?.Invoke($"Save sync ({safeId}): {response.Status} — {response.Message}");
                SaveSynced?.Invoke(response);
                LibraryChanged?.Invoke();
                return Results.Json(response, GolemSyncDefaults.JsonOptions);
            }
            finally
            {
                try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
            }
        });

        app.MapGet("/api/saves/{gameId}", async (string gameId, CancellationToken ct) =>
        {
            string safeId = SyncPathHelper.SanitizeSegment(gameId);
            InstalledGameState? game = storage.GetInstalledGames()
                .FirstOrDefault(g => string.Equals(g.GameId, safeId, StringComparison.OrdinalIgnoreCase));
            string memcardDir = storage.GetGameMemcardDir(safeId);
            string tmpZip = Path.Combine(storage.SavesStagingDir, $".outgoing_{Guid.NewGuid():N}.zip");
            await SaveStagingManager.CreateSaveZipAsync(
                memcardDir,
                safeId,
                game?.GameTitle ?? safeId,
                game?.Platform ?? "",
                storage.Settings.DeviceAlias,
                tmpZip,
                ct).ConfigureAwait(false);

            byte[] bytes = await File.ReadAllBytesAsync(tmpZip, ct).ConfigureAwait(false);
            try { File.Delete(tmpZip); } catch { }
            return Results.File(bytes, "application/zip", $"{safeId}_saves.zip");
        });
    }

    private void ConfigureBuildRoutes(WebApplication app)
    {
        app.MapPost("/api/saves/{gameId}", async (HttpContext ctx, string gameId, CancellationToken ct) =>
        {
            DisableRequestBodyLimit(ctx);
            SaveLocationInfo? loc = _buildSaveResolver?.Invoke(gameId);
            if (loc is null)
            {
                return Results.NotFound(new { error = $"No matching PC port project found for '{gameId}'." });
            }

            Directory.CreateDirectory(loc.StagingDir);
            string tmpZip = Path.Combine(loc.StagingDir, $".incoming_{Guid.NewGuid():N}.zip");
            try
            {
                await using (var fs = new FileStream(tmpZip, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                {
                    await ctx.Request.Body.CopyToAsync(fs, ct).ConfigureAwait(false);
                }

                SaveSyncResponse response = await SaveStagingManager.StageAndEvaluateIncomingSaveZipAsync(
                    tmpZip,
                    loc.MemcardDir,
                    loc.StagingDir,
                    loc.BackupDir,
                    gameId,
                    loc.GameTitle,
                    loc.Platform,
                    ct).ConfigureAwait(false);

                ActivityLog?.Invoke($"Received saves for {loc.GameTitle}: {response.Status} — {response.Message}");
                SaveSynced?.Invoke(response);
                return Results.Json(response, GolemSyncDefaults.JsonOptions);
            }
            finally
            {
                try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
            }
        });

        app.MapPost("/api/bug-bundles", async (HttpContext ctx, CancellationToken ct) =>
        {
            DisableRequestBodyLimit(ctx);
            if (_buildBugHandler is null)
            {
                return Results.StatusCode(503);
            }

            string gameId = ctx.Request.Headers["X-Golem-Game-Id"].FirstOrDefault() ?? "";
            string gameTitle = WebUtility.UrlDecode(ctx.Request.Headers["X-Golem-Game-Title"].FirstOrDefault() ?? "");
            string fileName = WebUtility.UrlDecode(ctx.Request.Headers["X-Golem-FileName"].FirstOrDefault() ?? "golem_br-handheld-00001.zip");

            BugBundleUploadResult res = await _buildBugHandler(
                new BugBundleReceiveRequest(gameId, gameTitle, fileName, ctx.Request.Body),
                ct).ConfigureAwait(false);

            ActivityLog?.Invoke($"Bug bundle for {res.GameTitle}: {res.Message}");
            BugBundleReceived?.Invoke(res);
            return Results.Json(res, GolemSyncDefaults.JsonOptions);
        });
    }

    private static void DisableRequestBodyLimit(HttpContext ctx)
    {
        IHttpMaxRequestBodySizeFeature? feature = ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is not null && !feature.IsReadOnly)
        {
            feature.MaxRequestBodySize = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        IsRunning = false;
        if (_app is not null)
        {
            try { await _app.StopAsync().ConfigureAwait(false); } catch { }
            try { await _app.DisposeAsync().ConfigureAwait(false); } catch { }
        }
    }

    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
