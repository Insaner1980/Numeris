using System.Linq;
using LiveChartsCore;
using LiveChartsCore.Drawing;
using LiveChartsCore.Drawing.Layouts;
using LiveChartsCore.Kernel.Sketches;
using LiveChartsCore.SkiaSharpView.Drawing;
using LiveChartsCore.SkiaSharpView.Drawing.Geometries;
using LiveChartsCore.SkiaSharpView.Drawing.Layouts;
using LiveChartsCore.SkiaSharpView.SKCharts;

namespace Numeris.Themes;

/// <summary>Line swatches for every series, including columns.</summary>
public sealed class ChartLegend : SKDefaultLegend
{
    protected override Layout<SkiaSharpDrawingContext> GetLayout(Chart chart)
    {
        var layout = new StackLayout
        {
            Orientation = ContainerOrientation.Horizontal,
            VerticalAlignment = Align.Middle,
            MaxWidth = chart.ControlSize.Width,
            Padding = new Padding(0, 4, 0, 12),
        };
        foreach (var series in chart.Series.Where(series => series.IsVisibleAtLegend))
        {
            var swatch = series is IStrokedAndFilled { Stroke: null } filled
                ? new RectangleGeometry { Width = 18, Height = 3, Fill = filled.Fill }
                : (IDrawnElement<SkiaSharpDrawingContext>)series.GetMiniatureGeometry(null);
            layout.Children.Add(new StackLayout
            {
                Orientation = ContainerOrientation.Horizontal,
                VerticalAlignment = Align.Middle,
                HorizontalAlignment = Align.Middle,
                Padding = new Padding(8, 4),
                Children =
                {
                    swatch,
                    new LabelGeometry
                    {
                        Text = series.Name ?? "",
                        Paint = chart.View.LegendTextPaint,
                        TextSize = (float)chart.View.LegendTextSize,
                        Padding = new Padding(8, 0),
                        HorizontalAlign = Align.Start,
                        VerticalAlign = Align.Start,
                    },
                },
            });
        }
        return layout;
    }
}
