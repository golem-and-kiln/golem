using System.Reflection;
using System.Text.Json;

namespace Golem.Sync;

/// <summary>
/// Curated baseline game metadata shipped with Golem (zero artwork / binary media).
/// </summary>
public static class BuiltInGameMetadataCatalog
{
    private static readonly Lazy<IReadOnlyDictionary<string, CatalogMetadataManifest>> ByKey = new(LoadEmbeddedCatalog);

    private static IReadOnlyDictionary<string, CatalogMetadataManifest> LoadEmbeddedCatalog()
    {
        var map = new Dictionary<string, CatalogMetadataManifest>(StringComparer.OrdinalIgnoreCase);
        try
        {
            Assembly asm = typeof(BuiltInGameMetadataCatalog).Assembly;
            using Stream? stream = asm.GetManifestResourceStream("Golem.Sync.game_metadata_catalog.json");
            if (stream is null) return map;

            List<CatalogMetadataManifest>? entries = JsonSerializer.Deserialize<List<CatalogMetadataManifest>>(
                stream,
                GolemSyncDefaults.JsonOptions);
            if (entries is null) return map;

            foreach (CatalogMetadataManifest item in entries)
            {
                if (!string.IsNullOrWhiteSpace(item.GameKey))
                {
                    string gk = item.GameKey.Trim();
                    map[gk] = item;
                    if (string.Equals(gk, "kings-field-iv", StringComparison.OrdinalIgnoreCase))
                    {
                        map["king-s-field-iv"] = item;
                        map["ps2-king-s-field-iv"] = item;
                    }
                }
                if (!string.IsNullOrWhiteSpace(item.GameId))
                {
                    map[item.GameId.Trim()] = item;
                }
            }
        }
        catch
        {
        }
        return map;
    }

    public static bool TryGet(string? gameIdOrKey, out CatalogMetadataManifest? manifest)
    {
        manifest = null;
        if (string.IsNullOrWhiteSpace(gameIdOrKey)) return false;
        string trimmed = gameIdOrKey.Trim();
        if (ByKey.Value.TryGetValue(trimmed, out CatalogMetadataManifest? hit))
        {
            manifest = hit;
            return true;
        }
        int dashIdx = trimmed.IndexOf('-', StringComparison.Ordinal);
        if (dashIdx > 0 && dashIdx + 1 < trimmed.Length)
        {
            string withoutPlat = trimmed[(dashIdx + 1)..];
            if (ByKey.Value.TryGetValue(withoutPlat, out hit))
            {
                manifest = hit;
                return true;
            }
        }
        return false;
    }
}
