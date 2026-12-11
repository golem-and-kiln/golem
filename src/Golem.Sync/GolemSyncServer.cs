using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging;

namespace Golem.Sync;

public sealed record SaveLocationInfo(string MemcardDir, string StagingDir, string BackupDir, string RevisionStatePath, string GameTitle, string Platform);

public sealed record BugBundleReceiveRequest(string GameId, string GameTitle, string FileName, Stream Body);

public sealed class GolemSyncServer : IAsyncDisposable, IDisposable
{
    private readonly string _role;
    private readonly int _port;
    private int _boundPort;
    private readonly Func<PeerAnnouncement> _infoFactory;
    private readonly HandheldStorageManager? _playStorage;
    private readonly Func<string, SaveLocationInfo?>? _buildSaveResolver;
    private readonly Func<BugBundleReceiveRequest, CancellationToken, Task<BugBundleUploadResult>>? _buildBugHandler;
    private readonly Func<List<CatalogGameItem>>? _buildCatalogProvider;
    private readonly Func<string, string, string?>? _buildArtworkResolver;
    private readonly Func<string, CancellationToken, Task<string?>>? _buildRcZipProvider;
    private readonly Func<string, (string Path, string FileName, string Platform, string Sha256)?>? _buildRomResolver;
    private readonly Func<PlayUpdateManifest?>? _buildPlayUpdateManifestProvider;
    private readonly Func<string, string?>? _buildPlayUpdatePackageResolver;
    private WebApplication? _app;
    private bool _disposed;

    public int ListenPort => _boundPort > 0 ? _boundPort : _port;
    public bool IsRunning { get; private set; }
    public string? LastError { get; private set; }

    public event Action<string>? ActivityLog;
    public event Action? LibraryChanged;
    public event Action<SaveSyncResponse>? SaveSynced;
    public event Action<BugBundleUploadResult>? BugBundleReceived;
    public event Action<CatalogPushEnvelope>? CatalogPushed;
    public event Action<string, string>? ArtworkReceived;
    public event Action<HandheldTransferStatusUpdate>? TransferStatusReceived;
    public Func<List<HandheldPendingRequest>>? PendingRequestsProvider { get; set; }

    public static GolemSyncServer CreatePlayServer(
        int port,
        Func<PeerAnnouncement> infoFactory,
        HandheldStorageManager playStorage)
        => new("play", port, infoFactory, playStorage, null, null, null, null, null, null, null, null);

    public static GolemSyncServer CreateBuildServer(
        int port,
        Func<PeerAnnouncement> infoFactory,
        Func<string, SaveLocationInfo?> buildSaveResolver,
        Func<BugBundleReceiveRequest, CancellationToken, Task<BugBundleUploadResult>> buildBugHandler,
        Func<List<CatalogGameItem>>? buildCatalogProvider = null,
        Func<string, string, string?>? buildArtworkResolver = null,
        Func<string, CancellationToken, Task<string?>>? buildRcZipProvider = null,
        Func<string, (string Path, string FileName, string Platform, string Sha256)?>? buildRomResolver = null,
        Func<PlayUpdateManifest?>? buildPlayUpdateManifestProvider = null,
        Func<string, string?>? buildPlayUpdatePackageResolver = null)
        => new("build", port, infoFactory, null, buildSaveResolver, buildBugHandler, buildCatalogProvider, buildArtworkResolver, buildRcZipProvider, buildRomResolver, buildPlayUpdateManifestProvider, buildPlayUpdatePackageResolver);

    private GolemSyncServer(
        string role,
        int port,
        Func<PeerAnnouncement> infoFactory,
        HandheldStorageManager? playStorage,
        Func<string, SaveLocationInfo?>? buildSaveResolver,
        Func<BugBundleReceiveRequest, CancellationToken, Task<BugBundleUploadResult>>? buildBugHandler,
        Func<List<CatalogGameItem>>? buildCatalogProvider,
        Func<string, string, string?>? buildArtworkResolver,
        Func<string, CancellationToken, Task<string?>>? buildRcZipProvider,
        Func<string, (string Path, string FileName, string Platform, string Sha256)?>? buildRomResolver,
        Func<PlayUpdateManifest?>? buildPlayUpdateManifestProvider,
        Func<string, string?>? buildPlayUpdatePackageResolver)
    {
        _role = role;
        _port = port;
        _boundPort = port;
        _infoFactory = infoFactory;
        _playStorage = playStorage;
        _buildSaveResolver = buildSaveResolver;
        _buildBugHandler = buildBugHandler;
        _buildCatalogProvider = buildCatalogProvider;
        _buildArtworkResolver = buildArtworkResolver;
        _buildRcZipProvider = buildRcZipProvider;
        _buildRomResolver = buildRomResolver;
        _buildPlayUpdateManifestProvider = buildPlayUpdateManifestProvider;
        _buildPlayUpdatePackageResolver = buildPlayUpdatePackageResolver;
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        if (IsRunning || _disposed) return;

        Environment.SetEnvironmentVariable("DOTNET_HOSTBUILDER__RELOADCONFIGONCHANGE", "false");

        var candidatePorts = new List<int> { _port, _port, _port, _port, _port };
        if (_role == "play")
        {
            for (int p = _port + 2; p <= _port + 12; p++)
            {
                if (p == GolemSyncDefaults.DefaultBuildPort) continue;
                candidatePorts.Add(p);
            }
        }

        Exception? lastEx = null;
        for (int i = 0; i < candidatePorts.Count; i++)
        {
            if (_disposed || ct.IsCancellationRequested) break;
            int candidatePort = candidatePorts[i];
            WebApplication? app = null;
            try
            {
                WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
                {
                    ContentRootPath = AppContext.BaseDirectory
                });
                builder.Logging.ClearProviders();
                builder.WebHost.ConfigureKestrel(options =>
                {
                    options.Limits.MaxRequestBodySize = null;
                    options.Limits.MinRequestBodyDataRate = null;
                    options.Limits.MinResponseDataRate = null;
                    options.Listen(IPAddress.Any, candidatePort);
                });

                app = builder.Build();
                ConfigureRoutes(app);
                await app.StartAsync(ct).ConfigureAwait(false);
                _app = app;
                _boundPort = candidatePort;
                IsRunning = true;
                LastError = null;
                ActivityLog?.Invoke($"HTTP listener started ({_role}) on port {_boundPort}.");
                return;
            }
            catch (Exception ex)
            {
                lastEx = ex;
                LastError = ex.Message;
                if (app is not null)
                {
                    try { await app.DisposeAsync().ConfigureAwait(false); } catch { }
                }
                if (candidatePort == _port && i < 4)
                {
                    await Task.Delay(250, ct).ConfigureAwait(false);
                }
            }
        }

        LastError = lastEx?.Message ?? $"Failed to bind HTTP listener on port {_port}.";
        ActivityLog?.Invoke($"HTTP listener failed on port {_port}: {LastError}");
    }

    private void ConfigureRoutes(WebApplication app)
    {
        app.MapGet("/api/info", () =>
        {
            PeerAnnouncement info = _infoFactory();
            info.Protocol = GolemSyncDefaults.ProtocolId;
            info.Role = _role;
            info.HttpPort = ListenPort;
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
            string gameId = ctx.Request.Headers["X-Golem-Game-Id"].FirstOrDefault() ?? "";

            if (string.IsNullOrWhiteSpace(fileName))
            {
                return Results.BadRequest(new { error = "Missing X-Golem-Filename header." });
            }

            ActivityLog?.Invoke($"Receiving ROM '{fileName}' ({platform})...");
            RomVaultEntry entry = await storage.ReceiveRomStreamAsync(ctx.Request.Body, platform, fileName, sha256, gameId, ct).ConfigureAwait(false);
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

                SaveRevisionState localRev = storage.RefreshSaveRevision(safeId, "Golem Play");
                SaveSyncResponse response = await SaveStagingManager.StageAndEvaluateIncomingSaveZipAsync(
                    tmpZip,
                    storage.GetGameMemcardDir(safeId),
                    storage.GetGameStagingDir(safeId),
                    storage.GetGameBackupDir(safeId),
                    safeId,
                    localRevisionState: localRev,
                    localRevisionStatePath: storage.GetSaveRevisionPath(safeId),
                    incomingOrigin: "Golem",
                    ct: ct).ConfigureAwait(false);

                if (response.Status == SaveSyncStatus.AutoPromoted)
                {
                    storage.MarkAllCurrentSavesOrigin(safeId, "Golem");
                }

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
            SaveRevisionState revState = storage.RefreshSaveRevision(safeId, "Golem Play");
            string tmpZip = Path.Combine(storage.SavesStagingDir, $".outgoing_{Guid.NewGuid():N}.zip");
            await SaveStagingManager.CreateSaveZipAsync(
                memcardDir,
                safeId,
                game?.GameTitle ?? safeId,
                game?.Platform ?? "",
                storage.Settings.DeviceAlias,
                tmpZip,
                revState.Revision,
                revState.LastSyncedRevision,
                ct).ConfigureAwait(false);

            byte[] bytes = await File.ReadAllBytesAsync(tmpZip, ct).ConfigureAwait(false);
            try { File.Delete(tmpZip); } catch { }
            return Results.File(bytes, "application/zip", $"{safeId}_saves.zip");
        });

        app.MapPost("/api/catalog-push", async (HttpRequest req, CancellationToken ct) =>
        {
            CatalogPushEnvelope? env = await JsonSerializer.DeserializeAsync<CatalogPushEnvelope>(req.Body, GolemSyncDefaults.JsonOptions, ct).ConfigureAwait(false);
            if (env is null)
            {
                return Results.BadRequest(new { error = "Invalid catalog push payload." });
            }
            CatalogPushed?.Invoke(env);
            return Results.Json(new { accepted = true, count = env.Items.Count }, GolemSyncDefaults.JsonOptions);
        });

        app.MapPost("/api/artwork/{gameId}/{kind}", async (HttpContext ctx, string gameId, string kind, CancellationToken ct) =>
        {
            DisableRequestBodyLimit(ctx);
            string safeId = SyncPathHelper.SanitizeSegment(gameId);
            using var ms = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(ms, ct).ConfigureAwait(false);
            byte[] bytes = ms.ToArray();
            if (bytes.Length == 0)
            {
                return Results.BadRequest(new { error = "Empty artwork payload." });
            }

            string? headerExt = ctx.Request.Headers["X-Golem-Ext"].FirstOrDefault();
            string ext = !string.IsNullOrWhiteSpace(headerExt)
                ? headerExt.Trim()
                : ctx.Request.ContentType switch
                {
                    "image/jpeg" => ".jpg",
                    "image/webp" => ".webp",
                    _ => ".png"
                };

            storage.SaveArtwork(safeId, kind, ext, bytes);
            ArtworkReceived?.Invoke(safeId, kind);
            return Results.Ok();
        });

        app.MapGet("/api/pending-requests", () =>
        {
            List<HandheldPendingRequest> list = PendingRequestsProvider?.Invoke() ?? [];
            return Results.Json(list, GolemSyncDefaults.JsonOptions);
        });

        app.MapPost("/api/transfer-status", async (HttpRequest req, CancellationToken ct) =>
        {
            HandheldTransferStatusUpdate? update = await JsonSerializer.DeserializeAsync<HandheldTransferStatusUpdate>(req.Body, GolemSyncDefaults.JsonOptions, ct).ConfigureAwait(false);
            if (update is null)
            {
                return Results.BadRequest(new { error = "Invalid transfer status payload." });
            }
            TransferStatusReceived?.Invoke(update);
            return Results.Ok();
        });
    }

    private void ConfigureBuildRoutes(WebApplication app)
    {
        app.MapGet("/api/catalog", () =>
        {
            try
            {
                List<CatalogGameItem> items = _buildCatalogProvider?.Invoke() ?? [];
                return Results.Json(items, GolemSyncDefaults.JsonOptions);
            }
            catch (Exception ex)
            {
                ActivityLog?.Invoke($"Catalog generation error: {ex.Message}");
                return Results.Json(new { error = $"Catalog build failed: {ex.Message}" }, GolemSyncDefaults.JsonOptions, statusCode: StatusCodes.Status500InternalServerError);
            }
        });

        app.MapGet("/api/artwork/{gameId}/{kind}", (string gameId, string kind) =>
        {
            string? filePath = _buildArtworkResolver?.Invoke(gameId, kind);
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return Results.NotFound();
            }
            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            string contentType = ext switch
            {
                ".jpg" or ".jpeg" => "image/jpeg",
                ".webp" => "image/webp",
                _ => "image/png"
            };
            return Results.File(filePath, contentType);
        });

        app.MapGet("/api/download/rc/{gameId}", async (HttpContext ctx, string gameId, CancellationToken ct) =>
        {
            if (_buildRcZipProvider is null) return Results.NotFound();
            string? zipPath = await _buildRcZipProvider(gameId, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            {
                return Results.NotFound(new { error = $"No downloadable RC bundle for '{gameId}'." });
            }

            try
            {
                ctx.Response.ContentType = "application/zip";
                ctx.Response.ContentLength = new FileInfo(zipPath).Length;
                await using var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 128, useAsync: true);
                await fs.CopyToAsync(ctx.Response.Body, ct).ConfigureAwait(false);
                return Results.Empty;
            }
            finally
            {
                try { File.Delete(zipPath); } catch { }
            }
        });

        app.MapGet("/api/download/rom/{gameId}", async (HttpContext ctx, string gameId, CancellationToken ct) =>
        {
            (string Path, string FileName, string Platform, string Sha256)? rom = _buildRomResolver?.Invoke(gameId);
            if (rom is null || !File.Exists(rom.Value.Path))
            {
                return Results.NotFound(new { error = $"No ROM available for '{gameId}'." });
            }

            ctx.Response.Headers["X-Golem-Filename"] = WebUtility.UrlEncode(rom.Value.FileName);
            ctx.Response.Headers["X-Golem-Platform"] = rom.Value.Platform;
            ctx.Response.Headers["X-Golem-Sha256"] = rom.Value.Sha256;
            ctx.Response.ContentType = "application/octet-stream";
            ctx.Response.ContentLength = new FileInfo(rom.Value.Path).Length;
            await using var fs = new FileStream(rom.Value.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1024 * 256, useAsync: true);
            await fs.CopyToAsync(ctx.Response.Body, ct).ConfigureAwait(false);
            return Results.Empty;
        });

        app.MapGet("/api/saves/{gameId}", async (string gameId, CancellationToken ct) =>
        {
            SaveLocationInfo? loc = _buildSaveResolver?.Invoke(gameId);
            if (loc is null)
            {
                return Results.NotFound(new { error = $"No matching PC port project found for '{gameId}'." });
            }

            Directory.CreateDirectory(loc.StagingDir);
            SaveRevisionState revState = SaveRevisionTracker.RefreshAndGetState(loc.MemcardDir, loc.RevisionStatePath, gameId, "Golem");
            string tmpZip = Path.Combine(loc.StagingDir, $".outgoing_{Guid.NewGuid():N}.zip");
            try
            {
                await SaveStagingManager.CreateSaveZipAsync(
                    loc.MemcardDir,
                    gameId,
                    loc.GameTitle,
                    loc.Platform,
                    _infoFactory().Alias,
                    tmpZip,
                    revState.Revision,
                    revState.LastSyncedRevision,
                    ct).ConfigureAwait(false);

                byte[] bytes = await File.ReadAllBytesAsync(tmpZip, ct).ConfigureAwait(false);
                return Results.File(bytes, "application/zip", $"{gameId}_saves.zip");
            }
            finally
            {
                try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
            }
        });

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

                SaveRevisionState localRev = SaveRevisionTracker.RefreshAndGetState(loc.MemcardDir, loc.RevisionStatePath, gameId, "Golem");
                SaveSyncResponse response = await SaveStagingManager.StageAndEvaluateIncomingSaveZipAsync(
                    tmpZip,
                    loc.MemcardDir,
                    loc.StagingDir,
                    loc.BackupDir,
                    gameId,
                    loc.GameTitle,
                    loc.Platform,
                    localRev,
                    loc.RevisionStatePath,
                    "Golem Play",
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

        app.MapGet("/api/golem-play/manifest", () =>
        {
            PlayUpdateManifest? manifest = _buildPlayUpdateManifestProvider?.Invoke();
            return manifest is null
                ? Results.NotFound(new { error = "No Golem Play update manifest published on this Build PC." })
                : Results.Json(manifest, GolemSyncDefaults.JsonOptions);
        });

        app.MapGet("/api/golem-play/package/{rid}", async (HttpContext ctx, string rid, CancellationToken ct) =>
        {
            string? pkgPath = _buildPlayUpdatePackageResolver?.Invoke(rid);
            if (string.IsNullOrWhiteSpace(pkgPath) || !File.Exists(pkgPath))
            {
                return Results.NotFound(new { error = $"No Golem Play package available for '{rid}'." });
            }

            ctx.Response.ContentType = pkgPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                ? "application/zip"
                : "application/gzip";
            ctx.Response.ContentLength = new FileInfo(pkgPath).Length;
            await using var fs = new FileStream(pkgPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 128, useAsync: true);
            await fs.CopyToAsync(ctx.Response.Body, ct).ConfigureAwait(false);
            return Results.Empty;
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
            try
            {
                using var stopCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
                await _app.StopAsync(stopCts.Token).ConfigureAwait(false);
            }
            catch { }
            try { await _app.DisposeAsync().ConfigureAwait(false); } catch { }
        }
    }

    public void Dispose()
    {
        try
        {
            Task.Run(() => DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
        }
    }
}
