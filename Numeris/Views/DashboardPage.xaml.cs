using System.ComponentModel;
using System;
using System.Linq;
using System.Threading.Tasks;
using LiveChartsCore.SkiaSharpView.WinUI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Numeris.Models;
using Numeris.Themes;
using Numeris.ViewModels;
using Numeris.Helpers;

namespace Numeris.Views;

public sealed partial class DashboardPage : Page
{
    public DashboardViewModel ViewModel { get; }
    public PageDetailViewModel PageDetail { get; }
    public ShellViewModel Shell { get; }
    public AiAnalysisViewModel Analysis { get; }
    private Control? _analysisTrigger;
    private (string Domain, string Path)? _analysisPage;

    private CartesianChart? _trafficChart;
    private CartesianChart? _searchChart;
    private CartesianChart? _pageChart;
    private bool _wiringUi;

    public DashboardPage()
    {
        ViewModel = App.Services.GetRequiredService<DashboardViewModel>();
        PageDetail = App.Services.GetRequiredService<PageDetailViewModel>();
        Shell = App.Services.GetRequiredService<ShellViewModel>();
        Analysis = App.Services.GetRequiredService<AiAnalysisViewModel>();
        InitializeComponent();
        AnalysisPanel.Attach(Analysis);
        RootGrid.SizeChanged += (_, _) => AnalysisPanel.Width = Math.Max(0, Math.Min(ThemeResources.Double("AiPanelPreferredWidth", 560), RootGrid.ActualWidth - (RootGrid.ActualWidth < 640 ? 16 : 32)));
        RootGrid.SizeChanged += (_, _) => AnalysisPanel.Margin = new Thickness(RootGrid.ActualWidth < 640 ? 8 : 16);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _trafficChart ??= ChartTheme.AttachChart(TrafficChartHost, bars: false);
        _searchChart ??= ChartTheme.AttachChart(SearchChartHost, bars: false);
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
        ApplySearchChart();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= OnViewModelChanged;
        PageDetail.PropertyChanged -= OnPageDetailChanged;
        Shell.PropertyChanged -= OnShellChanged;
        ViewModel.Dispose();
        PageDetail.Dispose();
        AnalysisPanel.Detach();
        Analysis.Dispose();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(DashboardViewModel.SearchSeries):
            case nameof(DashboardViewModel.SearchXAxes):
            case nameof(DashboardViewModel.SearchYAxes):
                ApplySearchChart();
                break;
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
        if (e.PropertyName is nameof(ShellViewModel.SelectedDomain) or nameof(ShellViewModel.SelectedPeriod)) Analysis.MarkStale();
        if (e.PropertyName != nameof(ShellViewModel.SelectedDomain) || Equals(DomainCombo.SelectedItem, Shell.SelectedDomain)) return;
        _wiringUi = true;
        DomainCombo.SelectedItem = Shell.SelectedDomain;
        _wiringUi = false;
    }

    private void ApplyTrafficChart()
        => ChartTheme.ApplyData(_trafficChart, ViewModel.TrafficSeries, ViewModel.TrafficXAxes, ViewModel.TrafficYAxes);

    private void ApplySearchChart()
        => ChartTheme.ApplyData(_searchChart, ViewModel.SearchSeries, ViewModel.SearchXAxes, ViewModel.SearchYAxes, "No Google or Bing clicks in this period");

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
        Analysis.MarkStale();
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
        Analysis.Close();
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

    private async Task OpenAnalysisAsync(AiFeature feature, object sender, string? metric = null, string? finding = null)
    {
        _analysisTrigger = sender as Control;
        _analysisPage = feature == AiFeature.Page ? (PageDetail.Domain, PageDetail.Path) : null;
        var range = Shell.SelectedPeriod.ToDateRange();
        var selectedDomains = Shell.SelectedDomain == "all" ? Shell.AvailableDomains.Where(d => d != "all").ToArray() : [Shell.SelectedDomain];
        var domains = _analysisPage.HasValue ? [_analysisPage.Value.Domain] : selectedDomains;
        var request = new AiRequest(feature, new AiScope(domains, _analysisPage?.Path, range.Start, range.End, range.Start.AddDays(-range.Days), range.Start.AddDays(-1)), metric, finding);
        PageDetail.Close();
        await Analysis.OpenAsync(request);
        AnalysisPanel.FocusPanel();
    }
    private async void AiBriefing_Click(object sender, RoutedEventArgs e) => await OpenAnalysisAsync(AiFeature.Briefing, sender);
    private async void AnalyzePage_Click(object sender, RoutedEventArgs e) => await OpenAnalysisAsync(AiFeature.Page, sender);
    private async void ExplainMetric_Click(object sender, RoutedEventArgs e) => await OpenAnalysisAsync(AiFeature.Change, sender, (sender as FrameworkElement)?.Tag as string);
    private async void ExplainFinding_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is InsightCard card) await OpenAnalysisAsync(AiFeature.Change, sender, finding: card.Priority.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
    private void Analysis_Close(object? sender, EventArgs e) { Analysis.Close(); _analysisTrigger?.Focus(FocusState.Programmatic); }
    private async void Analysis_Back(object? sender, EventArgs e)
    {
        Analysis.Close();
        if (_analysisPage is { } page) await PageDetail.OpenAsync(page.Domain, page.Path);
        ClosePanelButton.Focus(FocusState.Programmatic);
    }
    private async void Analysis_Evidence(object? sender, Numeris.Controls.AiEvidenceEventArgs e)
    {
        var fact = e.Fact;
        if (fact.Target.Path is not null && fact.Target.Page == "dashboard")
        { Analysis.Close(); await PageDetail.OpenAsync(fact.Target.Domain, fact.Target.Path); return; }
        var range = Shell.SelectedPeriod.ToDateRange();
        if (Analysis.Request is { } request && (range.Start != request.Scope.Start || range.End != request.Scope.End))
        { Analysis.Status = "The source report uses a different available date selection. The captured evidence remains above."; return; }
        Shell.SelectedDomain = fact.Target.Domain;
        Shell.NavigateTo(fact.Target.Page, fact.Target.Tab);
    }
}
