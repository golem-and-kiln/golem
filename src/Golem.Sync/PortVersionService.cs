using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Golem.Sync;

public sealed class PortVersionInfo
{
    public string Version { get; set; } = "1.0.0";
    public string UpdatedUtc { get; set; } = "";
    public string Notes { get; set; } = "";
}

public static class PortVersionService
{
    public const string FileName = "port_version.json";
    public const string DefaultVersion = "1.0.0";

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
        Directory.CreateDirectory(portDir);
        info.Version = Normalize(info.Version);
        info.UpdatedUtc = DateTime.UtcNow.ToString("O");
        info.Notes ??= "";
        string path = Path.Combine(portDir, FileName);
        File.WriteAllText(path, JsonSerializer.Serialize(info, GolemSyncDefaults.JsonOptions));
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
              .Append(SyncPathHelper.ComputeSha256(targets.LinuxExePath)).Append('\n');
        }
        if (!string.IsNullOrWhiteSpace(targets.WindowsExePath) && File.Exists(targets.WindowsExePath))
        {
            sb.Append("win:").Append(Path.GetFileName(targets.WindowsExePath)).Append(':')
              .Append(SyncPathHelper.ComputeSha256(targets.WindowsExePath)).Append('\n');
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
