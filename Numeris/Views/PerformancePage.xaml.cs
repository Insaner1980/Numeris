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

public sealed partial class PerformancePage : Page
{
    public PerformanceViewModel ViewModel { get; }
    public ShellViewModel Shell { get; }

    private CartesianChart? _cruxChart;
    private CartesianChart? _pageSpeedChart;
    private bool _wiringUi;

    public PerformancePage()
    {
        ViewModel = App.Services.GetRequiredService<PerformanceViewModel>();
        Shell = App.Services.GetRequiredService<ShellViewModel>();
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _cruxChart ??= ChartTheme.AttachChart(CruxChartHost, bars: false);
        _pageSpeedChart ??= ChartTheme.AttachChart(PageSpeedChartHost, bars: false);

        await Shell.RefreshAvailableDomainsAsync();
        if (!IsLoaded) return;
        _wiringUi = true;
        DomainCombo.ItemsSource = Shell.AvailableDomains;
        DomainCombo.SelectedItem = Shell.SelectedDomain;
        PeriodSelector.SelectedPeriod = Shell.SelectedPeriod;
        MetricCombo.ItemsSource = SelectOption.CruxMetrics;
        MetricCombo.SelectedItem = SelectOption.Find(SelectOption.CruxMetrics, ViewModel.SelectedMetric);
        FormFactorCombo.ItemsSource = SelectOption.FormFactors;
        FormFactorCombo.SelectedItem = SelectOption.Find(SelectOption.FormFactors, ViewModel.SelectedFormFactor);
        TabBar.SelectTab(Shell.TakePendingTab("performance"));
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
            case nameof(PerformanceViewModel.CruxSeries):
            case nameof(PerformanceViewModel.CruxXAxes):
            case nameof(PerformanceViewModel.CruxYAxes):
                ApplyCruxData();
                break;
            case nameof(PerformanceViewModel.PageSpeedSeries):
            case nameof(PerformanceViewModel.PageSpeedXAxes):
            case nameof(PerformanceViewModel.PageSpeedYAxes):
                ApplyPageSpeedData();
                break;
        }
    }

    private void ApplyAllChartData()
    {
        ApplyCruxData();
        ApplyPageSpeedData();
    }

    private void ApplyCruxData()
        => ChartTheme.ApplyData(_cruxChart, ViewModel.CruxSeries, ViewModel.CruxXAxes, ViewModel.CruxYAxes, ViewModel.CruxEmptyText);

    private void ApplyPageSpeedData()
        => ChartTheme.ApplyData(_pageSpeedChart, ViewModel.PageSpeedSeries, ViewModel.PageSpeedXAxes, ViewModel.PageSpeedYAxes, "No PageSpeed runs in this period");

    private void TabBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem is not SelectorBarItem item) return;
        if (item.Tag is not string tag) return;
        OverviewPanel.Visibility = tag == "overview" ? Visibility.Visible : Visibility.Collapsed;
        CruxPanel.Visibility = tag == "crux" ? Visibility.Visible : Visibility.Collapsed;
        PageSpeedPanel.Visibility = tag == "pagespeed" ? Visibility.Visible : Visibility.Collapsed;
        UrlsPanel.Visibility = tag == "urls" ? Visibility.Visible : Visibility.Collapsed;
        ViewModel.ActiveTab = tag;

        // PageSpeed-tabilla kaavio ja kaksi listaa eivät mahdu matalaan ikkunaan, joten sisältö saa vierittyä.
        ReportContent.MinHeight = ThemeResources.Double(tag == "pagespeed" ? "ReportTallContentMinHeight" : "ReportHeroMinHeight", 400);
        FitReportContent(PageScrollViewer.ActualHeight);
    }

    private void PageScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
        => FitReportContent(e.NewSize.Height);

    private void FitReportContent(double viewportHeight)
    {
        ReportContent.Height = Math.Max(viewportHeight, ReportContent.MinHeight);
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

    private void MetricCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_wiringUi) return;
        if (MetricCombo.SelectedItem is SelectOption option) ViewModel.SelectedMetric = option.Value;
    }

    private void FormFactorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_wiringUi) return;
        if (FormFactorCombo.SelectedItem is SelectOption option) ViewModel.SelectedFormFactor = option.Value;
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.RefreshAsync();
    }
}
