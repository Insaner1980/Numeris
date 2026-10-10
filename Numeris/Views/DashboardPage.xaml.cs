using System.ComponentModel;
using System;
using LiveChartsCore.SkiaSharpView.WinUI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Numeris.Models;
using Numeris.Themes;
using Numeris.ViewModels;

namespace Numeris.Views;

public sealed partial class DashboardPage : Page
{
    public DashboardViewModel ViewModel { get; }
    public PageDetailViewModel PageDetail { get; }
    public ShellViewModel Shell { get; }

    private CartesianChart? _trafficChart;
    private CartesianChart? _pageChart;
    private bool _wiringUi;

    public DashboardPage()
    {
        ViewModel = App.Services.GetRequiredService<DashboardViewModel>();
        PageDetail = App.Services.GetRequiredService<PageDetailViewModel>();
        Shell = App.Services.GetRequiredService<ShellViewModel>();
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _trafficChart ??= ChartTheme.AttachChart(TrafficChartHost, bars: false);
        _pageChart ??= ChartTheme.AttachChart(PageChartHost, bars: false);

        await Shell.RefreshAvailableDomainsAsync();
        if (!IsLoaded) return;
        _wiringUi = true;
        DomainCombo.ItemsSource = Shell.AvailableDomains;
        DomainCombo.SelectedItem = Shell.SelectedDomain;
        PeriodSelector.SelectedPeriod = Shell.SelectedPeriod;
        _wiringUi = false;

        ViewModel.PropertyChanged += OnViewModelChanged;
        PageDetail.PropertyChanged += OnPageDetailChanged;
        Shell.PropertyChanged += OnShellChanged;
        await ViewModel.LoadAsync();
        if (!IsLoaded) return;
        ApplyTrafficChart();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelChanged;
        PageDetail.PropertyChanged -= OnPageDetailChanged;
        Shell.PropertyChanged -= OnShellChanged;
        ViewModel.Dispose();
        PageDetail.Dispose();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(DashboardViewModel.TrafficSeries):
            case nameof(DashboardViewModel.TrafficXAxes):
            case nameof(DashboardViewModel.TrafficYAxes):
                ApplyTrafficChart();
                break;
        }
    }

    private void OnPageDetailChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PageDetailViewModel.TrafficSeries):
            case nameof(PageDetailViewModel.TrafficXAxes):
            case nameof(PageDetailViewModel.TrafficYAxes):
                ChartTheme.ApplyData(_pageChart, PageDetail.TrafficSeries, PageDetail.TrafficXAxes, PageDetail.TrafficYAxes, "No page views or clicks in this period");
                break;
        }
    }

    // Sites-taulukon rivi vaihtaa valitun sivuston, joten domain-valitsin seuraa shellin tilaa.
    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ShellViewModel.SelectedDomain) || Equals(DomainCombo.SelectedItem, Shell.SelectedDomain)) return;
        _wiringUi = true;
        DomainCombo.SelectedItem = Shell.SelectedDomain;
        _wiringUi = false;
    }

    private void ApplyTrafficChart()
        => ChartTheme.ApplyData(_trafficChart, ViewModel.TrafficSeries, ViewModel.TrafficXAxes, ViewModel.TrafficYAxes);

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

    private void AttentionList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is InsightCard card) Shell.NavigateTo(card.Target.Page, card.Target.Tab);
    }

    private void SitesList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is SiteSummaryRow site && ViewModel.CanRefresh) ViewModel.ToggleSite(site.Domain);
    }

    private async void TopPagesList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PortfolioPageRow page) await PageDetail.OpenAsync(page.Domain, page.Path);
    }

    private async void OpenPageButton_Click(object sender, RoutedEventArgs e)
    {
        if (Uri.TryCreate(PageDetail.PageUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
        {
            await Windows.System.Launcher.LaunchUriAsync(uri);
        }
    }

    private void OpenSourcesButton_Click(object sender, RoutedEventArgs e) => Shell.NavigateTo("sources", "");

    private void ClosePanelButton_Click(object sender, RoutedEventArgs e) => PageDetail.Close();
}
