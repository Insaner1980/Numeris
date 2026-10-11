using System;
using Microsoft.UI.Xaml;
using SkiaSharp;
using Windows.UI;

namespace Numeris.Themes;

public static class ChartPalette
{
    public static SKColor Accent => FromResource("NumerisAccentColor");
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

    /// <summary>Monisarjaisten kaavioiden järjestys: lava, petrooli, platina.</summary>
    public static SKColor Series(int index) => index switch
    {
        0 => Accent,
        1 => Secondary,
        _ => Tertiary,
    };

    private static SKColor FromResource(string key)
    {
        if (Application.Current?.Resources.TryGetValue(key, out var value) == true && value is Color color)
        {
            return new SKColor(color.R, color.G, color.B, color.A);
        }

        throw new InvalidOperationException($"Missing color resource '{key}'.");
    }
}
