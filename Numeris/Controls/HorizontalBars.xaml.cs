using System;
using System.Linq;
using System.Collections.Generic;
using System.Collections.Specialized;
using Numeris.Helpers;
using Numeris.Themes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

namespace Numeris.Controls;

public sealed partial class HorizontalBars : UserControl
{
    private INotifyCollectionChanged? _itemsCollection;

    public HorizontalBars()
    {
        InitializeComponent();
    }

    public static readonly DependencyProperty ItemsProperty =
        DependencyProperty.Register(nameof(Items), typeof(IEnumerable<BarRow>), typeof(HorizontalBars),
            new PropertyMetadata(null, OnItemsChanged));

    public IEnumerable<BarRow>? Items
    {
        get => (IEnumerable<BarRow>?)GetValue(ItemsProperty);
        set => SetValue(ItemsProperty, value);
    }

    public static readonly DependencyProperty HighlightTopValueProperty =
        DependencyProperty.Register(nameof(HighlightTopValue), typeof(bool), typeof(HorizontalBars),
            new PropertyMetadata(true, OnAppearanceChanged));

    public bool HighlightTopValue
    {
        get => (bool)GetValue(HighlightTopValueProperty);
        set => SetValue(HighlightTopValueProperty, value);
    }

    public static readonly DependencyProperty CompactProperty =
        DependencyProperty.Register(nameof(Compact), typeof(bool), typeof(HorizontalBars),
            new PropertyMetadata(false, OnAppearanceChanged));

    public bool Compact
    {
        get => (bool)GetValue(CompactProperty);
        set => SetValue(CompactProperty, value);
    }

    private static void OnItemsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is HorizontalBars bars)
        {
            if (bars._itemsCollection is not null)
            {
                bars._itemsCollection.CollectionChanged -= bars.OnItemsCollectionChanged;
            }

            bars._itemsCollection = e.NewValue as INotifyCollectionChanged;
            if (bars._itemsCollection is not null)
            {
                bars._itemsCollection.CollectionChanged += bars.OnItemsCollectionChanged;
            }

            bars.Render();
        }
    }

    private static void OnAppearanceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is HorizontalBars bars)
        {
            bars.Render();
        }
    }

    private void OnItemsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        Render();
    }

    private void Render()
    {
        ItemsHost.Items.Clear();
        var rows = Items?.ToList() ?? [];
        if (rows.Count == 0)
        {
            RenderEmptyState();
            return;
        }

        var max = Math.Max(0, rows.Max(row => row.Value));
        var scaleMax = max <= 0 ? 1 : max;

        var trackBrush = ThemeResources.Brush("HorizontalBarTrackBrush");
        var secondaryText = ThemeResources.Brush("NumerisTextSecondaryBrush");
        var tertiaryText = ThemeResources.Brush("NumerisTextTertiaryBrush");
        var neutralFill = ThemeResources.Brush("ChartBarNeutralBrush");
        var topFill = ThemeResources.Brush("NumerisTextPrimaryBrush");
        var highlightFill = ThemeResources.Brush("ChartBarHighlightBrush");
        var barHeight = ThemeResources.Double(Compact ? "HorizontalBarCompactHeight" : "HorizontalBarHeight", Compact ? 4 : 6);
        var barRadius = ThemeResources.Double(Compact ? "HorizontalBarCompactCornerRadius" : "HorizontalBarCornerRadius", Compact ? 2 : 3);
        var rowSpacing = ThemeResources.Double(Compact ? "HorizontalBarCompactRowSpacing" : "HorizontalBarRowSpacing", Compact ? 10 : 14);
        var fontSize = Compact ? 12 : 13;

        foreach (var row in rows)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, rowSpacing) };
            // Label ja palkki jakavat leveyden suhteessa, jotta palkki näkyy myös kapeissa korteissa.
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(ThemeResources.Double("HorizontalBarLabelShare", 1.4), GridUnitType.Star),
                MaxWidth = ThemeResources.Double("HorizontalBarLabelMaxWidth", 240),
            });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ThemeResources.Double("HorizontalBarValueWidth", 56)) });

            var label = new TextBlock
            {
                Text = row.Label,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                FontSize = fontSize,
                Foreground = secondaryText,
            };
            ToolTipService.SetToolTip(label, row.Label);
            Grid.SetColumn(label, 0);

            var trackContainer = new Grid { Height = barHeight, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
            var track = new Rectangle
            {
                Fill = trackBrush,
                RadiusX = barRadius,
                RadiusY = barRadius,
            };
            trackContainer.Children.Add(track);

            var fillWidth = Math.Clamp((double)Math.Max(0, row.Value) / scaleMax, 0, 1);
            var isTopValue = HighlightTopValue && row.Value == max && max > 0;
            var fillBrush = isTopValue ? topFill : neutralFill;
            var fill = new Rectangle
            {
                Fill = row.Highlight ? highlightFill : fillBrush,
                RadiusX = barRadius,
                RadiusY = barRadius,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            trackContainer.SizeChanged += (s, e) =>
            {
                fill.Width = e.NewSize.Width * fillWidth;
            };
            trackContainer.Children.Add(fill);
            Grid.SetColumn(trackContainer, 1);

            var valueText = new TextBlock
            {
                Text = DisplayFormat.Number(row.Value),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                FontSize = fontSize,
                Foreground = tertiaryText,
            };
            Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(valueText, FontNumeralAlignment.Tabular);
            Grid.SetColumn(valueText, 2);

            grid.Children.Add(label);
            grid.Children.Add(trackContainer);
            grid.Children.Add(valueText);
            ItemsHost.Items.Add(grid);
        }
    }

    private void RenderEmptyState()
    {
        var tertiaryText = ThemeResources.Brush("NumerisTextTertiaryBrush");
        ItemsHost.Items.Add(new TextBlock
        {
            Text = "No data",
            FontSize = 13,
            Foreground = tertiaryText,
        });
    }
}

public sealed class BarRow
{
    public string Label { get; set; } = "";
    public long Value { get; set; }
    public bool Highlight { get; set; }
}
