using Avalonia.Styling;

namespace Omnishelf.App.Theme;

/// <summary>
/// High-contrast versions of the light and dark themes (accessibility display mode, or a Windows contrast
/// theme). They inherit everything from Light or Dark and override only the colour tokens in Tokens.axaml.
/// </summary>
public static class ContrastThemes
{
    public static readonly ThemeVariant Light = new("HighContrastLight", ThemeVariant.Light);

    public static readonly ThemeVariant Dark = new("HighContrastDark", ThemeVariant.Dark);

    /// <summary>The high-contrast twin of a theme, or the theme itself when contrast is normal.</summary>
    public static ThemeVariant For(ThemeVariant baseVariant, bool high) =>
        !high ? baseVariant : baseVariant == ThemeVariant.Light ? Light : Dark;

    /// <summary>Whether a theme, high contrast or not, is a dark one.</summary>
    public static bool IsDark(ThemeVariant? v) => v == ThemeVariant.Dark || v == Dark;
}
