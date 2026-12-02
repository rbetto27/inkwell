using System.Text;

namespace Blog.Core.Services;

/// <summary>
/// Interface strings for one install. English (<see cref="DefaultLanguage"/>) is the complete pack; any other
/// language is a file of the same keys. A missing key walks the language tag (es-CO, then es, then en) and, if
/// nothing has it, returns the key so a gap is visible. Placeholders are <c>{name}</c> and are filled once, so a
/// value cannot expand another placeholder. Pure: the web app loads the files and picks the language.
/// </summary>
public sealed class TextCatalog
{
    public const string DefaultLanguage = "en";

    private readonly Dictionary<string, Dictionary<string, string>> _packs;

    public TextCatalog(IEnumerable<KeyValuePair<string, IReadOnlyDictionary<string, string>>> packs)
    {
        _packs = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var pack in packs)
        {
            var language = Canonical(pack.Key);
            if (!_packs.TryGetValue(language, out var dest))
            {
                dest = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                _packs[language] = dest;
            }
            foreach (var entry in pack.Value)
            {
                if (string.IsNullOrEmpty(entry.Key) || entry.Key[0] == '_' || entry.Value is null) continue;
                dest[entry.Key] = entry.Value;
            }
        }
    }

    public static TextCatalog Empty { get; } = new(Array.Empty<KeyValuePair<string, IReadOnlyDictionary<string, string>>>());

    public IReadOnlyCollection<string> Languages => _packs.Keys;

    /// <summary>True when a pack was loaded for this tag exactly (es-CO does not count as es).</summary>
    public bool HasPack(string? language) => _packs.ContainsKey(Canonical(language));

    /// <summary>The pack the interface should use: the first loaded tag in <see cref="Chain"/>, or English.</summary>
    public string Resolve(string? language)
    {
        foreach (var tag in Chain(language))
            if (_packs.ContainsKey(tag)) return Canonical(tag);
        return DefaultLanguage;
    }

    public string Get(string? language, string key, params (string Name, string? Value)[] tokens)
    {
        if (string.IsNullOrEmpty(key)) return string.Empty;
        string? found = null;
        foreach (var tag in Chain(language))
        {
            if (_packs.TryGetValue(tag, out var pack) && pack.TryGetValue(key, out var value))
            {
                found = value;
                break;
            }
        }
        return Apply(found ?? key, tokens);
    }

    /// <summary>
    /// BCP-47 tag in canonical form: language lower, script title case, region upper (<c>es-co</c> and
    /// <c>es_CO</c> are <c>es-CO</c>). Empty or unusable input is English.
    /// </summary>
    public static string Canonical(string? language)
    {
        if (string.IsNullOrWhiteSpace(language)) return DefaultLanguage;
        var parts = language.Trim().Replace('_', '-').Split('-', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !IsLetters(parts[0])) return DefaultLanguage;
        var tag = parts[0].ToLowerInvariant();
        for (var i = 1; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part.Length == 4 && IsLetters(part))
                tag += "-" + char.ToUpperInvariant(part[0]) + part[1..].ToLowerInvariant();
            else if (part.Length == 2 && IsLetters(part))
                tag += "-" + part.ToUpperInvariant();
            else if (part.Length == 3 && part.All(char.IsDigit))
                tag += "-" + part;
            else
                tag += "-" + part.ToLowerInvariant();
        }
        return tag;
    }

    /// <summary>es-CO, then es, then en. English appears once.</summary>
    public static IEnumerable<string> Chain(string? language)
    {
        var tag = Canonical(language);
        var parts = tag.Split('-');
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var n = parts.Length; n >= 1; n--)
        {
            var candidate = string.Join('-', parts.Take(n));
            if (seen.Add(candidate)) yield return candidate;
        }
        if (seen.Add(DefaultLanguage)) yield return DefaultLanguage;
    }

    /// <summary>Replaces <c>{name}</c> from the tokens. A token's own text is not scanned again.</summary>
    public static string Apply(string text, params (string Name, string? Value)[] tokens)
    {
        if (tokens is null || tokens.Length == 0 || text.IndexOf('{') < 0) return text;
        var map = new Dictionary<string, string>(tokens.Length, StringComparer.Ordinal);
        foreach (var (name, value) in tokens)
        {
            if (!string.IsNullOrEmpty(name)) map[name] = value ?? "";
        }
        if (map.Count == 0) return text;

        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '{')
            {
                var end = text.IndexOf('}', i + 1);
                if (end > i + 1 && map.TryGetValue(text.Substring(i + 1, end - i - 1), out var value))
                {
                    sb.Append(value);
                    i = end;
                    continue;
                }
            }
            sb.Append(text[i]);
        }
        return sb.ToString();
    }

    private static bool IsLetters(string value)
    {
        foreach (var c in value)
            if (!char.IsLetter(c)) return false;
        return value.Length > 0;
    }
}
