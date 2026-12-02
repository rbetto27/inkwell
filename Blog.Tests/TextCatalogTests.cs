using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Blog.Core.Services;
using Xunit;

namespace Blog.Tests;

/// <summary>
/// Interface language packs. English is complete; es-CO is the first added language. A missing key falls
/// back along the language tag and then to English. Formatting culture is not switched.
/// </summary>
public class TextCatalogTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DBScripts", "init.sql"))) dir = dir.Parent;
        return dir!.FullName;
    }

    private static TextCatalog Shipped() =>
        TextCatalogLoader.Load(Path.Combine(RepoRoot(), "Blog.Web", "Localization"), null);

    [Theory]
    [InlineData(null, "en")]
    [InlineData("", "en")]
    [InlineData("  ", "en")]
    [InlineData("EN", "en")]
    [InlineData("es-co", "es-CO")]
    [InlineData("es_CO", "es-CO")]
    [InlineData("zh-hans-cn", "zh-Hans-CN")]
    public void Language_tags_are_canonical(string? tag, string expected) =>
        Assert.Equal(expected, TextCatalog.Canonical(tag));

    [Fact]
    public void A_missing_key_walks_the_tag_and_then_english()
    {
        var catalog = new TextCatalog(new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["en"] = new Dictionary<string, string> { ["A"] = "english", ["B"] = "only english" },
            ["es"] = new Dictionary<string, string> { ["A"] = "español" },
            ["es-CO"] = new Dictionary<string, string> { ["C"] = "colombiano" },
        });

        Assert.Equal("colombiano", catalog.Get("es-CO", "C"));
        Assert.Equal("español", catalog.Get("es-co", "A"));
        Assert.Equal("only english", catalog.Get("es-CO", "B"));
        Assert.Equal("only english", catalog.Get("fr", "B"));
        Assert.Equal("Missing.Key", catalog.Get("es-CO", "Missing.Key"));
        Assert.Equal("es-CO", catalog.Resolve("es-CO"));
        Assert.Equal("es", catalog.Resolve("es"));
        Assert.Equal("en", catalog.Resolve("fr"));
        Assert.True(catalog.HasPack("es-co"));
        Assert.True(catalog.HasPack("es"));
        Assert.False(catalog.HasPack("fr"));

        // A regional pack does not stand in for the language on its own: es is not es-CO.
        var regional = new TextCatalog(new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["en"] = new Dictionary<string, string> { ["B"] = "only english" },
            ["es-CO"] = new Dictionary<string, string> { ["C"] = "colombiano" },
        });
        Assert.Equal("en", regional.Resolve("es"));
        Assert.Equal("only english", regional.Get("es", "B"));
    }

    [Fact]
    public void Placeholders_are_filled_once()
    {
        var catalog = new TextCatalog(new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["en"] = new Dictionary<string, string> { ["Hi"] = "Hello {name}" },
        });
        Assert.Equal("Hello Ada", catalog.Get("en", "Hi", ("name", "Ada")));
        Assert.Equal("Hello {name}", catalog.Get("en", "Hi", ("name", "{name}")));
        Assert.Equal("Hello {name}", catalog.Get("zz", "Hi"));
    }

    [Fact]
    public void An_overlay_replaces_keys_and_a_broken_overlay_is_skipped()
    {
        var root = Path.Combine(Path.GetTempPath(), "inkwell-text-" + Guid.NewGuid().ToString("N"));
        var shipped = Path.Combine(root, "shipped");
        var overlay = Path.Combine(root, "overlay");
        Directory.CreateDirectory(shipped);
        Directory.CreateDirectory(overlay);
        try
        {
            File.WriteAllText(Path.Combine(shipped, "en.json"), """{ "A": "one", "B": "two" }""");
            File.WriteAllText(Path.Combine(overlay, "en.json"), """{ "B": "replaced", "_note": "ignored" }""");
            File.WriteAllText(Path.Combine(overlay, "es-CO.json"), """{ "A": "uno" }""");
            File.WriteAllText(Path.Combine(overlay, "fr.json"), "{ not json");
            var errors = new List<string>();
            var catalog = TextCatalogLoader.Load(shipped, overlay, errors);
            Assert.Equal("one", catalog.Get("en", "A"));
            Assert.Equal("replaced", catalog.Get("en", "B"));
            Assert.Equal("uno", catalog.Get("es-CO", "A"));
            Assert.Equal("replaced", catalog.Get("es-CO", "B"));
            Assert.Contains(errors, e => e.StartsWith("fr.json", StringComparison.Ordinal));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void A_broken_pack_that_ships_with_the_app_is_not_ignored()
    {
        var dir = Path.Combine(Path.GetTempPath(), "inkwell-text-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "en.json"), "{");
            Assert.ThrowsAny<JsonException>(() => TextCatalogLoader.Load(dir, null));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Shipped_packs_share_keys_and_placeholders_and_keep_todays_english()
    {
        var catalog = Shipped();
        using var en = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "Blog.Web", "Localization", "en.json")));
        using var es = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "Blog.Web", "Localization", "es-CO.json")));
        var enKeys = Keys(en);
        var esKeys = Keys(es);
        Assert.Equal(enKeys.OrderBy(k => k, StringComparer.Ordinal), esKeys.OrderBy(k => k, StringComparer.Ordinal));

        foreach (var key in enKeys)
        {
            var enValue = en.RootElement.GetProperty(key).GetString()!;
            var esValue = es.RootElement.GetProperty(key).GetString()!;
            Assert.False(string.IsNullOrEmpty(enValue), key);
            Assert.False(string.IsNullOrEmpty(esValue), key);
            Assert.Equal(Placeholders(enValue), Placeholders(esValue));
        }

        Assert.Equal(MaintenanceMode.DefaultMessage, catalog.Get("en", "Maintenance.DefaultMessage"));
        Assert.Equal(CommentHolding.HeldMessage, catalog.Get("en", "Public.Comments.Held"));
        Assert.Equal(CommentHolding.PostedMessage, catalog.Get("en", "Public.Comments.Posted"));
        Assert.Equal("Press Subscribe to finish signing up. We'll send a confirmation email.", catalog.Get("en", "Public.Newsletter.FinishSignup"));
        Assert.Equal("Leave a comment", catalog.Get("en", "Public.Comments.Leave"));
        Assert.NotEqual(catalog.Get("en", "Public.Listing.ReadMore"), catalog.Get("es-CO", "Public.Listing.ReadMore"));
        Assert.Equal("Leer más", catalog.Get("es-co", "Public.Listing.ReadMore"));
        Assert.Contains("en", catalog.Languages);
        Assert.Contains("es-CO", catalog.Languages);

        var copy = new MaintenanceMode.HoldingCopy(
            catalog.Get("en", "Maintenance.FallbackSiteName"),
            catalog.Get("en", "Maintenance.TitleSuffix"),
            catalog.Get("en", "Maintenance.Heading"),
            catalog.Get("en", "Maintenance.DefaultMessage"));
        Assert.Equal(
            MaintenanceMode.Page("Tea <b>& Co", null, "en", "ltr"),
            MaintenanceMode.Page("Tea <b>& Co", null, "en", "ltr", copy));
    }

    [Fact]
    public void Ui_culture_does_not_change_how_numbers_are_parsed()
    {
        var previousUi = CultureInfo.CurrentUICulture;
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            UiCulture.Apply("es-CO");
            Assert.Equal("es-CO", CultureInfo.CurrentUICulture.Name);
            Assert.Same(CultureInfo.InvariantCulture, CultureInfo.CurrentCulture);
            UiCulture.Apply("not-a-real-culture-xyz");
            Assert.Equal("en", CultureInfo.CurrentUICulture.Name);
            Assert.Same(CultureInfo.InvariantCulture, CultureInfo.CurrentCulture);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousUi;
            CultureInfo.CurrentCulture = previous;
        }
    }

    private static HashSet<string> Keys(JsonDocument doc) =>
        doc.RootElement.EnumerateObject().Select(p => p.Name).Where(n => n.Length == 0 || n[0] != '_').ToHashSet(StringComparer.Ordinal);

    private static string Placeholders(string value) =>
        string.Join("|", Regex.Matches(value, @"\{[A-Za-z][A-Za-z0-9]*\}").Select(m => m.Value).OrderBy(v => v, StringComparer.Ordinal));
}
