using System;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Numeris.Helpers;
using Numeris.Models;
using Numeris.Services.Database.Repositories;
using Numeris.Services.Api;
using Numeris.Services.Insights;
using Numeris.Services.Sync;
using Numeris.Themes;

namespace Numeris.ViewModels;

/// <summary>
/// Overview on portfolio-näkymä: kaikkien sivustojen kävijät ja vertailujakso, huomiolista,
/// sivustokohtainen taulukko ja parhaat sivut lähteiden yli. Sivun yksityiskohdat ovat <see cref="PageDetailViewModel"/>issa.
/// </summary>
public sealed partial class DashboardViewModel : ObservableObject, IDisposable
{
    private const string NotSyncedText = "Not synced yet";
    private const int TopPageLimit = 10;
    private const string IsoDate = "yyyy-MM-dd";

    private readonly ShellViewModel _shell;
    private int _loadVersion;
    private bool _disposed;
    private readonly SummaryRepository _summaryRepo;
    private readonly CloudflareRepository _cfRepo;
    private readonly SitemapRepository _sitemapRepo;
    private readonly HealthRepository _healthRepo;
    private readonly PortfolioRepository _portfolioRepo;
    private readonly SearchConsoleRepository _searchRepo;
    private readonly BingRepository _bingRepo;
    private readonly InsightMetricsRepository _insightMetricsRepo;
    private readonly CloudflareSyncService _cloudflareSync;
    private readonly SearchConsoleSyncService _searchSync;
    private readonly BingWebmasterSyncService _bingSync;
    private readonly PerformanceSyncService _performanceSync;

    [ObservableProperty] public partial bool IsLoading { get; set; } = true;
    [ObservableProperty] public partial bool IsRefreshing { get; set; }
    [ObservableProperty] public partial string RefreshStatusMessage { get; set; } = "";
    [ObservableProperty] public partial InfoBarSeverity RefreshSeverity { get; set; } = InfoBarSeverity.Informational;
    public bool CanRefresh => !IsLoading && !IsRefreshing;
    public bool HasRefreshStatusMessage => !string.IsNullOrWhiteSpace(RefreshStatusMessage);
    [ObservableProperty] public partial string LastSyncText { get; set; } = NotSyncedText;
    /// <summary>Ensikäynnistys: mitään ei ole synkronoitu eikä dataa ole, joten Overview näyttää tervetulonäkymän.</summary>
    [ObservableProperty] public partial bool IsFirstRun { get; set; }
    public bool HasReportContent => !IsFirstRun;

    public ObservableCollection<InsightCard> Insights { get; } = new();
    [ObservableProperty] public partial string InsightsSummaryText { get; set; } = "Connect or refresh sources to generate insights.";
    public bool HasInsightRows => Insights.Count > 0;
    public string AttentionCountText => Insights.Count == 1 ? "1 item" : $"{Insights.Count} items";

    [ObservableProperty] public partial string VisitorsLabel { get; set; } = "Visitors";
    [ObservableProperty] public partial string VisitorsTotal { get; set; } = DisplayFormat.Missing;
    [ObservableProperty] public partial double? VisitorsChangePct { get; set; }
    public double VisitorsChangeValue => VisitorsChangePct ?? 0;
    public Visibility VisitorsChangeVisibility => VisitorsChangePct.HasValue ? Visibility.Visible : Visibility.Collapsed;
    [ObservableProperty] public partial string VisitorsDetail { get; set; } = "";
    [ObservableProperty] public partial ISeries[] TrafficSeries { get; set; } = Array.Empty<ISeries>();
    [ObservableProperty] public partial Axis[] TrafficXAxes { get; set; } = Array.Empty<Axis>();
    [ObservableProperty] public partial Axis[] TrafficYAxes { get; set; } = Array.Empty<Axis>();

    [ObservableProperty] public partial string SearchClicksTotal { get; set; } = DisplayFormat.Missing;
    [ObservableProperty] public partial string SearchClicksDetail { get; set; } = "";
    [ObservableProperty] public partial ISeries[] SearchSeries { get; set; } = Array.Empty<ISeries>();
    [ObservableProperty] public partial Axis[] SearchXAxes { get; set; } = Array.Empty<Axis>();
    [ObservableProperty] public partial Axis[] SearchYAxes { get; set; } = Array.Empty<Axis>();
    [ObservableProperty] public partial string IndexedShare { get; set; } = DisplayFormat.Missing;
    [ObservableProperty] public partial string IndexedDetail { get; set; } = "";
    [ObservableProperty] public partial string UptimeShare { get; set; } = DisplayFormat.Missing;
    [ObservableProperty] public partial string UptimeDetail { get; set; } = "";

    public ObservableCollection<SiteSummaryRow> Sites { get; } = new();
    [ObservableProperty] public partial string SitesSubtitle { get; set; } = "";
    public ObservableCollection<PortfolioPageRow> TopPages { get; } = new();
    [ObservableProperty] public partial string TopPagesTitle { get; set; } = "Top pages across all sites";

    [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
    public DashboardViewModel(
        ShellViewModel shell,
        SummaryRepository summaryRepo,
        CloudflareRepository cfRepo,
        SitemapRepository sitemapRepo,
        HealthRepository healthRepo,
        PortfolioRepository portfolioRepo,
        InsightMetricsRepository insightMetricsRepo,
        CloudflareSyncService cloudflareSync,
        SearchConsoleSyncService searchSync,
        BingWebmasterSyncService bingSync,
        PerformanceSyncService performanceSync,
        SearchConsoleRepository searchRepo,
        BingRepository bingRepo)
    {
        _shell = shell;
        _summaryRepo = summaryRepo;
        _cfRepo = cfRepo;
        _sitemapRepo = sitemapRepo;
        _healthRepo = healthRepo;
        _portfolioRepo = portfolioRepo;
        _searchRepo = searchRepo;
        _bingRepo = bingRepo;
        _insightMetricsRepo = insightMetricsRepo;
        _cloudflareSync = cloudflareSync;
        _searchSync = searchSync;
        _bingSync = bingSync;
        _performanceSync = performanceSync;
        _shell.PropertyChanged += OnShellChanged;
    }

    partial void OnIsLoadingChanged(bool value) => OnPropertyChanged(nameof(CanRefresh));
    partial void OnIsRefreshingChanged(bool value) => OnPropertyChanged(nameof(CanRefresh));
    partial void OnRefreshStatusMessageChanged(string value) => OnPropertyChanged(nameof(HasRefreshStatusMessage));
    partial void OnIsFirstRunChanged(bool value) => OnPropertyChanged(nameof(HasReportContent));

    partial void OnVisitorsChangePctChanged(double? value)
    {
        OnPropertyChanged(nameof(VisitorsChangeValue));
        OnPropertyChanged(nameof(VisitorsChangeVisibility));
    }

    public void Dispose()
    {
        _disposed = true;
        _loadVersion++;
        _shell.PropertyChanged -= OnShellChanged;
    }

    /// <summary>Sivuston rivin valinta rajaa Overview'n siihen; saman rivin uusi valinta palaa kaikkiin sivustoihin.</summary>
    public void ToggleSite(string domain)
        => _shell.SelectedDomain = _shell.SelectedDomain == domain ? "all" : domain;

    private void OnShellChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellViewModel.SelectedPeriod) or nameof(ShellViewModel.SelectedDomain))
        {
            _ = LoadFromShellAsync();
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
            var startStr = range.Start.ToString(IsoDate, CultureInfo.InvariantCulture);
            var endStr = range.End.ToString(IsoDate, CultureInfo.InvariantCulture);
            var previousStart = range.Start.AddDays(-range.Days);
            var previousStartStr = previousStart.ToString(IsoDate, CultureInfo.InvariantCulture);
            var previousEndStr = range.Start.AddDays(-1).ToString(IsoDate, CultureInfo.InvariantCulture);
            var domain = _shell.SelectedDomain;
            var sites = _shell.AvailableDomains.Where(site => site != "all").ToArray();
            var scope = domain == "all" ? sites : new[] { domain };

            var summaryTask = _summaryRepo.GetSummaryAsync(domain, range.Days);
            var bingSummaryTask = _summaryRepo.GetBingOverviewAsync(domain, range.Days);
            var lastSyncTask = _summaryRepo.GetLatestSyncAsync();
            var trafficTask = _cfRepo.GetTrafficDailyAsync(domain, startStr, endStr);
            var previousTrafficTask = _cfRepo.GetTrafficDailyAsync(domain, previousStartStr, previousEndStr);
            var googleTrafficTask = _searchRepo.GetSearchDailyAsync(domain, startStr, endStr);
            var bingTrafficTask = _bingRepo.GetTrafficDailyAsync(domain, startStr, endStr);
            var sitemapTask = _sitemapRepo.ListUrlsAsync(domain);
            var uptimeTask = Task.WhenAll(scope.Select(_healthRepo.GetUptimeStatusAsync));
            var topPagesTask = _portfolioRepo.GetTopPagesAsync(domain, startStr, endStr, TopPageLimit);
            var insightsTask = _insightMetricsRepo.GetInsightMetricsAsync(domain, range.Days);
            var siteRowsTask = Task.WhenAll(sites.Select(site => LoadSiteRowAsync(site, range.Days, startStr, endStr, site == domain)));

            await Task.WhenAll(summaryTask, bingSummaryTask, lastSyncTask, trafficTask, previousTrafficTask, sitemapTask,
                uptimeTask, topPagesTask, insightsTask, siteRowsTask, googleTrafficTask, bingTrafficTask);
            if (_disposed || loadVersion != _loadVersion) return;

            var summary = await summaryTask;
            var bingSummary = await bingSummaryTask;
            var sitemap = await sitemapTask;

            VisitorsLabel = "Visitors";
            VisitorsTotal = summary.VisitorsDays > 0 ? DisplayFormat.Number(summary.VisitorsTotal) : DisplayFormat.Missing;
            VisitorsChangePct = summary.VisitorsChangePct;
            VisitorsDetail = DataDetail("Cloudflare", summary.VisitorsDays, range.Days, summary.VisitorsLatestDate);
            BuildTrafficChart(await trafficTask, await previousTrafficTask, _shell.SelectedPeriod == Period.All ? null : range, range.Days);
            BuildSearchChart(await googleTrafficTask, await bingTrafficTask, _shell.SelectedPeriod == Period.All ? null : range);

            var hasSearch = summary.ClicksDays > 0 || bingSummary.Days > 0;
            SearchClicksTotal = hasSearch ? DisplayFormat.Number(summary.ClicksTotal + bingSummary.Clicks) : DisplayFormat.Missing;
            SearchClicksDetail = hasSearch
                ? $"Google {DisplayFormat.Number(summary.ClicksTotal)}, Bing {DisplayFormat.Number(bingSummary.Clicks)}"
                : "No Google or Bing data for this period";
            ApplyIndexing(sitemap);
            ApplyUptime((await uptimeTask).SelectMany(rows => rows).ToList());

            var lastSync = await lastSyncTask;
            LastSyncText = string.IsNullOrWhiteSpace(lastSync) ? NotSyncedText : $"Updated {DisplayFormat.Relative(lastSync)}";
            var topPages = await topPagesTask;
            IsFirstRun = string.IsNullOrWhiteSpace(lastSync) && summary.VisitorsDays == 0 && !hasSearch && topPages.Count == 0;
            SitesSubtitle = $"{_shell.SelectedPeriod.DisplayLabel()}, change compared with the previous period";
            Sites.ReplaceWith((await siteRowsTask).OrderByDescending(row => row.Visitors).ThenBy(row => row.Domain, StringComparer.Ordinal));
            TopPagesTitle = domain == "all" ? "Top pages across all sites" : $"Top pages on {domain}";
            TopPages.ReplaceWith(WithIndexStatus(topPages, sitemap));
            ApplyInsights(await insightsTask);
        }
        finally
        {
            if (!_disposed && loadVersion == _loadVersion) IsLoading = false;
        }
    }

    private async Task<SiteSummaryRow> LoadSiteRowAsync(string site, int days, string start, string end, bool selected)
    {
        var summaryTask = _summaryRepo.GetSummaryAsync(site, days);
        var bingTask = _summaryRepo.GetBingOverviewAsync(site, days);
        var vitalsTask = _summaryRepo.GetWebVitalsOverviewAsync(site);
        var pageSpeedTask = _summaryRepo.GetPageSpeedOverviewAsync(site);
        var uptimeTask = _healthRepo.GetUptimeStatusAsync(site);
        var trafficTask = _cfRepo.GetTrafficDailyAsync(site, start, end);
        await Task.WhenAll(summaryTask, bingTask, vitalsTask, pageSpeedTask, uptimeTask, trafficTask);

        var summary = await summaryTask;
        var bing = await bingTask;
        var vitals = await vitalsTask;
        var pageSpeed = await pageSpeedTask;
        var uptime = (await uptimeTask).FirstOrDefault(row => !string.IsNullOrWhiteSpace(row.LastCheckedAt));
        return new SiteSummaryRow
        {
            Domain = site,
            Visitors = summary.VisitorsTotal,
            HasVisitors = summary.VisitorsDays > 0,
            Trend = DailyTrend(await trafficTask, row => row.Date, row => row.UniqueVisitors),
            ChangePct = summary.VisitorsChangePct,
            GoogleClicksText = summary.ClicksDays > 0 ? DisplayFormat.Number(summary.ClicksTotal) : DisplayFormat.Missing,
            BingClicksText = bing.Days > 0 ? DisplayFormat.Number(bing.Clicks) : DisplayFormat.Missing,
            VitalsStatus = vitals.Status == "No data" ? "" : DisplayFormat.VitalsStatus(vitals.Status),
            PageSpeedText = pageSpeed.MobilePerformanceScore.HasValue
                ? DisplayFormat.Number(pageSpeed.MobilePerformanceScore.Value * 100.0)
                : DisplayFormat.Missing,
            UptimeText = uptime is null ? DisplayFormat.Missing : DisplayFormat.PercentValue(uptime.UptimePct),
            IsSelected = selected,
        };
    }

    private void ApplyIndexing(IReadOnlyList<SitemapUrl> sitemap)
    {
        var active = sitemap.Where(url => url.RemovedAt is null).ToList();
        var inspected = active.Count(url => url.HasInspectionData);
        var indexed = active.Count(url => url.IsIndexed);
        IndexedShare = inspected == 0 ? DisplayFormat.Missing : DisplayFormat.Share(indexed, inspected);
        if (active.Count == 0) IndexedDetail = "No sitemap URLs stored";
        else if (inspected == 0) IndexedDetail = $"{DisplayFormat.Number(active.Count)} sitemap URLs, not inspected yet";
        else IndexedDetail = $"{DisplayFormat.Number(indexed)} of {DisplayFormat.Number(inspected)} inspected sitemap URLs";
    }

    private void ApplyUptime(IReadOnlyList<UptimeDomainStatus> statuses)
    {
        var checkedSites = statuses.Where(status => !string.IsNullOrWhiteSpace(status.LastCheckedAt)).ToList();
        if (checkedSites.Count == 0)
        {
            UptimeShare = DisplayFormat.Missing;
            UptimeDetail = "No uptime checks yet";
            return;
        }

        UptimeShare = DisplayFormat.PercentValue(checkedSites.Average(status => status.UptimePct));
        var incidents = checkedSites.Sum(status => status.Incidents);
        UptimeDetail = incidents switch
        {
            0 => "No failed probes recorded",
            1 => "1 failed probe recorded",
            _ => $"{DisplayFormat.Number(incidents)} failed probes recorded",
        };
    }

    /// <summary>Indeksointitila tulee sitemapin URL Inspection -tuloksista samalla sivupolkuavaimella.</summary>
    private static IEnumerable<PortfolioPageRow> WithIndexStatus(IEnumerable<PortfolioPageRow> pages, IReadOnlyList<SitemapUrl> sitemap)
    {
        var statuses = sitemap
            .Where(url => url.RemovedAt is null)
            .GroupBy(url => (url.Domain, Path: SiteIdentity.PagePath(url.Url)))
            .ToDictionary(group => group.Key, group => group.First().IndexingStatusText);
        foreach (var page in pages)
        {
            page.IndexStatus = statuses.TryGetValue((page.Domain, page.Path), out var status) ? status : "";
            yield return page;
        }
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (!CanRefresh) return;
        IsRefreshing = true;
        RefreshSeverity = InfoBarSeverity.Informational;
        var updated = new List<string>();
        var missing = new List<string>();
        var failures = new List<string>();
        var warnings = new List<string>();
        try
        {
            var domain = _shell.SelectedDomain;
            var days = _shell.SelectedPeriod.Days();
            await SyncSourceAsync("Cloudflare", async () => (await _cloudflareSync.SyncConfiguredAsync(domain, days)).Count > 0);
            await SyncSourceAsync("Google Search", async () => await _searchSync.SyncConfiguredAsync(days) is not null);
            await SyncSourceAsync("Bing", async () => await _bingSync.SyncConfiguredAsync() is not null);
            await RefreshPerformanceAsync(updated, missing, failures, warnings);

            if (updated.Count > 0) await LoadAsync();
            ApplyRefreshResult(updated, missing, failures, warnings);
        }
        catch (Exception ex)
        {
            RefreshSeverity = InfoBarSeverity.Error;
            RefreshStatusMessage = $"Refresh failed: {ApiErrorMessage.Sanitize(ex)}. Stored data is shown.";
        }
        finally
        {
            IsRefreshing = false;
        }

        async Task SyncSourceAsync(string name, Func<Task<bool>> sync)
        {
            RefreshStatusMessage = $"Refreshing {name}...";
            try
            {
                if (await sync()) updated.Add(name);
                else missing.Add(name);
            }
            catch (Exception ex)
            {
                failures.Add($"{name}: {ApiErrorMessage.Sanitize(ex)}");
            }
        }
    }

    private void ApplyRefreshResult(List<string> updated, List<string> missing, List<string> failures, List<string> warnings)
    {
        if (failures.Count > 0 && updated.Count == 0) RefreshSeverity = InfoBarSeverity.Error;
        else if (failures.Count > 0 || missing.Count > 0 || warnings.Count > 0) RefreshSeverity = InfoBarSeverity.Warning;
        else RefreshSeverity = InfoBarSeverity.Success;
        RefreshStatusMessage = updated.Count > 0 ? $"Updated: {string.Join(", ", updated)}." : "No sources were updated.";
        if (missing.Count > 0) RefreshStatusMessage += $" Configure {string.Join(", ", missing)} in Sources.";
        if (warnings.Count > 0) RefreshStatusMessage += " " + string.Join("; ", warnings) + ". Stored data is shown.";
        if (failures.Count > 0) RefreshStatusMessage += " Refresh failed: " + string.Join("; ", failures) + ". Stored data is shown.";
    }

    private async Task RefreshPerformanceAsync(List<string> updated, List<string> missing, List<string> failures, List<string> warnings)
    {
        RefreshStatusMessage = "Refreshing Performance...";
        try
        {
            var result = await _performanceSync.SyncConfiguredAsync();
            if (result is null)
            {
                missing.Add("Performance");
            }
            else
            {
                if (result.PageSpeedErrors > 0) failures.Add($"Performance: {result.PageSpeedErrors} PageSpeed request(s) failed");
                if (result.CruxSkipped > 0) warnings.Add($"Performance: {result.CruxSkipped} CrUX target/form-factor request(s) had no field data");
                if (result.CruxMetricPoints > 0 || result.PageSpeedRuns > 0) updated.Add("Performance");
                else warnings.Add("Performance: no new reports were stored");
            }
        }
        catch (Exception ex)
        {
            failures.Add($"Performance: {ApiErrorMessage.Sanitize(ex)}");
        }
    }

    private static string DataDetail(string source, int storedDays, int requestedDays, string latestDate)
        => storedDays == 0 ? $"No {source} data for this period"
            : $"{storedDays} of {requestedDays} days, through {DisplayFormat.ShortDate(latestDate)}";

    private static double[] DailyTrend<TRow>(IEnumerable<TRow> rows, Func<TRow, string> date, Func<TRow, long> value)
    {
        var totals = DateSeries.SumByDate(rows, date, value);
        return DateSeries.Trend(DateSeries.Align(DateSeries.ContinuousDates(totals.Keys), totals));
    }

    private void ApplyInsights(InsightMetrics insightMetrics)
    {
        var rows = InsightEngine.Generate(insightMetrics);
        Insights.ReplaceWith(rows);
        InsightsSummaryText = rows.Count == 0
            ? InsightEngine.GetEmptyStateText(insightMetrics)
            : "";
        OnPropertyChanged(nameof(HasInsightRows));
        OnPropertyChanged(nameof(AttentionCountText));
    }

    /// <summary>Kävijät nykyiseltä jaksolta ja edellinen jakso samoille päiville siirrettynä katkoviivaksi.</summary>
    private void BuildTrafficChart(List<TrafficDay> rows, List<TrafficDay> previousRows, DateRange? range, int days)
    {
        var dates = range is { } selected
            ? DateSeries.ContinuousDates([selected.Start.ToString(IsoDate, CultureInfo.InvariantCulture), selected.End.ToString(IsoDate, CultureInfo.InvariantCulture)])
            : DateSeries.ContinuousDates(rows.Select(row => row.Date));
        var visitors = DateSeries.Align(dates, DateSeries.SumByDate(rows, row => row.Date, row => row.UniqueVisitors));
        var previous = DateSeries.Align(DateSeries.ShiftDays(dates, -days), DateSeries.SumByDate(previousRows, row => row.Date, row => row.UniqueVisitors));
        var current = ChartTheme.CreateLineSeries(_shell.SelectedPeriod.DisplayLabel(), visitors, ChartPalette.Accent, area: false);
        current.DataPadding = new(0.7f, 0.25f);
        var comparison = ChartTheme.CreateComparisonLineSeries("Previous period", previous);
        TrafficSeries = DateSeries.LatestIndex(visitors) is int index && visitors[index] is long value
            ? [comparison, current, ChartTheme.CreateLatestVisitorMarker(index, value)]
            : [comparison, current];
        TrafficXAxes = new[] { ChartTheme.StyleXAxis(new Axis { Labels = DateSeries.Labels(dates), LabelsRotation = 0 }) };
        TrafficYAxes = new[] { ChartTheme.StyleYAxis(new Axis { MinLimit = 0 }) };
    }

    private void BuildSearchChart(List<SearchDay> google, List<BingTrafficDay> bing, DateRange? range)
    {
        var dates = range is { } selected
            ? DateSeries.ContinuousDates([selected.Start.ToString(IsoDate, CultureInfo.InvariantCulture), selected.End.ToString(IsoDate, CultureInfo.InvariantCulture)])
            : DateSeries.ContinuousDates(google.Select(row => row.Date).Concat(bing.Select(row => row.Date)));
        SearchSeries = new ISeries[]
        {
            ChartTheme.CreateLineSeries("Google", DateSeries.Align(dates, DateSeries.SumByDate(google, row => row.Date, row => row.TotalClicks)), ChartPalette.Accent, area: false),
            ChartTheme.CreateLineSeries("Bing", DateSeries.Align(dates, DateSeries.SumByDate(bing, row => row.Date, row => row.Clicks)), ChartPalette.Secondary, area: false),
        };
        SearchXAxes = new[] { ChartTheme.StyleXAxis(new Axis { Labels = DateSeries.Labels(dates), LabelsRotation = 0 }) };
        SearchYAxes = new[] { ChartTheme.StyleYAxis(new Axis { MinLimit = 0 }) };
    }
}
