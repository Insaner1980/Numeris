using System.ComponentModel;
using System;
using LiveChartsCore.Measure;
using LiveChartsCore.SkiaSharpView.WinUI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Numeris.Helpers;
using Numeris.Themes;
using Numeris.ViewModels;

namespace Numeris.Views;

public sealed partial class HealthPage : Page
{
    public HealthViewModel ViewModel { get; }
    public ShellViewModel Shell { get; }

    private CartesianChart? _responseChart;
    private CartesianChart? _incidentsChart;
    private bool _wiringUi;

    public HealthPage()
    {
        ViewModel = App.Services.GetRequiredService<HealthViewModel>();
        Shell = App.Services.GetRequiredService<ShellViewModel>();
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Yksisarjaisissa kaavioissa kortin otsikko kertoo sarjan, joten selite olisi toistoa.
        _responseChart ??= ChartTheme.AttachChart(ResponseChartHost, bars: false);
        _responseChart.LegendPosition = LegendPosition.Hidden;
        _incidentsChart ??= ChartTheme.AttachChart(IncidentsChartHost, bars: true);
        _incidentsChart.LegendPosition = LegendPosition.Hidden;

        await Shell.RefreshAvailableDomainsAsync();
        if (!IsLoaded) return;
        _wiringUi = true;
        DomainCombo.ItemsSource = Shell.AvailableDomains;
        DomainCombo.SelectedItem = Shell.SelectedDomain;
        PeriodSelector.SelectedPeriod = Shell.SelectedPeriod;
        TabBar.SelectTab(Shell.TakePendingTab("health"));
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

    private void HealthContentScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
        => SitemapUrlsList.MaxHeight = e.NewSize.Height;

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(HealthViewModel.ResponseSeries):
            case nameof(HealthViewModel.ResponseXAxes):
            case nameof(HealthViewModel.ResponseYAxes):
                ApplyResponseData();
                break;
            case nameof(HealthViewModel.IncidentsSeries):
            case nameof(HealthViewModel.IncidentsXAxes):
            case nameof(HealthViewModel.IncidentsYAxes):
                ApplyIncidentsData();
                break;
        }
    }

    private void ApplyAllChartData()
    {
        ApplyResponseData();
        ApplyIncidentsData();
    }

    private void ApplyResponseData()
        => ChartTheme.ApplyData(_responseChart, ViewModel.ResponseSeries, ViewModel.ResponseXAxes, ViewModel.ResponseYAxes, "No timed probes in this period");

    private void ApplyIncidentsData()
        => ChartTheme.ApplyData(_incidentsChart, ViewModel.IncidentsSeries, ViewModel.IncidentsXAxes, ViewModel.IncidentsYAxes, "No failed probes in this period");

    private void TabBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem is not SelectorBarItem item) return;
        if (item.Tag is not string tag) return;
        UptimePanel.Visibility = tag == "uptime" ? Visibility.Visible : Visibility.Collapsed;
        SitemapPanel.Visibility = tag == "sitemap" ? Visibility.Visible : Visibility.Collapsed;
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

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.RefreshAsync();
    }

    private async void CheckNowButton_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.CheckUptimeNowAsync();
    }

    private async void RefreshSitemapButton_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.RefreshSitemapAsync();
    }
}
