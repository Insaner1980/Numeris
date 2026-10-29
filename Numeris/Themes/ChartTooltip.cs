using System.Collections.Generic;
using System.Linq;
using LiveChartsCore;
using LiveChartsCore.Drawing;
using LiveChartsCore.Drawing.Layouts;
using LiveChartsCore.Kernel;
using LiveChartsCore.SkiaSharpView.Drawing;
using LiveChartsCore.SkiaSharpView.Drawing.Geometries;
using LiveChartsCore.SkiaSharpView.Drawing.Layouts;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.SKCharts;
using Numeris.Helpers;
using SkiaSharp;

namespace Numeris.Themes;

/// <summary>A shared date heading and aligned values without decorative separators.</summary>
public sealed class ChartTooltip : SKDefaultTooltip
{
    private static readonly SKTypeface TooltipTypeface = SKTypeface.FromFamilyName("Segoe UI");
    protected override void Initialize(Chart chart)
    {
        base.Initialize(chart);
        Wedge = 0;
        Geometry.Wedge = 0;
        Geometry.Fill = new SolidColorPaint(ChartPalette.TooltipBackground);
        Geometry.Stroke = new SolidColorPaint(ChartPalette.GridLine) { StrokeThickness = 1 };
    }

    protected override Layout<SkiaSharpDrawingContext> GetLayout(IEnumerable<ChartPoint> foundPoints, Chart chart)
    {
        var points = foundPoints.ToArray();
        var content = new StackLayout
        {
            Orientation = ContainerOrientation.Vertical,
            HorizontalAlignment = Align.Start,
            Padding = new Padding(12),
        };
        if (points.Length == 0) return content;

        var first = points[0];
        content.Children.Add(Label(first.Context.Series.GetSecondaryToolTipText(first) ?? "", 0, 8));
        var table = new TableLayout();
        for (var row = 0; row < points.Length; row++)
        {
            var point = points[row];
            table.AddChild(Label(point.Context.Series.Name ?? "", 20, 4), row, 0, Align.Start);
            table.AddChild(Label(point.Context.Series.GetPrimaryToolTipText(point) ?? DisplayFormat.Missing, 0, 4), row, 1, Align.End);
        }
        content.Children.Add(table);
        return content;
    }

    private static LabelGeometry Label(string text, float right, float bottom) => new()
    {
        Text = text,
        TextSize = 13,
        Paint = new SolidColorPaint(ChartPalette.TooltipText) { SKTypeface = TooltipTypeface },
        Padding = new Padding(0, 0, right, bottom),
        HorizontalAlign = Align.Start,
        VerticalAlign = Align.Start,
    };
}
