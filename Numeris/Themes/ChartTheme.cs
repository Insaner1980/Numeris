using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using LiveChartsCore;
using LiveChartsCore.Drawing;
using LiveChartsCore.Kernel.Sketches;
using LiveChartsCore.Measure;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Drawing;
using LiveChartsCore.SkiaSharpView.Drawing.Geometries;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.Painting.Effects;
using LiveChartsCore.SkiaSharpView.WinUI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Numeris.Controls;
using Numeris.Helpers;
using SkiaSharp;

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

    static ChartTheme()
    {
        LiveCharts.Configure(settings => settings.HasTextSettings(new TextSettings
        {
            DefaultTypeface = ChartPalette.Typeface,
        }));
    }

    public static CartesianChart CreateCartesianChart()
    {
        return new CartesianChart
        {
            Background = ThemeResources.Brush("TransparentLayerBrush"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            LegendPosition = LegendPosition.Top,
            Legend = new ChartLegend(),
            LegendTextPaint = new SolidColorPaint(ChartPalette.LegendText),
            LegendTextSize = 12,
            TooltipPosition = TooltipPosition.Top,
            TooltipTextPaint = new SolidColorPaint(ChartPalette.TooltipText),
            TooltipBackgroundPaint = new SolidColorPaint(ChartPalette.TooltipBackground),
            TooltipTextSize = 13,
            Tooltip = new ChartTooltip(),
            FindingStrategy = FindingStrategy.CompareOnlyXTakeClosest,
        };
    }

    /// <summary>Creates a chart on the shared flat surface.</summary>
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

    public static ColumnSeries<T, TopRoundedColumnGeometry> CreateMatteColumnSeries<T>(string name, IReadOnlyList<T> values, int? highlightIndex = null)
    {
        var matteFill = new SolidColorPaint(ChartPalette.BarNeutral);
        var series = new ColumnSeries<T, TopRoundedColumnGeometry>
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

    public static ICartesianSeries CreateTrafficVisitorsSeries(IReadOnlyList<long?> values)
    {
        if (IsDense(values.Count))
            return CreateVolumeSeries("Visitors", values, SeriesEmphasis.Primary);

        var series = CreateMatteColumnSeries("Visitors", values, DateSeries.LatestIndex(values));
        if (values.Count <= 7)
        {
            series.DataLabelsPaint = new SolidColorPaint(ChartPalette.Accent);
            series.DataLabelsSize = 12;
            series.DataLabelsPosition = DataLabelsPosition.Top;
            series.DataLabelsFormatter = point => point.Context.Chart.ControlSize.Width >= 70 * values.Count
                ? DisplayFormat.AxisNumber(point.Coordinate.PrimaryValue)
                : "";
        }

        return series;
    }

    public static ScatterSeries<ObservablePoint> CreateLatestVisitorMarker(int index, long value) => new()
    {
        Values = [new ObservablePoint(index, value)],
        Fill = new SolidColorPaint(ChartPalette.CardSurface),
        Stroke = new SolidColorPaint(ChartPalette.BarHighlight) { StrokeThickness = 2.5f },
        GeometrySize = 8,
        MinGeometrySize = 8,
        ZIndex = 5,
        DataPadding = new LvcPoint(0, 0),
        IsHoverable = false,
        IsVisibleAtLegend = false,
        DataLabelsPaint = new SolidColorPaint(ChartPalette.Accent),
        DataLabelsSize = 12,
        DataLabelsPosition = DataLabelsPosition.Top,
        DataLabelsPadding = new Padding(6, 3),
        DataLabelsFormatter = point => point.Context.Chart.ControlSize.Width >= 220 ? DisplayFormat.Number(value) : "",
    };

    public static ColumnSeries<T, TopRoundedColumnGeometry> CreateMutedColumnSeries<T>(string name, IReadOnlyList<T> values)
    {
        var series = new ColumnSeries<T, TopRoundedColumnGeometry>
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

    public static bool IsDense(int pointCount) => pointCount > ThemeResources.Double("ChartDenseSeriesThreshold", 14);

    public static LineSeries<T> CreateLineSeries<T>(string name, IReadOnlyList<T> values, SKColor color, bool area, int scalesYAt = 0)
    {
        var sparse = NeedsMarkers(values);
        var series = new LineSeries<T>
        {
            Name = name,
            Values = values,
            Stroke = new SolidColorPaint(color) { StrokeThickness = 2 },
            GeometryStroke = sparse ? new SolidColorPaint(color) { StrokeThickness = 2 } : null,
            GeometryFill = sparse ? new SolidColorPaint(color) : null,
            GeometrySize = sparse ? 6 : 0,
            Fill = area ? CreateAreaFill(color) : null,
            LineSmoothness = 0,
            ScalesYAt = scalesYAt,
        };
        series.YToolTipLabelFormatter = point => DisplayFormat.AxisNumber(point.Coordinate.PrimaryValue);
        return series;
    }

    /// <summary>Edellisen jakson vertailuviiva: haalea katkoviiva ilman täyttöä ja pisteitä, piirretään nykyisen sarjan taakse.</summary>
    public static LineSeries<T> CreateComparisonLineSeries<T>(string name, IReadOnlyList<T> values)
    {
        var sparse = NeedsMarkers(values);
        var color = ChartPalette.Tertiary;
        var series = new LineSeries<T>
        {
            Name = name,
            Values = values,
            Stroke = new SolidColorPaint(color)
            {
                StrokeThickness = 1.5f,
                PathEffect = new DashEffect(ComparisonDashPattern),
            },
            GeometryStroke = null,
            GeometryFill = sparse ? new SolidColorPaint(color) : null,
            GeometrySize = sparse ? 5 : 0,
            Fill = null,
            LineSmoothness = 0,
        };
        series.YToolTipLabelFormatter = point => DisplayFormat.AxisNumber(point.Coordinate.PrimaryValue);
        return series;
    }

    private static ColumnSeries<T, TopRoundedColumnGeometry> StyleColumnSeries<T>(ColumnSeries<T, TopRoundedColumnGeometry> series)
    {
        series.Stroke = null;
        series.MaxBarWidth = ThemeResources.Double("ChartColumnMaxBarWidth", 72);
        series.Padding = ThemeResources.Double("ChartColumnPadding", 8);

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
        series.MaxBarWidth = ThemeResources.Double("ChartColumnMaxBarWidth", 72);
        series.Padding = ThemeResources.Double("ChartColumnPadding", 8);

        var cornerRadius = ThemeResources.Double("ChartColumnCornerRadius", 4);
        series.Rx = cornerRadius;
        series.Ry = cornerRadius;
        series.DataPadding = new LvcPoint(
            (float)ThemeResources.Double("ChartColumnDataPaddingX", 0.38),
            (float)ThemeResources.Double("ChartColumnDataPaddingY", 0.12));
        series.YToolTipLabelFormatter = point => DisplayFormat.AxisNumber(point.Coordinate.PrimaryValue);

        return series;
    }

    public sealed class TopRoundedColumnGeometry : BaseRoundedRectangleGeometry, IDrawnElement<SkiaSharpDrawingContext>
    {
        private readonly SKPoint[] _corners = new SKPoint[4];

        public void Draw(SkiaSharpDrawingContext context)
        {
            var bounds = SKRect.Create(X, Y, Width, Height);
            var radius = BorderRadius;
            _corners[0] = _corners[1] = new SKPoint(Math.Min(radius.X, Width / 2), Math.Min(radius.Y, Height / 2));
            using var shape = new SKRoundRect();
            shape.SetRectRadii(bounds, _corners);
            context.Canvas.DrawRoundRect(shape, context.ActiveSkiaPaint);
        }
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
        axis.CrosshairPaint = new SolidColorPaint(ChartPalette.Tertiary.WithAlpha(120))
        {
            StrokeThickness = 1,
            PathEffect = new DashEffect(ComparisonDashPattern),
        };
        axis.CrosshairSnapEnabled = true;
        axis.CrosshairLabelsPaint = null;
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

        return present <= ThemeResources.Double("ChartSparseMarkerThreshold", 3) || isolated * 2 >= present;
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

}
