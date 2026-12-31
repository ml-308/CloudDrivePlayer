using Microsoft.Win32;
using System.Windows;
using System.Windows.Media;

namespace CloudDrivePlayer.App;

internal static class ThemePalette
{
    internal static string NormalizeMode(string? mode, bool legacyDark) =>
        mode is "light" or "dark" or "system" ? mode : legacyDark ? "dark" : "light";

    // All text roles are checked against the surfaces they can sit on. The accent
    // here is also the fallback for tracks without usable cached artwork.
    private static readonly (string Role, uint Light, uint Dark)[] Tokens =
    [
        ("Canvas", 0xF5F7FA, 0x0B0E13),
        ("Surface", 0xFFFFFF, 0x121820),
        ("Alternate", 0xEDF1F6, 0x10151B),
        ("Input", 0xFFFFFF, 0x19212A),
        ("Raised", 0xE6EDF4, 0x23303A),
        ("Tint", 0xE1F1E9, 0x172821),
        ("Selected", 0xCFE9DC, 0x253C32),
        ("Text", 0x18232E, 0xF0F4F8),
        ("Muted", 0x465463, 0xB0BAC5),
        ("Accent", 0x126148, 0xA9E7CB),
        ("OnAccent", 0xFFFFFF, 0x112019),
        ("Divider", 0xD3DBE3, 0x313D48),
        ("Outline", 0x6B7784, 0x7A8896),
        ("Focus", 0x004C96, 0x9CCAFF),
    ];

    private static readonly string[] Surfaces = ["Canvas", "Surface", "Alternate", "Input", "Raised", "Tint", "Selected"];

    internal static void Apply(ResourceDictionary resources, string mode, Color? artwork = null, string accentName = "forest")
    {
        if (SystemParameters.HighContrast)
        {
            ApplySystemContrast(resources, SystemColors.WindowBrush, SystemColors.WindowTextBrush,
                SystemColors.HighlightBrush, SystemColors.HighlightTextBrush);
            return;
        }

        var dark = mode == "dark" || (mode == "system" && WindowsPrefersDark());
        var palette = accentName switch
        {
            "clay" => dark ? (0xF0A18Du, 0x2E1A18u, 0x4A2823u) : (0x8F3428u, 0xF5E5E1u, 0xEACBC3u),
            "teal" => dark ? (0x78D6CEu, 0x142725u, 0x20403D) : (0x00605Au, 0xE0F1EFu, 0xC8E5E1u),
            "amber" => dark ? (0xF3C76Bu, 0x2A2418u, 0x443720u) : (0x725100u, 0xF4EEDC, 0xE9DCB6u),
            _ => dark ? (0xA9E7CBu, 0x172821u, 0x253C32u) : (0x126148u, 0xE1F1E9u, 0xCFE9DCu)
        };
        var brushes = Tokens.ToDictionary(token => token.Role, token => MakeBrush(dark ? token.Dark : token.Light));
        brushes["Accent"] = MakeBrush(palette.Item1);
        brushes["Tint"] = MakeBrush(palette.Item2);
        brushes["Selected"] = MakeBrush(palette.Item3);
        brushes["OnAccent"] = MakeBrush(dark ? 0x142019u : 0xFFFFFFu);
        if (accentName == "forest" && artwork is Color sampled)
        {
            var fallback = brushes["Accent"].Color;
            for (var step = 0; step < 10; step++)
            {
                var candidate = Mix(sampled, fallback, step / 10.0);
                if (Surfaces.All(surface => Contrast(candidate, brushes[surface].Color) >= 4.5) &&
                    Contrast(candidate, brushes["OnAccent"].Color) >= 4.5)
                {
                    var brush = new SolidColorBrush(candidate);
                    brush.Freeze();
                    brushes["Accent"] = brush;
                    break;
                }
            }
        }
        ValidateContrast(brushes);
        foreach (var (role, brush) in brushes)
            resources["Theme" + role] = brush;
        resources["ThemeSelectedText"] = brushes["Text"];
        resources["ThemeSelectedMuted"] = brushes["Muted"];
        resources["ThemeSelectedAccent"] = brushes["Accent"];
        resources["ThemeSelectedFocus"] = brushes["Focus"];
    }

    private static void ApplySystemContrast(ResourceDictionary resources, Brush background, Brush text, Brush selected, Brush selectedText)
    {
        foreach (var (role, _, _) in Tokens)
            resources["Theme" + role] = role switch
            {
                "Text" or "Muted" or "Accent" or "Divider" or "Outline" or "Focus" => text,
                "OnAccent" => background,
                "Selected" => selected,
                _ => background
            };
        resources["ThemeSelectedText"] = selectedText;
        resources["ThemeSelectedMuted"] = selectedText;
        resources["ThemeSelectedAccent"] = selectedText;
        resources["ThemeSelectedFocus"] = selectedText;
    }

    private static bool WindowsPrefersDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int value) return value == 0;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        {
            // Windows can restrict registry reads. Use the current window color instead.
        }
        return Luminance(SystemColors.WindowColor) < 0.18;
    }

    private static SolidColorBrush MakeBrush(uint value)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value));
        brush.Freeze();
        return brush;
    }

    private static void ValidateContrast(IReadOnlyDictionary<string, SolidColorBrush> brushes)
    {
        foreach (var surface in Surfaces)
        {
            Check("Text", surface, 4.5);
            Check("Muted", surface, 4.5);
            Check("Accent", surface, 4.5);
            Check("Focus", surface, 3);
            Check("Outline", surface, 3);
        }
        Check("OnAccent", "Accent", 4.5);

        void Check(string foreground, string background, double minimum)
        {
            var ratio = Contrast(brushes[foreground].Color, brushes[background].Color);
            if (ratio < minimum)
                throw new InvalidOperationException($"Theme contrast for {foreground} on {background} is {ratio:F2}:1 (minimum {minimum}:1).");
        }
    }

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t),
        (byte)Math.Round(a.B + (b.B - a.B) * t));

    private static double Contrast(Color a, Color b)
    {
        var first = Luminance(a);
        var second = Luminance(b);
        return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
    }

    private static double Luminance(Color color) => 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
    private static double Linear(byte channel)
    {
        var value = channel / 255.0;
        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }
}
