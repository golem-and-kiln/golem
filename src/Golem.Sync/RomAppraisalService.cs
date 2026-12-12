using System.Text;
using System.Text.RegularExpressions;

namespace Golem.Sync;

public sealed class AppraisedRomFile
{
    public string FullPath { get; set; } = "";
    public string RelativePath { get; set; } = "";
    public string FileName { get; set; } = "";
    public long SizeBytes { get; set; }
    public string DetectedPlatform { get; set; } = "console";
    public string? CartOrSerialId { get; set; }
    public string? InternalTitle { get; set; }
    public string NormalizedName { get; set; } = "";
}

public sealed class RomPairingResult
{
    public string GameId { get; set; } = "";
    public AppraisedRomFile Rom { get; set; } = new();
    public string MatchReason { get; set; } = "";
    public int Confidence { get; set; }
}

public sealed class RomProjectCandidate
{
    public string GameId { get; set; } = "";
    public string GameKey { get; set; } = "";
    public string Title { get; set; } = "";
    public string DisplayTitle { get; set; } = "";
    public string Platform { get; set; } = "";
    public string? RomFileName { get; set; }
    public string? RomSha256 { get; set; }
}

public static partial class RomAppraisalService
{
    private const long Ps2IsoSizeThresholdBytes = 750L * 1024L * 1024L;

    private static readonly Dictionary<string, string> N64PrefixToGameId = new(StringComparer.OrdinalIgnoreCase)
    {
        ["NO7"] = "n64-007-the-world-is-not-enough",
        ["NAR"] = "n64-armorines-project-s-w-a-r-m-u",
        ["NBH"] = "n64-body-harvest-u",
        ["ND3"] = "n64-castlevania-legacy-of-darkness-u",
        ["NJF"] = "n64-jet-force-gemini-u",
    };

    private static readonly Dictionary<string, string> DiscSerialToGameId = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SLUS-20046"] = "ps2-evergrace",
        ["SLES-50068"] = "ps2-evergrace",
        ["SLPS-20007"] = "ps2-evergrace",
        ["SLUS-20015"] = "ps2-eternal-ring",
        ["SLES-50002"] = "ps2-eternal-ring",
        ["SLPS-20001"] = "ps2-eternal-ring",
        ["SLPS-25217"] = "ps2-shadow-tower-abyss",
        ["SLES-52950"] = "ps2-michigan-report-from-hell-europe-en-fr-es-it",
        ["SLPS-25387"] = "ps2-michigan-report-from-hell-europe-en-fr-es-it",
        ["SLUS-20318"] = "ps2-king-s-field-iv",
        ["SLES-50920"] = "ps2-king-s-field-iv",
        ["SLPS-25057"] = "ps2-king-s-field-iv",
    };

    private static readonly HashSet<string> N64Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".z64", ".v64", ".n64"
    };

    private static readonly HashSet<string> DiscExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".iso", ".chd", ".bin", ".cue", ".img"
    };

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "of", "and", "a", "an", "in", "to"
    };

    [GeneratedRegex(@"[\(\[].*?[\)\]]", RegexOptions.Compiled)]
    private static partial Regex BracketedTagsRegex();

    [GeneratedRegex(@"(SLUS|SLES|SLPS|SCUS|SCES|SCPS)[_\-](\d{3})\.?(\d{2})", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex BootSerialRegex();

    /// <summary>
    /// Strictly read-only scan of <paramref name="romsDir"/> (up to depth 3) that identifies
    /// retail ROMs and ISOs without creating, modifying, moving, or extracting anything.
    /// </summary>
    public static List<AppraisedRomFile> ScanRomsFolder(string romsDir)
    {
        var results = new List<AppraisedRomFile>();
        if (string.IsNullOrWhiteSpace(romsDir) || !Directory.Exists(romsDir))
        {
            return results;
        }

        var rawFiles = new List<string>();
        CollectFilesRecursive(romsDir, depth: 0, maxDepth: 3, rawFiles);

        // Prefer .cue when both .cue and .bin share the exact same directory and stem.
        var cueKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in rawFiles)
        {
            if (string.Equals(Path.GetExtension(path), ".cue", StringComparison.OrdinalIgnoreCase))
            {
                string dir = Path.GetDirectoryName(path) ?? "";
                string stem = Path.GetFileNameWithoutExtension(path);
                cueKeys.Add($"{dir}|{stem}");
            }
        }

        foreach (string path in rawFiles.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            string ext = Path.GetExtension(path);
            if (string.Equals(ext, ".bin", StringComparison.OrdinalIgnoreCase))
            {
                string dir = Path.GetDirectoryName(path) ?? "";
                string stem = Path.GetFileNameWithoutExtension(path);
                if (cueKeys.Contains($"{dir}|{stem}"))
                {
                    continue;
                }
            }

            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists) continue;

                string rel = SyncPathHelper.NormalizeForwardSlashes(Path.GetRelativePath(romsDir, path));
                var appraised = AppraiseFile(path, rel, fi.Length);
                results.Add(appraised);
            }
            catch
            {
                // Ignore unreadable or transient files
            }
        }

        return results;
    }

    private static void CollectFilesRecursive(string dir, int depth, int maxDepth, List<string> output)
    {
        try
        {
            foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.TopDirectoryOnly))
            {
                string name = Path.GetFileName(file);
                if (name.StartsWith('.') || string.Equals(name, "roms_index.json", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (SyncPathHelper.IsRetailMediaFile(file))
                {
                    output.Add(file);
                }
            }

            if (depth >= maxDepth) return;

            foreach (string subDir in Directory.EnumerateDirectories(dir, "*", SearchOption.TopDirectoryOnly))
            {
                string subName = Path.GetFileName(subDir);
                if (subName.StartsWith('.')) continue;
                CollectFilesRecursive(subDir, depth + 1, maxDepth, output);
            }
        }
        catch
        {
        }
    }

    private static AppraisedRomFile AppraiseFile(string fullPath, string relativePath, long sizeBytes)
    {
        string fileName = Path.GetFileName(fullPath);
        string ext = Path.GetExtension(fileName);
        string detectedPlatform = N64Extensions.Contains(ext)
            ? "n64"
            : DiscExtensions.Contains(ext)
                ? (sizeBytes > Ps2IsoSizeThresholdBytes ? "ps2" : "console")
                : "console";

        string? cartOrSerial = null;
        string? internalTitle = null;

        if (N64Extensions.Contains(ext))
        {
            TryReadN64Header(fullPath, out internalTitle, out cartOrSerial);
        }
        else if (string.Equals(ext, ".iso", StringComparison.OrdinalIgnoreCase))
        {
            TryReadPlayStationIsoSerial(fullPath, sizeBytes, out cartOrSerial, ref detectedPlatform);
        }

        // If serial wasn't inside an ISO (e.g. .chd/.cue), still detect PS serial patterns in filename if present.
        if (string.IsNullOrWhiteSpace(cartOrSerial) && DiscExtensions.Contains(ext))
        {
            Match m = BootSerialRegex().Match(fileName);
            if (m.Success)
            {
                cartOrSerial = $"{m.Groups[1].Value.ToUpperInvariant()}-{m.Groups[2].Value}{m.Groups[3].Value}";
                RefinePlatformFromSerial(cartOrSerial, sizeBytes, ref detectedPlatform);
            }
        }

        return new AppraisedRomFile
        {
            FullPath = fullPath,
            RelativePath = relativePath,
            FileName = fileName,
            SizeBytes = sizeBytes,
            DetectedPlatform = detectedPlatform,
            CartOrSerialId = cartOrSerial,
            InternalTitle = internalTitle,
            NormalizedName = NormalizeTitle(Path.GetFileNameWithoutExtension(fileName))
        };
    }

    private static void TryReadN64Header(string path, out string? internalTitle, out string? cartId)
    {
        internalTitle = null;
        cartId = null;

        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length < 64) return;

            byte[] header = new byte[64];
            int readTotal = 0;
            while (readTotal < 64)
            {
                int n = fs.Read(header, readTotal, 64 - readTotal);
                if (n <= 0) break;
                readTotal += n;
            }
            if (readTotal < 64) return;

            if (header[0] == 0x80 && header[1] == 0x37 && header[2] == 0x12 && header[3] == 0x40)
            {
                // .z64 big-endian native
            }
            else if (header[0] == 0x37 && header[1] == 0x80 && header[2] == 0x40 && header[3] == 0x12)
            {
                // .v64 byte-swapped 16-bit pairs
                for (int i = 0; i + 1 < 64; i += 2)
                {
                    (header[i], header[i + 1]) = (header[i + 1], header[i]);
                }
            }
            else if (header[0] == 0x40 && header[1] == 0x12 && header[2] == 0x37 && header[3] == 0x80)
            {
                // .n64 little-endian 32-bit words
                for (int i = 0; i + 3 < 64; i += 4)
                {
                    (header[i], header[i + 3]) = (header[i + 3], header[i]);
                    (header[i + 1], header[i + 2]) = (header[i + 2], header[i + 1]);
                }
            }
            else
            {
                return;
            }

            string rawTitle = Encoding.ASCII.GetString(header, 0x20, 20).Trim('\0', ' ');
            internalTitle = CleanAsciiPrintable(rawTitle);

            string rawCart = Encoding.ASCII.GetString(header, 0x3B, 4).Trim('\0', ' ').ToUpperInvariant();
            if (rawCart.Length >= 3 && rawCart.All(char.IsLetterOrDigit))
            {
                cartId = rawCart;
            }
        }
        catch
        {
        }
    }

    private static void TryReadPlayStationIsoSerial(
        string path,
        long sizeBytes,
        out string? serial,
        ref string detectedPlatform)
    {
        serial = null;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            const int sectorSize = 2048;
            long pvdOffset = 16L * sectorSize;
            if (fs.Length < pvdOffset + sectorSize) return;

            byte[] sector = new byte[sectorSize];
            fs.Position = pvdOffset;
            if (!ReadExact(fs, sector, sectorSize)) return;

            // ISO-9660 Primary Volume Descriptor: type 0x01 + "CD001"
            if (sector[0] != 0x01 || Encoding.ASCII.GetString(sector, 1, 5) != "CD001")
            {
                return;
            }

            // Root directory record begins at offset 156 (extent LBA LE at 156+2, data length LE at 156+10)
            uint rootLba = BitConverter.ToUInt32(sector, 158);
            uint rootLen = BitConverter.ToUInt32(sector, 166);
            if (rootLba == 0 || rootLen == 0 || rootLen > 256 * 1024) return;

            long rootOffset = (long)rootLba * sectorSize;
            if (fs.Length < rootOffset + rootLen) return;

            byte[] rootDir = new byte[Math.Min((int)rootLen, 64 * 1024)];
            fs.Position = rootOffset;
            if (!ReadExact(fs, rootDir, rootDir.Length)) return;

            int pos = 0;
            while (pos + 33 < rootDir.Length)
            {
                byte recLen = rootDir[pos];
                if (recLen == 0)
                {
                    int nextSector = ((pos / sectorSize) + 1) * sectorSize;
                    if (nextSector >= rootDir.Length) break;
                    pos = nextSector;
                    continue;
                }
                if (pos + recLen > rootDir.Length) break;

                byte idLen = rootDir[pos + 32];
                if (idLen > 0 && pos + 33 + idLen <= rootDir.Length)
                {
                    string entryName = Encoding.ASCII.GetString(rootDir, pos + 33, idLen);
                    int semi = entryName.IndexOf(';');
                    if (semi >= 0) entryName = entryName[..semi];

                    if (string.Equals(entryName, "SYSTEM.CNF", StringComparison.OrdinalIgnoreCase))
                    {
                        uint cnfLba = BitConverter.ToUInt32(rootDir, pos + 2);
                        uint cnfLen = BitConverter.ToUInt32(rootDir, pos + 10);
                        long cnfOffset = (long)cnfLba * sectorSize;
                        int toRead = (int)Math.Min(cnfLen, 4096);
                        if (toRead > 0 && cnfOffset + toRead <= fs.Length)
                        {
                            byte[] cnfBytes = new byte[toRead];
                            fs.Position = cnfOffset;
                            if (ReadExact(fs, cnfBytes, toRead))
                            {
                                string cnfText = Encoding.ASCII.GetString(cnfBytes);
                                if (cnfText.Contains("BOOT2", StringComparison.OrdinalIgnoreCase))
                                {
                                    detectedPlatform = "ps2";
                                }
                                else if (cnfText.Contains("BOOT", StringComparison.OrdinalIgnoreCase))
                                {
                                    detectedPlatform = sizeBytes > Ps2IsoSizeThresholdBytes ? "ps2" : "ps1";
                                }

                                Match m = BootSerialRegex().Match(cnfText);
                                if (m.Success)
                                {
                                    serial = $"{m.Groups[1].Value.ToUpperInvariant()}-{m.Groups[2].Value}{m.Groups[3].Value}";
                                    RefinePlatformFromSerial(serial, sizeBytes, ref detectedPlatform);
                                }
                            }
                        }
                        break;
                    }
                }
                pos += recLen;
            }
        }
        catch
        {
        }
    }

    private static void RefinePlatformFromSerial(string serial, long sizeBytes, ref string detectedPlatform)
    {
        if (serial.StartsWith("SLUS-2", StringComparison.OrdinalIgnoreCase)
            || serial.StartsWith("SLES-5", StringComparison.OrdinalIgnoreCase)
            || serial.StartsWith("SLPS-2", StringComparison.OrdinalIgnoreCase)
            || serial.StartsWith("SCUS-97", StringComparison.OrdinalIgnoreCase))
        {
            detectedPlatform = "ps2";
        }
        else if (serial.StartsWith("SLUS-0", StringComparison.OrdinalIgnoreCase)
            || serial.StartsWith("SLES-0", StringComparison.OrdinalIgnoreCase)
            || serial.StartsWith("SCUS-94", StringComparison.OrdinalIgnoreCase))
        {
            detectedPlatform = "ps1";
        }
        else if (sizeBytes > Ps2IsoSizeThresholdBytes)
        {
            detectedPlatform = "ps2";
        }
    }

    private static bool ReadExact(Stream s, byte[] buffer, int count)
    {
        int readTotal = 0;
        while (readTotal < count)
        {
            int n = s.Read(buffer, readTotal, count - readTotal);
            if (n <= 0) return false;
            readTotal += n;
        }
        return true;
    }

    public static RomPairingResult? FindBestRomForProject(
        IReadOnlyList<AppraisedRomFile> scannedRoms,
        RomProjectCandidate project)
    {
        if (scannedRoms.Count == 0 || string.IsNullOrWhiteSpace(project.GameId)) return null;
        string plat = (project.Platform ?? "").Trim().ToLowerInvariant();
        if (plat == "pc") return null;

        string safeGameFolder = SyncPathHelper.SanitizeSegment(project.GameId);
        List<string> projectTargets = BuildNormalizedTargetNames(project);

        RomPairingResult? best = null;

        foreach (AppraisedRomFile rom in scannedRoms)
        {
            if (!IsPlatformCompatible(plat, rom)) continue;

            int score = 0;
            string reason = "";

            // 1. Cart ID / Disc serial signature match
            if (!string.IsNullOrWhiteSpace(rom.CartOrSerialId) && MatchesKnownSignature(rom.CartOrSerialId!, project))
            {
                score = 100;
                string label = plat == "n64" ? "Header ID" : "Disc serial";
                reason = $"{label} {rom.CartOrSerialId}";
            }

            // 2. Inside ROMs/<gameId>/
            if (score < 95 && IsInsideGameSubfolder(rom.RelativePath, safeGameFolder))
            {
                score = 95;
                reason = "Game folder";
            }

            // 3. Exact RomFileName match anywhere in ROMs/
            if (score < 90 && !string.IsNullOrWhiteSpace(project.RomFileName))
            {
                string expectedName = Path.GetFileName(project.RomFileName);
                if (string.Equals(rom.FileName, expectedName, StringComparison.OrdinalIgnoreCase))
                {
                    score = 90;
                    reason = "Exact filename";
                }
            }

            // 4. N64 internal header title match
            if (score < 85 && !string.IsNullOrWhiteSpace(rom.InternalTitle))
            {
                string normInternal = NormalizeTitle(rom.InternalTitle!);
                if (!string.IsNullOrEmpty(normInternal) && projectTargets.Any(t =>
                        string.Equals(t, normInternal, StringComparison.OrdinalIgnoreCase)
                        || (normInternal.Length >= 6 && t.Contains(normInternal, StringComparison.OrdinalIgnoreCase))))
                {
                    score = 85;
                    reason = $"Header title '{rom.InternalTitle}'";
                }
            }

            // 5. Normalized filename exact match
            if (score < 80 && !string.IsNullOrEmpty(rom.NormalizedName))
            {
                if (projectTargets.Any(t => string.Equals(t, rom.NormalizedName, StringComparison.OrdinalIgnoreCase)))
                {
                    score = 80;
                    reason = "Title match";
                }
            }

            // 6. Token coverage match
            if (score < 70 && !string.IsNullOrEmpty(rom.NormalizedName))
            {
                if (MatchesTokens(rom.NormalizedName, projectTargets))
                {
                    score = 70;
                    reason = "Title match";
                }
            }

            if (score <= 0) continue;

            if (best is null
                || score > best.Confidence
                || (score == best.Confidence && IsBetterTieBreak(rom, best.Rom)))
            {
                best = new RomPairingResult
                {
                    GameId = project.GameId,
                    Rom = rom,
                    MatchReason = reason,
                    Confidence = score
                };
            }
        }

        return best;
    }

    public static (List<AppraisedRomFile> ScannedRoms, Dictionary<string, RomPairingResult> PairedByGameId)
        PairProjectsWithRoms(string romsDir, IEnumerable<RomProjectCandidate> projects)
    {
        List<AppraisedRomFile> scanned = ScanRomsFolder(romsDir);
        var paired = new Dictionary<string, RomPairingResult>(StringComparer.OrdinalIgnoreCase);

        if (scanned.Count == 0)
        {
            return (scanned, paired);
        }

        foreach (RomProjectCandidate project in projects)
        {
            if (string.IsNullOrWhiteSpace(project.GameId)) continue;
            if (paired.ContainsKey(project.GameId)) continue;

            RomPairingResult? match = FindBestRomForProject(scanned, project);
            if (match is not null)
            {
                paired[project.GameId] = match;
            }
        }

        return (scanned, paired);
    }

    private static bool IsPlatformCompatible(string projectPlatform, AppraisedRomFile rom)
    {
        string ext = Path.GetExtension(rom.FileName);
        if (projectPlatform == "n64")
        {
            return N64Extensions.Contains(ext);
        }
        if (projectPlatform == "ps2")
        {
            return DiscExtensions.Contains(ext)
                && !string.Equals(rom.DetectedPlatform, "n64", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(rom.DetectedPlatform, "ps1", StringComparison.OrdinalIgnoreCase);
        }
        if (projectPlatform == "ps1")
        {
            return DiscExtensions.Contains(ext)
                && !string.Equals(rom.DetectedPlatform, "n64", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(rom.DetectedPlatform, "ps2", StringComparison.OrdinalIgnoreCase);
        }
        return !string.Equals(projectPlatform, "pc", StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesKnownSignature(string cartOrSerialId, RomProjectCandidate project)
    {
        if (cartOrSerialId.Length >= 3)
        {
            string prefix3 = cartOrSerialId[..3];
            if (N64PrefixToGameId.TryGetValue(prefix3, out string? mappedN64Id)
                && IsSameProject(mappedN64Id, project))
            {
                return true;
            }
        }

        if (DiscSerialToGameId.TryGetValue(cartOrSerialId, out string? mappedDiscId)
            && IsSameProject(mappedDiscId, project))
        {
            return true;
        }

        return false;
    }

    private static bool IsSameProject(string mappedGameId, RomProjectCandidate project)
    {
        if (string.Equals(mappedGameId, project.GameId, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string strippedMapped = StripPlatformPrefix(mappedGameId);
        string strippedCandidate = StripPlatformPrefix(project.GameId);
        return string.Equals(strippedMapped, strippedCandidate, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrWhiteSpace(project.GameKey)
                && string.Equals(strippedMapped, project.GameKey.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private static string StripPlatformPrefix(string gameId)
    {
        foreach (string prefix in new[] { "n64-", "ps2-", "ps1-", "pc-" })
        {
            if (gameId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return gameId[prefix.Length..];
            }
        }
        return gameId;
    }

    private static bool IsInsideGameSubfolder(string relativePath, string safeGameFolder)
    {
        string norm = SyncPathHelper.NormalizeForwardSlashes(relativePath);
        int slash = norm.IndexOf('/');
        if (slash <= 0) return false;
        string top = norm[..slash];
        return string.Equals(top, safeGameFolder, StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> BuildNormalizedTargetNames(RomProjectCandidate project)
    {
        var list = new List<string>();
        void AddIfNew(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            string n = NormalizeTitle(raw);
            if (!string.IsNullOrEmpty(n) && !list.Contains(n, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(n);
            }
        }

        AddIfNew(project.DisplayTitle);
        AddIfNew(project.Title);
        AddIfNew(StripPlatformPrefix(project.GameId));
        AddIfNew(project.GameKey);
        if (!string.IsNullOrWhiteSpace(project.RomFileName))
        {
            AddIfNew(Path.GetFileNameWithoutExtension(project.RomFileName));
        }

        return list;
    }

    private static bool MatchesTokens(string normalizedRomName, List<string> projectTargets)
    {
        List<string> romTokens = TokenizeSignificant(normalizedRomName);
        if (romTokens.Count == 0) return false;

        foreach (string target in projectTargets)
        {
            List<string> targetTokens = TokenizeSignificant(target);
            if (targetTokens.Count == 0) continue;

            int matched = targetTokens.Count(t => romTokens.Contains(t, StringComparer.OrdinalIgnoreCase));
            double targetCoverage = (double)matched / targetTokens.Count;
            double romCoverage = (double)matched / romTokens.Count;

            // Require every significant project word to match AND avoid matching shorter/wrong sequels
            if (matched == targetTokens.Count && romCoverage >= 0.70)
            {
                return true;
            }
            if (targetTokens.Count >= 3 && targetCoverage >= 0.75 && romCoverage >= 0.75)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns known N64 cart prefixes and PlayStation disc serials associated with <paramref name="gameId"/>.
    /// </summary>
    public static (IReadOnlyList<string> N64CartPrefixes, IReadOnlyList<string> DiscSerials) GetKnownIdentifiersForGame(string? gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId))
        {
            return (Array.Empty<string>(), Array.Empty<string>());
        }

        List<string> n64Prefixes = N64PrefixToGameId
            .Where(kvp => string.Equals(kvp.Value, gameId, StringComparison.OrdinalIgnoreCase))
            .Select(kvp => kvp.Key)
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToList();

        List<string> discSerials = DiscSerialToGameId
            .Where(kvp => string.Equals(kvp.Value, gameId, StringComparison.OrdinalIgnoreCase))
            .Select(kvp => kvp.Key)
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return (n64Prefixes, discSerials);
    }

    private static List<string> TokenizeSignificant(string normalized)
    {
        var tokens = normalized
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .ToList();
        var filtered = tokens.Where(t => !StopWords.Contains(t)).ToList();
        return filtered.Count > 0 ? filtered : tokens;
    }

    private static bool IsBetterTieBreak(AppraisedRomFile a, AppraisedRomFile b)
    {
        int ExtRank(string ext) => ext.ToLowerInvariant() switch
        {
            ".z64" or ".iso" or ".chd" or ".cue" => 3,
            ".v64" or ".n64" => 2,
            _ => 1
        };

        int ra = ExtRank(Path.GetExtension(a.FileName));
        int rb = ExtRank(Path.GetExtension(b.FileName));
        if (ra != rb) return ra > rb;
        return string.Compare(a.FileName, b.FileName, StringComparison.OrdinalIgnoreCase) < 0;
    }

    public static string NormalizeTitle(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string noTags = BracketedTagsRegex().Replace(raw, " ");
        var sb = new StringBuilder(noTags.Length);
        bool prevSpace = true;
        foreach (char c in noTags)
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(char.ToLowerInvariant(c));
                prevSpace = false;
            }
            else if (!prevSpace)
            {
                sb.Append(' ');
                prevSpace = true;
            }
        }
        return sb.ToString().Trim();
    }

    private static string CleanAsciiPrintable(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            if (c >= 0x20 && c <= 0x7E)
            {
                sb.Append(c);
            }
        }
        return sb.ToString().Trim();
    }
}
