using System.Security.Claims;
using Blog.Core.Interfaces;
using Blog.Core.Services;

namespace Blog.Web.Services;

/// <summary>
/// The site's interface strings for this request. The language is <see cref="Blog.Core.Domain.UserSettings.SiteLanguage"/>
/// (the same code that sets <c>html lang</c>); a language with no pack falls back inside <see cref="TextCatalog"/>.
/// Fails open: unreadable settings mean English. Views call <c>@Text["Public.Search.Submit"]</c>.
/// </summary>
public sealed class SiteText
{
    private readonly TextCatalog _catalog;
    private readonly ISettingRepository _settings;
    private readonly IUserRepository _users;
    private readonly ITenantContext _tenant;
    private readonly IHttpContextAccessor _http;
    private string? _language;

    public SiteText(TextCatalog catalog, ISettingRepository settings, IUserRepository users, ITenantContext tenant, IHttpContextAccessor http)
    {
        _catalog = catalog;
        _settings = settings;
        _users = users;
        _tenant = tenant;
        _http = http;
    }

    /// <summary>The site's content language, or English when the settings cannot be read.</summary>
    public string Language => _language ??= Load();

    /// <summary>The pack in use: the site language when one is loaded, otherwise English.</summary>
    public string UiLanguage => _catalog.Resolve(Language);

    public string this[string key] => Get(key);

    public string Get(string key, params (string Name, string? Value)[] tokens) => _catalog.Get(Language, key, tokens);

    private string Load()
    {
        try
        {
            Guid owner;
            if (_tenant.IsCloudMode && _tenant.IsResolved) owner = _tenant.UserId;
            else if (_tenant.IsCloudMode && Guid.TryParse(_http.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier), out var me)) owner = me;
            else owner = _users.GetFirstAdminAsync().GetAwaiter().GetResult()?.Id ?? Guid.Empty;
            var language = _settings.GetSettingsAsync(owner).GetAwaiter().GetResult().SiteLanguage;
            return string.IsNullOrWhiteSpace(language) ? TextCatalog.DefaultLanguage : language.Trim();
        }
        catch { return TextCatalog.DefaultLanguage; }
    }
}
