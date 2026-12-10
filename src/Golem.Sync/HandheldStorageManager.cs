using System.IO.Compression;
using System.Text.Json;

namespace Golem.Sync;

public sealed class PlaySettings
{
    public string DeviceAlias { get; set; } = Environment.MachineName;
    public int HttpPort { get; set; } = GolemSyncDefaults.DefaultPlayPort;
    public bool DeveloperMode { get; set; }
    public string ManualBuildHost { get; set; } = "";
    public int ManualBuildPort { get; set; } = GolemSyncDefaults.DefaultBuildPort;
    public string CustomProtonPath { get; set; } = "";
    public Dictionary<string, bool> PreferProtonByGame { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class ActiveReleasePointer
{
    public string GameId { get; set; } = "";
    public string ActiveVersion { get; set; } = "";
    public string? LastLaunchUtc { get; set; }
    public string? LastLaunchMode { get; set; }
    public int? LastExitCode { get; set; }
}

public sealed class HandheldStorageManager
{
    private readonly object _gate = new();

    public string RootDir { get; }
    public string RomsDir { get; }
    public string ReleasesDir { get; }
    public string SavesDir { get; }
    public string SavesStagingDir { get; }
    public string SavesBackupDir { get; }
    public string SettingsDir { get; }
    public string LogsDir { get; }
    public string BugBundlesDir { get; }
    public string ProtonPrefixDir { get; }
    public string MetadataDir { get; }
    public string ArtworkDir { get; }
    public string ControlsDir { get; }
    public string PlaySettingsPath { get; }
    public string RomsIndexPath { get; }

    public PlaySettings Settings { get; private set; }

    public HandheldStorageManager(string? explicitRoot = null)
    {
        RootDir = !string.IsNullOrWhiteSpace(explicitRoot)
            ? Path.GetFullPath(explicitRoot)
            : OperatingSystem.IsLinux()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "GolemPlay")
                : Path.Combine(AppContext.BaseDirectory, "GolemPlayData");

        RomsDir = Path.Combine(RootDir, "roms");
        ReleasesDir = Path.Combine(RootDir, "releases");
        SavesDir = Path.Combine(RootDir, "saves");
        SavesStagingDir = Path.Combine(RootDir, "saves_staging");
        SavesBackupDir = Path.Combine(RootDir, "saves_backup");
        SettingsDir = Path.Combine(RootDir, "settings");
        LogsDir = Path.Combine(RootDir, "logs");
        BugBundlesDir = Path.Combine(RootDir, "bug_bundles");
        ProtonPrefixDir = Path.Combine(RootDir, "proton_prefix");
        MetadataDir = Path.Combine(RootDir, "metadata");
        ArtworkDir = Path.Combine(RootDir, "artwork");
        ControlsDir = Path.Combine(RootDir, "controls");
        PlaySettingsPath = Path.Combine(RootDir, "play_settings.json");
        RomsIndexPath = Path.Combine(RomsDir, "roms_index.json");

        EnsureDirectories();
        Settings = LoadSettings();
    }

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(RootDir);
        Directory.CreateDirectory(RomsDir);
        Directory.CreateDirectory(ReleasesDir);
        Directory.CreateDirectory(SavesDir);
        Directory.CreateDirectory(SavesStagingDir);
        Directory.CreateDirectory(SavesBackupDir);
        Directory.CreateDirectory(SettingsDir);
        Directory.CreateDirectory(LogsDir);
        Directory.CreateDirectory(BugBundlesDir);
        Directory.CreateDirectory(ProtonPrefixDir);
        Directory.CreateDirectory(MetadataDir);
        Directory.CreateDirectory(ArtworkDir);
        Directory.CreateDirectory(ControlsDir);
    }

    public PlaySettings LoadSettings()
    {
        lock (_gate)
        {
            if (File.Exists(PlaySettingsPath))
            {
                try
                {
                    var loaded = JsonSerializer.Deserialize<PlaySettings>(File.ReadAllText(PlaySettingsPath), GolemSyncDefaults.JsonOptions);
                    if (loaded is not null)
                    {
                        if (string.IsNullOrWhiteSpace(loaded.DeviceAlias))
                            loaded.DeviceAlias = Environment.MachineName;
                        if (loaded.HttpPort <= 0)
                            loaded.HttpPort = GolemSyncDefaults.DefaultPlayPort;
                        if (loaded.ManualBuildPort <= 0)
                            loaded.ManualBuildPort = GolemSyncDefaults.DefaultBuildPort;
                        Settings = loaded;
                        return loaded;
                    }
                }
                catch
                {
                }
            }

            var fresh = new PlaySettings();
            Settings = fresh;
            SaveSettings(fresh);
            return fresh;
        }
    }

    public void SaveSettings(PlaySettings settings)
    {
        lock (_gate)
        {
            Settings = settings;
            Directory.CreateDirectory(RootDir);
            File.WriteAllText(PlaySettingsPath, JsonSerializer.Serialize(settings, GolemSyncDefaults.JsonOptions));
        }
    }

    public long GetFreeSpaceBytes()
    {
        try
        {
            return new DriveInfo(RootDir).AvailableFreeSpace;
        }
        catch
        {
            try
            {
                string? root = Path.GetPathRoot(RootDir);
                if (!string.IsNullOrWhiteSpace(root))
                {
                    return new DriveInfo(root).AvailableFreeSpace;
                }
            }
            catch
            {
            }
        }
        return 0;
    }

    public string GetGameMemcardDir(string gameId)
    {
        string safeId = SyncPathHelper.SanitizeSegment(gameId);
        string dir = Path.Combine(SavesDir, safeId, "memcard");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public string GetGameStagingDir(string gameId)
    {
        string safeId = SyncPathHelper.SanitizeSegment(gameId);
        string dir = Path.Combine(SavesStagingDir, safeId);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public string GetGameBackupDir(string gameId)
    {
        string safeId = SyncPathHelper.SanitizeSegment(gameId);
        string dir = Path.Combine(SavesBackupDir, safeId);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public string GetGameSettingsFile(string gameId)
    {
        string safeId = SyncPathHelper.SanitizeSegment(gameId);
        string dir = Path.Combine(SettingsDir, safeId);
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "settings.json");
    }

    public string GetGameLogPath(string gameId)
    {
        string safeId = SyncPathHelper.SanitizeSegment(gameId);
        string dir = Path.Combine(LogsDir, safeId);
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "port.log");
    }

    public string GetGameBugBundleDir(string gameId)
    {
        string safeId = SyncPathHelper.SanitizeSegment(gameId);
        string dir = Path.Combine(BugBundlesDir, safeId);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public string GetGameInGameReportsDir(string gameId)
    {
        string dir = Path.Combine(GetGameBugBundleDir(gameId), "in_game_reports");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public string GetProtonPrefixDir(string gameId)
    {
        string safeId = SyncPathHelper.SanitizeSegment(gameId);
        string dir = Path.Combine(ProtonPrefixDir, safeId);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public RomCheckResponse CheckRom(RomCheckRequest req)
    {
        lock (_gate)
        {
            List<RomVaultEntry> entries = LoadRomsIndex();
            if (!string.IsNullOrWhiteSpace(req.Sha256))
            {
                RomVaultEntry? byHash = entries.FirstOrDefault(e =>
                    string.Equals(e.Sha256, req.Sha256, StringComparison.OrdinalIgnoreCase));
                if (byHash is not null)
                {
                    string abs = SyncPathHelper.GetSafeSubPath(RomsDir, byHash.RelativePath);
                    if (File.Exists(abs))
                    {
                        return new RomCheckResponse { Exists = true, StoredPath = abs, Sha256 = byHash.Sha256 };
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(req.FileName))
            {
                string plat = SyncPathHelper.SanitizeSegment(string.IsNullOrWhiteSpace(req.Platform) ? "other" : req.Platform.ToLowerInvariant());
                string safeName = SyncPathHelper.SanitizeSegment(Path.GetFileName(req.FileName));
                string candidate = Path.Combine(RomsDir, plat, safeName);
                if (File.Exists(candidate))
                {
                    string actualSha = SyncPathHelper.ComputeSha256(candidate);
                    if (string.IsNullOrWhiteSpace(req.Sha256) || string.Equals(actualSha, req.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        return new RomCheckResponse { Exists = true, StoredPath = candidate, Sha256 = actualSha };
                    }
                }
            }

            return new RomCheckResponse { Exists = false };
        }
    }

    public async Task<RomVaultEntry> ReceiveRomStreamAsync(
        Stream body,
        string platform,
        string fileName,
        string? expectedSha256,
        CancellationToken ct = default)
    {
        string safePlatform = SyncPathHelper.SanitizeSegment(string.IsNullOrWhiteSpace(platform) ? "other" : platform.ToLowerInvariant());
        string safeFile = SyncPathHelper.SanitizeSegment(Path.GetFileName(fileName), "rom.bin");
        string platDir = Path.Combine(RomsDir, safePlatform);
        Directory.CreateDirectory(platDir);

        string destPath = Path.Combine(platDir, safeFile);
        string tmpPath = Path.Combine(platDir, $".tmp_{Guid.NewGuid():N}_{safeFile}");

        try
        {
            await using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024, useAsync: true))
            {
                await body.CopyToAsync(fs, 1024 * 1024, ct).ConfigureAwait(false);
            }

            string actualSha = await SyncPathHelper.ComputeSha256Async(tmpPath, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(expectedSha256) &&
                !string.Equals(actualSha, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"ROM SHA-256 mismatch: expected {expectedSha256}, got {actualSha}.");
            }

            if (File.Exists(destPath))
            {
                File.Delete(destPath);
            }
            File.Move(tmpPath, destPath);

            var entry = new RomVaultEntry
            {
                Platform = safePlatform,
                FileName = safeFile,
                RelativePath = SyncPathHelper.NormalizeForwardSlashes(Path.GetRelativePath(RomsDir, destPath)),
                Sha256 = actualSha,
                SizeBytes = new FileInfo(destPath).Length,
                AddedAtUtc = DateTime.UtcNow.ToString("O")
            };

            lock (_gate)
            {
                List<RomVaultEntry> entries = LoadRomsIndex();
                entries.RemoveAll(e =>
                    string.Equals(e.RelativePath, entry.RelativePath, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(e.Sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase));
                entries.Add(entry);
                SaveRomsIndex(entries);
            }

            return entry;
        }
        catch
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            throw;
        }
    }

    public string? ResolveRomPath(ReleaseManifest? manifest)
    {
        if (manifest is null) return null;
        lock (_gate)
        {
            List<RomVaultEntry> entries = LoadRomsIndex();
            if (!string.IsNullOrWhiteSpace(manifest.RomSha256))
            {
                RomVaultEntry? match = entries.FirstOrDefault(e =>
                    string.Equals(e.Sha256, manifest.RomSha256, StringComparison.OrdinalIgnoreCase));
                if (match is not null)
                {
                    string abs = SyncPathHelper.GetSafeSubPath(RomsDir, match.RelativePath);
                    if (File.Exists(abs)) return abs;
                }
            }

            if (!string.IsNullOrWhiteSpace(manifest.RomFileName))
            {
                string safePlat = SyncPathHelper.SanitizeSegment(string.IsNullOrWhiteSpace(manifest.Platform) ? "other" : manifest.Platform.ToLowerInvariant());
                string direct = Path.Combine(RomsDir, safePlat, Path.GetFileName(manifest.RomFileName));
                if (File.Exists(direct)) return direct;

                RomVaultEntry? byName = entries.FirstOrDefault(e =>
                    string.Equals(e.FileName, Path.GetFileName(manifest.RomFileName), StringComparison.OrdinalIgnoreCase));
                if (byName is not null)
                {
                    string abs = SyncPathHelper.GetSafeSubPath(RomsDir, byName.RelativePath);
                    if (File.Exists(abs)) return abs;
                }
            }
        }
        return null;
    }

    public async Task<ReleaseManifest> ReceiveReleaseZipAsync(Stream body, CancellationToken ct = default)
    {
        Directory.CreateDirectory(ReleasesDir);
        string tmpZip = Path.Combine(ReleasesDir, $".upload_{Guid.NewGuid():N}.zip");
        string? tmpExtract = null;

        try
        {
            await using (var fs = new FileStream(tmpZip, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024, useAsync: true))
            {
                await body.CopyToAsync(fs, 1024 * 1024, ct).ConfigureAwait(false);
            }

            tmpExtract = Path.Combine(ReleasesDir, $".unpack_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tmpExtract);

            using (ZipArchive zip = ZipFile.OpenRead(tmpZip))
            {
                foreach (ZipArchiveEntry entry in zip.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    if (string.IsNullOrEmpty(entry.Name)) continue;

                    if (SyncPathHelper.IsRetailMediaFile(entry.FullName))
                    {
                        throw new InvalidDataException($"Rejected RC bundle: retail media '{entry.FullName}' is forbidden in release archives.");
                    }

                    string dest = SyncPathHelper.GetSafeSubPath(tmpExtract, entry.FullName);
                    string? parent = Path.GetDirectoryName(dest);
                    if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);

                    await using Stream es = entry.Open();
                    await using var outFs = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true);
                    await es.CopyToAsync(outFs, ct).ConfigureAwait(false);
                }
            }

            string manifestPath = Path.Combine(tmpExtract, "manifest.json");
            if (!File.Exists(manifestPath))
            {
                throw new InvalidDataException("Invalid RC bundle: missing manifest.json.");
            }

            ReleaseManifest? manifest = JsonSerializer.Deserialize<ReleaseManifest>(
                await File.ReadAllTextAsync(manifestPath, ct).ConfigureAwait(false),
                GolemSyncDefaults.JsonOptions);
            if (manifest is null || string.IsNullOrWhiteSpace(manifest.GameTitle))
            {
                throw new InvalidDataException("Invalid RC bundle: manifest.json is empty or missing gameTitle.");
            }

            if (string.IsNullOrWhiteSpace(manifest.GameId))
            {
                manifest.GameId = SyncPathHelper.SlugifyGameId(manifest.GameTitle);
            }
            manifest.GameId = SyncPathHelper.SanitizeSegment(manifest.GameId);
            manifest.Version = SyncPathHelper.SanitizeSegment(string.IsNullOrWhiteSpace(manifest.Version)
                ? $"rc-{DateTime.UtcNow:yyyyMMdd-HHmmss}"
                : manifest.Version);

            string gameRoot = Path.Combine(ReleasesDir, manifest.GameId);
            Directory.CreateDirectory(gameRoot);
            string targetVersionDir = Path.Combine(gameRoot, manifest.Version);

            if (Directory.Exists(targetVersionDir))
            {
                Directory.Delete(targetVersionDir, recursive: true);
            }
            Directory.Move(tmpExtract, targetVersionDir);
            tmpExtract = null;

            EnsureUnixExecutablePermissions(targetVersionDir, manifest);
            if (manifest.Metadata is not null)
            {
                SaveGameMetadata(manifest.GameId, manifest.Metadata);
            }
            string bundledArtDir = Path.Combine(targetVersionDir, "artwork");
            if (Directory.Exists(bundledArtDir))
            {
                foreach (string artFile in Directory.EnumerateFiles(bundledArtDir))
                {
                    string name = Path.GetFileNameWithoutExtension(artFile).ToLowerInvariant();
                    string ext = Path.GetExtension(artFile);
                    if (name is "cover" or "hero")
                    {
                        SaveArtwork(manifest.GameId, name, ext, await File.ReadAllBytesAsync(artFile, ct).ConfigureAwait(false));
                    }
                }
            }
            SaveActivePointer(gameRoot, new ActiveReleasePointer
            {
                GameId = manifest.GameId,
                ActiveVersion = manifest.Version
            }, preserveLaunchStats: true);

            return manifest;
        }
        finally
        {
            try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
            try { if (tmpExtract is not null && Directory.Exists(tmpExtract)) Directory.Delete(tmpExtract, recursive: true); } catch { }
        }
    }

    public List<InstalledGameState> GetInstalledGames()
    {
        var results = new List<InstalledGameState>();
        if (!Directory.Exists(ReleasesDir)) return results;

        List<SaveConflictRecord> allConflicts = SaveStagingManager.ListPendingConflicts(SavesStagingDir);

        foreach (string gameDir in Directory.EnumerateDirectories(ReleasesDir))
        {
            string dirName = Path.GetFileName(gameDir);
            if (dirName.StartsWith('.')) continue;

            var versions = Directory.EnumerateDirectories(gameDir)
                .Select(Path.GetFileName)
                .Where(v => !string.IsNullOrWhiteSpace(v) && !v.StartsWith('.'))
                .OrderByDescending(v => v, StringComparer.OrdinalIgnoreCase)
                .Cast<string>()
                .ToList();

            if (versions.Count == 0) continue;

            ActiveReleasePointer? pointer = LoadActivePointer(gameDir);
            string activeVer = pointer is not null && versions.Contains(pointer.ActiveVersion, StringComparer.OrdinalIgnoreCase)
                ? pointer.ActiveVersion
                : versions[0];

            string activeDir = Path.Combine(gameDir, activeVer);
            string manifestPath = Path.Combine(activeDir, "manifest.json");
            if (!File.Exists(manifestPath)) continue;

            ReleaseManifest? manifest = null;
            try
            {
                manifest = JsonSerializer.Deserialize<ReleaseManifest>(File.ReadAllText(manifestPath), GolemSyncDefaults.JsonOptions);
            }
            catch
            {
            }
            if (manifest is null) continue;

            string gameId = string.IsNullOrWhiteSpace(manifest.GameId) ? dirName : manifest.GameId;
            bool hasLinux = !string.IsNullOrWhiteSpace(manifest.LinuxRelativeExe)
                && File.Exists(SyncPathHelper.GetSafeSubPath(activeDir, manifest.LinuxRelativeExe));
            bool hasWin = !string.IsNullOrWhiteSpace(manifest.WindowsRelativeExe)
                && File.Exists(SyncPathHelper.GetSafeSubPath(activeDir, manifest.WindowsRelativeExe));
            string? resolvedRom = ResolveRomPath(manifest);

            string inGameReportsDir = Path.Combine(BugBundlesDir, SyncPathHelper.SanitizeSegment(gameId), "in_game_reports");
            int bugCount = Directory.Exists(inGameReportsDir)
                ? Directory.EnumerateFiles(inGameReportsDir, "*.zip", SearchOption.TopDirectoryOnly).Count()
                : 0;

            results.Add(new InstalledGameState
            {
                GameId = gameId,
                GameTitle = manifest.GameTitle,
                Platform = manifest.Platform,
                ActiveVersion = activeVer,
                InstalledVersions = versions,
                ActiveReleaseDir = activeDir,
                HasLinuxBinary = hasLinux,
                HasWindowsBinary = hasWin,
                LinuxRelativeExe = manifest.LinuxRelativeExe,
                WindowsRelativeExe = manifest.WindowsRelativeExe,
                RomFileName = manifest.RomFileName,
                RomSha256 = manifest.RomSha256,
                HasRom = resolvedRom is not null,
                ResolvedRomPath = resolvedRom,
                ModCount = manifest.ModFolders.Count,
                ModFolders = manifest.ModFolders,
                PendingConflictCount = allConflicts.Count(c => string.Equals(c.GameId, gameId, StringComparison.OrdinalIgnoreCase)),
                PendingBugReportCount = bugCount,
                LastLaunchUtc = pointer?.LastLaunchUtc,
                LastLaunchMode = pointer?.LastLaunchMode,
                LastExitCode = pointer?.LastExitCode,
                Manifest = manifest,
                Metadata = manifest.Metadata ?? LoadGameMetadata(gameId),
                CoverImagePath = GetArtworkPath(gameId, "cover"),
                HeroImagePath = GetArtworkPath(gameId, "hero")
            });
        }

        return results.OrderBy(g => g.GameTitle, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public void SaveGameMetadata(string gameId, GameMetadataPayload metadata)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(MetadataDir);
            string path = Path.Combine(MetadataDir, $"{SyncPathHelper.SanitizeSegment(gameId)}.json");
            File.WriteAllText(path, JsonSerializer.Serialize(metadata, GolemSyncDefaults.JsonOptions));
        }
    }

    public GameMetadataPayload? LoadGameMetadata(string gameId)
    {
        string path = Path.Combine(MetadataDir, $"{SyncPathHelper.SanitizeSegment(gameId)}.json");
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<GameMetadataPayload>(File.ReadAllText(path), GolemSyncDefaults.JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public string SaveArtwork(string gameId, string kind, string ext, byte[] bytes)
    {
        string safeKind = kind.Equals("hero", StringComparison.OrdinalIgnoreCase) ? "hero" : "cover";
        string safeExt = string.IsNullOrWhiteSpace(ext) ? ".png" : (ext.StartsWith('.') ? ext.ToLowerInvariant() : "." + ext.ToLowerInvariant());
        string dir = Path.Combine(ArtworkDir, SyncPathHelper.SanitizeSegment(gameId));
        Directory.CreateDirectory(dir);
        foreach (string old in Directory.EnumerateFiles(dir, $"{safeKind}.*"))
        {
            try { File.Delete(old); } catch { }
        }
        string dest = Path.Combine(dir, $"{safeKind}{safeExt}");
        File.WriteAllBytes(dest, bytes);
        return dest;
    }

    public string? GetArtworkPath(string gameId, string kind)
    {
        string safeKind = kind.Equals("hero", StringComparison.OrdinalIgnoreCase) ? "hero" : "cover";
        string dir = Path.Combine(ArtworkDir, SyncPathHelper.SanitizeSegment(gameId));
        if (!Directory.Exists(dir)) return null;
        return Directory.EnumerateFiles(dir, $"{safeKind}.*").FirstOrDefault();
    }

    public GameControlsConfig LoadOrCreateControls(string gameId, string platform)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(ControlsDir);
            string safeId = SyncPathHelper.SanitizeSegment(gameId);
            string path = Path.Combine(ControlsDir, $"{safeId}.json");
            if (File.Exists(path))
            {
                try
                {
                    var loaded = JsonSerializer.Deserialize<GameControlsConfig>(File.ReadAllText(path), GolemSyncDefaults.JsonOptions);
                    if (loaded is not null)
                    {
                        loaded.GameId = safeId;
                        if (string.IsNullOrWhiteSpace(loaded.Platform)) loaded.Platform = platform;
                        return PortControlsTranslator.NormalizeSorted(loaded);
                    }
                }
                catch
                {
                }
            }

            GameControlsConfig fresh = PortControlsTranslator.BuildDefaultConfig(safeId, platform);
            File.WriteAllText(path, JsonSerializer.Serialize(fresh, GolemSyncDefaults.JsonOptions));
            return fresh;
        }
    }

    public void SaveControls(GameControlsConfig config)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(ControlsDir);
            string safeId = SyncPathHelper.SanitizeSegment(config.GameId);
            config.GameId = safeId;
            config.UpdatedUtc = DateTime.UtcNow.ToString("O");
            PortControlsTranslator.NormalizeSorted(config);
            string path = Path.Combine(ControlsDir, $"{safeId}.json");
            File.WriteAllText(path, JsonSerializer.Serialize(config, GolemSyncDefaults.JsonOptions));
            PortControlsTranslator.ApplyControlsToSettingsJson(GetGameSettingsFile(safeId), config);
        }
    }

    public void MarkAllCurrentSavesOrigin(string gameId, string origin)
    {
        lock (_gate)
        {
            string memcardDir = GetGameMemcardDir(gameId);
            SaveOriginStore store = LoadSaveOriginsLocked(gameId);
            string now = DateTime.UtcNow.ToString("O");

            var liveRels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in Directory.EnumerateFiles(memcardDir, "*", SearchOption.AllDirectories))
            {
                string rel = SyncPathHelper.NormalizeForwardSlashes(Path.GetRelativePath(memcardDir, file));
                liveRels.Add(rel);
                var fi = new FileInfo(file);
                string sha = SyncPathHelper.ComputeSha256(file);
                store.Files[rel] = new SaveOriginEntry
                {
                    RelativePath = rel,
                    Origin = origin,
                    Sha256 = sha,
                    SizeBytes = fi.Length,
                    LastWriteUtc = fi.LastWriteTimeUtc,
                    RecordedUtc = now
                };
            }

            foreach (string stale in store.Files.Keys.Where(k => !liveRels.Contains(k)).ToList())
            {
                store.Files.Remove(stale);
            }

            SaveSaveOriginsLocked(gameId, store);
        }
    }

    public void ScanAndMarkLocalPlaySaves(string gameId)
    {
        lock (_gate)
        {
            string memcardDir = GetGameMemcardDir(gameId);
            SaveOriginStore store = LoadSaveOriginsLocked(gameId);
            string now = DateTime.UtcNow.ToString("O");

            var liveRels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in Directory.EnumerateFiles(memcardDir, "*", SearchOption.AllDirectories))
            {
                string rel = SyncPathHelper.NormalizeForwardSlashes(Path.GetRelativePath(memcardDir, file));
                liveRels.Add(rel);
                var fi = new FileInfo(file);
                string sha = SyncPathHelper.ComputeSha256(file);
                if (!store.Files.TryGetValue(rel, out SaveOriginEntry? existing)
                    || !string.Equals(existing.Sha256, sha, StringComparison.OrdinalIgnoreCase))
                {
                    store.Files[rel] = new SaveOriginEntry
                    {
                        RelativePath = rel,
                        Origin = "Golem Play",
                        Sha256 = sha,
                        SizeBytes = fi.Length,
                        LastWriteUtc = fi.LastWriteTimeUtc,
                        RecordedUtc = now
                    };
                }
            }

            foreach (string stale in store.Files.Keys.Where(k => !liveRels.Contains(k)).ToList())
            {
                store.Files.Remove(stale);
            }

            SaveSaveOriginsLocked(gameId, store);
        }
    }

    public List<SaveFileViewItem> GetSaveEntriesWithOrigin(string gameId)
    {
        lock (_gate)
        {
            string memcardDir = GetGameMemcardDir(gameId);
            SaveOriginStore store = LoadSaveOriginsLocked(gameId);
            var list = new List<SaveFileViewItem>();
            if (!Directory.Exists(memcardDir)) return list;

            foreach (string file in Directory.EnumerateFiles(memcardDir, "*", SearchOption.AllDirectories))
            {
                string rel = SyncPathHelper.NormalizeForwardSlashes(Path.GetRelativePath(memcardDir, file));
                var fi = new FileInfo(file);
                string origin = store.Files.TryGetValue(rel, out SaveOriginEntry? entry) && !string.IsNullOrWhiteSpace(entry.Origin)
                    ? entry.Origin
                    : "Golem Play";
                list.Add(new SaveFileViewItem
                {
                    RelativePath = rel,
                    SizeBytes = fi.Length,
                    LastWriteUtc = fi.LastWriteTimeUtc,
                    Origin = origin
                });
            }

            return list.OrderByDescending(f => f.LastWriteUtc).ThenBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    private string GetSaveOriginPath(string gameId)
        => Path.Combine(SavesDir, SyncPathHelper.SanitizeSegment(gameId), "save_origin.json");

    private SaveOriginStore LoadSaveOriginsLocked(string gameId)
    {
        string path = GetSaveOriginPath(gameId);
        if (File.Exists(path))
        {
            try
            {
                var loaded = JsonSerializer.Deserialize<SaveOriginStore>(File.ReadAllText(path), GolemSyncDefaults.JsonOptions);
                if (loaded is not null)
                {
                    loaded.Files ??= new Dictionary<string, SaveOriginEntry>(StringComparer.OrdinalIgnoreCase);
                    return loaded;
                }
            }
            catch
            {
            }
        }
        return new SaveOriginStore { GameId = SyncPathHelper.SanitizeSegment(gameId) };
    }

    private void SaveSaveOriginsLocked(string gameId, SaveOriginStore store)
    {
        string path = GetSaveOriginPath(gameId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(store, GolemSyncDefaults.JsonOptions));
    }

    public void SetActiveVersion(string gameId, string version)
    {
        string gameDir = Path.Combine(ReleasesDir, SyncPathHelper.SanitizeSegment(gameId));
        if (!Directory.Exists(gameDir)) return;
        string verDir = Path.Combine(gameDir, SyncPathHelper.SanitizeSegment(version));
        if (!Directory.Exists(verDir)) return;

        SaveActivePointer(gameDir, new ActiveReleasePointer
        {
            GameId = gameId,
            ActiveVersion = version
        }, preserveLaunchStats: true);
    }

    public void RecordLaunchOutcome(string gameId, string launchMode, int exitCode)
    {
        string gameDir = Path.Combine(ReleasesDir, SyncPathHelper.SanitizeSegment(gameId));
        if (!Directory.Exists(gameDir)) return;

        ActiveReleasePointer ptr = LoadActivePointer(gameDir) ?? new ActiveReleasePointer { GameId = gameId };
        ptr.LastLaunchUtc = DateTime.UtcNow.ToString("O");
        ptr.LastLaunchMode = launchMode;
        ptr.LastExitCode = exitCode;
        SaveActivePointer(gameDir, ptr, preserveLaunchStats: false);
    }

    private ActiveReleasePointer? LoadActivePointer(string gameDir)
    {
        string path = Path.Combine(gameDir, "active.json");
        if (!File.Exists(path)) return null;
        try
        {
            return JsonSerializer.Deserialize<ActiveReleasePointer>(File.ReadAllText(path), GolemSyncDefaults.JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private void SaveActivePointer(string gameDir, ActiveReleasePointer pointer, bool preserveLaunchStats)
    {
        string path = Path.Combine(gameDir, "active.json");
        if (preserveLaunchStats)
        {
            ActiveReleasePointer? existing = LoadActivePointer(gameDir);
            if (existing is not null)
            {
                pointer.LastLaunchUtc ??= existing.LastLaunchUtc;
                pointer.LastLaunchMode ??= existing.LastLaunchMode;
                pointer.LastExitCode ??= existing.LastExitCode;
            }
        }
        File.WriteAllText(path, JsonSerializer.Serialize(pointer, GolemSyncDefaults.JsonOptions));
    }

    private static void EnsureUnixExecutablePermissions(string releaseDir, ReleaseManifest manifest)
    {
        if (!OperatingSystem.IsLinux()) return;
        try
        {
            if (!string.IsNullOrWhiteSpace(manifest.LinuxRelativeExe))
            {
                string exe = SyncPathHelper.GetSafeSubPath(releaseDir, manifest.LinuxRelativeExe);
                if (File.Exists(exe))
                {
                    File.SetUnixFileMode(exe,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                        UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                        UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                }
            }
        }
        catch
        {
        }
    }

    private List<RomVaultEntry> LoadRomsIndex()
    {
        if (!File.Exists(RomsIndexPath)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<RomVaultEntry>>(File.ReadAllText(RomsIndexPath), GolemSyncDefaults.JsonOptions) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private void SaveRomsIndex(List<RomVaultEntry> entries)
    {
        Directory.CreateDirectory(RomsDir);
        File.WriteAllText(RomsIndexPath, JsonSerializer.Serialize(entries, GolemSyncDefaults.JsonOptions));
    }
}
