using System.IO.Compression;
using System.Text.Json;

namespace Golem.Sync;

public sealed class PortTargetDiscovery
{
    public string PortDir { get; set; } = "";
    public string? WindowsExePath { get; set; }
    public string? WindowsBinDir { get; set; }
    public string? NativeGameRoot { get; set; }
    public string? LinuxExePath { get; set; }
    public string? LinuxBinDir { get; set; }
    public List<string> ModFolders { get; set; } = [];
    public bool HasAnyBinary => !string.IsNullOrWhiteSpace(WindowsExePath) || !string.IsNullOrWhiteSpace(LinuxExePath);
}

public static class ReleaseBundlePacker
{
    private static readonly string[] ExcludeExeSubstrs =
    [
        "test", "compiler", "tool", "glslang", "bench", "sampler", "replay", "a.exe", "_vanilla"
    ];

    private static readonly HashSet<string> SkippedRuntimeExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdb", ".ilk", ".exp", ".lib", ".a", ".o", ".obj", ".log", ".tmp", ".dmp",
        ".ninja", ".ninja_deps", ".ninja_log", ".cmake", ".c", ".cpp", ".cc", ".cxx", ".h", ".hpp", ".hh"
    };

    private static readonly HashSet<string> SkippedRuntimeDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "userdata", "CMakeFiles", "recomp_unity", "semantic_bridge", "decomp_src", "Testing", "third_party", ".cmake"
    };

    private static readonly HashSet<string> SkippedRuntimeFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "CMakeCache.txt", "compile_commands.json", "CTestTestfile.cmake", "build.ninja", "cmake_install.cmake", "build_rev.h"
    };

    private static readonly HashSet<string> SkippedNativePcDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "editor", "screenshots", "backups", ".git", "_golem_vanilla_backup"
    };

    private static readonly string[] SkippedNativePcRelPrefixes =
    [
        "user data/logs/", "user data/screenshots/", "user data/save/"
    ];

    private static readonly HashSet<string> SkippedNativePcFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "editor.exe", "farcry_winsv.exe", "editor.lua", "farcry_d3d9.log", "error.log", "log.txt", "editor.log", "collectibles.cfg"
    };

    private static readonly HashSet<string> AlreadyCompressedExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pak", ".zip", ".7z", ".rar", ".gz", ".xz",
        ".ogg", ".mp3", ".bik", ".webm", ".mp4",
        ".jpg", ".jpeg", ".png", ".dds"
    };

    public static PortTargetDiscovery DiscoverPortTargets(string portDir)
    {
        var result = new PortTargetDiscovery { PortDir = portDir };
        if (string.IsNullOrWhiteSpace(portDir) || !Directory.Exists(portDir))
        {
            return result;
        }

        string outDir = Path.Combine(portDir, "out");
        if (Directory.Exists(outDir))
        {
            // Windows binaries
            var winExes = Directory.EnumerateFiles(outDir, "*.exe", SearchOption.AllDirectories)
                .Where(f =>
                {
                    string low = Path.GetFileName(f).ToLowerInvariant();
                    return !ExcludeExeSubstrs.Any(bad => low.Contains(bad, StringComparison.Ordinal));
                })
                .OrderBy(f => f.Contains("linux", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenBy(f => f.Length)
                .ToList();

            if (winExes.Count > 0)
            {
                result.WindowsExePath = winExes[0];
                result.WindowsBinDir = Path.GetDirectoryName(winExes[0]);
            }

            // Linux ELF binaries
            string[] linuxSubDirs =
            [
                Path.Combine(outDir, "linux-x64"),
                Path.Combine(outDir, "linux-clang"),
                Path.Combine(outDir, "linux")
            ];

            var linuxCandidates = new List<string>();
            foreach (string sub in linuxSubDirs)
            {
                if (!Directory.Exists(sub)) continue;
                linuxCandidates.AddRange(Directory.EnumerateFiles(sub, "*", SearchOption.TopDirectoryOnly)
                    .Where(IsRunnableLinuxBinary));
            }

            if (linuxCandidates.Count == 0)
            {
                linuxCandidates.AddRange(Directory.EnumerateFiles(outDir, "*", SearchOption.AllDirectories)
                    .Where(f => !f.EndsWith(".so", StringComparison.OrdinalIgnoreCase)
                        && !Path.GetFileName(f).Contains(".so.", StringComparison.OrdinalIgnoreCase)
                        && IsRunnableLinuxBinary(f)));
            }

            if (linuxCandidates.Count > 0)
            {
                result.LinuxExePath = linuxCandidates[0];
                result.LinuxBinDir = Path.GetDirectoryName(linuxCandidates[0]);
            }
        }

        string modsDir = Path.Combine(portDir, "mods");
        if (Directory.Exists(modsDir))
        {
            result.ModFolders = Directory.EnumerateDirectories(modsDir)
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .Cast<string>()
                .ToList();
        }

        return result;
    }

    public static async Task<(string ZipPath, ReleaseManifest Manifest)> PackRcBundleAsync(
        string gameTitle,
        string platform,
        string? portDir,
        string? romPath,
        string version,
        string sourceDevice,
        string destZipPath,
        bool includeMods = true,
        GameMetadataPayload? metadata = null,
        string? coverImagePath = null,
        string? heroImagePath = null,
        string? nativeExePath = null,
        string? portVersion = null,
        string? versionNotes = null,
        CancellationToken ct = default,
        string? nativeGameRoot = null)
    {
        PortTargetDiscovery targets = !string.IsNullOrWhiteSpace(portDir)
            ? DiscoverPortTargets(portDir)
            : new PortTargetDiscovery();

        string? effectiveWinRoot = null;
        if (!targets.HasAnyBinary && !string.IsNullOrWhiteSpace(nativeExePath) && File.Exists(nativeExePath))
        {
            targets.WindowsExePath = nativeExePath;
            targets.WindowsBinDir = Path.GetDirectoryName(nativeExePath);
            if (!string.IsNullOrWhiteSpace(nativeGameRoot) && Directory.Exists(nativeGameRoot))
            {
                string rootFull = Path.GetFullPath(nativeGameRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string rootPrefix = rootFull + Path.DirectorySeparatorChar;
                string exeFull = Path.GetFullPath(nativeExePath);
                if (exeFull.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    effectiveWinRoot = rootFull;
                    targets.NativeGameRoot = effectiveWinRoot;
                }
            }
        }

        if (!targets.HasAnyBinary)
        {
            throw new InvalidOperationException($"No runnable Windows or Linux build found for '{gameTitle}'.");
        }

        string gameId = SyncPathHelper.SlugifyGameId(gameTitle);
        PortVersionInfo? diskVer = !string.IsNullOrWhiteSpace(portDir)
            ? PortVersionService.EnsureAutoVersioned(portDir, targets)
            : null;
        string normalizedPortVer = !string.IsNullOrWhiteSpace(portVersion)
            ? PortVersionService.Normalize(portVersion)
            : (diskVer?.Version ?? PortVersionService.DefaultVersion);
        string? effectiveNotes = !string.IsNullOrWhiteSpace(versionNotes) ? versionNotes : diskVer?.Notes;

        string rawDisplayVer = string.IsNullOrWhiteSpace(version)
            ? PortVersionService.FormatDisplay(normalizedPortVer)
            : version;
        string safeVersion = SyncPathHelper.SanitizeSegment(rawDisplayVer);
        string binaryHash = PortVersionService.ComputeBinaryFingerprint(targets);

        string? romFileName = null;
        string? romSha = null;
        long romSize = 0;
        bool isNativePc = string.Equals(platform, "pc", StringComparison.OrdinalIgnoreCase);
        if (!isNativePc && !string.IsNullOrWhiteSpace(romPath) && File.Exists(romPath))
        {
            romFileName = Path.GetFileName(romPath);
            romSize = new FileInfo(romPath).Length;
            romSha = await SyncPathHelper.ComputeSha256Async(romPath, ct).ConfigureAwait(false);
        }

        string platLower = (platform ?? "").Trim().ToLowerInvariant();
        string romArgFlag = platLower == "ps2" ? "--disc" : "--rom";
        string? memcardArgFlag = platLower == "ps2" ? "--memcard" : null;

        List<ControlBindingEntry>? defaultControls = null;
        if (!string.IsNullOrWhiteSpace(portDir))
        {
            string canonicalControlsPath = Path.Combine(portDir, "userdata", "default_controls.json");
            GameControlsConfig? canonical = PortControlsTranslator.LoadDefaultControlsFile(canonicalControlsPath, gameTitle, platLower);
            if (canonical is { Bindings.Count: > 0 })
            {
                defaultControls = canonical.Bindings;
            }
            else
            {
                string portSettingsPath = Path.Combine(portDir, "userdata", "settings.json");
                defaultControls = PortControlsTranslator.LoadFromSettingsJson(portSettingsPath, gameTitle, platLower).Bindings;
            }
        }

        var manifest = new ReleaseManifest
        {
            GameId = gameId,
            GameTitle = gameTitle,
            Platform = platLower,
            Version = safeVersion,
            PortVersion = normalizedPortVer,
            VersionNotes = string.IsNullOrWhiteSpace(effectiveNotes) ? null : effectiveNotes,
            BinaryHash = binaryHash,
            CreatedAtUtc = DateTime.UtcNow.ToString("O"),
            SourceDevice = sourceDevice,
            RomFileName = romFileName,
            RomSha256 = romSha,
            RomSizeBytes = romSize,
            RomArgFlag = romArgFlag,
            MemcardArgFlag = memcardArgFlag,
            ModFolders = includeMods ? targets.ModFolders : [],
            DefaultControls = defaultControls,
            Metadata = metadata
        };

        string? parentDir = Path.GetDirectoryName(destZipPath);
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }
        if (File.Exists(destZipPath))
        {
            File.Delete(destZipPath);
        }

        using var zip = ZipFile.Open(destZipPath, ZipArchiveMode.Create);

        if (!string.IsNullOrWhiteSpace(targets.LinuxExePath) && !string.IsNullOrWhiteSpace(targets.LinuxBinDir))
        {
            string exeName = Path.GetFileName(targets.LinuxExePath);
            manifest.LinuxRelativeExe = $"linux-x64/{exeName}";
            await AddRuntimeFolderAsync(zip, targets.LinuxBinDir, "linux-x64", ct).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(targets.WindowsExePath) && !string.IsNullOrWhiteSpace(targets.WindowsBinDir))
        {
            if (!string.IsNullOrWhiteSpace(effectiveWinRoot))
            {
                string relExe = SyncPathHelper.NormalizeForwardSlashes(Path.GetRelativePath(effectiveWinRoot, targets.WindowsExePath));
                manifest.WindowsRelativeExe = $"win-x64/{relExe}";
                await AddRuntimeFolderAsync(zip, effectiveWinRoot, "win-x64", ct, isNativePcRoot: true).ConfigureAwait(false);
            }
            else
            {
                string exeName = Path.GetFileName(targets.WindowsExePath);
                manifest.WindowsRelativeExe = $"win-x64/{exeName}";
                await AddRuntimeFolderAsync(zip, targets.WindowsBinDir, "win-x64", ct).ConfigureAwait(false);
            }
        }

        if (includeMods && targets.ModFolders.Count > 0 && !string.IsNullOrWhiteSpace(portDir))
        {
            string modsRoot = Path.Combine(portDir, "mods");
            await AddFolderTreeAsync(zip, modsRoot, "mods", ct).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(coverImagePath) && File.Exists(coverImagePath))
        {
            string ext = Path.GetExtension(coverImagePath).ToLowerInvariant();
            await WriteEntryFromFileAsync(zip, coverImagePath, $"artwork/cover{ext}", ct).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(heroImagePath) && File.Exists(heroImagePath))
        {
            string ext = Path.GetExtension(heroImagePath).ToLowerInvariant();
            await WriteEntryFromFileAsync(zip, heroImagePath, $"artwork/hero{ext}", ct).ConfigureAwait(false);
        }

        // Also copy any runtime data folders required by the port (like data/ if small & non-retail) only if explicitly beside exe
        ZipArchiveEntry manifestEntry = zip.CreateEntry("manifest.json", CompressionLevel.Fastest);
        await using (Stream ms = manifestEntry.Open())
        {
            await JsonSerializer.SerializeAsync(ms, manifest, GolemSyncDefaults.JsonOptions, ct).ConfigureAwait(false);
        }

        return (destZipPath, manifest);
    }

    private static bool IsRunnableLinuxBinary(string path)
    {
        string name = Path.GetFileName(path).ToLowerInvariant();
        if (ExcludeExeSubstrs.Any(bad => name.Contains(bad, StringComparison.Ordinal))) return false;
        if (name.EndsWith(".exe", StringComparison.Ordinal) || name.EndsWith(".dll", StringComparison.Ordinal)) return false;
        return SyncPathHelper.IsElfBinary(path);
    }

    internal static bool ShouldSkipRuntimeFile(string relForwardSlash, string fileName, string ext, bool isNativePcRoot)
    {
        string[] segments = relForwardSlash.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length > 1 && segments[..^1].Any(seg => SkippedRuntimeDirs.Contains(seg))) return true;
        if (isNativePcRoot)
        {
            if (segments.Length > 1 && segments[..^1].Any(seg => SkippedNativePcDirs.Contains(seg))) return true;
            if (SkippedNativePcRelPrefixes.Any(prefix => relForwardSlash.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))) return true;
        }
        if (!string.IsNullOrEmpty(ext) && SyncPathHelper.IsRetailMediaFile(fileName)) return true;

        if (SkippedRuntimeFiles.Contains(fileName)) return true;
        if (isNativePcRoot && SkippedNativePcFiles.Contains(fileName)) return true;
        if (SkippedRuntimeExts.Contains(ext)) return true;

        string lowName = fileName.ToLowerInvariant();
        if ((ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(ext))
            && ExcludeExeSubstrs.Any(bad => lowName.Contains(bad, StringComparison.Ordinal)))
        {
            return true;
        }
        return false;
    }

    private static async Task AddRuntimeFolderAsync(ZipArchive zip, string sourceDir, string zipPrefix, CancellationToken ct, bool isNativePcRoot = false)
    {
        foreach (string file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            string rel = SyncPathHelper.NormalizeForwardSlashes(Path.GetRelativePath(sourceDir, file));
            string fileName = Path.GetFileName(file);
            string ext = Path.GetExtension(file);
            if (ShouldSkipRuntimeFile(rel, fileName, ext, isNativePcRoot)) continue;

            await WriteEntryFromFileAsync(zip, file, $"{zipPrefix}/{rel}", ct).ConfigureAwait(false);
        }
    }

    private static async Task AddFolderTreeAsync(ZipArchive zip, string sourceDir, string zipPrefix, CancellationToken ct)
    {
        if (!Directory.Exists(sourceDir)) return;
        foreach (string file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            if (SyncPathHelper.IsRetailMediaFile(file)) continue;
            string rel = SyncPathHelper.NormalizeForwardSlashes(Path.GetRelativePath(sourceDir, file));
            await WriteEntryFromFileAsync(zip, file, $"{zipPrefix}/{rel}", ct).ConfigureAwait(false);
        }
    }

    private static async Task WriteEntryFromFileAsync(ZipArchive zip, string filePath, string entryPath, CancellationToken ct)
    {
        var fi = new FileInfo(filePath);
        string ext = Path.GetExtension(filePath);
        CompressionLevel level = AlreadyCompressedExts.Contains(ext)
            ? CompressionLevel.NoCompression
            : CompressionLevel.Fastest;
        ZipArchiveEntry entry = zip.CreateEntry(entryPath, level);
        entry.LastWriteTime = new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero);
        await using Stream es = entry.Open();
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1024 * 128, useAsync: true);
        await fs.CopyToAsync(es, ct).ConfigureAwait(false);
    }
}
