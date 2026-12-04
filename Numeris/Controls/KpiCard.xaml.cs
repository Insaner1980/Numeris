using System.Collections.Generic;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Numeris.Helpers;
using Numeris.Themes;

namespace Numeris.Controls;

public sealed partial class KpiCard : UserControl
{
    public KpiCard()
    {
        InitializeComponent();
    }

    public static readonly DependencyProperty InlineProperty =
        DependencyProperty.Register(nameof(Inline), typeof(bool), typeof(KpiCard),
            new PropertyMetadata(false, OnCardChanged));

    public bool Inline
    {
        get => (bool)GetValue(InlineProperty);
        set => SetValue(InlineProperty, value);
    }

    public static readonly DependencyProperty LabelProperty =
        DependencyProperty.Register(nameof(Label), typeof(string), typeof(KpiCard),
            new PropertyMetadata("", OnCardChanged));

    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(string), typeof(KpiCard),
            new PropertyMetadata("", OnCardChanged));

    public static readonly DependencyProperty DetailProperty =
        DependencyProperty.Register(nameof(Detail), typeof(string), typeof(KpiCard),
            new PropertyMetadata("", OnCardChanged));

    public static readonly DependencyProperty ChangePctProperty =
        DependencyProperty.Register(nameof(ChangePct), typeof(double?), typeof(KpiCard),
            new PropertyMetadata(null, OnCardChanged));

    public static readonly DependencyProperty InvertChangeProperty =
        DependencyProperty.Register(nameof(InvertChange), typeof(bool), typeof(KpiCard),
            new PropertyMetadata(false, OnCardChanged));

    public static readonly DependencyProperty TrendProperty =
        DependencyProperty.Register(nameof(Trend), typeof(IReadOnlyList<double>), typeof(KpiCard),
            new PropertyMetadata(null, OnCardChanged));

    /// <summary>Pinnan tyyli: oletuksena kortti, Overview'n hero-sarakkeessa reunaton ja sivupaneelissa laatta.</summary>
    public static readonly DependencyProperty SurfaceStyleProperty =
        DependencyProperty.Register(nameof(SurfaceStyle), typeof(Style), typeof(KpiCard),
            new PropertyMetadata(null, OnSurfaceStyleChanged));

    public Style? SurfaceStyle
    {
        get => (Style?)GetValue(SurfaceStyleProperty);
        set => SetValue(SurfaceStyleProperty, value);
    }

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public string Value
    {
        get => (string)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public string Detail
    {
        get => (string)GetValue(DetailProperty);
        set => SetValue(DetailProperty, value);
    }

    public double? ChangePct
    {
        get => (double?)GetValue(ChangePctProperty);
        set => SetValue(ChangePctProperty, value);
    }

    /// <summary>True, kun pienempi arvo on parempi (esim. keskimääräinen sijoitus).</summary>
    public bool InvertChange
    {
        get => (bool)GetValue(InvertChangeProperty);
        set => SetValue(InvertChangeProperty, value);
    }

    public IReadOnlyList<double>? Trend
    {
        get => (IReadOnlyList<double>?)GetValue(TrendProperty);
        set => SetValue(TrendProperty, value);
    }

    public double ChangeValue => ChangePct ?? 0;

    public string ChangeTooltip
    {
        get
        {
            if (ChangePct is not double pct) return "";
            var sign = pct > 0 ? "+" : "";
            return $"{sign}{pct.ToString("0.#", CultureInfo.InvariantCulture)}% vs previous period";
        }
    }

    public Visibility ShowChange => ChangePct.HasValue ? Visibility.Visible : Visibility.Collapsed;

    public Visibility DetailVisibility => string.IsNullOrWhiteSpace(Detail) ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Puuttuva arvo näytetään hiljaisena viivana, ei KPI-koon "No data" -tekstinä.</summary>
    public Brush ValueBrush => ThemeResources.Brush(IsMissing ? "NumerisTextDisabledBrush" : "NumerisTextPrimaryBrush");

    private bool IsMissing => string.IsNullOrWhiteSpace(Value) || Value == DisplayFormat.Missing;

    private static void OnSurfaceStyleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is KpiCard card && e.NewValue is Style style)
        {
            card.MetricContent.Style = style;
        }
    }

    private static void OnCardChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is KpiCard card)
        {
            card.Bindings.Update();
        }
    }
}
