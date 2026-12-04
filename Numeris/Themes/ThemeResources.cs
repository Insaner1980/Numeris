using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Numeris.Themes;

/// <summary>Tokens.xaml-resurssien haku koodista. Puuttuva resurssi on ohjelmointivirhe, joten se heittää.</summary>
public static class ThemeResources
{
    public static Style Style(string key) => Application.Current.Resources[key] as Style
        ?? throw new InvalidOperationException($"Missing style resource '{key}'.");
    public static Brush Brush(string key)
    {
        if (Application.Current?.Resources.TryGetValue(key, out var value) == true && value is Brush brush)
        {
            return brush;
        }

        throw new InvalidOperationException($"Missing brush resource '{key}'.");
    }

    /// <summary>x:Bind-funktio: valittu taulukkorivi erottuu kontrollipinnalla, muut ovat läpinäkyviä.</summary>
    public static Brush RowBackground(bool selected) => Brush(selected ? "ControlSurfaceBrush" : "TransparentLayerBrush");

    public static Brush IndexingStatusBrush(string status)
        => Brush(status switch
        {
            "Not indexed" => "DangerBrush",
            "Indexed" => "NumerisTextPrimaryBrush",
            _ => "NumerisTextTertiaryBrush",
        });

    public static Color Color(string key)
    {
        if (Application.Current?.Resources.TryGetValue(key, out var value) == true && value is Color color)
        {
            return color;
        }

        throw new InvalidOperationException($"Missing color resource '{key}'.");
    }

    public static double Double(string key, double fallback)
    {
        return Application.Current?.Resources.TryGetValue(key, out var value) == true && value is double number
            ? number
            : fallback;
    }
}
