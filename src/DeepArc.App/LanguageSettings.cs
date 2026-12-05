using System.Globalization;
using System.Security;
using DeepArc.Core.Localization;
using Microsoft.Win32;

namespace DeepArc.App;

internal static class LanguageSettings
{
    private const string SettingsPath = @"Software\DeepArc";
    private const string ValueName = "Language";

    public static string Current { get; private set; } = TextCatalog.MatchLanguage(CultureInfo.CurrentUICulture);

    public static void Load()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(SettingsPath);
            if (key?.GetValue(ValueName) is string language && IsSupported(language))
                Current = language;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            // Match the current Windows language if preferences cannot be read.
        }
        TextCatalog.UseLanguage(Current);
    }

    public static bool Save(string language)
    {
        if (!IsSupported(language)) return false;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(SettingsPath);
            key.SetValue(ValueName, language);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }

    private static bool IsSupported(string language) => language is "zh-CN" or "en-US" or "ja-JP";
}
