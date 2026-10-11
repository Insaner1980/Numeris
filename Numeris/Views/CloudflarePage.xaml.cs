using System;
using System.ComponentModel;
using LiveChartsCore.SkiaSharpView.WinUI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Numeris.Helpers;
using Numeris.Themes;
using Numeris.ViewModels;

namespace Numeris.Views;

public sealed partial class CloudflarePage : Page
{
    public CloudflareViewModel ViewModel { get; }
    public ShellViewModel Shell { get; }

    private CartesianChart? _trafficChart;
    private CartesianChart? _cacheChart;
    private CartesianChart? _securityChart;
    private CartesianChart? _statusChart;
    private CartesianChart? _waChart;
    private bool _wiringUi;

    public CloudflarePage()
    {
        ViewModel = App.Services.GetRequiredService<CloudflareViewModel>();
        Shell = App.Services.GetRequiredService<ShellViewModel>();
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _trafficChart ??= ChartTheme.AttachChart(TrafficChartHost, bars: true);
        _cacheChart ??= ChartTheme.AttachChart(CacheChartHost, bars: false);
        _securityChart ??= ChartTheme.AttachChart(SecurityChartHost, bars: true);
        _statusChart ??= ChartTheme.AttachChart(StatusChartHost, bars: true);
        _waChart ??= ChartTheme.AttachChart(WaChartHost, bars: true);

        await Shell.RefreshAvailableDomainsAsync();
        if (!IsLoaded) return;
        _wiringUi = true;
        DomainCombo.ItemsSource = Shell.AvailableDomains;
        DomainCombo.SelectedItem = Shell.SelectedDomain;
        PeriodSelector.SelectedPeriod = Shell.SelectedPeriod;
        TabBar.SelectTab(Shell.TakePendingTab("cloudflare"));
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
            case nameof(CloudflareViewModel.TrafficSeries):
            case nameof(CloudflareViewModel.TrafficXAxes):
            case nameof(CloudflareViewModel.TrafficYAxes):
                ChartTheme.ApplyData(_trafficChart, ViewModel.TrafficSeries, ViewModel.TrafficXAxes, ViewModel.TrafficYAxes);
                break;
            case nameof(CloudflareViewModel.CacheSeries):
            case nameof(CloudflareViewModel.CacheXAxes):
            case nameof(CloudflareViewModel.CacheYAxes):
                ChartTheme.ApplyData(_cacheChart, ViewModel.CacheSeries, ViewModel.CacheXAxes, ViewModel.CacheYAxes);
                break;
            case nameof(CloudflareViewModel.SecuritySeries):
            case nameof(CloudflareViewModel.SecurityXAxes):
            case nameof(CloudflareViewModel.SecurityYAxes):
                ChartTheme.ApplyData(_securityChart, ViewModel.SecuritySeries, ViewModel.SecurityXAxes, ViewModel.SecurityYAxes);
                break;
            case nameof(CloudflareViewModel.StatusCodesSeries):
            case nameof(CloudflareViewModel.StatusCodesXAxes):
            case nameof(CloudflareViewModel.StatusCodesYAxes):
                ChartTheme.ApplyData(_statusChart, ViewModel.StatusCodesSeries, ViewModel.StatusCodesXAxes, ViewModel.StatusCodesYAxes);
                break;
            case nameof(CloudflareViewModel.WaSeries):
            case nameof(CloudflareViewModel.WaXAxes):
            case nameof(CloudflareViewModel.WaYAxes):
                ChartTheme.ApplyData(_waChart, ViewModel.WaSeries, ViewModel.WaXAxes, ViewModel.WaYAxes);
                break;
        }
    }

    private void ApplyAllChartData()
    {
        ChartTheme.ApplyData(_trafficChart, ViewModel.TrafficSeries, ViewModel.TrafficXAxes, ViewModel.TrafficYAxes);
        ChartTheme.ApplyData(_cacheChart, ViewModel.CacheSeries, ViewModel.CacheXAxes, ViewModel.CacheYAxes);
        ChartTheme.ApplyData(_securityChart, ViewModel.SecuritySeries, ViewModel.SecurityXAxes, ViewModel.SecurityYAxes);
        ChartTheme.ApplyData(_statusChart, ViewModel.StatusCodesSeries, ViewModel.StatusCodesXAxes, ViewModel.StatusCodesYAxes);
        ChartTheme.ApplyData(_waChart, ViewModel.WaSeries, ViewModel.WaXAxes, ViewModel.WaYAxes);
    }

    private void TabBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem is not SelectorBarItem item) return;
        if (item.Tag is not string tag) return;

        TrafficPanel.Visibility = tag == "traffic" ? Visibility.Visible : Visibility.Collapsed;
        CachePanel.Visibility = tag == "cache" ? Visibility.Visible : Visibility.Collapsed;
        SecurityPanel.Visibility = tag == "security" ? Visibility.Visible : Visibility.Collapsed;
        StatusPanel.Visibility = tag == "status" ? Visibility.Visible : Visibility.Collapsed;
        WaPanel.Visibility = tag == "webanalytics" ? Visibility.Visible : Visibility.Collapsed;

        ViewModel.ActiveTab = tag;
    }

    private void DomainCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_wiringUi) return;
        if (DomainCombo.SelectedItem is string s)
        {
            Shell.SelectedDomain = s;
        }
    }

    private void PeriodSelector_SelectionChanged(object? sender, EventArgs e)
    {
        if (_wiringUi) return;
        Shell.SelectedPeriod = PeriodSelector.SelectedPeriod;
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.RefreshAsync();
    }
}
