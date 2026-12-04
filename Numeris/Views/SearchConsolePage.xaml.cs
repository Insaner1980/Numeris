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

public sealed partial class SearchConsolePage : Page
{
    public SearchConsoleViewModel ViewModel { get; }
    public ShellViewModel Shell { get; }

    private CartesianChart? _overviewChart;
    private CartesianChart? _devicesChart;
    private bool _wiringUi;

    public SearchConsolePage()
    {
        ViewModel = App.Services.GetRequiredService<SearchConsoleViewModel>();
        Shell = App.Services.GetRequiredService<ShellViewModel>();
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _overviewChart ??= ChartTheme.AttachChart(OverviewChartHost, bars: false);
        _devicesChart ??= ChartTheme.AttachChart(DevicesChartHost, bars: false);

        await Shell.RefreshAvailableDomainsAsync();
        if (!IsLoaded) return;
        _wiringUi = true;
        DomainCombo.ItemsSource = Shell.AvailableDomains;
        DomainCombo.SelectedItem = Shell.SelectedDomain;
        PeriodSelector.SelectedPeriod = Shell.SelectedPeriod;
        QuerySortCombo.ItemsSource = SelectOption.QuerySorts;
        QuerySortCombo.SelectedItem = SelectOption.Find(SelectOption.QuerySorts, ViewModel.QuerySortBy);
        TabBar.SelectTab(Shell.TakePendingTab("search"));
        _wiringUi = false;

        ViewModel.PropertyChanged += OnViewModelChanged;
        await ViewModel.LoadAsync();
        if (!IsLoaded) return;
        ApplyAllChartData();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelChanged;
        ViewModel.Dispose();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SearchConsoleViewModel.OverviewSeries):
            case nameof(SearchConsoleViewModel.OverviewXAxes):
            case nameof(SearchConsoleViewModel.OverviewYAxes):
                ChartTheme.ApplyData(_overviewChart, ViewModel.OverviewSeries, ViewModel.OverviewXAxes, ViewModel.OverviewYAxes);
                break;
            case nameof(SearchConsoleViewModel.DevicesSeries):
            case nameof(SearchConsoleViewModel.DevicesXAxes):
            case nameof(SearchConsoleViewModel.DevicesYAxes):
                ChartTheme.ApplyData(_devicesChart, ViewModel.DevicesSeries, ViewModel.DevicesXAxes, ViewModel.DevicesYAxes);
                break;
        }
    }

    private void ApplyAllChartData()
    {
        ChartTheme.ApplyData(_overviewChart, ViewModel.OverviewSeries, ViewModel.OverviewXAxes, ViewModel.OverviewYAxes);
        ChartTheme.ApplyData(_devicesChart, ViewModel.DevicesSeries, ViewModel.DevicesXAxes, ViewModel.DevicesYAxes);
    }

    private void TabBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem is not SelectorBarItem item) return;
        if (item.Tag is not string tag) return;
        OverviewPanel.Visibility = tag == "overview" ? Visibility.Visible : Visibility.Collapsed;
        QueriesPanel.Visibility = tag == "queries" ? Visibility.Visible : Visibility.Collapsed;
        PagesPanel.Visibility = tag == "pages" ? Visibility.Visible : Visibility.Collapsed;
        DevicesPanel.Visibility = tag == "devices" ? Visibility.Visible : Visibility.Collapsed;
        var indexing = tag == "indexing";
        IndexingPanel.Visibility = indexing ? Visibility.Visible : Visibility.Collapsed;
        ReportContentScrollViewer.Visibility = indexing ? Visibility.Collapsed : Visibility.Visible;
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

    private void QueryFilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ViewModel.QueryFilter = QueryFilterBox.Text;
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.RefreshAsync();
    }
}
