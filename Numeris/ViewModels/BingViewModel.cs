using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using Microsoft.UI.Xaml.Controls;
using Numeris.Helpers;
using Numeris.Models;
using Numeris.Services.Api;
using Numeris.Services.Database.Repositories;
using Numeris.Services.Sync;
using Numeris.Themes;

namespace Numeris.ViewModels;

public sealed partial class BingViewModel : ObservableObject, IDisposable
{
    private const string DateFormat = "yyyy-MM-dd";

    private readonly ShellViewModel _shell;
    private int _loadVersion;
    private bool _disposed;
    private readonly BingRepository _bingRepo;
    private readonly BingWebmasterSyncService _sync;

    [ObservableProperty] public partial bool IsLoading { get; set; }
    [ObservableProperty] public partial bool IsRefreshing { get; set; }
    [ObservableProperty] public partial string RefreshStatusMessage { get; set; } = "";
    [ObservableProperty] public partial InfoBarSeverity RefreshSeverity { get; set; } = InfoBarSeverity.Informational;
    public bool CanRefresh => !IsLoading && !IsRefreshing;
    public bool HasRefreshStatusMessage => !string.IsNullOrWhiteSpace(RefreshStatusMessage);
    [ObservableProperty] public partial string ActiveTab { get; set; } = "overview";
    [ObservableProperty] public partial string QuerySortBy { get; set; } = "clicks";
    [ObservableProperty] public partial ISeries[] TrafficSeries { get; set; } = Array.Empty<ISeries>();
    [ObservableProperty] public partial Axis[] TrafficXAxes { get; set; } = Array.Empty<Axis>();
    [ObservableProperty] public partial Axis[] TrafficYAxes { get; set; } = Array.Empty<Axis>();
    [ObservableProperty] public partial string TotalClicksText { get; set; } = "—";
    [ObservableProperty] public partial double? ClicksChangePct { get; set; }
    [ObservableProperty] public partial IReadOnlyList<double>? ClicksTrend { get; set; }
    [ObservableProperty] public partial string TotalImpressionsText { get; set; } = "—";
    [ObservableProperty] public partial double? ImpressionsChangePct { get; set; }
    [ObservableProperty] public partial IReadOnlyList<double>? ImpressionsTrend { get; set; }
    [ObservableProperty] public partial string CtrText { get; set; } = "—";
    [ObservableProperty] public partial double? CtrChangePct { get; set; }
    [ObservableProperty] public partial string CoverageText { get; set; } = "";
    [ObservableProperty] public partial ObservableCollection<BingQueryRow> Queries { get; set; } = new();
    [ObservableProperty] public partial ObservableCollection<BingPageRow> Pages { get; set; } = new();
    [ObservableProperty] public partial ObservableCollection<BingRawMethodSummary> CrawlSummaries { get; set; } = new();
    [ObservableProperty] public partial ObservableCollection<BingRawItem> CrawlIssues { get; set; } = new();

    public BingViewModel(ShellViewModel shell, BingRepository bingRepo, BingWebmasterSyncService sync)
    {
        _shell = shell;
        _bingRepo = bingRepo;
        _sync = sync;
        _shell.PropertyChanged += OnShellChanged;
    }

    partial void OnIsLoadingChanged(bool value) => OnPropertyChanged(nameof(CanRefresh));
    partial void OnIsRefreshingChanged(bool value) => OnPropertyChanged(nameof(CanRefresh));
    partial void OnRefreshStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasRefreshStatusMessage));

    public void Dispose()
    {
        _disposed = true;
        _loadVersion++;
        _shell.PropertyChanged -= OnShellChanged;
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellViewModel.SelectedPeriod) or nameof(ShellViewModel.SelectedDomain))
        {
            _ = LoadFromShellAsync();
        }
    }

    partial void OnQuerySortByChanged(string value) => _ = LoadFromShellAsync();

    private async Task LoadFromShellAsync()
    {
        var loadVersion = _loadVersion + 1;
        try { await LoadAsync(); }
        catch (Exception ex)
        {
            if (_disposed || loadVersion != _loadVersion) return;
            RefreshSeverity = InfoBarSeverity.Error;
            RefreshStatusMessage = $"Load failed: {ApiErrorMessage.Sanitize(ex)}. Previously loaded data is still shown.";
        }
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (_disposed) return;
        var loadVersion = ++_loadVersion;
        IsLoading = true;
        try
        {
            var range = _shell.SelectedPeriod.ToDateRange();
            var start = range.Start.ToString(DateFormat, CultureInfo.InvariantCulture);
            var end = range.End.ToString(DateFormat, CultureInfo.InvariantCulture);
            var prevStart = range.Start.AddDays(-range.Days).ToString(DateFormat, CultureInfo.InvariantCulture);
            var prevEnd = range.Start.AddDays(-1).ToString(DateFormat, CultureInfo.InvariantCulture);
            var siteUrl = SelectedBingSiteUrl();

            var trafficTask = _bingRepo.GetTrafficDailyAsync(siteUrl, start, end);
            var previousTrafficTask = _bingRepo.GetTrafficDailyAsync(siteUrl, prevStart, prevEnd);
            var coverageTask = _bingRepo.HasCompleteTrafficPeriodsAsync(siteUrl, start, end, prevStart, range.Days);
            var queriesTask = _bingRepo.GetQueriesAsync(siteUrl, start, end, QuerySortBy, 100);
            var pagesTask = _bingRepo.GetPagesAsync(siteUrl, start, end, 50);
            var summariesTask = _bingRepo.GetRawMethodSummaryAsync(siteUrl);
            var issuesTask = _bingRepo.GetCrawlIssueItemsAsync(siteUrl, 50);

            await Task.WhenAll(trafficTask, previousTrafficTask, coverageTask, queriesTask, pagesTask, summariesTask, issuesTask);
            if (_disposed || loadVersion != _loadVersion) return;

            BuildTraffic(await trafficTask, await previousTrafficTask, range.Days, await coverageTask);
            Queries.ReplaceWith(await queriesTask);
            Pages.ReplaceWith(await pagesTask);
            CrawlSummaries.ReplaceWith(await summariesTask);
            CrawlIssues.ReplaceWith(await issuesTask);
        }
        finally
        {
            if (!_disposed && loadVersion == _loadVersion) IsLoading = false;
        }
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (!CanRefresh)
        {
            return;
        }

        IsRefreshing = true;
        RefreshSeverity = InfoBarSeverity.Informational;
        RefreshStatusMessage = "Refreshing Bing data for all configured sites...";
        try
        {
            var result = await _sync.SyncConfiguredAsync();
            if (result is null)
            {
                RefreshSeverity = InfoBarSeverity.Warning;
                RefreshStatusMessage = "Configure Bing in Sources first.";
                return;
            }
            await LoadAsync();
            RefreshSeverity = result.SitesSynced == 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success;
            RefreshStatusMessage = result.SitesSynced == 0
                ? "No active Bing sites. Add a site in Sources first."
                : $"Updated {result.SitesSynced} site(s): {result.RankRows} traffic rows, {result.QueryRows} queries and {result.PageRows} pages.";
        }
        catch (Exception ex)
        {
            RefreshSeverity = InfoBarSeverity.Error;
            RefreshStatusMessage = $"Refresh failed: {ApiErrorMessage.Sanitize(ex)}";
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    private void BuildTraffic(List<BingTrafficDay> rows, IReadOnlyList<BingTrafficDay> previousRows, int days, bool completeSites)
    {
        var clicks = rows.Sum(r => r.Clicks);
        var impressions = rows.Sum(r => r.Impressions);
        var previousClicks = previousRows.Sum(r => r.Clicks);
        var previousImpressions = previousRows.Sum(r => r.Impressions);
        var currentDays = rows.Select(r => r.Date).Distinct().Count();
        var previousDays = previousRows.Select(r => r.Date).Distinct().Count();
        var ctr = impressions > 0 ? (double)clicks / impressions : 0;
        var previousCtr = previousImpressions > 0 ? (double)previousClicks / previousImpressions : 0;

        TotalClicksText = rows.Count > 0 ? DisplayFormat.Number(clicks) : DisplayFormat.Missing;
        TotalImpressionsText = rows.Count > 0 ? DisplayFormat.Number(impressions) : DisplayFormat.Missing;
        CtrText = impressions > 0 ? DisplayFormat.Percent(ctr) : DisplayFormat.Missing;
        ClicksChangePct = PeriodComparison.CompleteChange(previousClicks, clicks, previousDays, currentDays, days, completeSites);
        ImpressionsChangePct = PeriodComparison.CompleteChange(previousImpressions, impressions, previousDays, currentDays, days, completeSites);
        CtrChangePct = PeriodComparison.CompleteChange(previousCtr, ctr, previousDays, currentDays, days, completeSites);

        var dates = DateSeries.ContinuousDates(rows.Select(r => r.Date));
        var dailyClicks = DateSeries.Align(dates, DateSeries.SumByDate(rows, r => r.Date, r => r.Clicks));
        var dailyImpressions = DateSeries.Align(dates, DateSeries.SumByDate(rows, r => r.Date, r => r.Impressions));
        ClicksTrend = DateSeries.Trend(dailyClicks);
        ImpressionsTrend = DateSeries.Trend(dailyImpressions);
        CoverageText = rows.Count > 0
            ? $"{currentDays} of {days} days with data, through {DisplayFormat.ShortDate(dates[^1])}"
            : "No Bing data for this period";

        TrafficSeries = new ISeries[]
            {
                ChartTheme.CreateLineSeries("Clicks", dailyClicks, ChartPalette.Accent, area: true),
                ChartTheme.CreateLineSeries("Impressions", dailyImpressions, ChartPalette.Secondary, area: false, scalesYAt: 1),
            };
        TrafficXAxes = new[] { ChartTheme.StyleXAxis(new Axis { Labels = DateSeries.Labels(dates) }) };
        TrafficYAxes = new[]
        {
            ChartTheme.StyleYAxis(new Axis { MinLimit = 0 }),
            ChartTheme.StyleYAxis(new Axis { MinLimit = 0, Position = LiveChartsCore.Measure.AxisPosition.End, ShowSeparatorLines = false }),
        };
    }

    private string SelectedBingSiteUrl()
        => _shell.SelectedDomain == "all" ? "all" : SiteIdentity.NormalizeHomePageUrl(_shell.SelectedDomain);
}
