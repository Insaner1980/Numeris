using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Numeris.Themes;

namespace Numeris.Controls;

public sealed partial class DeltaBadge : UserControl
{
    public DeltaBadge()
    {
        InitializeComponent();
    }

    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(double), typeof(DeltaBadge),
            new PropertyMetadata(0d, OnBadgePropertyChanged));

    public static readonly DependencyProperty InvertProperty =
        DependencyProperty.Register(nameof(Invert), typeof(bool), typeof(DeltaBadge),
            new PropertyMetadata(false, OnBadgePropertyChanged));

    public static readonly DependencyProperty SuffixProperty =
        DependencyProperty.Register(nameof(Suffix), typeof(string), typeof(DeltaBadge),
            new PropertyMetadata("", OnBadgePropertyChanged));

    public static readonly DependencyProperty ShowSignProperty =
        DependencyProperty.Register(nameof(ShowSign), typeof(bool), typeof(DeltaBadge),
            new PropertyMetadata(true, OnBadgePropertyChanged));

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public bool Invert
    {
        get => (bool)GetValue(InvertProperty);
        set => SetValue(InvertProperty, value);
    }

    public string Suffix
    {
        get => (string)GetValue(SuffixProperty);
        set => SetValue(SuffixProperty, value);
    }

    public bool ShowSign
    {
        get => (bool)GetValue(ShowSignProperty);
        set => SetValue(ShowSignProperty, value);
    }

    public string DisplayText
    {
        get
        {
            var arrow = Value switch
            {
                > 0 => "\u25B2 ",
                < 0 => "\u25BC ",
                _ => "",
            };
            var sign = ShowSign && Value > 0 ? "+" : "";
            return $"{arrow}{sign}{Value.ToString("0.#", CultureInfo.InvariantCulture)}{Suffix}";
        }
    }

    public Brush DeltaBrush => ThemeResources.Brush(Tone switch
    {
        > 0 => "PositiveDeltaBrush",
        < 0 => "NegativeDeltaBrush",
        _ => "NeutralDeltaBrush",
    });

    public Brush DeltaBackground => ThemeResources.Brush(Tone switch
    {
        > 0 => "SuccessSubtleBrush",
        < 0 => "DangerSubtleBrush",
        _ => "NeutralSubtleBrush",
    });

    // +1 = hyvä suunta, -1 = huono suunta, 0 = neutraali. Invert kääntää esim. sijoituksen, jossa pienempi on parempi.
    private int Tone => Value switch
    {
        > 0 => Invert ? -1 : 1,
        < 0 => Invert ? 1 : -1,
        _ => 0,
    };

    private static void OnBadgePropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is DeltaBadge badge)
        {
            badge.Bindings.Update();
        }
    }
}
