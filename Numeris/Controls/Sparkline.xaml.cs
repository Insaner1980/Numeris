using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Numeris.Controls;

/// <summary>Kevyt trendiviiva KPI-kortteihin ilman akseleita tai LiveCharts-kuormaa.</summary>
public sealed partial class Sparkline : UserControl
{
    public Sparkline()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Render();
    }

    public static readonly DependencyProperty ValuesProperty =
        DependencyProperty.Register(nameof(Values), typeof(IReadOnlyList<double>), typeof(Sparkline),
            new PropertyMetadata(null, OnValuesChanged));

    public IReadOnlyList<double>? Values
    {
        get => (IReadOnlyList<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public bool HasTrend => Values is { Count: >= 2 };

    private static void OnValuesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is Sparkline sparkline)
        {
            sparkline.Render();
        }
    }

    private void Render()
    {
        var points = new PointCollection();
        var values = Values;
        var width = ActualWidth;
        var height = ActualHeight;
        if (values is { Count: >= 2 } && width > 0 && height > 0)
        {
            var min = values.Min();
            var max = values.Max();
            var range = max - min;
            const double inset = 2;
            var usableHeight = Math.Max(1, height - inset * 2);
            for (var index = 0; index < values.Count; index++)
            {
                var x = width * index / (values.Count - 1);
                var normalized = range > 0 ? (values[index] - min) / range : 0.5;
                points.Add(new Point(x, inset + usableHeight * (1 - normalized)));
            }
        }

        Line.Points = points;
        Visibility = HasTrend ? Visibility.Visible : Visibility.Collapsed;
    }
}
