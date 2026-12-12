using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Golem.Sync;

public sealed class PortVersionInfo
{
    public string Version { get; set; } = "1.0.0";
    public string UpdatedUtc { get; set; } = "";
    public string Notes { get; set; } = "";
    public string ContentHash { get; set; } = "";
}

public static class PortVersionService
{
    public const string FileName = "port_version.json";
    public const string DefaultVersion = "1.0.0";
    private static readonly object _saveLock = new();
    private static readonly ConcurrentDictionary<string, (long Length, long LastWriteTicks, string Sha256)> _shaCache = new(StringComparer.OrdinalIgnoreCase);

    private static string ComputeSha256Cached(string path)
    {
        var fi = new FileInfo(path);
        long len = fi.Length;
        long ticks = fi.LastWriteTimeUtc.Ticks;
        if (_shaCache.TryGetValue(path, out var entry) && entry.Length == len && entry.LastWriteTicks == ticks)
        {
            return entry.Sha256;
        }
        string sha = SyncPathHelper.ComputeSha256(path);
        _shaCache[path] = (len, ticks, sha);
        return sha;
    }

    public static PortVersionInfo LoadOrDefault(string? portDir)
    {
        if (!string.IsNullOrWhiteSpace(portDir))
        {
            string path = Path.Combine(portDir, FileName);
            if (File.Exists(path))
            {
                try
                {
                    var loaded = JsonSerializer.Deserialize<PortVersionInfo>(
                        File.ReadAllText(path),
                        GolemSyncDefaults.JsonOptions);
                    if (loaded is not null)
                    {
                        loaded.Version = Normalize(loaded.Version);
                        return loaded;
                    }
                }
                catch
                {
                }
            }
        }

        return new PortVersionInfo { Version = DefaultVersion };
    }

    public static void Save(string portDir, PortVersionInfo info)
    {
        if (string.IsNullOrWhiteSpace(portDir)) return;
        info.Version = Normalize(info.Version);
        info.UpdatedUtc = DateTime.UtcNow.ToString("O");
        info.Notes ??= "";
        info.ContentHash ??= "";
        string json = JsonSerializer.Serialize(info, GolemSyncDefaults.JsonOptions);
        string path = Path.Combine(portDir, FileName);
        lock (_saveLock)
        {
            string? tmp = null;
            try
            {
                Directory.CreateDirectory(portDir);
                tmp = $"{path}.{Guid.NewGuid():N}.tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, path, overwrite: true);
            }
            catch
            {
                if (tmp is not null)
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
            }
        }
    }

    public static string ComputePortContentHash(string? portDir, PortTargetDiscovery? targets = null)
    {
        if (string.IsNullOrWhiteSpace(portDir) || !Directory.Exists(portDir))
        {
            return "";
        }

        targets ??= ReleaseBundlePacker.DiscoverPortTargets(portDir);
        string binFp = ComputeBinaryFingerprint(targets);
        string settingsPath = Path.Combine(portDir, "userdata", "settings.json");
        bool hasSettings = File.Exists(settingsPath);
        if (string.IsNullOrEmpty(binFp) && !hasSettings)
        {
            return "";
        }

        var sb = new StringBuilder();
        sb.Append("bin=").Append(binFp).Append('\n');

        string modsDir = Path.Combine(portDir, "mods");
        if (Directory.Exists(modsDir))
        {
            foreach (string modFolder in Directory.EnumerateDirectories(modsDir).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            {
                string folderName = Path.GetFileName(modFolder);
                if (string.IsNullOrWhiteSpace(folderName)) continue;
                sb.Append("mod=").Append(folderName).Append('\n');
                foreach (string file in Directory.EnumerateFiles(modFolder, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    string ext = Path.GetExtension(file);
                    string fileName = Path.GetFileName(file);
                    if (!fileName.Equals("mod.json", StringComparison.OrdinalIgnoreCase)
                        && !ext.Equals(".dll", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    try
                    {
                        var fi = new FileInfo(file);
                        string rel = SyncPathHelper.NormalizeForwardSlashes(Path.GetRelativePath(modFolder, file));
                        sb.Append("  ").Append(rel).Append(':').Append(fi.Length).Append(':').Append(fi.LastWriteTimeUtc.Ticks).Append('\n');
                    }
                    catch
                    {
                    }
                }
            }
        }

        if (hasSettings)
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(settingsPath)) is JsonObject root
                    && root["controls"] is JsonObject ctrl)
                {
                    bool classic = ctrl["classic_controls"] is JsonValue cv && cv.TryGetValue(out bool cb) && cb;
                    sb.Append("classic=").Append(classic ? "1" : "0").Append('\n');
                    if (ctrl["action_bindings"] is JsonArray arr)
                    {
                        sb.Append("actions=").Append(arr.ToJsonString(GolemSyncDefaults.CompactJsonOptions)).Append('\n');
                    }
                }
            }
            catch
            {
            }
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant()[..16];
    }

    public static PortVersionInfo EnsureAutoVersioned(string? portDir, PortTargetDiscovery? targets = null)
    {
        PortVersionInfo loaded = LoadOrDefault(portDir);
        if (string.IsNullOrWhiteSpace(portDir) || !Directory.Exists(portDir))
        {
            return loaded;
        }

        string currentHash = ComputePortContentHash(portDir, targets);
        if (string.IsNullOrEmpty(currentHash))
        {
            return loaded;
        }

        string versionFile = Path.Combine(portDir, FileName);
        if (!File.Exists(versionFile))
        {
            loaded.Version = DefaultVersion;
            loaded.ContentHash = currentHash;
            Save(portDir, loaded);
            return loaded;
        }

        if (string.IsNullOrWhiteSpace(loaded.ContentHash))
        {
            loaded.ContentHash = currentHash;
            Save(portDir, loaded);
            return loaded;
        }

        if (!string.Equals(loaded.ContentHash, currentHash, StringComparison.OrdinalIgnoreCase))
        {
            loaded.Version = Bump(loaded.Version, "patch");
            loaded.ContentHash = currentHash;
            Save(portDir, loaded);
        }

        return loaded;
    }

    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return DefaultVersion;
        string trimmed = raw.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..].Trim();
        }
        return string.IsNullOrWhiteSpace(trimmed) ? DefaultVersion : trimmed;
    }

    public static string FormatDisplay(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return $"v{DefaultVersion}";
        string trimmed = version.Trim();
        if (trimmed.StartsWith("rc-", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }
        return $"v{Normalize(trimmed)}";
    }

    public static string Bump(string? version, string part)
    {
        (int major, int minor, int patch, bool isSemver) = ParseTuple(version);
        if (!isSemver)
        {
            major = 1;
            minor = 0;
            patch = 0;
        }

        switch ((part ?? "patch").Trim().ToLowerInvariant())
        {
            case "major":
                major++;
                minor = 0;
                patch = 0;
                break;
            case "minor":
                minor++;
                patch = 0;
                break;
            default:
                patch++;
                break;
        }

        return $"{major}.{minor}.{patch}";
    }

    public static int CompareVersions(string? a, string? b)
    {
        (int aMaj, int aMin, int aPat, bool aSem) = ParseTuple(a);
        (int bMaj, int bMin, int bPat, bool bSem) = ParseTuple(b);

        if (aSem && bSem)
        {
            int c = aMaj.CompareTo(bMaj);
            if (c != 0) return c;
            c = aMin.CompareTo(bMin);
            if (c != 0) return c;
            return aPat.CompareTo(bPat);
        }

        // Any valid semver (1.0.0+) supersedes legacy rc-... timestamp tags
        if (aSem != bSem)
        {
            return aSem ? 1 : -1;
        }

        return string.Compare(a?.Trim() ?? "", b?.Trim() ?? "", StringComparison.OrdinalIgnoreCase);
    }

    public static string ComputeBinaryFingerprint(PortTargetDiscovery targets)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(targets.LinuxExePath) && File.Exists(targets.LinuxExePath))
        {
            sb.Append("linux:").Append(Path.GetFileName(targets.LinuxExePath)).Append(':')
              .Append(ComputeSha256Cached(targets.LinuxExePath)).Append('\n');
        }
        if (!string.IsNullOrWhiteSpace(targets.WindowsExePath) && File.Exists(targets.WindowsExePath))
        {
            sb.Append("win:").Append(Path.GetFileName(targets.WindowsExePath)).Append(':')
              .Append(ComputeSha256Cached(targets.WindowsExePath)).Append('\n');
        }
        if (!string.IsNullOrWhiteSpace(targets.NativeGameRoot) && Directory.Exists(targets.NativeGameRoot))
        {
            string rootFull = Path.GetFullPath(targets.NativeGameRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            sb.Append("pcroot:").Append(Path.GetFileName(rootFull)).Append('\n');

            if (!string.IsNullOrWhiteSpace(targets.WindowsBinDir) && Directory.Exists(targets.WindowsBinDir))
            {
                foreach (string dllPath in Directory.EnumerateFiles(targets.WindowsBinDir, "*.dll", SearchOption.TopDirectoryOnly)
                    .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        sb.Append("dll:").Append(Path.GetFileName(dllPath)).Append(':')
                          .Append(ComputeSha256Cached(dllPath)).Append('\n');
                    }
                    catch
                    {
                    }
                }
            }

            var contentEntries = new List<(string Rel, long Length, long Ticks)>();
            try
            {
                foreach (FileInfo fi in new DirectoryInfo(rootFull).EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    string rel = SyncPathHelper.NormalizeForwardSlashes(Path.GetRelativePath(rootFull, fi.FullName));
                    if (ReleaseBundlePacker.ShouldSkipRuntimeFile(rel, fi.Name, fi.Extension, isNativePcRoot: true))
                    {
                        continue;
                    }
                    contentEntries.Add((rel, fi.Length, fi.LastWriteTimeUtc.Ticks));
                }
            }
            catch
            {
            }

            contentEntries.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Rel, b.Rel));
            foreach (var entry in contentEntries)
            {
                sb.Append("file:").Append(entry.Rel).Append(':')
                  .Append(entry.Length).Append(':').Append(entry.Ticks).Append('\n');
            }
        }
        if (sb.Length == 0) return "";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant()[..16];
    }

    private static (int Major, int Minor, int Patch, bool IsSemver) ParseTuple(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return (0, 0, 0, false);
        string s = raw.Trim();
        if (s.StartsWith('v') || s.StartsWith('V')) s = s[1..].Trim();
        if (s.StartsWith("rc-", StringComparison.OrdinalIgnoreCase)) return (0, 0, 0, false);

        int dashIdx = s.IndexOf('-');
        if (dashIdx > 0) s = s[..dashIdx];
        int plusIdx = s.IndexOf('+');
        if (plusIdx > 0) s = s[..plusIdx];

        string[] parts = s.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 1 or > 4) return (0, 0, 0, false);

        if (!int.TryParse(parts[0], out int maj) || maj < 0) return (0, 0, 0, false);
        int min = 0, pat = 0;
        if (parts.Length >= 2 && (!int.TryParse(parts[1], out min) || min < 0)) return (0, 0, 0, false);
        if (parts.Length >= 3 && (!int.TryParse(parts[2], out pat) || pat < 0)) return (0, 0, 0, false);
        return (maj, min, pat, true);
    }
}
