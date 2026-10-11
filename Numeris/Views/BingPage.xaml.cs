using System.ComponentModel;
using System;
using LiveChartsCore.SkiaSharpView.WinUI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Numeris.Helpers;
using Numeris.Models;
using Numeris.Themes;
using Numeris.ViewModels;

namespace Numeris.Views;

public sealed partial class BingPage : Page
{
    public BingViewModel ViewModel { get; }
    public ShellViewModel Shell { get; }

    private CartesianChart? _trafficChart;
    private bool _wiringUi;

    public BingPage()
    {
        ViewModel = App.Services.GetRequiredService<BingViewModel>();
        Shell = App.Services.GetRequiredService<ShellViewModel>();
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _trafficChart ??= ChartTheme.AttachChart(TrafficChartHost, bars: false);

        await Shell.RefreshAvailableDomainsAsync();
        if (!IsLoaded) return;
        _wiringUi = true;
        DomainCombo.ItemsSource = Shell.AvailableDomains;
        DomainCombo.SelectedItem = Shell.SelectedDomain;
        PeriodSelector.SelectedPeriod = Shell.SelectedPeriod;
        QuerySortCombo.ItemsSource = SelectOption.QuerySorts;
        QuerySortCombo.SelectedItem = SelectOption.Find(SelectOption.QuerySorts, ViewModel.QuerySortBy);
        TabBar.SelectTab(Shell.TakePendingTab("bing"));
        _wiringUi = false;

        ViewModel.PropertyChanged += OnViewModelChanged;
        await ViewModel.LoadAsync();
        if (!IsLoaded) return;
        ApplyChartData();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelChanged;
        ViewModel.Dispose();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BingViewModel.TrafficSeries)
            or nameof(BingViewModel.TrafficXAxes)
            or nameof(BingViewModel.TrafficYAxes))
        {
            ApplyChartData();
        }
    }

    private void ApplyChartData()
        => ChartTheme.ApplyData(_trafficChart, ViewModel.TrafficSeries, ViewModel.TrafficXAxes, ViewModel.TrafficYAxes);

    private void TabBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem is not SelectorBarItem item) return;
        if (item.Tag is not string tag) return;
        OverviewPanel.Visibility = tag == "overview" ? Visibility.Visible : Visibility.Collapsed;
        QueriesPanel.Visibility = tag == "queries" ? Visibility.Visible : Visibility.Collapsed;
        PagesPanel.Visibility = tag == "pages" ? Visibility.Visible : Visibility.Collapsed;
        CrawlPanel.Visibility = tag == "crawl" ? Visibility.Visible : Visibility.Collapsed;
        ViewModel.ActiveTab = tag;
    }

    private void DomainCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_wiringUi) return;
        if (DomainCombo.SelectedItem is string s) Shell.SelectedDomain = s;
    }

    private void PeriodSelector_SelectionChanged(object? sender, EventArgs e)
    {
        if (_wiringUi) return;
        Shell.SelectedPeriod = PeriodSelector.SelectedPeriod;
    }

    private void QuerySortCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_wiringUi) return;
        if (QuerySortCombo.SelectedItem is SelectOption option) ViewModel.QuerySortBy = option.Value;
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.RefreshAsync();
    }
}
