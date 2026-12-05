using System.Globalization;
using System.Resources;

namespace DeepArc.Core.Localization;

public static class TextCatalog
{
    private static readonly ResourceManager Catalog = new("DeepArc.Core.Localization.Messages", typeof(TextCatalog).Assembly);

    public static string T(string key) => Catalog.GetString(key, CultureInfo.CurrentUICulture)
        ?? throw new InvalidOperationException($"Missing resource: {key}");

    public static string T(string key, params object?[] arguments) => string.Format(CultureInfo.CurrentCulture, T(key), arguments);

    public static string MatchLanguage(CultureInfo culture) => culture.TwoLetterISOLanguageName switch
    {
        "zh" => "zh-CN",
        "ja" => "ja-JP",
        _ => "en-US",
    };

    public static void UseLanguage(string tag)
    {
        var culture = CultureInfo.GetCultureInfo(tag);
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }
}
