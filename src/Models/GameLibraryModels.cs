using System.Text.Json.Serialization;
using DecompObserver.Views;

namespace DecompObserver.Models;

public sealed class GameMetadataRecord
{
    public string GameKey { get; set; } = "";
    public string? DisplayTitle { get; set; }
    public int? SteamGridDbGameId { get; set; }
    public string? CoverFileName { get; set; }
    public string? HeroFileName { get; set; }
    public bool CoverIsCustom { get; set; }
    public bool MetadataIsCustom { get; set; }
    public bool SuppressAutoScrape { get; set; }
    public string? ReleaseDate { get; set; }
    public string? ReleaseYear { get; set; }
    public string? Developer { get; set; }
    public string? Publisher { get; set; }
    public string? Genre { get; set; }
    public string? PlatformLabel { get; set; }
    public string? Summary { get; set; }
    public string? Notes { get; set; }
    public string? WikipediaUrl { get; set; }
    public string? LastScrapedUtc { get; set; }
}

public sealed class GameMetadataStore
{
    public int SchemaVersion { get; set; } = 1;
    public Dictionary<string, GameMetadataRecord> Games { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class UnifiedGameEntry
{
    public string GameKey { get; set; } = "";
    public string RawTitle { get; set; } = "";
    public string Platform { get; set; } = PlatformIds.Ps2;
    public ResolvedProjectRecord? Project { get; set; }
    public GameCanvasSnapshot? Snapshot { get; set; }
    public CommunityPortEntry? CommunityPort { get; set; }
    public List<ModProjectEntry> Mods { get; set; } = [];
    public GameMetadataRecord? Metadata { get; set; }
    public string? CoverImagePath { get; set; }
    public string? HeroImagePath { get; set; }
    public ReferenceLibraryEntry? SourceLeakReference { get; set; }

    [JsonIgnore]
    public bool HasSourceLeakReference => SourceLeakReference is not null;

    [JsonIgnore]
    public string DisplayTitle
        => !string.IsNullOrWhiteSpace(Metadata?.DisplayTitle)
            ? Metadata.DisplayTitle.Trim()
            : RawTitle;

    [JsonIgnore]
    public bool HasCoverImage
        => !string.IsNullOrWhiteSpace(CoverImagePath) && File.Exists(CoverImagePath);

    [JsonIgnore]
    public bool HasHeroImage
        => !string.IsNullOrWhiteSpace(HeroImagePath) && File.Exists(HeroImagePath);

    [JsonIgnore]
    public bool HasDecomp => Snapshot is not null;

    [JsonIgnore]
    public double DecompPercent
        => Snapshot is not null ? HomeWorkspaceView.GetDecompReadyInfo(Snapshot).Percent : 0.0;

    [JsonIgnore]
    public bool DecompComplete
        => Snapshot is not null && HomeWorkspaceView.IsDecompComplete(Snapshot);

    [JsonIgnore]
    public bool HasPcPort
        => (Snapshot is not null && HomeWorkspaceView.IsInPcPortsList(Platform, Snapshot))
            || CommunityPort is not null;

    [JsonIgnore]
    public double PcPortPercent
        => Snapshot is not null
            ? HomeWorkspaceView.GetPcPortInfo(Platform, Snapshot).Percent
            : (CommunityPort is not null ? 100.0 : 0.0);

    [JsonIgnore]
    public bool PcPortComplete
        => (Snapshot is not null && HomeWorkspaceView.IsPcPortComplete(Platform, Snapshot))
            || CommunityPort is not null;

    [JsonIgnore]
    public bool IsNativePc
        => string.Equals(Platform, PlatformIds.Pc, StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool HasMods => Mods.Count > 0;

    [JsonIgnore]
    public bool IsRomDisconnected => Snapshot?.IsRomDisconnected == true;

    [JsonIgnore]
    public bool NeedsCoverScrape
        => Metadata?.SuppressAutoScrape != true
            && !HasCoverImage
            && Metadata?.CoverIsCustom != true;

    [JsonIgnore]
    public bool NeedsMetadataScrape
        => Metadata?.SuppressAutoScrape != true
            && Metadata?.MetadataIsCustom != true
            && (string.IsNullOrWhiteSpace(Metadata?.Summary)
                || string.IsNullOrWhiteSpace(Metadata?.Developer)
                || string.IsNullOrWhiteSpace(Metadata?.ReleaseYear));
}

public sealed record SteamGridDbGameCandidate(
    int Id,
    string Name,
    long? ReleaseDateUnix,
    bool Verified,
    List<string> Types);

public sealed record SteamGridDbArtworkItem(
    int Id,
    string Url,
    string ThumbUrl,
    int Width,
    int Height,
    string Style,
    int Score,
    string Mime,
    string AuthorName);

public sealed record ScrapedWikiMetadata(
    string? CanonicalTitle,
    string? Summary,
    string? Developer,
    string? Publisher,
    string? Genre,
    string? ReleaseDate,
    string? ReleaseYear,
    string? WikipediaUrl);

public sealed record GameScrapeProgress(
    int CurrentIndex,
    int TotalCount,
    string GameTitle,
    string Message);

public sealed record GameScrapeResult(
    string GameKey,
    bool Success,
    bool CoverDownloaded,
    bool HeroDownloaded,
    bool MetadataUpdated,
    string? ErrorMessage = null,
    string? SkippedReason = null);

public sealed record BulkScrapeSummary(
    int TotalGames,
    int CoversDownloaded,
    int HeroesDownloaded,
    int MetadataUpdated,
    int SkippedCount,
    int ErrorCount,
    string? FirstError = null,
    bool Cancelled = false,
    bool MissingApiKey = false);
