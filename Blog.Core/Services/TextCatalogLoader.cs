using System.Text.Json;

namespace Blog.Core.Services;

/// <summary>
/// Reads language packs from <c>Localization/*.json</c>. A file is named for its language (<c>es-CO.json</c>).
/// Keys that start with <c>_</c> are notes for translators and are not strings. A second directory
/// (App_Data/Localization) overlays keys, so a host can correct wording or add a language without rebuilding.
/// A broken overlay is skipped; a broken pack that ships with the app is a mistake and throws.
/// </summary>
public static class TextCatalogLoader
{
    private static readonly JsonSerializerOptions Json = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static TextCatalog Load(string shippedDirectory, string? overlayDirectory, IList<string>? overlayErrors = null)
    {
        var packs = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        Read(shippedDirectory, packs, overlay: false, overlayErrors);
        if (!string.IsNullOrWhiteSpace(overlayDirectory))
            Read(overlayDirectory, packs, overlay: true, overlayErrors);
        return new TextCatalog(packs.Select(p => new KeyValuePair<string, IReadOnlyDictionary<string, string>>(p.Key, p.Value)));
    }

    private static void Read(string directory, Dictionary<string, Dictionary<string, string>> packs, bool overlay, IList<string>? overlayErrors)
    {
        if (!Directory.Exists(directory)) return;
        foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
        {
            try
            {
                var language = TextCatalog.Canonical(Path.GetFileNameWithoutExtension(file));
                var map = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file), Json);
                if (map is null) continue;
                if (!packs.TryGetValue(language, out var dest))
                {
                    dest = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    packs[language] = dest;
                }
                foreach (var entry in map)
                {
                    if (string.IsNullOrEmpty(entry.Key) || entry.Key[0] == '_' || entry.Value is null) continue;
                    dest[entry.Key] = entry.Value;
                }
            }
            catch (Exception ex) when (overlay)
            {
                overlayErrors?.Add(Path.GetFileName(file) + ": " + ex.Message);
            }
        }
    }
}
