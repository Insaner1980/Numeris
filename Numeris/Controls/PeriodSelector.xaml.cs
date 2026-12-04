using System;
using System.Linq;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Numeris.Models;
using Numeris.Themes;
using Windows.UI.ViewManagement;

namespace Numeris.Controls;

public sealed partial class PeriodSelector : UserControl
{
    private static readonly UISettings UiSettings = new();
    private Storyboard? _selectionMotion;

    public PeriodSelector()
    {
        InitializeComponent();
        ApplyLabels();
        UpdateSelectionVisuals();
        IsEnabledChanged += (_, _) => SelectionHighlight.Opacity = IsEnabled ? 1 : 0.46;
        Unloaded += (_, _) => _selectionMotion?.Stop();
    }

    public event EventHandler? SelectionChanged;

    public static readonly DependencyProperty SelectedPeriodProperty =
        DependencyProperty.Register(nameof(SelectedPeriod), typeof(Period), typeof(PeriodSelector),
            new PropertyMetadata(Period.Last7Days, OnSelectedPeriodChanged));

    public Period SelectedPeriod
    {
        get => (Period)GetValue(SelectedPeriodProperty);
        set => SetValue(SelectedPeriodProperty, value);
    }

    private void Last7Button_Click(object sender, RoutedEventArgs e) => SetSelectedPeriod(Period.Last7Days);
    private void Last30Button_Click(object sender, RoutedEventArgs e) => SetSelectedPeriod(Period.Last30Days);
    private void Last90Button_Click(object sender, RoutedEventArgs e) => SetSelectedPeriod(Period.Last90Days);
    private void AllButton_Click(object sender, RoutedEventArgs e) => SetSelectedPeriod(Period.All);

    private static void OnSelectedPeriodChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is PeriodSelector selector)
        {
            selector.UpdateSelectionVisuals();
        }
    }

    private void SetSelectedPeriod(Period period)
    {
        if (SelectedPeriod == period) return;
        SelectedPeriod = period;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyLabels()
    {
        foreach (var period in PeriodOptions.All.Select(option => option.Value))
        {
            var button = ButtonFor(period);
            button.Content = period.ShortLabel();
            ToolTipService.SetToolTip(button, period.DisplayLabel());
        }
    }

    private void UpdateSelectionVisuals()
    {
        var oldColumn = Grid.GetColumn(SelectionHighlight);
        var newColumn = Grid.GetColumn(ButtonFor(SelectedPeriod));
        Grid.SetColumn(SelectionHighlight, newColumn);

        foreach (var period in PeriodOptions.All.Select(option => option.Value))
        {
            var button = ButtonFor(period);
            var selected = period == SelectedPeriod;
            AutomationProperties.SetName(button, period.DisplayLabel() + (selected ? ", selected" : ""));
            AutomationProperties.SetItemStatus(button, selected ? "Selected" : "Not selected");
            button.Foreground = ThemeResources.Brush(selected ? "PeriodSelectorSelectedForegroundBrush" : "NumerisTextTertiaryBrush");
        }

        _selectionMotion?.Stop();
        if (oldColumn == newColumn || !IsLoaded || !UiSettings.AnimationsEnabled) return;

        var slide = new DoubleAnimation
        {
            From = oldColumn < newColumn ? -5 : 5,
            To = 0,
            Duration = TimeSpan.FromMilliseconds(150),
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop,
        };
        Storyboard.SetTarget(slide, SelectionOffset);
        Storyboard.SetTargetProperty(slide, "X");
        _selectionMotion = new Storyboard { Children = { slide } };
        _selectionMotion.Begin();
    }

    private Button ButtonFor(Period period)
    {
        return period switch
        {
            Period.Last7Days => Last7Button,
            Period.Last30Days => Last30Button,
            Period.Last90Days => Last90Button,
            Period.All => AllButton,
            _ => Last7Button,
        };
    }
}
