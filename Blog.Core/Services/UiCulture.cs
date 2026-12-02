using System.Globalization;

namespace Blog.Core.Services;

/// <summary>
/// Sets the UI culture for resource lookup and leaves the formatting culture alone. Model binding and the
/// parsers that expect a dot as the decimal separator follow <see cref="CultureInfo.CurrentCulture"/>;
/// switching that to es-CO would read <c>1,5</c> as one and a half. Dates keep going through
/// <see cref="DateDisplay"/>.
/// </summary>
public static class UiCulture
{
    public static void Apply(string? language)
    {
        CultureInfo culture;
        try
        {
            // predefinedOnly: ICU would otherwise invent a culture for any tag, and that invention must not
            // become the request's UI culture.
            culture = CultureInfo.GetCultureInfo(string.IsNullOrWhiteSpace(language) ? TextCatalog.DefaultLanguage : language, predefinedOnly: true);
        }
        catch (CultureNotFoundException)
        {
            culture = CultureInfo.GetCultureInfo(TextCatalog.DefaultLanguage, predefinedOnly: true);
        }
        CultureInfo.CurrentUICulture = culture;
    }
}
