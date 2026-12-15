using System.Windows.Media;
using Microsoft.Win32;

namespace CosmicWin.Core;

/// <summary>
/// The shared look of CosmicWin's overlays: Windows 11's own flyout colours, light or dark
/// like the rest of Windows, with a tint of the outline's colour.
/// </summary>
public readonly record struct OverlayTheme(Color Accent, bool Dark)
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string DwmKey = @"Software\Microsoft\Windows\DWM";

    /// <summary>Windows' own default accent colour, for when the chosen one cannot be read.</summary>
    public static readonly Color DefaultAccent = Color.FromRgb(0x00, 0x78, 0xD4);

    public Color Surface => Mix(Dark ? Color.FromRgb(0x2C, 0x2C, 0x2C) : Color.FromRgb(0xF9, 0xF9, 0xF9), Accent, 0.14);
    public Color Outline => Mix(Dark ? Color.FromRgb(0x45, 0x45, 0x45) : Color.FromRgb(0xD6, 0xD6, 0xD6), Accent, 0.30);
    /// <summary>Pastel accents read well on dark but vanish on light: deepen them there.</summary>
    public Color Icon => Dark ? Mix(Accent, Colors.White, 0.25) : Mix(Accent, Colors.Black, 0.50);
    public Color Text => Dark ? Colors.White : Color.FromRgb(0x1B, 0x1B, 0x1B);
    /// <summary>For an icon drawn on the accent colour itself.</summary>
    public Color IconOnAccent =>
        0.299 * Accent.R + 0.587 * Accent.G + 0.114 * Accent.B > 140 ? Colors.Black : Colors.White;

    public static Color ParseAccent(string hex)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch { return DefaultAccent; }
    }

    /// <summary>The accent colour chosen under Windows' Settings > Personalization > Colors.</summary>
    public static Color WindowsAccent()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(DwmKey, writable: false);
            if (key?.GetValue("AccentColor") is int abgr) return FromAbgr(abgr);
            Logger.Instance.WarnOnce("accent-colour", "Windows has no accent colour set, using its default blue");
        }
        catch (Exception ex)
        {
            Logger.Instance.WarnOnce("accent-colour", $"Could not read the Windows accent colour, using its default blue: {ex.Message}");
        }
        return DefaultAccent;
    }

    /// <summary>The registry keeps the accent as 0xAABBGGRR. The alpha is dropped.</summary>
    public static Color FromAbgr(int abgr) => Color.FromRgb((byte)abgr, (byte)(abgr >> 8), (byte)(abgr >> 16));

    /// <summary>The app theme chosen under Windows' Settings > Personalization > Colors.</summary>
    public static bool AppsUseDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey, writable: false);
            return key?.GetValue("AppsUseLightTheme") is 0;
        }
        catch (Exception ex)
        {
            Logger.Instance.WarnOnce("app-theme", $"Could not read the Windows app theme, using light: {ex.Message}");
            return false;
        }
    }

    public static Color Mix(Color a, Color b, double amount) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * amount),
        (byte)(a.G + (b.G - a.G) * amount),
        (byte)(a.B + (b.B - a.B) * amount));

    public static Brush Solid(Color c, double opacity = 1)
    {
        var brush = new SolidColorBrush(c) { Opacity = opacity };
        brush.Freeze();
        return brush;
    }
}
