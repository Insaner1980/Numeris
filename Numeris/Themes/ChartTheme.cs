using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using LiveChartsCore;
using LiveChartsCore.Drawing;
using LiveChartsCore.Kernel.Sketches;
using LiveChartsCore.Measure;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.Painting.Effects;
using LiveChartsCore.SkiaSharpView.WinUI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Numeris.Controls;
using Numeris.Helpers;
using SkiaSharp;
using Windows.Foundation;

namespace Numeris.Themes;

public enum SeriesEmphasis
{
    Primary,
    Secondary,
}

public static class ChartTheme
{
    public const string DefaultEmptyText = "No data for this period";
    private const string EmptyStateTag = "ChartEmptyState";
    private static readonly float[] ComparisonDashPattern = [4f, 4f];

    public static CartesianChart CreateCartesianChart()
    {
        return new CartesianChart
        {
            Background = ThemeResources.Brush("TransparentLayerBrush"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            LegendPosition = LegendPosition.Bottom,
            LegendTextPaint = new SolidColorPaint(ChartPalette.LegendText),
            LegendTextSize = 12,
            TooltipPosition = TooltipPosition.Top,
            TooltipTextPaint = new SolidColorPaint(ChartPalette.TooltipText),
            TooltipBackgroundPaint = new SolidColorPaint(ChartPalette.TooltipBackground),
            TooltipTextSize = 12,
        };
    }

    /// <summary>Luo kaavion hostiin ja palauttaa sen. Palkkikaaviot saavat animaation, viivakaaviot taustaverkon.</summary>
    public static CartesianChart AttachChart(Border host, bool bars)
    {
        var chart = CreateCartesianChart();
        host.Child = bars ? CreateBarChartSurface(chart) : CreateChartSurface(chart);
        chart.SizeChanged += (_, _) => FitXAxisLabels(chart);
        return chart;
    }

    /// <summary>Asettaa sarjat ja akselit ja näyttää tyhjän tilan, kun sarjoissa ei ole yhtään arvoa.</summary>
    public static void ApplyData(
        CartesianChart? chart,
        IEnumerable<ISeries>? series,
        IEnumerable<ICartesianAxis>? xAxes,
        IEnumerable<ICartesianAxis>? yAxes,
        string emptyText = DefaultEmptyText)
    {
        if (chart is null) return;
        var seriesList = series?.ToArray() ?? Array.Empty<ISeries>();
        chart.Series = seriesList;
        chart.XAxes = xAxes?.ToArray() ?? Array.Empty<ICartesianAxis>();
        chart.YAxes = yAxes?.ToArray() ?? Array.Empty<ICartesianAxis>();
        FitXAxisLabels(chart);

        var empty = !HasValues(seriesList);
        chart.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (chart.Parent is Grid surface
            && surface.Children.OfType<StackPanel>().FirstOrDefault(panel => EmptyStateTag.Equals(panel.Tag)) is { } emptyState)
        {
            emptyState.Children.OfType<TextBlock>().First().Text = emptyText;
            emptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public static ColumnSeries<T> CreateMatteColumnSeries<T>(string name, IReadOnlyList<T> values, int? highlightIndex = null)
    {
        var matteFill = new SolidColorPaint(ChartPalette.BarNeutral);
        var series = new ColumnSeries<T>
        {
            Name = name,
            Values = values,
            Fill = matteFill,
        };

        if (highlightIndex.HasValue)
        {
            var highlightFill = new SolidColorPaint(ChartPalette.BarHighlight);
            series.PointMeasured += point =>
            {
                if (point.Visual is null)
                {
                    return;
                }

                point.Visual.Fill = point.Index == highlightIndex.Value ? highlightFill : matteFill;
                point.Visual.Stroke = null;
            };
        }

        return StyleColumnSeries(series);
    }

    public static ColumnSeries<T> CreateMutedColumnSeries<T>(string name, IReadOnlyList<T> values)
    {
        var series = new ColumnSeries<T>
        {
            Name = name,
            Values = values,
            Fill = new SolidColorPaint(ChartPalette.BarMuted),
        };

        return StyleColumnSeries(series);
    }

    /// <summary>
    /// Määräsarja: lyhyillä jaksoilla mattapalkit, pitkillä (yli <c>ChartDenseSeriesThreshold</c> pistettä) viiva,
    /// jotta palkit eivät kutistu hiusviivoiksi. Korostus koskee aina viimeisintä jaksoa.
    /// </summary>
    public static ICartesianSeries CreateVolumeSeries<T>(string name, IReadOnlyList<T> values, SeriesEmphasis emphasis, int? highlightIndex = null)
    {
        if (IsDense(values.Count))
        {
            return emphasis == SeriesEmphasis.Primary
                ? CreateLineSeries(name, values, ChartPalette.Accent, area: true)
                : CreateLineSeries(name, values, ChartPalette.Tertiary, area: false);
        }

        return emphasis == SeriesEmphasis.Primary
            ? CreateMatteColumnSeries(name, values, highlightIndex)
            : CreateMutedColumnSeries(name, values);
    }

    public static bool IsDense(int pointCount) => pointCount > ThemeResources.Double("ChartDenseSeriesThreshold", 60);

    public static LineSeries<T> CreateLineSeries<T>(string name, IReadOnlyList<T> values, SKColor color, bool area, int scalesYAt = 0)
    {
        var sparse = NeedsMarkers(values);
        var series = new LineSeries<T>
        {
            Name = name,
            Values = values,
            Stroke = new SolidColorPaint(color) { StrokeThickness = 2 },
            GeometryStroke = null,
            GeometryFill = sparse ? new SolidColorPaint(color) : null,
            GeometrySize = sparse ? 8 : 0,
            Fill = area ? CreateAreaFill(color) : null,
            LineSmoothness = 0.35,
            ScalesYAt = scalesYAt,
        };
        series.YToolTipLabelFormatter = point => DisplayFormat.AxisNumber(point.Coordinate.PrimaryValue);
        return series;
    }

    /// <summary>Edellisen jakson vertailuviiva: haalea katkoviiva ilman täyttöä ja pisteitä, piirretään nykyisen sarjan taakse.</summary>
    public static LineSeries<T> CreateComparisonLineSeries<T>(string name, IReadOnlyList<T> values)
    {
        var series = new LineSeries<T>
        {
            Name = name,
            Values = values,
            Stroke = new SolidColorPaint(ChartPalette.Tertiary)
            {
                StrokeThickness = 1.5f,
                PathEffect = new DashEffect(ComparisonDashPattern),
            },
            GeometryStroke = null,
            GeometryFill = null,
            GeometrySize = 0,
            Fill = null,
            LineSmoothness = 0.35,
        };
        series.YToolTipLabelFormatter = point => DisplayFormat.AxisNumber(point.Coordinate.PrimaryValue);
        return series;
    }

    public static ColumnSeries<T> StyleColumnSeries<T>(ColumnSeries<T> series)
    {
        series.Stroke = null;
        series.MaxBarWidth = ThemeResources.Double("ChartColumnMaxBarWidth", 36);
        series.Padding = ThemeResources.Double("ChartColumnPadding", 2);

        var cornerRadius = ThemeResources.Double("ChartColumnCornerRadius", 4);
        series.Rx = cornerRadius;
        series.Ry = cornerRadius;
        series.DataPadding = new LvcPoint(
            (float)ThemeResources.Double("ChartColumnDataPaddingX", 0.38),
            (float)ThemeResources.Double("ChartColumnDataPaddingY", 0.12));
        series.YToolTipLabelFormatter = point => DisplayFormat.AxisNumber(point.Coordinate.PrimaryValue);

        return series;
    }

    public static StackedColumnSeries<T> StyleStackedColumnSeries<T>(StackedColumnSeries<T> series)
    {
        series.Stroke = null;
        series.MaxBarWidth = ThemeResources.Double("ChartColumnMaxBarWidth", 36);
        series.Padding = ThemeResources.Double("ChartColumnPadding", 2);

        var cornerRadius = ThemeResources.Double("ChartColumnCornerRadius", 4);
        series.Rx = cornerRadius;
        series.Ry = cornerRadius;
        series.DataPadding = new LvcPoint(
            (float)ThemeResources.Double("ChartColumnDataPaddingX", 0.38),
            (float)ThemeResources.Double("ChartColumnDataPaddingY", 0.12));
        series.YToolTipLabelFormatter = point => DisplayFormat.AxisNumber(point.Coordinate.PrimaryValue);

        return series;
    }

    public static CartesianChart StyleChartForBars(CartesianChart chart)
    {
        chart.AnimationsSpeed = TimeSpan.FromMilliseconds(ThemeResources.Double("ChartBarAnimationMilliseconds", 420));
        chart.EasingFunction = EasingFunctions.CubicOut;
        return chart;
    }

    public static Grid CreateChartSurface(CartesianChart chart)
    {
        return new Grid
        {
            Children =
            {
                CreateMeshBackdrop(),
                chart,
                CreateEmptyState(),
            },
        };
    }

    public static Grid CreateBarChartSurface(CartesianChart chart)
    {
        StyleChartForBars(chart);

        return new Grid
        {
            Children =
            {
                chart,
                CreateEmptyState(),
            },
        };
    }

    public static Axis StyleXAxis(Axis axis)
    {
        return StyleAxis(axis, showSeparators: false);
    }

    public static Axis StyleYAxis(Axis axis)
    {
        axis.Labeler = DisplayFormat.AxisNumber;
        return StyleAxis(axis, showSeparators: true);
    }

    private static Axis StyleAxis(Axis axis, bool showSeparators)
    {
        axis.TextSize = 12;
        axis.LabelsPaint = new SolidColorPaint(ChartPalette.AxisText);
        axis.SeparatorsPaint = showSeparators
            ? new SolidColorPaint(ChartPalette.GridLine) { StrokeThickness = 1 }
            : null;
        return axis;
    }

    /// <summary>
    /// Harvassa sarjassa (vähän mittauksia tai enimmäkseen yksittäisiä päiviä aukkojen välissä) viiva ei näy
    /// ilman pistemerkkejä, joten niille piirretään pisteet.
    /// </summary>
    private static bool NeedsMarkers<T>(IReadOnlyList<T> values)
    {
        var present = 0;
        var isolated = 0;
        for (var i = 0; i < values.Count; i++)
        {
            if (values[i] is null) continue;
            present++;
            var hasNeighbour = (i > 0 && values[i - 1] is not null) || (i < values.Count - 1 && values[i + 1] is not null);
            if (!hasNeighbour) isolated++;
        }

        return present <= ThemeResources.Double("ChartSparseMarkerThreshold", 12) || isolated * 2 >= present;
    }

    /// <summary>Harventaa x-akselin päivämäärälabelit kaavion leveyden mukaan, jotta ne eivät mene päällekkäin.</summary>
    private static void FitXAxisLabels(CartesianChart chart)
    {
        var width = chart.ActualWidth;
        if (width <= 0) return;
        var maxLabels = Math.Max(2, (int)(width / ThemeResources.Double("ChartXAxisLabelSlotWidth", 96)));
        foreach (var axis in chart.XAxes.OfType<Axis>())
        {
            var count = axis.Labels?.Count ?? 0;
            if (count == 0) continue;
            axis.MinStep = Math.Max(1, Math.Ceiling((double)count / maxLabels));
        }
    }

    private static bool HasValues(IEnumerable<ISeries> series)
        => series.Any(item => item.Values is IEnumerable values && values.Cast<object?>().Any(value => value is not null));

    private static LinearGradientPaint CreateAreaFill(SKColor color)
    {
        return new LinearGradientPaint(
            new[] { color.WithAlpha((byte)ThemeResources.Double("ChartAreaFillAlpha", 36)), color.WithAlpha(0) },
            new SKPoint(0.5f, 0f),
            new SKPoint(0.5f, 1f));
    }

    /// <summary>Tyhjä kaavio: haalea logo ja selitys keskellä, jotta tyhjä tila näyttää tarkoitukselliselta.</summary>
    private static StackPanel CreateEmptyState()
    {
        return new StackPanel
        {
            Tag = EmptyStateTag,
            Spacing = ThemeResources.Double("Space3", 12),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            Children =
            {
                new NumerisLogo { Style = (Style)Application.Current.Resources["EmptyStateLogoStyle"] },
                new TextBlock
                {
                    Text = DefaultEmptyText,
                    Style = (Style)Application.Current.Resources["EmptyStateTextStyle"],
                },
            },
        };
    }

    private static Viewbox CreateMeshBackdrop()
    {
        var lineBrush = ThemeResources.Brush("ChartMeshLineBrush");
        var pointBrush = ThemeResources.Brush("ChartMeshPointBrush");
        var canvas = new Canvas
        {
            Width = 1000,
            Height = 320,
            IsHitTestVisible = false,
            Opacity = ThemeResources.Double("ChartMeshOpacity", 0.16),
            VerticalAlignment = VerticalAlignment.Bottom,
        };

        var rows = new[]
        {
            new[] { new Point(0, 245), new Point(130, 214), new Point(275, 236), new Point(430, 198), new Point(590, 224), new Point(760, 184), new Point(1000, 214) },
            new[] { new Point(0, 275), new Point(135, 246), new Point(280, 268), new Point(440, 232), new Point(600, 258), new Point(765, 218), new Point(1000, 250) },
            new[] { new Point(0, 305), new Point(140, 284), new Point(290, 302), new Point(455, 270), new Point(620, 292), new Point(780, 260), new Point(1000, 288) },
        };

        foreach (var row in rows)
        {
            canvas.Children.Add(new Polyline
            {
                Points = ToPointCollection(row),
                Stroke = lineBrush,
                StrokeThickness = 1,
            });
        }

        for (var rowIndex = 0; rowIndex < rows.Length - 1; rowIndex++)
        {
            for (var pointIndex = 0; pointIndex < rows[rowIndex].Length; pointIndex++)
            {
                canvas.Children.Add(new Polyline
                {
                    Points = ToPointCollection(new[] { rows[rowIndex][pointIndex], rows[rowIndex + 1][pointIndex] }),
                    Stroke = lineBrush,
                    StrokeThickness = 1,
                });

                if (pointIndex < rows[rowIndex].Length - 1)
                {
                    canvas.Children.Add(new Polyline
                    {
                        Points = ToPointCollection(new[] { rows[rowIndex][pointIndex], rows[rowIndex + 1][pointIndex + 1] }),
                        Stroke = lineBrush,
                        StrokeThickness = 0.8,
                    });
                }
            }
        }

        foreach (var point in rows.SelectMany(row => row))
        {
            var dot = new Ellipse
            {
                Width = 3,
                Height = 3,
                Fill = pointBrush,
            };
            Canvas.SetLeft(dot, point.X - 1.5);
            Canvas.SetTop(dot, point.Y - 1.5);
            canvas.Children.Add(dot);
        }

        return new Viewbox
        {
            Stretch = Stretch.Fill,
            Child = canvas,
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
    }

    private static PointCollection ToPointCollection(IEnumerable<Point> points)
    {
        var collection = new PointCollection();
        foreach (var point in points)
        {
            collection.Add(point);
        }
        return collection;
    }
}
