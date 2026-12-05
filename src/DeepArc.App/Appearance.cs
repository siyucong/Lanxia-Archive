using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace DeepArc.App;

internal static class Appearance
{
    private const string SettingsKey = @"Software\DeepArc";
    private const string ThemeValue = "Theme";
    private const int CaptionColor = 35;
    private const int TextColor = 36;
    private const uint DefaultColor = 0xFFFFFFFF;

    public static bool IsDark { get; private set; }

    public static void Load()
    {
        try
        {
            using var settings = Registry.CurrentUser.OpenSubKey(SettingsKey);
            if (settings?.GetValue(ThemeValue) is "Dark") Apply(dark: true);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            // Start with the default palette if preferences cannot be read.
        }
    }

    public static void Toggle()
    {
        Apply(!IsDark);
        try
        {
            using var settings = Registry.CurrentUser.CreateSubKey(SettingsKey);
            settings.SetValue(ThemeValue, IsDark ? "Dark" : "Light");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            // Keep the selected palette for this session.
        }
    }

    private static void Apply(bool dark)
    {
        var app = Application.Current;
        var dictionaries = app.Resources.MergedDictionaries;
        var previous = dictionaries.Single(d => d.Source?.OriginalString.EndsWith("Palette.xaml", StringComparison.Ordinal) == true);
        var name = dark ? "DarkPalette.xaml" : "LightPalette.xaml";
        dictionaries[dictionaries.IndexOf(previous)] = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/DeepArc;component/{name}"),
        };
        IsDark = dark;
        foreach (Window window in app.Windows) ApplyCaption(window);
    }

    public static void Attach(Window window) => window.SourceInitialized += (_, _) => ApplyCaption(window);

    private static void ApplyCaption(Window window)
    {
        // Explicit caption colors keep the two modes independent of the Windows theme.
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;

        uint caption = IsDark ? ReadColor("SurfaceQuiet") : DefaultColor;
        uint text = IsDark ? ReadColor("Ink") : DefaultColor;
        _ = DwmSetWindowAttribute(handle, CaptionColor, in caption, sizeof(uint));
        _ = DwmSetWindowAttribute(handle, TextColor, in text, sizeof(uint));
    }

    private static uint ReadColor(string key)
    {
        var color = ((SolidColorBrush)Application.Current.FindResource(key)).Color;
        return (uint)(color.R | (color.G << 8) | (color.B << 16));
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, in uint value, int size);
}
