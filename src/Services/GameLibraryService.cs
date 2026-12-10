using System.Text.RegularExpressions;
using DecompObserver.Models;

namespace DecompObserver.Services;

public static class GameLibraryService
{
    private static readonly Regex ReferenceParenSuffixRegex = new(@"\s*\([^)]*\)\s*$", RegexOptions.Compiled);

    public static string BuildGameKey(string rawTitle)
        => PublishSanitizerService.GetGameSlug(rawTitle);

    public static List<UnifiedGameEntry> BuildUnifiedCatalog(
        IReadOnlyList<ResolvedProjectRecord> projects,
        IReadOnlyList<CommunityPortEntry> communityPorts,
        IReadOnlyList<ModProjectEntry> mods,
        GameMetadataService metadataService,
        IReadOnlyList<ReferenceLibraryEntry>? referenceEntries = null)
    {
        var byKey = new Dictionary<string, UnifiedGameEntry>(StringComparer.OrdinalIgnoreCase);

        foreach (ResolvedProjectRecord proj in projects)
        {
            if (string.IsNullOrWhiteSpace(proj.Title)) continue;
            string key = BuildGameKey(proj.Title);
            if (!byKey.TryGetValue(key, out UnifiedGameEntry? existing))
            {
                existing = new UnifiedGameEntry
                {
                    GameKey = key,
                    RawTitle = proj.Title,
                    Platform = NormalizePlatformOrDefault(proj.Platform),
                    Project = proj,
                    Snapshot = proj.Snapshot
                };
                byKey[key] = existing;
            }
            else
            {
                existing.Project ??= proj;
                existing.Snapshot ??= proj.Snapshot;
            }
        }

        foreach (CommunityPortEntry port in communityPorts)
        {
            if (string.IsNullOrWhiteSpace(port.Title)) continue;
            UnifiedGameEntry? match = FindMatchByTitleOrCleanSlug(byKey, port.Title);
            if (match is not null)
            {
                match.CommunityPort ??= port;
            }
            else
            {
                string key = BuildGameKey(port.Title);
                byKey[key] = new UnifiedGameEntry
                {
                    GameKey = key,
                    RawTitle = port.Title,
                    Platform = NormalizePlatformOrDefault(port.Platform),
                    CommunityPort = port
                };
            }
        }

        foreach (ModProjectEntry mod in mods)
        {
            UnifiedGameEntry? match = null;
            if (!string.IsNullOrWhiteSpace(mod.CommunityPortId))
            {
                match = byKey.Values.FirstOrDefault(e =>
                    e.CommunityPort is not null
                    && string.Equals(e.CommunityPort.Id, mod.CommunityPortId, StringComparison.OrdinalIgnoreCase));
            }
            if (match is null && !string.IsNullOrWhiteSpace(mod.SourceProjectTitle))
            {
                match = FindMatchByTitleOrCleanSlug(byKey, mod.SourceProjectTitle);
            }
            if (match is null && !string.IsNullOrWhiteSpace(mod.Title))
            {
                match = FindMatchByTitleOrCleanSlug(byKey, mod.Title);
            }

            if (match is not null)
            {
                match.Mods.Add(mod);
            }
            else
            {
                string rawTitle = !string.IsNullOrWhiteSpace(mod.SourceProjectTitle)
                    ? mod.SourceProjectTitle
                    : (string.IsNullOrWhiteSpace(mod.Title) ? mod.Id : mod.Title);
                string key = BuildGameKey(rawTitle);
                if (!byKey.TryGetValue(key, out UnifiedGameEntry? entry))
                {
                    entry = new UnifiedGameEntry
                    {
                        GameKey = key,
                        RawTitle = rawTitle,
                        Platform = NormalizePlatformOrDefault(mod.Platform)
                    };
                    byKey[key] = entry;
                }
                entry.Mods.Add(mod);
            }
        }

        GameMetadataStore store = metadataService.LoadStore();
        foreach (UnifiedGameEntry entry in byKey.Values)
        {
            if (store.Games.TryGetValue(entry.GameKey, out GameMetadataRecord? rec))
            {
                entry.Metadata = rec;
                entry.CoverImagePath = metadataService.ResolveMediaPath(rec.CoverFileName);
                entry.HeroImagePath = metadataService.ResolveMediaPath(rec.HeroFileName);
            }
        }

        if (referenceEntries is not null)
        {
            foreach (ReferenceLibraryEntry refEntry in referenceEntries)
            {
                if (refEntry is null
                    || refEntry.IsMissing
                    || !string.Equals(refEntry.MaterialType, "Leaked source code", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string baseTitle = ReferenceParenSuffixRegex.Replace(refEntry.Title ?? "", "").Trim();
                UnifiedGameEntry? match = !string.IsNullOrWhiteSpace(baseTitle)
                    ? FindMatchByTitleOrCleanSlug(byKey, baseTitle)
                    : null;
                match ??= FindMatchByTitleOrCleanSlug(byKey, refEntry.Title ?? "");

                if (match is not null
                    && (string.Equals(refEntry.Platform, "multi", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(match.Platform, refEntry.Platform, StringComparison.OrdinalIgnoreCase)))
                {
                    match.SourceLeakReference ??= refEntry;
                }
            }
        }

        return byKey.Values
            .OrderBy(e => e.DisplayTitle, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static UnifiedGameEntry? FindMatchByTitleOrCleanSlug(
        Dictionary<string, UnifiedGameEntry> byKey,
        string candidateTitle)
    {
        if (string.IsNullOrWhiteSpace(candidateTitle)) return null;

        string directSlug = BuildGameKey(candidateTitle);
        if (byKey.TryGetValue(directSlug, out UnifiedGameEntry? direct))
        {
            return direct;
        }

        string cleanCandidate = SteamGridDbService.CleanTitleForSearch(candidateTitle);
        string cleanCandidateSlug = BuildGameKey(cleanCandidate);

        foreach (UnifiedGameEntry entry in byKey.Values)
        {
            if (string.Equals(entry.RawTitle, candidateTitle, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
            string cleanEntrySlug = BuildGameKey(SteamGridDbService.CleanTitleForSearch(entry.RawTitle));
            if (!string.IsNullOrWhiteSpace(cleanCandidateSlug)
                && string.Equals(cleanEntrySlug, cleanCandidateSlug, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
        }

        return null;
    }

    private static string NormalizePlatformOrDefault(string? plat)
    {
        string norm = (plat ?? "").Trim().ToLowerInvariant();
        return string.IsNullOrWhiteSpace(norm) ? PlatformIds.Pc : norm;
    }

    public static string FormatPlatformShortBadge(string? platformId)
        => (platformId ?? "").Trim().ToLowerInvariant() switch
        {
            PlatformIds.N64 => "N64",
            PlatformIds.Ps1 => "PS1",
            PlatformIds.Ps2 => "PS2",
            PlatformIds.Pc => "PC",
            "xbox" => "XBOX",
            _ => string.IsNullOrWhiteSpace(platformId) ? "GAME" : platformId.Trim().ToUpperInvariant()
        };

    public static string FormatPlatformDisplayName(string? platformId)
        => (platformId ?? "").Trim().ToLowerInvariant() switch
        {
            PlatformIds.N64 => "Nintendo 64",
            PlatformIds.Ps1 => "PlayStation",
            PlatformIds.Ps2 => "PlayStation 2",
            PlatformIds.Pc => "PC",
            "xbox" => "Xbox",
            _ => string.IsNullOrWhiteSpace(platformId) ? "Unknown" : platformId.Trim().ToUpperInvariant()
        };

    public static string GetPlatformAccentHex(string? platformId)
        => (platformId ?? "").Trim().ToLowerInvariant() switch
        {
            PlatformIds.N64 => "#EF4444",
            PlatformIds.Ps2 => "#3B82F6",
            PlatformIds.Ps1 => "#94A3B8",
            PlatformIds.Pc => "#22C55E",
            "xbox" => "#10B981",
            _ => "#38BDF8"
        };
}
