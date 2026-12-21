using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;

namespace RedFox.UI;

/// <summary>
/// Applies an accent colour and font to the RedFox UI theme. Include <c>avares://RedFox.UI/Themes/RedFoxUI.axaml</c> in the application styles first.
/// </summary>
public static class RedFoxUITheme
{
    private static readonly Color LightAccentForeground	= Color.Parse("#FFFBEB");
    private static readonly Color DarkAccentForeground	= Color.Parse("#171717");

    /// <summary>
    /// Gets the high contrast theme variant, which falls back to the dark theme for resources it does not override.
    /// </summary>
    public static ThemeVariant HighContrastVariant { get; } = new("HighContrast", ThemeVariant.Dark);

    /// <summary>
    /// Gets the default accent colour.
    /// </summary>
    public static Color DefaultAccent { get; } = Color.Parse("#9F0712");

    /// <summary>
    /// Writes accent-derived brushes and the optional font into the application resources, overriding the theme defaults.
    /// </summary>
    /// <param name="application">The application to update.</param>
    /// <param name="accent">The accent colour.</param>
    /// <param name="tintStrength">How strongly the accent tints toolbars and panel headers, from 0 to 1.</param>
    /// <param name="fontFamily">An optional font family name that replaces the default Geist font.</param>
    public static void Apply(Application application, Color accent, double tintStrength, string? fontFamily)
    {
        IResourceDictionary resources	= application.Resources;
        Color hover						= Shift(accent, 24);
        Color pressed					= Shift(accent, -24);

        resources["AccentBrush"]						= new SolidColorBrush(accent);
        resources["AccentHoverBrush"]					= new SolidColorBrush(hover);
        resources["AccentPressedBrush"]					= new SolidColorBrush(pressed);
        resources["AccentForegroundBrush"]				= new SolidColorBrush(ContrastRatio(accent, LightAccentForeground) >= 4.5 ? LightAccentForeground : DarkAccentForeground);
        resources["AssetSelectionBrush"]				= new SolidColorBrush(accent, 0.16);
        resources["SliderTrackValueFill"]				= resources["AccentBrush"];
        resources["SliderTrackValueFillPointerOver"]	= resources["AccentHoverBrush"];
        resources["SliderTrackValueFillPressed"]		= resources["AccentHoverBrush"];
        resources["SliderThumbBackgroundPressed"]		= resources["AccentHoverBrush"];
        resources["SystemAccentColor"]					= accent;
        resources["SystemAccentColorLight1"]			= hover;
        resources["SystemAccentColorLight2"]			= Shift(accent, 48);
        resources["SystemAccentColorLight3"]			= Shift(accent, 72);
        resources["SystemAccentColorDark1"]				= pressed;
        resources["SystemAccentColorDark2"]				= Shift(accent, -48);
        resources["SystemAccentColorDark3"]				= Shift(accent, -72);

        foreach (ThemeVariant variant in new[] { ThemeVariant.Dark, ThemeVariant.Light, HighContrastVariant })
        {
            if (!application.TryGetResource("ThemeCardBrush", variant, out object? card) || !application.TryGetResource("ThemeHeaderBrush", variant, out object? header))
            {
                continue;
            }

            if (!resources.ThemeDictionaries.TryGetValue(variant, out IThemeVariantProvider? provider) || provider is not ResourceDictionary themeResources)
            {
                themeResources = [];
                resources.ThemeDictionaries[variant] = themeResources;
            }

            ApplyAccent(themeResources, ((ISolidColorBrush)card!).Color, ((ISolidColorBrush)header!).Color, accent, tintStrength);
        }

        if (!string.IsNullOrEmpty(fontFamily))
        {
            resources["AppFont"]						= new FontFamily(fontFamily);
            resources["ContentControlThemeFontFamily"]	= resources["AppFont"];
        }
    }

    /// <summary>
    /// Switches the application to the selected interface theme.
    /// </summary>
    /// <param name="application">The application to update.</param>
    /// <param name="theme">The theme to apply.</param>
    public static void ApplyTheme(Application application, InterfaceTheme theme)
    {
        if (theme == InterfaceTheme.System && application.PlatformSettings?.GetColorValues().ContrastPreference == ColorContrastPreference.High)
        {
            theme = InterfaceTheme.HighContrast;
        }

        application.RequestedThemeVariant = theme switch
        {
            InterfaceTheme.Light		=> ThemeVariant.Light,
            InterfaceTheme.HighContrast	=> HighContrastVariant,
            InterfaceTheme.System		=> ThemeVariant.Default,
            _							=> ThemeVariant.Dark,
        };
    }

    /// <summary>
    /// Mixes an accent into a surface colour, normalising the accent's saturation and brightness so different accents tint by a similar visible amount.
    /// </summary>
    /// <param name="surface">The surface colour to tint.</param>
    /// <param name="accent">The accent colour.</param>
    /// <param name="amount">The tint strength, from 0 (none) to 1.</param>
    /// <returns>The opaque tinted colour.</returns>
    public static Color Tint(Color surface, Color accent, double amount)
    {
        HslColor hsl		= accent.ToHsl();
        Color normalized	= HslColor.ToRgb(hsl.H, Math.Min(hsl.S, 0.7), 0.45);
        double luma			= (normalized.R * 0.299 + normalized.G * 0.587 + normalized.B * 0.114) / byte.MaxValue;
        double weight		= Math.Clamp(amount * 0.35 / luma, 0.0, 1.0);

        return Color.FromRgb((byte)(surface.R + (normalized.R - surface.R) * weight), (byte)(surface.G + (normalized.G - surface.G) * weight), (byte)(surface.B + (normalized.B - surface.B) * weight));
    }

    private static void ApplyAccent(ResourceDictionary resources, Color card, Color header, Color accent, double tintStrength)
    {
        Color readable = ReadableAccent(accent, card);

        resources["AssetSelectionBorderBrush"]				= new SolidColorBrush(readable);
        resources["TextControlBorderBrushFocused"]			= resources["AssetSelectionBorderBrush"];
        resources["ComboBoxBackgroundBorderBrushFocused"]	= resources["AssetSelectionBorderBrush"];
        resources["ThemePanelHeaderBrush"]					= new SolidColorBrush(Tint(header, accent, tintStrength / 4));
        resources["ThemeToolbarBrush"]						= new RadialGradientBrush
        {
            Center			= new RelativePoint(0.04, 0.5, RelativeUnit.Relative),
            GradientOrigin	= new RelativePoint(0.04, 0.5, RelativeUnit.Relative),
            RadiusX			= RelativeScalar.Parse("35%"),
            RadiusY			= RelativeScalar.Parse("400%"),
            GradientStops	= { new GradientStop(Tint(card, accent, tintStrength * 3), 0), new GradientStop(Tint(card, accent, tintStrength), 0.45), new GradientStop(card, 1) }
        };
    }

    private static Color ReadableAccent(Color accent, Color background)
    {
        Color target = Luminance(background) < 0.5 ? Colors.White : Colors.Black;
        Color result = accent;

        for (int step = 1; step <= 10 && ContrastRatio(result, background) < 3; step++)
        {
            double amount = step / 10.0;

            result = Color.FromRgb((byte)(accent.R + (target.R - accent.R) * amount), (byte)(accent.G + (target.G - accent.G) * amount), (byte)(accent.B + (target.B - accent.B) * amount));
        }

        return result;
    }

    private static double ContrastRatio(Color first, Color second)
    {
        double lighter	= Math.Max(Luminance(first), Luminance(second));
        double darker	= Math.Min(Luminance(first), Luminance(second));

        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double Luminance(Color color)
    {
        static double Channel(byte value)
        {
            double c = value / 255.0;

            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

    private static Color Shift(Color color, int amount)
    {
        return Color.FromArgb(color.A, (byte)Math.Clamp(color.R + amount, 0, 255), (byte)Math.Clamp(color.G + amount, 0, 255), (byte)Math.Clamp(color.B + amount, 0, 255));
    }
}
