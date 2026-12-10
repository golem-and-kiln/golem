using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Golem.Sync;

public static class BugBundlePacker
{
    public static async Task<string> CreateHandheldBugBundleAsync(
        HandheldStorageManager storage,
        InstalledGameState game,
        string userNote,
        bool includeMemcardSnapshot,
        CancellationToken ct = default)
    {
        string bundleDir = storage.GetGameBugBundleDir(game.GameId);
        string slug = SyncPathHelper.SlugifyGameId(game.GameTitle).Replace("-", "_");
        string digits = (Random.Shared.Next(10000, 99999)).ToString();
        string zipName = $"golem_br-{slug}-{digits}.zip";
        string zipPath = Path.Combine(bundleDir, zipName);

        if (File.Exists(zipPath))
        {
            File.Delete(zipPath);
        }

        string logPath = storage.GetGameLogPath(game.GameId);
        string settingsPath = storage.GetGameSettingsFile(game.GameId);
        string memcardDir = storage.GetGameMemcardDir(game.GameId);

        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);

        string noteText = string.IsNullOrWhiteSpace(userNote)
            ? $"Handheld Developer Mode report for {game.GameTitle} ({game.ActiveVersion})."
            : userNote.Trim();
        await WriteTextEntryAsync(zip, "note.txt", noteText, ct).ConfigureAwait(false);

        var sysSb = new StringBuilder();
        sysSb.AppendLine($"Game: {game.GameTitle}");
        sysSb.AppendLine($"GameId: {game.GameId}");
        sysSb.AppendLine($"Platform: {game.Platform}");
        sysSb.AppendLine($"RC Version: {game.ActiveVersion}");
        sysSb.AppendLine($"Device Alias: {storage.Settings.DeviceAlias}");
        sysSb.AppendLine($"Host OS: {Environment.OSVersion}");
        sysSb.AppendLine($"Last Launch Mode: {game.LastLaunchMode ?? "unknown"}");
        sysSb.AppendLine($"Last Exit Code: {(game.LastExitCode.HasValue ? game.LastExitCode.Value.ToString() : "n/a")}");
        sysSb.AppendLine($"Last Launch UTC: {game.LastLaunchUtc ?? "n/a"}");
        await WriteTextEntryAsync(zip, "system.txt", sysSb.ToString(), ct).ConfigureAwait(false);

        var stateObj = new
        {
            origin = "player",
            source = "golem_play",
            device_alias = storage.Settings.DeviceAlias,
            game_id = game.GameId,
            game_title = game.GameTitle,
            platform = game.Platform,
            rc_version = game.ActiveVersion,
            launch_mode = game.LastLaunchMode ?? "unknown",
            exit_code = game.LastExitCode,
            timestamp_utc = DateTime.UtcNow.ToString("O")
        };
        await WriteTextEntryAsync(zip, "state.json", JsonSerializer.Serialize(stateObj, GolemSyncDefaults.JsonOptions), ct).ConfigureAwait(false);

        if (File.Exists(settingsPath))
        {
            await WriteFileEntryAsync(zip, settingsPath, "settings.json", ct).ConfigureAwait(false);
        }
        else
        {
            await WriteTextEntryAsync(zip, "settings.json", "{}", ct).ConfigureAwait(false);
        }

        if (File.Exists(logPath))
        {
            string logTail = ReadTail(logPath, 512 * 1024);
            await WriteTextEntryAsync(zip, "port.log", logTail, ct).ConfigureAwait(false);
        }

        if (includeMemcardSnapshot && Directory.Exists(memcardDir))
        {
            foreach (string file in Directory.EnumerateFiles(memcardDir, "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                string rel = SyncPathHelper.NormalizeForwardSlashes(Path.GetRelativePath(memcardDir, file));
                await WriteFileEntryAsync(zip, file, $"memcard/{rel}", ct).ConfigureAwait(false);
            }
        }

        return zipPath;
    }

    public static List<string> ListInGameBugReports(HandheldStorageManager storage, string gameId)
    {
        string dir = storage.GetGameInGameReportsDir(gameId);
        if (!Directory.Exists(dir)) return [];
        return Directory.EnumerateFiles(dir, "*.zip", SearchOption.TopDirectoryOnly)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .ToList();
    }

    private static string ReadTail(string path, int maxBytes)
    {
        try
        {
            var fi = new FileInfo(path);
            if (fi.Length <= maxBytes) return File.ReadAllText(path);
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            fs.Seek(fi.Length - maxBytes, SeekOrigin.Begin);
            byte[] buf = new byte[maxBytes];
            int read = fs.Read(buf, 0, buf.Length);
            return Encoding.UTF8.GetString(buf, 0, read);
        }
        catch
        {
            return "";
        }
    }

    private static async Task WriteTextEntryAsync(ZipArchive zip, string entryName, string content, CancellationToken ct)
    {
        ZipArchiveEntry entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        await using Stream s = entry.Open();
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        await s.WriteAsync(bytes, ct).ConfigureAwait(false);
    }

    private static async Task WriteFileEntryAsync(ZipArchive zip, string sourcePath, string entryName, CancellationToken ct)
    {
        ZipArchiveEntry entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        await using Stream es = entry.Open();
        await using var fs = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, useAsync: true);
        await fs.CopyToAsync(es, ct).ConfigureAwait(false);
    }
}
