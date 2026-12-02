using Blog.Core.Services;
using Blog.Web.Services;

namespace Blog.Web.Middleware;

/// <summary>
/// Chooses the UI culture after the tenant is known. Reader pages and the sign-in steps follow the site language.
/// The Desk, profile, two-factor setup, the API and the setup wizard stay in English until those surfaces are
/// translated. Only <see cref="System.Globalization.CultureInfo.CurrentUICulture"/> changes — see <see cref="UiCulture"/>.
/// </summary>
public sealed class UiCultureMiddleware
{
    private static readonly string[] EnglishPrefixes = { "/admin", "/account", "/api", "/mcp", "/setup" };

    /// <summary>
    /// Exact paths that use the site language even though they sit under <c>/account</c>. Children such as
    /// <c>/account/profile</c> and <c>/account/two-factor/setup</c> stay English.
    /// </summary>
    private static readonly string[] SiteLanguagePaths =
    {
        "/account",
        "/account/login",
        "/account/register",
        "/account/forgot-password",
        "/account/reset-password",
        "/account/two-factor"
    };

    private readonly RequestDelegate _next;

    public UiCultureMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext ctx, SiteText text)
    {
        var path = ctx.Request.Path.Value ?? "/";
        var language = TextCatalog.DefaultLanguage;
        if (UsesSiteLanguage(path))
        {
            try { language = text.UiLanguage; }
            catch { language = TextCatalog.DefaultLanguage; }
        }
        UiCulture.Apply(language);
        await _next(ctx);
    }

    private static bool UsesSiteLanguage(string path)
    {
        if (path.Length > 1) path = path.TrimEnd('/');
        foreach (var auth in SiteLanguagePaths)
        {
            if (path.Equals(auth, StringComparison.OrdinalIgnoreCase)) return true;
        }
        foreach (var prefix in EnglishPrefixes)
        {
            if (path.Equals(prefix, StringComparison.OrdinalIgnoreCase)) return false;
            if (path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }
}
