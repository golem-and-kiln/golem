using System.IO.Compression;
using System.Text.Json;

namespace Golem.Sync;

public static class SaveStagingManager
{
    private const string ManifestFileName = "save_manifest.json";
    private const string ConflictFileName = "conflict.json";
    private const string PayloadFolderName = "payload";

    public static async Task<string> CreateSaveZipAsync(
        string memcardDir,
        string gameId,
        string gameTitle,
        string platform,
        string sourceDevice,
        string destZipPath,
        int saveRevision = 0,
        int baseRevision = 0,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(memcardDir);
        string? parent = Path.GetDirectoryName(destZipPath);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }

        var manifest = new SaveManifest
        {
            GameId = gameId,
            GameTitle = gameTitle,
            Platform = platform,
            SourceDevice = sourceDevice,
            SaveRevision = saveRevision,
            BaseRevision = baseRevision,
            CompositeSha256 = SaveRevisionTracker.ComputeCompositeSha256(memcardDir),
            CreatedUtc = DateTime.UtcNow
        };

        if (File.Exists(destZipPath))
        {
            File.Delete(destZipPath);
        }

        using var zip = ZipFile.Open(destZipPath, ZipArchiveMode.Create);
        var files = Directory.EnumerateFiles(memcardDir, "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (string file in files)
        {
            ct.ThrowIfCancellationRequested();
            string rel = SyncPathHelper.NormalizeForwardSlashes(Path.GetRelativePath(memcardDir, file));
            var fi = new FileInfo(file);
            string sha = await SyncPathHelper.ComputeSha256Async(file, ct).ConfigureAwait(false);
            manifest.Files.Add(new SaveFileEntry
            {
                RelativePath = rel,
                Sha256 = sha,
                SizeBytes = fi.Length,
                LastWriteUtc = fi.LastWriteTimeUtc
            });

            ZipArchiveEntry entry = zip.CreateEntry($"files/{rel}", CompressionLevel.Optimal);
            entry.LastWriteTime = new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero);
            await using Stream entryStream = entry.Open();
            await using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1024 * 64, useAsync: true);
            await fs.CopyToAsync(entryStream, ct).ConfigureAwait(false);
        }

        ZipArchiveEntry manifestEntry = zip.CreateEntry(ManifestFileName, CompressionLevel.Optimal);
        await using (Stream ms = manifestEntry.Open())
        {
            await JsonSerializer.SerializeAsync(ms, manifest, GolemSyncDefaults.JsonOptions, ct).ConfigureAwait(false);
        }

        return destZipPath;
    }

    public static async Task<SaveSyncResponse> StageAndEvaluateIncomingSaveZipAsync(
        string zipPath,
        string liveMemcardDir,
        string stagingRoot,
        string backupRoot,
        string fallbackGameId,
        string fallbackGameTitle = "",
        string fallbackPlatform = "",
        SaveRevisionState? localRevisionState = null,
        string? localRevisionStatePath = null,
        string incomingOrigin = "Golem",
        CancellationToken ct = default,
        bool forceOverwrite = false)
    {
        Directory.CreateDirectory(liveMemcardDir);
        Directory.CreateDirectory(stagingRoot);
        Directory.CreateDirectory(backupRoot);

        string stamp = $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}_{Guid.NewGuid().ToString("N")[..6]}";
        string stageDir = Path.Combine(stagingRoot, stamp);
        string payloadDir = Path.Combine(stageDir, PayloadFolderName);
        Directory.CreateDirectory(payloadDir);

        SaveManifest? incomingManifest = null;
        using (ZipArchive zip = ZipFile.OpenRead(zipPath))
        {
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(entry.Name)) continue;
                string norm = SyncPathHelper.NormalizeForwardSlashes(entry.FullName);

                if (string.Equals(norm, ManifestFileName, StringComparison.OrdinalIgnoreCase))
                {
                    await using Stream es = entry.Open();
                    incomingManifest = await JsonSerializer.DeserializeAsync<SaveManifest>(es, GolemSyncDefaults.JsonOptions, ct).ConfigureAwait(false);
                }
                else if (norm.StartsWith("files/", StringComparison.OrdinalIgnoreCase))
                {
                    string rel = norm["files/".Length..];
                    string dest = SyncPathHelper.GetSafeSubPath(payloadDir, rel);
                    string? destParent = Path.GetDirectoryName(dest);
                    if (!string.IsNullOrWhiteSpace(destParent))
                    {
                        Directory.CreateDirectory(destParent);
                    }
                    await using (Stream es = entry.Open())
                    await using (var fs = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                    {
                        await es.CopyToAsync(fs, ct).ConfigureAwait(false);
                    }
                    DateTime utcTime = entry.LastWriteTime.UtcDateTime;
                    if (utcTime.Year >= 1980)
                    {
                        File.SetLastWriteTimeUtc(dest, utcTime);
                    }
                }
            }
        }

        string gameId = string.IsNullOrWhiteSpace(incomingManifest?.GameId) ? fallbackGameId : incomingManifest.GameId;
        string gameTitle = string.IsNullOrWhiteSpace(incomingManifest?.GameTitle) ? fallbackGameTitle : incomingManifest.GameTitle;
        string platform = string.IsNullOrWhiteSpace(incomingManifest?.Platform) ? fallbackPlatform : incomingManifest.Platform;

        var incomingFiles = BuildFileMap(payloadDir, incomingManifest);
        var localFiles = BuildLocalFileMap(liveMemcardDir);

        if (incomingFiles.Count == 0 && localFiles.Count == 0)
        {
            TryDeleteDir(stageDir);
            return new SaveSyncResponse
            {
                Status = SaveSyncStatus.Identical,
                GameId = gameId,
                Message = "Both local and incoming save folders are empty."
            };
        }

        if (forceOverwrite && incomingFiles.Count > 0)
        {
            string? backupDir = localFiles.Count > 0 ? BackupDirectory(liveMemcardDir, backupRoot, stamp) : null;
            PromoteFiles(payloadDir, liveMemcardDir, incomingFiles);
            int syncedRev = Math.Max((localRevisionState?.Revision ?? 0) + 1, incomingManifest?.SaveRevision ?? 1);
            if (!string.IsNullOrWhiteSpace(localRevisionStatePath))
            {
                SaveRevisionTracker.RecordSyncedState(liveMemcardDir, localRevisionStatePath, gameId, Math.Max(1, syncedRev), incomingOrigin);
            }
            TryDeleteDir(stageDir);
            ClearPendingConflicts(stagingRoot);
            return new SaveSyncResponse
            {
                Status = SaveSyncStatus.AutoPromoted,
                GameId = gameId,
                FilesUpdated = incomingFiles.Count,
                BackupDir = backupDir,
                Message = backupDir is null
                    ? $"Force-promoted {incomingFiles.Count} save file(s) from manual push."
                    : $"Manual push backed up local saves and force-promoted {incomingFiles.Count} save file(s)."
            };
        }

        var diffs = new List<SaveFileDiff>();
        bool allIdentical = true;
        bool safeToAutoPromote = true;
        bool hasDifferingSharedFile = false;
        bool hasLocalOnlyFile = false;
        bool hasDifferingNonMetaFile = false;
        bool hasLocalOnlyNonMetaFile = false;
        bool? revisionDecision = null;
        string? revisionReason = null;

        if (incomingManifest is not null && incomingManifest.SaveRevision > 0 && localRevisionState is not null)
        {
            string localComp = !string.IsNullOrEmpty(localRevisionState.CompositeSha256)
                ? localRevisionState.CompositeSha256
                : SaveRevisionTracker.ComputeCompositeSha256(liveMemcardDir);
            string incComp = !string.IsNullOrEmpty(incomingManifest.CompositeSha256)
                ? incomingManifest.CompositeSha256
                : SaveRevisionTracker.ComputeCompositeSha256(payloadDir);

            if (!string.IsNullOrEmpty(localComp) && !string.IsNullOrEmpty(incComp)
                && string.Equals(localComp, incComp, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(localRevisionStatePath))
                {
                    SaveRevisionTracker.RecordSyncedState(liveMemcardDir, localRevisionStatePath, gameId, Math.Max(localRevisionState.Revision, incomingManifest.SaveRevision), incomingOrigin);
                }
                TryDeleteDir(stageDir);
                return new SaveSyncResponse
                {
                    Status = SaveSyncStatus.Identical,
                    GameId = gameId,
                    Message = $"Saves already match (r{localRevisionState.Revision})."
                };
            }

            bool localUnmodifiedSinceSync = localRevisionState.Revision <= localRevisionState.LastSyncedRevision;
            if (localFiles.Count == 0
                || (incomingManifest.SaveRevision > localRevisionState.Revision
                    && (localUnmodifiedSinceSync || incomingManifest.BaseRevision >= localRevisionState.Revision)))
            {
                revisionDecision = true;
                revisionReason = $"Incoming save revision r{incomingManifest.SaveRevision} supersedes local r{localRevisionState.Revision}";
            }
            else if (localRevisionState.Revision > incomingManifest.SaveRevision
                     && incomingManifest.SaveRevision <= localRevisionState.LastSyncedRevision)
            {
                revisionDecision = false;
                revisionReason = $"Local save revision r{localRevisionState.Revision} is ahead of incoming r{incomingManifest.SaveRevision}";
            }
            else
            {
                revisionDecision = false;
                revisionReason = $"Concurrent offline edits (local r{localRevisionState.Revision}, incoming r{incomingManifest.SaveRevision})";
            }
        }

        if (incomingFiles.Count == 0 && localFiles.Count > 0)
        {
            allIdentical = false;
            safeToAutoPromote = false;
            foreach (var kv in localFiles)
            {
                diffs.Add(new SaveFileDiff
                {
                    RelativePath = kv.Key,
                    Reason = "Local-only save file (incoming is empty)",
                    LocalWriteUtc = kv.Value.LastWriteUtc,
                    LocalSize = kv.Value.SizeBytes
                });
            }
        }
        else
        {
            foreach (var kv in incomingFiles)
            {
                string rel = kv.Key;
                SaveFileEntry inc = kv.Value;
                if (!localFiles.TryGetValue(rel, out SaveFileEntry? loc))
                {
                    allIdentical = false;
                    diffs.Add(new SaveFileDiff
                    {
                        RelativePath = rel,
                        Reason = "New incoming save file",
                        IncomingWriteUtc = inc.LastWriteUtc,
                        IncomingSize = inc.SizeBytes
                    });
                    continue;
                }

                if (!string.Equals(inc.Sha256, loc.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    allIdentical = false;
                    hasDifferingSharedFile = true;
                    if (!IsMetadataOnlyFile(rel))
                    {
                        hasDifferingNonMetaFile = true;
                    }
                    bool strictlyNewer = inc.LastWriteUtc > loc.LastWriteUtc.AddSeconds(2);
                    if (!strictlyNewer)
                    {
                        safeToAutoPromote = false;
                    }
                    diffs.Add(new SaveFileDiff
                    {
                        RelativePath = rel,
                        Reason = strictlyNewer
                            ? "Incoming is strictly newer"
                            : loc.LastWriteUtc > inc.LastWriteUtc.AddSeconds(2)
                                ? "Local save is newer than incoming"
                                : "Files differ with near-equal timestamps",
                        LocalWriteUtc = loc.LastWriteUtc,
                        IncomingWriteUtc = inc.LastWriteUtc,
                        LocalSize = loc.SizeBytes,
                        IncomingSize = inc.SizeBytes
                    });
                }
            }

            foreach (var kv in localFiles)
            {
                if (!incomingFiles.ContainsKey(kv.Key))
                {
                    allIdentical = false;
                    hasLocalOnlyFile = true;
                    if (!IsMetadataOnlyFile(kv.Key))
                    {
                        hasLocalOnlyNonMetaFile = true;
                    }
                    safeToAutoPromote = false;
                    diffs.Add(new SaveFileDiff
                    {
                        RelativePath = kv.Key,
                        Reason = "Exists locally but missing in incoming",
                        LocalWriteUtc = kv.Value.LastWriteUtc,
                        LocalSize = kv.Value.SizeBytes
                    });
                }
            }
        }

        if (allIdentical)
        {
            TryDeleteDir(stageDir);
            return new SaveSyncResponse
            {
                Status = SaveSyncStatus.Identical,
                GameId = gameId,
                Message = "Saves already match (identical SHA-256)."
            };
        }

        bool hasPopulatedPakRegression = HasPopulatedControllerPakRegression(liveMemcardDir, payloadDir, incomingFiles, localFiles);
        bool allLocalDifferingPaksBlank = AreAllDifferingLocalNonMetaFilesBlankPaks(liveMemcardDir, payloadDir, incomingFiles, localFiles);

        if (incomingFiles.Count > 0 && !hasDifferingSharedFile && !hasLocalOnlyFile)
        {
            safeToAutoPromote = true;
            revisionReason = "Incoming saves add new file(s) without overwriting any existing local file";
        }
        else if (incomingFiles.Count > 0 && !hasDifferingNonMetaFile && !hasLocalOnlyNonMetaFile)
        {
            safeToAutoPromote = true;
            revisionReason = "Incoming saves add save data with no local save file conflict";
        }
        else if (revisionDecision.HasValue)
        {
            safeToAutoPromote = revisionDecision.Value;
        }

        if (hasPopulatedPakRegression)
        {
            safeToAutoPromote = false;
            revisionReason = "Incoming N64 Controller Pak appears empty compared to populated local save";
        }
        else if (localFiles.Count > 0
                 && incomingManifest is not null
                 && incomingManifest.BaseRevision == 0
                 && localRevisionState is not null
                 && localRevisionState.Revision > 0
                 && !allLocalDifferingPaksBlank)
        {
            safeToAutoPromote = false;
            revisionReason = "Incoming save has never synced from this device (BaseRevision=0) — refusing to auto-overwrite existing local saves";
        }

        if (safeToAutoPromote)
        {
            string? backupDir = localFiles.Count > 0 ? BackupDirectory(liveMemcardDir, backupRoot, stamp) : null;
            PromoteFiles(payloadDir, liveMemcardDir, incomingFiles);
            int syncedRev = incomingManifest?.SaveRevision ?? (localRevisionState?.Revision ?? 0) + 1;
            if (!string.IsNullOrWhiteSpace(localRevisionStatePath))
            {
                SaveRevisionTracker.RecordSyncedState(liveMemcardDir, localRevisionStatePath, gameId, Math.Max(1, syncedRev), incomingOrigin);
            }
            TryDeleteDir(stageDir);
            return new SaveSyncResponse
            {
                Status = SaveSyncStatus.AutoPromoted,
                GameId = gameId,
                FilesUpdated = incomingFiles.Count,
                BackupDir = backupDir,
                Message = revisionReason is not null
                    ? $"{revisionReason} — promoted {incomingFiles.Count} save file(s)."
                    : backupDir is null
                        ? $"Promoted {incomingFiles.Count} save file(s)."
                        : $"Incoming saves were strictly newer — backed up local saves and promoted {incomingFiles.Count} file(s)."
            };
        }

        var conflict = new SaveConflictRecord
        {
            ConflictId = stamp,
            StagingDir = stageDir,
            GameId = gameId,
            GameTitle = gameTitle,
            Platform = platform,
            SourceDevice = incomingManifest?.SourceDevice ?? "Remote",
            ReceivedUtc = DateTime.UtcNow.ToString("O"),
            Summary = revisionReason is not null
                ? $"{revisionReason}. Confirmation required before overwriting local saves."
                : $"{diffs.Count} save difference(s) require confirmation before overwriting local saves.",
            Diffs = diffs
        };

        string conflictPath = Path.Combine(stageDir, ConflictFileName);
        await File.WriteAllTextAsync(conflictPath, JsonSerializer.Serialize(conflict, GolemSyncDefaults.JsonOptions), ct).ConfigureAwait(false);

        return new SaveSyncResponse
        {
            Status = SaveSyncStatus.ConflictHeld,
            GameId = gameId,
            Message = conflict.Summary,
            Conflict = conflict
        };
    }

    public static List<SaveConflictRecord> ListPendingConflicts(string stagingRoot)
    {
        var list = new List<SaveConflictRecord>();
        if (!Directory.Exists(stagingRoot)) return list;

        try
        {
            foreach (string conflictFile in Directory.EnumerateFiles(stagingRoot, ConflictFileName, SearchOption.AllDirectories))
            {
                try
                {
                    var rec = JsonSerializer.Deserialize<SaveConflictRecord>(File.ReadAllText(conflictFile), GolemSyncDefaults.JsonOptions);
                    if (rec is not null)
                    {
                        rec.StagingDir = Path.GetDirectoryName(conflictFile) ?? rec.StagingDir;
                        list.Add(rec);
                    }
                }
                catch
                {
                }
            }
        }
        catch
        {
        }

        return list.OrderByDescending(c => c.ReceivedUtc, StringComparer.Ordinal).ToList();
    }

    public static void ResolveConflict(
        string stagingDir,
        string liveMemcardDir,
        string backupRoot,
        SaveConflictResolution resolution)
    {
        if (!Directory.Exists(stagingDir))
        {
            return;
        }

        string payloadDir = Path.Combine(stagingDir, PayloadFolderName);
        if (resolution == SaveConflictResolution.KeepLocal)
        {
            TryDeleteDir(stagingDir);
            return;
        }

        string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
        if (Directory.Exists(liveMemcardDir) && Directory.EnumerateFiles(liveMemcardDir, "*", SearchOption.AllDirectories).Any())
        {
            BackupDirectory(liveMemcardDir, backupRoot, stamp);
        }

        if (resolution == SaveConflictResolution.UseIncoming)
        {
            if (Directory.Exists(payloadDir))
            {
                var incoming = BuildFileMap(payloadDir, null);
                PromoteFiles(payloadDir, liveMemcardDir, incoming);
            }
            TryDeleteDir(stagingDir);
            return;
        }

        // KeepBoth: preserve local files, copy incoming files that don't exist or write conflict suffix for colliding files
        if (Directory.Exists(payloadDir))
        {
            Directory.CreateDirectory(liveMemcardDir);
            foreach (string src in Directory.EnumerateFiles(payloadDir, "*", SearchOption.AllDirectories))
            {
                string rel = SyncPathHelper.NormalizeForwardSlashes(Path.GetRelativePath(payloadDir, src));
                string dest = SyncPathHelper.GetSafeSubPath(liveMemcardDir, rel);
                if (File.Exists(dest))
                {
                    string dir = Path.GetDirectoryName(dest) ?? liveMemcardDir;
                    string name = Path.GetFileNameWithoutExtension(dest);
                    string ext = Path.GetExtension(dest);
                    dest = Path.Combine(dir, $"{name}.incoming_{stamp}{ext}");
                }
                else
                {
                    string? parent = Path.GetDirectoryName(dest);
                    if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
                }

                File.Copy(src, dest, overwrite: true);
                File.SetLastWriteTimeUtc(dest, File.GetLastWriteTimeUtc(src));
            }
        }
        TryDeleteDir(stagingDir);
    }

    private static Dictionary<string, SaveFileEntry> BuildFileMap(string dir, SaveManifest? manifest)
    {
        var manifestTimes = manifest?.Files.ToDictionary(
            f => SyncPathHelper.NormalizeForwardSlashes(f.RelativePath),
            f => f.LastWriteUtc,
            StringComparer.OrdinalIgnoreCase);

        var map = new Dictionary<string, SaveFileEntry>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(dir)) return map;

        foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            string rel = SyncPathHelper.NormalizeForwardSlashes(Path.GetRelativePath(dir, file));
            var fi = new FileInfo(file);
            DateTime writeUtc = manifestTimes is not null && manifestTimes.TryGetValue(rel, out DateTime mUtc)
                ? mUtc
                : fi.LastWriteTimeUtc;
            map[rel] = new SaveFileEntry
            {
                RelativePath = rel,
                Sha256 = SyncPathHelper.ComputeSha256(file),
                SizeBytes = fi.Length,
                LastWriteUtc = writeUtc
            };
        }
        return map;
    }

    private static Dictionary<string, SaveFileEntry> BuildLocalFileMap(string dir)
        => BuildFileMap(dir, null);

    private static string BackupDirectory(string liveMemcardDir, string backupRoot, string stamp)
    {
        string backupDir = Path.Combine(backupRoot, stamp);
        Directory.CreateDirectory(backupDir);
        foreach (string file in Directory.EnumerateFiles(liveMemcardDir, "*", SearchOption.AllDirectories))
        {
            string rel = SyncPathHelper.NormalizeForwardSlashes(Path.GetRelativePath(liveMemcardDir, file));
            string dest = SyncPathHelper.GetSafeSubPath(backupDir, rel);
            string? parent = Path.GetDirectoryName(dest);
            if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
            File.Copy(file, dest, overwrite: true);
            File.SetLastWriteTimeUtc(dest, File.GetLastWriteTimeUtc(file));
        }
        return backupDir;
    }

    private static void PromoteFiles(string payloadDir, string liveMemcardDir, Dictionary<string, SaveFileEntry> incomingFiles)
    {
        Directory.CreateDirectory(liveMemcardDir);
        foreach (var kv in incomingFiles)
        {
            string src = SyncPathHelper.GetSafeSubPath(payloadDir, kv.Key);
            string dest = SyncPathHelper.GetSafeSubPath(liveMemcardDir, kv.Key);
            string? parent = Path.GetDirectoryName(dest);
            if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
            File.Copy(src, dest, overwrite: true);
            if (kv.Value.LastWriteUtc.Year >= 1980)
            {
                File.SetLastWriteTimeUtc(dest, kv.Value.LastWriteUtc);
            }
        }
    }

    private static bool IsMetadataOnlyFile(string relativePath)
    {
        string fileName = Path.GetFileName((relativePath ?? "").Replace('\\', '/'));
        return string.Equals(fileName, "mods.json", StringComparison.OrdinalIgnoreCase)
            || string.Equals(fileName, "mods.json.bak", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsGolemControllerPak(string path, out bool hasPayloadData)
    {
        hasPayloadData = false;
        try
        {
            if (!File.Exists(path)) return false;
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length < 0x100) return false;
            if (bytes[0] != (byte)'G' || bytes[1] != (byte)'P' || bytes[2] != (byte)'K' || bytes[3] != (byte)'1')
            {
                return false;
            }
            for (int i = 0x6E; i < bytes.Length; i++)
            {
                if (bytes[i] != 0)
                {
                    hasPayloadData = true;
                    break;
                }
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool HasPopulatedControllerPakRegression(
        string liveMemcardDir,
        string payloadDir,
        Dictionary<string, SaveFileEntry> incomingFiles,
        Dictionary<string, SaveFileEntry> localFiles)
    {
        foreach (KeyValuePair<string, SaveFileEntry> kv in incomingFiles)
        {
            if (!localFiles.TryGetValue(kv.Key, out SaveFileEntry? loc)) continue;
            if (string.Equals(kv.Value.Sha256, loc.Sha256, StringComparison.OrdinalIgnoreCase)) continue;
            string locPath = SyncPathHelper.GetSafeSubPath(liveMemcardDir, kv.Key);
            string incPath = SyncPathHelper.GetSafeSubPath(payloadDir, kv.Key);
            if (IsGolemControllerPak(locPath, out bool locHasData)
                && IsGolemControllerPak(incPath, out bool incHasData)
                && locHasData
                && !incHasData)
            {
                return true;
            }
        }
        return false;
    }

    private static bool AreAllDifferingLocalNonMetaFilesBlankPaks(
        string liveMemcardDir,
        string payloadDir,
        Dictionary<string, SaveFileEntry> incomingFiles,
        Dictionary<string, SaveFileEntry> localFiles)
    {
        bool sawDifferingNonMeta = false;
        foreach (KeyValuePair<string, SaveFileEntry> kv in localFiles)
        {
            if (IsMetadataOnlyFile(kv.Key)) continue;
            if (!incomingFiles.TryGetValue(kv.Key, out SaveFileEntry? inc)) return false;
            if (string.Equals(inc.Sha256, kv.Value.Sha256, StringComparison.OrdinalIgnoreCase)) continue;
            sawDifferingNonMeta = true;
            string locPath = SyncPathHelper.GetSafeSubPath(liveMemcardDir, kv.Key);
            string incPath = SyncPathHelper.GetSafeSubPath(payloadDir, kv.Key);
            if (!IsGolemControllerPak(locPath, out bool locHasData) || locHasData) return false;
            if (!IsGolemControllerPak(incPath, out bool incHasData) || !incHasData) return false;
        }
        return sawDifferingNonMeta;
    }

    private static void ClearPendingConflicts(string stagingRoot)
    {
        if (!Directory.Exists(stagingRoot)) return;
        try
        {
            foreach (string conflictFile in Directory.EnumerateFiles(stagingRoot, ConflictFileName, SearchOption.AllDirectories))
            {
                string? dir = Path.GetDirectoryName(conflictFile);
                if (!string.IsNullOrWhiteSpace(dir)) TryDeleteDir(dir);
            }
        }
        catch
        {
        }
    }

    private static void TryDeleteDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch
        {
        }
    }
}
