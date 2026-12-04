using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using Numeris.Helpers;
using Numeris.Models;
using Numeris.Services.Api;
using Numeris.Services.Database.Repositories;
using Numeris.Themes;

namespace Numeris.ViewModels;

/// <summary>
/// Overview'n sivupaneeli: yhden sivun liikenne, haku ja terveys kaikista tallennetuista lähteistä.
/// Paneeli lukee vain SQLitea; se ei tee API-kutsuja.
/// </summary>
public sealed partial class PageDetailViewModel : ObservableObject, IDisposable
{
    private const string IsoDate = "yyyy-MM-dd";
    private const int QueryLimit = 8;

    private readonly ShellViewModel _shell;
    private readonly PortfolioRepository _portfolioRepo;
    private readonly SearchConsoleRepository _searchRepo;
    private readonly SitemapRepository _sitemapRepo;
    private readonly PerformanceRepository _performanceRepo;
    private int _loadVersion;
    private bool _disposed;

    [ObservableProperty] public partial bool IsOpen { get; set; }
    [ObservableProperty] public partial bool IsLoading { get; set; }
    [ObservableProperty] public partial string ErrorMessage { get; set; } = "";
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    [ObservableProperty] public partial string Domain { get; set; } = "";
    [ObservableProperty] public partial string Path { get; set; } = "";
    public string SiteInitial => string.IsNullOrEmpty(Domain) ? "" : Domain[..1].ToUpperInvariant();
    public string PageUrl => string.IsNullOrEmpty(Domain) ? "" : $"https://{Domain}{Path}";

    [ObservableProperty] public partial string PageViewsTotal { get; set; } = DisplayFormat.Missing;
    [ObservableProperty] public partial double? PageViewsChangePct { get; set; }
    [ObservableProperty] public partial string GoogleClicksTotal { get; set; } = DisplayFormat.Missing;
    [ObservableProperty] public partial double? GoogleClicksChangePct { get; set; }
    [ObservableProperty] public partial string BingClicksTotal { get; set; } = DisplayFormat.Missing;
    [ObservableProperty] public partial string PositionText { get; set; } = DisplayFormat.Missing;
    [ObservableProperty] public partial string PositionDetail { get; set; } = "";

    [ObservableProperty] public partial string ChartSubtitle { get; set; } = "";
    [ObservableProperty] public partial ISeries[] TrafficSeries { get; set; } = Array.Empty<ISeries>();
    [ObservableProperty] public partial Axis[] TrafficXAxes { get; set; } = Array.Empty<Axis>();
    [ObservableProperty] public partial Axis[] TrafficYAxes { get; set; } = Array.Empty<Axis>();

    public ObservableCollection<PageQueryRow> Queries { get; } = new();
    [ObservableProperty] public partial string QueriesSubtitle { get; set; } = "";

    public ObservableCollection<PageHealthRow> HealthRows { get; } = new();
    [ObservableProperty] public partial string TopOpportunity { get; set; } = "";
    public bool HasTopOpportunity => !string.IsNullOrWhiteSpace(TopOpportunity);

    public PageDetailViewModel(
        ShellViewModel shell,
        PortfolioRepository portfolioRepo,
        SearchConsoleRepository searchRepo,
        SitemapRepository sitemapRepo,
        PerformanceRepository performanceRepo)
    {
        _shell = shell;
        _portfolioRepo = portfolioRepo;
        _searchRepo = searchRepo;
        _sitemapRepo = sitemapRepo;
        _performanceRepo = performanceRepo;
        _shell.PropertyChanged += OnShellChanged;
    }

    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));
    partial void OnTopOpportunityChanged(string value) => OnPropertyChanged(nameof(HasTopOpportunity));

    partial void OnDomainChanged(string value)
    {
        OnPropertyChanged(nameof(SiteInitial));
        OnPropertyChanged(nameof(PageUrl));
    }

    partial void OnPathChanged(string value) => OnPropertyChanged(nameof(PageUrl));

    public void Dispose()
    {
        _disposed = true;
        _loadVersion++;
        _shell.PropertyChanged -= OnShellChanged;
    }

    public Task OpenAsync(string domain, string path)
    {
        Domain = domain;
        Path = path;
        IsOpen = true;
        return LoadAsync();
    }

    public void Close()
    {
        _loadVersion++;
        IsOpen = false;
        IsLoading = false;
    }

    private void OnShellChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!IsOpen) return;
        if (e.PropertyName == nameof(ShellViewModel.SelectedPeriod)) _ = LoadAsync();
        // Toiseen sivustoon rajattu Overview ei enää sisällä tätä sivua.
        if (e.PropertyName == nameof(ShellViewModel.SelectedDomain) && _shell.SelectedDomain is not "all" && _shell.SelectedDomain != Domain) Close();
    }

    public async Task LoadAsync()
    {
        if (_disposed || !IsOpen) return;
        var loadVersion = ++_loadVersion;
        IsLoading = true;
        ErrorMessage = "";
        try
        {
            var range = _shell.SelectedPeriod.ToDateRange();
            var start = range.Start.ToString(IsoDate, CultureInfo.InvariantCulture);
            var end = range.End.ToString(IsoDate, CultureInfo.InvariantCulture);
            var previousStart = range.Start.AddDays(-range.Days).ToString(IsoDate, CultureInfo.InvariantCulture);

            var trafficTask = _portfolioRepo.GetPageTrafficAsync(Domain, Path, previousStart, start, end);
            var queriesTask = _searchRepo.GetLatestPageQueriesAsync(Domain);
            var sitemapTask = _sitemapRepo.ListUrlsAsync(Domain);
            var runsTask = _performanceRepo.GetLatestPageSpeedRunsAsync(Domain);
            var issuesTask = _performanceRepo.GetPageSpeedAuditIssuesAsync(Domain, 50);
            await Task.WhenAll(trafficTask, queriesTask, sitemapTask, runsTask, issuesTask);
            if (_disposed || loadVersion != _loadVersion) return;

            ApplyTraffic(await trafficTask, start, range.Days);
            ApplyQueries(await queriesTask);
            var opportunity = (await issuesTask).FirstOrDefault(issue => IsThisPage(issue.Url) && issue.Strategy == "MOBILE");
            HealthRows.ReplaceWith(BuildHealthRows(
                (await sitemapTask).FirstOrDefault(url => url.RemovedAt is null && IsThisPage(url.Url)),
                (await runsTask).Where(run => IsThisPage(run.Url)).ToList()));
            TopOpportunity = opportunity switch
            {
                null => "",
                { HasDisplayValue: true } => $"{opportunity.Title}, {opportunity.DisplayValue}",
                _ => opportunity.Title,
            };
        }
        catch (Exception ex)
        {
            if (_disposed || loadVersion != _loadVersion) return;
            ErrorMessage = $"Page details could not be loaded: {ApiErrorMessage.Sanitize(ex)}";
        }
        finally
        {
            if (!_disposed && loadVersion == _loadVersion) IsLoading = false;
        }
    }

    private bool IsThisPage(string url) => SiteIdentity.PagePath(url) == Path;

    private void ApplyTraffic(PageTrafficData data, string start, int days)
    {
        static (long Current, long Previous) Split(IEnumerable<DatedValue> rows, string start)
            => (rows.Where(row => string.CompareOrdinal(row.Date, start) >= 0).Sum(row => row.Value),
                rows.Where(row => string.CompareOrdinal(row.Date, start) < 0).Sum(row => row.Value));

        var views = Split(data.PageViews, start);
        var google = Split(data.GoogleClicks, start);
        var bing = Split(data.BingClicks, start);
        PageViewsTotal = data.WebAnalyticsCurrentDays > 0 ? DisplayFormat.Number(views.Current) : DisplayFormat.Missing;
        PageViewsChangePct = PeriodComparison.CompleteChange(views.Previous, views.Current, data.WebAnalyticsPreviousDays, data.WebAnalyticsCurrentDays, days);
        GoogleClicksTotal = data.SearchCurrentDays > 0 ? DisplayFormat.Number(google.Current) : DisplayFormat.Missing;
        GoogleClicksChangePct = PeriodComparison.CompleteChange(google.Previous, google.Current, data.SearchPreviousDays, data.SearchCurrentDays, days);
        BingClicksTotal = data.BingClicks.Count > 0 ? DisplayFormat.Number(bing.Current) : DisplayFormat.Missing;
        PositionText = data.GooglePosition is double position ? DisplayFormat.Decimal(position) : DisplayFormat.Missing;
        PositionDetail = data.GoogleImpressions > 0 ? $"{DisplayFormat.Number(data.GoogleImpressions)} Google impressions" : "No Google impressions";

        var current = data.PageViews.Concat(data.GoogleClicks).Where(row => string.CompareOrdinal(row.Date, start) >= 0).ToList();
        var dates = DateSeries.ContinuousDates(current.Select(row => row.Date));
        static IReadOnlyDictionary<string, long> ByDate(IEnumerable<DatedValue> rows) => rows.ToDictionary(row => row.Date, row => row.Value);
        TrafficSeries = new ISeries[]
        {
            ChartTheme.CreateLineSeries("Page views", DateSeries.Align(dates, ByDate(data.PageViews)), ChartPalette.Accent, area: true),
            ChartTheme.CreateLineSeries("Google clicks", DateSeries.Align(dates, ByDate(data.GoogleClicks)), ChartPalette.Secondary, area: false, scalesYAt: 1),
        };
        TrafficXAxes = new[] { ChartTheme.StyleXAxis(new Axis { Labels = DateSeries.Labels(dates), LabelsRotation = 0 }) };
        TrafficYAxes = new[]
        {
            ChartTheme.StyleYAxis(new Axis { MinLimit = 0 }),
            ChartTheme.StyleYAxis(new Axis { MinLimit = 0, Position = LiveChartsCore.Measure.AxisPosition.End, ShowSeparatorLines = false }),
        };
        ChartSubtitle = $"{_shell.SelectedPeriod.DisplayLabel()}, Google clicks on the right axis";
    }

    private void ApplyQueries(PageQueriesData data)
    {
        var rows = data.Rows.Where(row => IsThisPage(row.Page)).Take(QueryLimit).ToList();
        Queries.ReplaceWith(rows);
        QueriesSubtitle = rows.Count == 0
            ? "No Google queries stored for this page"
            : $"Google, {DisplayFormat.ShortDate(data.PeriodStart)} to {DisplayFormat.ShortDate(data.PeriodEnd)}";
    }

    private static IEnumerable<PageHealthRow> BuildHealthRows(SitemapUrl? url, IReadOnlyList<PageSpeedLatestRun> runs)
    {
        yield return new PageHealthRow
        {
            Label = "Google index",
            Detail = IndexDetail(url),
            Status = url?.IndexingStatusText ?? "",
        };
        foreach (var (strategy, label) in new[] { ("MOBILE", "PageSpeed mobile"), ("DESKTOP", "PageSpeed desktop") })
        {
            var run = runs.FirstOrDefault(item => item.Strategy == strategy);
            yield return new PageHealthRow
            {
                Label = label,
                Detail = run is null
                    ? "Not tracked in Performance, add this URL in Sources"
                    : $"Latest lab run {DisplayFormat.Relative(run.AnalysisUtc)}",
                Value = run?.PerformanceScoreText ?? "",
                Status = run?.PerformanceScore is null ? "" : run.RatingText,
            };
        }
    }

    private static string IndexDetail(SitemapUrl? url)
    {
        if (url is null) return "Not in the stored sitemap";
        if (!url.HasInspectionData) return "In the sitemap, not inspected yet";
        var coverage = string.IsNullOrWhiteSpace(url.CoverageState) ? "Inspected" : url.CoverageState;
        return string.IsNullOrWhiteSpace(url.LastCrawlTime) ? coverage : $"{coverage}, last crawled {DisplayFormat.ShortDate(url.LastCrawlTime)}";
    }
}
