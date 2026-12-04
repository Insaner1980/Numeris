using System;
using System.IO;
using Microsoft.UI.Xaml;
using SkiaSharp;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Numeris.Themes;

public static class ChartPalette
{
    private static readonly AccessibilitySettings Accessibility = new();
    private static readonly UISettings UiSettings = new();

    public static SKColor Accent => FromResource("NumerisTextPrimaryColor");
    public static SKColor CardSurface => FromResource("CardSurfaceColor");
    public static SKTypeface Typeface { get; } = SKTypeface.FromFile(
        Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", "inter.ttf")) ?? SKTypeface.Default;
    public static SKColor Secondary => FromResource("ChartSecondaryColor");
    public static SKColor Tertiary => FromResource("ChartTertiaryColor");
    public static SKColor Success => FromResource("SuccessColor");
    public static SKColor Warning => FromResource("WarningColor");
    public static SKColor Danger => FromResource("DangerColor");
    public static SKColor Info => FromResource("InfoColor");
    public static SKColor Muted => FromResource("ChartMutedColor");
    public static SKColor GridLine => FromResource("ChartGridLineColor");
    public static SKColor AxisText => FromResource("NumerisTextTertiaryColor");
    public static SKColor LegendText => FromResource("NumerisTextSecondaryColor");
    public static SKColor TooltipText => FromResource("NumerisTextPrimaryColor");
    public static SKColor TooltipBackground => FromResource("ControlSurfaceColor");
    public static SKColor BarNeutral => FromResource("ChartBarNeutralColor");
    public static SKColor BarMuted => FromResource("ChartBarMutedColor");
    public static SKColor BarHighlight => FromResource("ChartBarHighlightColor");
    public static SKColor PositiveDelta => FromResource("PositiveDeltaColor");
    public static SKColor NegativeDelta => FromResource("NegativeDeltaColor");
    public static SKColor NeutralDelta => FromResource("NeutralDeltaColor");

    /// <summary>Monisarjaisten kaavioiden järjestys: natural white, muted teal, warm gray.</summary>
    public static SKColor Series(int index) => index switch
    {
        0 => Accent,
        1 => Secondary,
        _ => Tertiary,
    };

    private static SKColor FromResource(string key)
    {
        if (Accessibility.HighContrast)
        {
            var role = key switch
            {
                "CardSurfaceColor" or "ControlSurfaceColor" => UIElementType.Window,
                "ChartBarMutedColor" or "ChartMutedColor" or "ChartGridLineColor" => UIElementType.GrayText,
                "ChartBarHighlightColor" or "DangerColor" or "WarningColor" or "NegativeDeltaColor"
                    or "ChartSecondaryColor" => UIElementType.Highlight,
                "ChartTertiaryColor" => UIElementType.Hotlight,
                _ => UIElementType.WindowText,
            };
            var system = UiSettings.UIElementColor(role);
            return new SKColor(system.R, system.G, system.B, system.A);
        }

        if (Application.Current?.Resources.TryGetValue(key, out var value) == true && value is Color color)
        {
            return new SKColor(color.R, color.G, color.B, color.A);
        }

        throw new InvalidOperationException($"Missing color resource '{key}'.");
    }
}
