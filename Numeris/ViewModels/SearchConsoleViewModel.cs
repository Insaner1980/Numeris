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
using Numeris.Controls;
using Numeris.Helpers;
using Numeris.Models;
using Numeris.Services.Api;
using Numeris.Services.Database.Repositories;
using Numeris.Services.Sync;
using Numeris.Themes;

namespace Numeris.ViewModels;

public sealed partial class SearchConsoleViewModel : ObservableObject, IDisposable
{
    private const string DateFormat = "yyyy-MM-dd";

    private readonly ShellViewModel _shell;
    private int _loadVersion;
    private bool _disposed;
    private readonly SearchConsoleRepository _scRepo;
    private readonly SitemapRepository _sitemapRepo;
    private readonly SearchConsoleSyncService _sync;

    [ObservableProperty] public partial bool IsLoading { get; set; }
    [ObservableProperty] public partial bool IsRefreshing { get; set; }
    [ObservableProperty] public partial string RefreshStatusMessage { get; set; } = "";
    [ObservableProperty] public partial InfoBarSeverity RefreshSeverity { get; set; } = InfoBarSeverity.Informational;
    public bool CanRefresh => !IsLoading && !IsRefreshing && !IsInspectingIndexing;
    public bool HasRefreshStatusMessage => !string.IsNullOrWhiteSpace(RefreshStatusMessage);
    [ObservableProperty] public partial string ActiveTab { get; set; } = "overview";
    [ObservableProperty] public partial string QuerySortBy { get; set; } = "clicks";
    [ObservableProperty] public partial string QueryFilter { get; set; } = "";
    // Overview
    [ObservableProperty] public partial ISeries[] OverviewSeries { get; set; } = Array.Empty<ISeries>();
    [ObservableProperty] public partial Axis[] OverviewXAxes { get; set; } = Array.Empty<Axis>();
    [ObservableProperty] public partial Axis[] OverviewYAxes { get; set; } = Array.Empty<Axis>();
    [ObservableProperty] public partial string TotalClicksText { get; set; } = "—";
    [ObservableProperty] public partial double? ClicksChangePct { get; set; }
    [ObservableProperty] public partial IReadOnlyList<double>? ClicksTrend { get; set; }
    [ObservableProperty] public partial string TotalImpressionsText { get; set; } = "—";
    [ObservableProperty] public partial double? ImpressionsChangePct { get; set; }
    [ObservableProperty] public partial IReadOnlyList<double>? ImpressionsTrend { get; set; }
    [ObservableProperty] public partial string CtrText { get; set; } = "—";
    [ObservableProperty] public partial double? CtrChangePct { get; set; }
    [ObservableProperty] public partial string AvgPositionText { get; set; } = "—";
    [ObservableProperty] public partial double? PositionChangePct { get; set; }
    [ObservableProperty] public partial string CoverageText { get; set; } = "";
    // Queries
    [ObservableProperty] public partial ObservableCollection<SearchQuery> Queries { get; set; } = new();
    private List<SearchQuery> _allQueries = new();
    [ObservableProperty] public partial ObservableCollection<SearchQuery> NewQueries { get; set; } = new();
    // Pages
    [ObservableProperty] public partial ObservableCollection<SearchPageRow> Pages { get; set; } = new();
    [ObservableProperty] public partial ObservableCollection<DecliningPage> DecliningPages { get; set; } = new();
    // Devices
    [ObservableProperty] public partial ISeries[] DevicesSeries { get; set; } = Array.Empty<ISeries>();
    [ObservableProperty] public partial Axis[] DevicesXAxes { get; set; } = Array.Empty<Axis>();
    [ObservableProperty] public partial Axis[] DevicesYAxes { get; set; } = Array.Empty<Axis>();
    [ObservableProperty] public partial List<BarRow> DeviceTotals { get; set; } = new();
    // Indexing
    [ObservableProperty] public partial ObservableCollection<SitemapUrl> SitemapUrls { get; set; } = new();
    [ObservableProperty] public partial string InspectedCountText { get; set; } = DisplayFormat.Missing;
    [ObservableProperty] public partial string IndexedCountText { get; set; } = DisplayFormat.Missing;
    [ObservableProperty] public partial string NotIndexedCountText { get; set; } = DisplayFormat.Missing;
    [ObservableProperty] public partial string IndexingDetailText { get; set; } = "";
    [ObservableProperty] public partial bool IsInspectingIndexing { get; set; }
    public SearchConsoleViewModel(
        ShellViewModel shell,
        SearchConsoleRepository scRepo,
        SitemapRepository sitemapRepo,
        SearchConsoleSyncService sync)
    {
        _shell = shell;
        _scRepo = scRepo;
        _sitemapRepo = sitemapRepo;
        _sync = sync;
        _shell.PropertyChanged += OnShellChanged;
    }

    partial void OnIsLoadingChanged(bool value) => OnPropertyChanged(nameof(CanRefresh));
    partial void OnIsRefreshingChanged(bool value) => OnPropertyChanged(nameof(CanRefresh));
    partial void OnRefreshStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasRefreshStatusMessage));
    partial void OnIsInspectingIndexingChanged(bool value) => OnPropertyChanged(nameof(CanRefresh));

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
    partial void OnQueryFilterChanged(string value) => ApplyQueryFilter();

    [RelayCommand]
    public async Task InspectIndexingAsync()
    {
        if (IsInspectingIndexing)
        {
            return;
        }

        IsInspectingIndexing = true;
        try
        {
            var domain = _shell.SelectedDomain;
            IndexingDetailText = "Inspecting sitemap URLs with Google Search Console...";
            var urls = await _sitemapRepo.ListUrlsAsync(domain);
            var domains = domain == "all"
                ? urls.Where(url => url.RemovedAt is null).Select(url => url.Domain).Distinct().ToArray()
                : new[] { domain };
            if (domains.Length == 0) throw new InvalidOperationException("No sitemap URLs found. Refresh sitemap first.");
            var result = new IndexingInspectionResult { Domain = domain };
            foreach (var site in domains)
            {
                try
                {
                    var progress = new Progress<IndexingInspectionResult>(p =>
                        IndexingDetailText = $"{site}: checked {p.UrlsChecked + p.Errors} of {p.TotalUrls} URLs");
                    var inspected = await _sync.InspectSitemapUrlsAsync(site, progress);
                    result.UrlsChecked += inspected.UrlsChecked;
                    result.Errors += inspected.Errors;
                    result.FirstError ??= inspected.FirstError;
                }
                catch (Exception ex)
                {
                    result.Errors += Math.Max(1, urls.Count(url => url.Domain == site && url.RemovedAt is null));
                    result.FirstError ??= ApiErrorMessage.Sanitize(ex);
                }
            }
            BuildIndexing(await _sitemapRepo.ListUrlsAsync(domain));
            if (result.Errors > 0 && result.UrlsChecked == 0)
                IndexingDetailText = $"Inspection failed for all URLs: {result.FirstError ?? "unknown error"}";
            else if (result.Errors > 0)
                IndexingDetailText = $"Checked {result.UrlsChecked} URLs, {result.Errors} failed";
            else
                IndexingDetailText = $"Checked {result.UrlsChecked} URLs";
            if (result.Errors > 0)
            {
                RefreshSeverity = result.UrlsChecked == 0 ? InfoBarSeverity.Error : InfoBarSeverity.Warning;
                RefreshStatusMessage = IndexingDetailText;
            }
        }
        catch (Exception ex)
        {
            IndexingDetailText = $"Inspection failed: {ApiErrorMessage.Sanitize(ex)}";
            RefreshSeverity = InfoBarSeverity.Error;
            RefreshStatusMessage = IndexingDetailText;
        }
        finally
        {
            IsInspectingIndexing = false;
        }
    }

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
            var startStr = range.Start.ToString(DateFormat, CultureInfo.InvariantCulture);
            var endStr = range.End.ToString(DateFormat, CultureInfo.InvariantCulture);
            var prevStart = range.Start.AddDays(-range.Days).ToString(DateFormat, CultureInfo.InvariantCulture);
            var prevEnd = range.Start.AddDays(-1).ToString(DateFormat, CultureInfo.InvariantCulture);
            var domain = _shell.SelectedDomain;

            var dailyTask = _scRepo.GetSearchDailyAsync(domain, startStr, endStr);
            var previousDailyTask = _scRepo.GetSearchDailyAsync(domain, prevStart, prevEnd);
            var coverageTask = _scRepo.HasCompleteSearchPeriodsAsync(domain, startStr, endStr, prevStart, range.Days);
            var queriesTask = _scRepo.GetQueriesAsync(domain, startStr, endStr, QuerySortBy, 100);
            var pagesTask = _scRepo.GetPagesAsync(domain, startStr, endStr, 50);
            var devicesTask = _scRepo.GetDevicesAsync(domain, startStr, endStr);
            var newQueriesTask = domain == "all"
                ? Task.FromResult(new List<SearchQuery>())
                : _scRepo.GetNewQueriesAsync(domain, startStr, endStr, prevStart, prevEnd, 20);
            var decliningTask = domain == "all"
                ? Task.FromResult(new List<DecliningPage>())
                : _scRepo.GetDecliningPagesAsync(domain, startStr, endStr, prevStart, prevEnd, 10, 5);
            var sitemapTask = _sitemapRepo.ListUrlsAsync(domain);

            await Task.WhenAll(dailyTask, previousDailyTask, coverageTask, queriesTask, pagesTask, devicesTask, newQueriesTask, decliningTask, sitemapTask);
            if (_disposed || loadVersion != _loadVersion) return;

            BuildOverview(await dailyTask, await previousDailyTask, range.Days, await coverageTask);
            _allQueries = await queriesTask;
            ApplyQueryFilter();
            NewQueries.ReplaceWith(await newQueriesTask);
            Pages.ReplaceWith(await pagesTask);
            DecliningPages.ReplaceWith(await decliningTask);
            BuildDevicesChart(await devicesTask);
            BuildIndexing(await sitemapTask);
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
        RefreshStatusMessage = "Refreshing Google Search Console data...";
        try
        {
            var result = await _sync.SyncConfiguredAsync(_shell.SelectedPeriod.Days());
            if (result is null)
            {
                RefreshSeverity = InfoBarSeverity.Warning;
                RefreshStatusMessage = "Connect Google Search Console in Sources first.";
                return;
            }
            await LoadAsync();
            RefreshSeverity = InfoBarSeverity.Success;
            RefreshStatusMessage = $"Search Console updated: {DisplayFormat.Number(result.RecordsUpserted)} rows saved.";

            if (ActiveTab == "indexing")
            {
                await InspectIndexingAsync();
            }
        }
        catch (Exception ex)
        {
            RefreshSeverity = InfoBarSeverity.Error;
            RefreshStatusMessage = $"Refresh failed: {ApiErrorMessage.Sanitize(ex)}. Previously loaded data is still shown.";
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    private void ApplyQueryFilter()
    {
        var filter = QueryFilter.Trim();
        var filtered = string.IsNullOrEmpty(filter)
            ? _allQueries
            : _allQueries.Where(q => q.Query.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
        Queries.ReplaceWith(filtered);
    }

    private void BuildOverview(List<SearchDay> rows, IReadOnlyList<SearchDay> previousRows, int days, bool completeSites)
    {
        var dates = DateSeries.ContinuousDates(rows.Select(row => row.Date));
        var clicks = DateSeries.Align(dates, DateSeries.SumByDate(rows, row => row.Date, row => row.TotalClicks));
        var impressions = DateSeries.Align(dates, DateSeries.SumByDate(rows, row => row.Date, row => row.TotalImpressions));
        OverviewSeries = new ISeries[]
            {
                ChartTheme.CreateLineSeries("Clicks", clicks, ChartPalette.Accent, area: true),
                ChartTheme.CreateLineSeries("Impressions", impressions, ChartPalette.Secondary, area: false, scalesYAt: 1),
            };
        OverviewXAxes = new[] { ChartTheme.StyleXAxis(new Axis { Labels = DateSeries.Labels(dates) }) };
        OverviewYAxes = new[]
        {
            ChartTheme.StyleYAxis(new Axis { MinLimit = 0 }),
            ChartTheme.StyleYAxis(new Axis { MinLimit = 0, Position = LiveChartsCore.Measure.AxisPosition.End, ShowSeparatorLines = false }),
        };

        var current = Totals(rows);
        var previous = Totals(previousRows);
        var currentDays = rows.Select(row => row.Date).Distinct().Count();
        var previousDays = previousRows.Select(row => row.Date).Distinct().Count();
        var hasData = rows.Count > 0;

        TotalClicksText = hasData ? DisplayFormat.Number(current.Clicks) : DisplayFormat.Missing;
        TotalImpressionsText = hasData ? DisplayFormat.Number(current.Impressions) : DisplayFormat.Missing;
        CtrText = current.Impressions > 0 ? DisplayFormat.Percent(current.Ctr) : DisplayFormat.Missing;
        AvgPositionText = current.Impressions > 0 ? DisplayFormat.Decimal(current.Position) : DisplayFormat.Missing;
        ClicksChangePct = PeriodComparison.CompleteChange(previous.Clicks, current.Clicks, previousDays, currentDays, days, completeSites);
        ImpressionsChangePct = PeriodComparison.CompleteChange(previous.Impressions, current.Impressions, previousDays, currentDays, days, completeSites);
        CtrChangePct = PeriodComparison.CompleteChange(previous.Ctr, current.Ctr, previousDays, currentDays, days, completeSites);
        PositionChangePct = PeriodComparison.CompleteChange(previous.Position, current.Position, previousDays, currentDays, days, completeSites);
        ClicksTrend = DateSeries.Trend(clicks);
        ImpressionsTrend = DateSeries.Trend(impressions);
        CoverageText = hasData
            ? $"{currentDays} of {days} days with data, through {DisplayFormat.ShortDate(dates[^1])}"
            : "No Search Console data for this period";
    }

    private static (long Clicks, long Impressions, double Ctr, double Position) Totals(IReadOnlyList<SearchDay> rows)
    {
        var clicks = rows.Sum(r => r.TotalClicks);
        var impressions = rows.Sum(r => r.TotalImpressions);
        var ctr = impressions > 0 ? (double)clicks / impressions : 0;
        var position = impressions > 0 ? rows.Sum(r => r.AvgPosition * r.TotalImpressions) / impressions : 0;
        return (clicks, impressions, ctr, position);
    }

    private void BuildDevicesChart(IReadOnlyList<SearchDeviceDay> rows)
    {
        var dates = DateSeries.ContinuousDates(rows.Select(r => r.Date));
        var devices = rows.GroupBy(r => r.Device)
            .Select(group => (Device: group.Key, Clicks: group.Sum(r => r.Clicks)))
            .OrderByDescending(device => device.Clicks)
            .ToArray();

        DevicesSeries = devices
            .Select((device, index) => (ISeries)ChartTheme.CreateLineSeries(
                DisplayFormat.DeviceLabel(device.Device),
                DateSeries.Align(dates, DateSeries.SumByDate(rows.Where(r => r.Device == device.Device), r => r.Date, r => r.Clicks)),
                ChartPalette.Series(index),
                area: index == 0))
            .ToArray();
        DevicesXAxes = new[] { ChartTheme.StyleXAxis(new Axis { Labels = DateSeries.Labels(dates) }) };
        DevicesYAxes = new[] { ChartTheme.StyleYAxis(new Axis { MinLimit = 0 }) };
        DeviceTotals = devices.Select(device => new BarRow { Label = DisplayFormat.DeviceLabel(device.Device), Value = device.Clicks }).ToList();
    }

    private void BuildIndexing(IReadOnlyList<SitemapUrl> urls)
    {
        var active = urls.Where(u => u.RemovedAt is null).ToList();
        var inspected = active.Count(u => u.HasInspectionData);
        var indexed = active.Count(u => u.HasInspectionData && u.IsIndexed);
        SitemapUrls = new(active);
        InspectedCountText = active.Count == 0 ? DisplayFormat.Missing : DisplayFormat.Number(inspected);
        IndexedCountText = active.Count == 0 ? DisplayFormat.Missing : DisplayFormat.Number(indexed);
        NotIndexedCountText = active.Count == 0 ? DisplayFormat.Missing : DisplayFormat.Number(inspected - indexed);
        IndexingDetailText = active.Count switch
        {
            0 => "No sitemap data. Refresh the sitemap on the Health page.",
            _ when inspected == 0 => "Not inspected yet. Refresh this tab to run URL Inspection.",
            _ => "Based on URL Inspection of sitemap URLs. Search Console's page indexing report is a separate aggregate and can differ.",
        };
    }
}
