using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using Microsoft.UI.Xaml.Controls;
using Numeris.Controls;
using Numeris.Helpers;
using Numeris.Models;
using Numeris.Services.Api;
using Numeris.Services.Database.Repositories;
using Numeris.Services.Sync;
using Numeris.Themes;
using SkiaSharp;

namespace Numeris.ViewModels;

public sealed partial class CloudflareViewModel : ObservableObject, IDisposable
{
    private const string DateFormat = "yyyy-MM-dd";

    private readonly ShellViewModel _shell;
    private int _loadVersion;
    private bool _disposed;
    private readonly CloudflareRepository _cfRepo;
    private readonly WebAnalyticsRepository _waRepo;
    private readonly CloudflareSyncService _cloudflareSync;
    private readonly WebAnalyticsSyncService _webAnalyticsSync;

    [ObservableProperty] public partial bool IsLoading { get; set; }
    [ObservableProperty] public partial bool IsRefreshing { get; set; }
    [ObservableProperty] public partial string RefreshStatusMessage { get; set; } = "";
    [ObservableProperty] public partial InfoBarSeverity RefreshSeverity { get; set; } = InfoBarSeverity.Informational;
    public bool CanRefresh => !IsLoading && !IsRefreshing;
    public bool HasRefreshStatusMessage => !string.IsNullOrWhiteSpace(RefreshStatusMessage);
    [ObservableProperty] public partial string ActiveTab { get; set; } = "traffic";
    // Traffic tab
    [ObservableProperty] public partial ISeries[] TrafficSeries { get; set; } = Array.Empty<ISeries>();
    [ObservableProperty] public partial Axis[] TrafficXAxes { get; set; } = Array.Empty<Axis>();
    [ObservableProperty] public partial Axis[] TrafficYAxes { get; set; } = Array.Empty<Axis>();
    [ObservableProperty] public partial List<BarRow> TrafficCountries { get; set; } = new();
    [ObservableProperty] public partial List<BarRow> TrafficPages { get; set; } = new();
    [ObservableProperty] public partial string TrafficVisitorsText { get; set; } = "—";
    [ObservableProperty] public partial double? TrafficVisitorsChangePct { get; set; }
    [ObservableProperty] public partial IReadOnlyList<double>? TrafficVisitorsTrend { get; set; }
    [ObservableProperty] public partial string TrafficPageviewsText { get; set; } = "—";
    [ObservableProperty] public partial double? TrafficPageviewsChangePct { get; set; }
    [ObservableProperty] public partial IReadOnlyList<double>? TrafficPageviewsTrend { get; set; }
    [ObservableProperty] public partial string TrafficPagesPerVisitText { get; set; } = "—";
    [ObservableProperty] public partial string TrafficCoverageText { get; set; } = "";
    // Cache tab
    [ObservableProperty] public partial ISeries[] CacheSeries { get; set; } = Array.Empty<ISeries>();
    [ObservableProperty] public partial Axis[] CacheXAxes { get; set; } = Array.Empty<Axis>();
    [ObservableProperty] public partial Axis[] CacheYAxes { get; set; } = Array.Empty<Axis>();
    [ObservableProperty] public partial string CacheHitRatioText { get; set; } = "—";
    [ObservableProperty] public partial string CacheHitDetailText { get; set; } = "";
    [ObservableProperty] public partial string CacheBytesSavedText { get; set; } = "—";
    [ObservableProperty] public partial string CacheBytesDetailText { get; set; } = "";
    // Security tab
    [ObservableProperty] public partial ISeries[] SecuritySeries { get; set; } = Array.Empty<ISeries>();
    [ObservableProperty] public partial Axis[] SecurityXAxes { get; set; } = Array.Empty<Axis>();
    [ObservableProperty] public partial Axis[] SecurityYAxes { get; set; } = Array.Empty<Axis>();
    [ObservableProperty] public partial string TotalThreatsText { get; set; } = "—";
    [ObservableProperty] public partial string ThreatsDetailText { get; set; } = "";
    // Status codes tab
    [ObservableProperty] public partial ISeries[] StatusCodesSeries { get; set; } = Array.Empty<ISeries>();
    [ObservableProperty] public partial Axis[] StatusCodesXAxes { get; set; } = Array.Empty<Axis>();
    [ObservableProperty] public partial Axis[] StatusCodesYAxes { get; set; } = Array.Empty<Axis>();
    [ObservableProperty] public partial string StatusSuccessRateText { get; set; } = "—";
    [ObservableProperty] public partial string StatusClientErrorsText { get; set; } = "—";
    [ObservableProperty] public partial string StatusClientErrorsShareText { get; set; } = "";
    [ObservableProperty] public partial string StatusServerErrorsText { get; set; } = "—";
    [ObservableProperty] public partial string StatusServerErrorsShareText { get; set; } = "";
    [ObservableProperty] public partial string StatusTopIssueText { get; set; } = "None";
    [ObservableProperty] public partial string StatusTopIssueDetailText { get; set; } = "";
    [ObservableProperty] public partial List<StatusCodeIssueRow> StatusTopCodes { get; set; } = new();
    // Web Analytics tab
    [ObservableProperty] public partial ISeries[] WaSeries { get; set; } = Array.Empty<ISeries>();
    [ObservableProperty] public partial Axis[] WaXAxes { get; set; } = Array.Empty<Axis>();
    [ObservableProperty] public partial Axis[] WaYAxes { get; set; } = Array.Empty<Axis>();
    [ObservableProperty] public partial List<BarRow> WaReferrers { get; set; } = new();
    [ObservableProperty] public partial List<BarRow> WaPages { get; set; } = new();
    [ObservableProperty] public partial List<BarRow> WaCountries { get; set; } = new();
    public CloudflareViewModel(
        ShellViewModel shell,
        CloudflareRepository cfRepo,
        WebAnalyticsRepository waRepo,
        CloudflareSyncService cloudflareSync,
        WebAnalyticsSyncService webAnalyticsSync)
    {
        _shell = shell;
        _cfRepo = cfRepo;
        _waRepo = waRepo;
        _cloudflareSync = cloudflareSync;
        _webAnalyticsSync = webAnalyticsSync;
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
            var prevStartStr = range.Start.AddDays(-range.Days).ToString(DateFormat, CultureInfo.InvariantCulture);
            var prevEndStr = range.Start.AddDays(-1).ToString(DateFormat, CultureInfo.InvariantCulture);
            var domain = _shell.SelectedDomain;

            var trafficTask = _cfRepo.GetTrafficDailyAsync(domain, startStr, endStr);
            var previousTrafficTask = _cfRepo.GetTrafficDailyAsync(domain, prevStartStr, prevEndStr);
            var coverageTask = _cfRepo.HasCompleteTrafficPeriodsAsync(domain, startStr, endStr, prevStartStr, range.Days);
            var countriesTask = _cfRepo.GetTrafficCountriesAsync(domain, startStr, endStr);
            var pagesTask = _cfRepo.GetTrafficPagesAsync(domain, startStr, endStr);
            var cacheTask = _cfRepo.GetCacheDailyAsync(domain, startStr, endStr);
            var securityTask = _cfRepo.GetSecurityDailyAsync(domain, startStr, endStr);
            var statusTask = _cfRepo.GetStatusCodesDailyAsync(domain, startStr, endStr);
            var waDailyTask = _waRepo.GetDailyAsync(domain, startStr, endStr);
            var waReferrersTask = _waRepo.GetReferrersAsync(domain, startStr, endStr);
            var waPagesTask = _waRepo.GetPagesAsync(domain, startStr, endStr);
            var waCountriesTask = _waRepo.GetCountriesAsync(domain, startStr, endStr);

            await Task.WhenAll(trafficTask, previousTrafficTask, coverageTask, countriesTask, pagesTask, cacheTask, securityTask, statusTask,
                               waDailyTask, waReferrersTask, waPagesTask, waCountriesTask);
            if (_disposed || loadVersion != _loadVersion) return;

            BuildTrafficTab(await trafficTask, await previousTrafficTask, range, await coverageTask, await countriesTask, await pagesTask);
            BuildCacheTab(await cacheTask);
            BuildSecurityTab(await securityTask);
            BuildStatusCodesTab(await statusTask);
            BuildWebAnalyticsTab(await waDailyTask, await waReferrersTask, await waPagesTask, await waCountriesTask);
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
        RefreshStatusMessage = "Refreshing Cloudflare data...";
        try
        {
            var days = _shell.SelectedPeriod.Days();
            long records;
            if (ActiveTab == "webanalytics")
            {
                var result = await _webAnalyticsSync.SyncConfiguredAsync(days);
                if (result is null)
                {
                    RefreshSeverity = InfoBarSeverity.Warning;
                    RefreshStatusMessage = "Configure Cloudflare Web Analytics in Sources first.";
                    return;
                }
                records = result.RecordsUpserted;
                RefreshStatusMessage = $"Web Analytics updated for {result.Domain} ({Math.Min(days, 90)} days fetched).";
            }
            else
            {
                var results = await _cloudflareSync.SyncConfiguredAsync(_shell.SelectedDomain, days);
                if (results.Count == 0)
                {
                    RefreshSeverity = InfoBarSeverity.Warning;
                    RefreshStatusMessage = $"Configure Cloudflare Zone Analytics for {_shell.SelectedDomain} in Sources. Web Analytics has a separate connection and tab.";
                    return;
                }
                records = results.Sum(result => result.RecordsUpserted);
                RefreshStatusMessage = $"Zone Analytics updated for {results.Count} site(s).";
            }
            await LoadAsync();
            RefreshSeverity = records > 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning;
            if (records == 0)
            {
                RefreshStatusMessage += " Cloudflare returned no data for the requested period.";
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

    private void BuildTrafficTab(List<TrafficDay> rows, IReadOnlyList<TrafficDay> previousRows, DateRange range,
        bool completeSites, IReadOnlyList<CountryData> countries, IReadOnlyList<PageData> pages)
    {
        var days = range.Days;
        var dates = _shell.SelectedPeriod == Period.All
            ? DateSeries.ContinuousDates(rows.Select(row => row.Date))
            : DateSeries.ContinuousDates([range.Start.ToString(DateFormat, CultureInfo.InvariantCulture), range.End.ToString(DateFormat, CultureInfo.InvariantCulture)]);
        var visitors = DateSeries.Align(dates, DateSeries.SumByDate(rows, row => row.Date, row => row.UniqueVisitors));
        var pageviews = DateSeries.Align(dates, DateSeries.SumByDate(rows, row => row.Date, row => row.Pageviews));
        TrafficSeries = new ISeries[]
            {
                ChartTheme.CreateTrafficVisitorsSeries(visitors),
                ChartTheme.CreateVolumeSeries("Pageviews", pageviews, SeriesEmphasis.Secondary),
            };
        TrafficXAxes = new[] { ChartTheme.StyleXAxis(new Axis { Labels = DateSeries.Labels(dates) }) };
        TrafficYAxes = new[] { ChartTheme.StyleYAxis(new Axis { MinLimit = 0 }) };

        var currentDays = rows.Select(row => row.Date).Distinct().Count();
        var previousDays = previousRows.Select(row => row.Date).Distinct().Count();
        var visitorsTotal = rows.Sum(row => row.UniqueVisitors);
        var pageviewsTotal = rows.Sum(row => row.Pageviews);
        TrafficVisitorsText = rows.Count > 0 ? DisplayFormat.Number(visitorsTotal) : DisplayFormat.Missing;
        TrafficPageviewsText = rows.Count > 0 ? DisplayFormat.Number(pageviewsTotal) : DisplayFormat.Missing;
        TrafficVisitorsChangePct = PeriodComparison.CompleteChange(previousRows.Sum(row => row.UniqueVisitors), visitorsTotal, previousDays, currentDays, days, completeSites);
        TrafficPageviewsChangePct = PeriodComparison.CompleteChange(previousRows.Sum(row => row.Pageviews), pageviewsTotal, previousDays, currentDays, days, completeSites);
        TrafficVisitorsTrend = DateSeries.Trend(visitors);
        TrafficPageviewsTrend = DateSeries.Trend(pageviews);
        TrafficPagesPerVisitText = visitorsTotal > 0 ? DisplayFormat.Decimal((double)pageviewsTotal / visitorsTotal) : DisplayFormat.Missing;
        TrafficCoverageText = rows.Count > 0 ? $"{currentDays} of {days} days with data" : "No Cloudflare data for this period";

        TrafficCountries = countries.Select(c => new BarRow { Label = DisplayFormat.CountryName(c.Country), Value = c.Value }).ToList();
        TrafficPages = pages.Select(p => new BarRow { Label = p.Path, Value = p.Pageviews }).ToList();
    }

    private void BuildCacheTab(List<CacheDay> rows)
    {
        var dates = DateSeries.ContinuousDates(rows.Select(row => row.Date));
        var hitPct = DateSeries.Align(dates, rows.GroupBy(row => row.Date).ToDictionary(
            group => group.Key,
            group =>
            {
                var total = group.Sum(row => row.TotalRequests);
                return total > 0 ? (double)group.Sum(row => row.CachedRequests) / total * 100.0 : 0.0;
            }));
        CacheSeries = new ISeries[] { ChartTheme.CreateLineSeries("Hit ratio %", hitPct, ChartPalette.Accent, area: true) };
        CacheXAxes = new[] { ChartTheme.StyleXAxis(new Axis { Labels = DateSeries.Labels(dates) }) };
        CacheYAxes = new[] { ChartTheme.StyleYAxis(new Axis { MinLimit = 0, MaxLimit = 100 }) };

        var totalReq = rows.Sum(r => r.TotalRequests);
        var cachedReq = rows.Sum(r => r.CachedRequests);
        var cachedBytes = rows.Sum(r => r.CachedBytes);
        CacheHitRatioText = DisplayFormat.Share(cachedReq, totalReq);
        CacheHitDetailText = totalReq > 0
            ? $"{DisplayFormat.Number(cachedReq)} of {DisplayFormat.Number(totalReq)} requests from cache"
            : "";
        CacheBytesSavedText = rows.Count > 0 ? DisplayFormat.Bytes(cachedBytes) : DisplayFormat.Missing;
        CacheBytesDetailText = rows.Count > 0 ? "Served from Cloudflare cache" : "";
    }

    private void BuildSecurityTab(List<SecurityDay> rows)
    {
        var dates = DateSeries.ContinuousDates(rows.Select(row => row.Date));
        var daily = DateSeries.SumByDate(rows, row => row.Date, row => row.Threats);
        var threats = DateSeries.Align(dates, daily);
        SecuritySeries = new ISeries[] { ChartTheme.CreateVolumeSeries("Threats", threats, SeriesEmphasis.Primary, DateSeries.LatestIndex(threats)) };
        SecurityXAxes = new[] { ChartTheme.StyleXAxis(new Axis { Labels = DateSeries.Labels(dates) }) };
        SecurityYAxes = new[] { ChartTheme.StyleYAxis(new Axis { MinLimit = 0 }) };

        var total = rows.Sum(r => r.Threats);
        var peak = daily.OrderByDescending(day => day.Value).FirstOrDefault();
        TotalThreatsText = rows.Count > 0 ? DisplayFormat.Number(total) : DisplayFormat.Missing;
        ThreatsDetailText = total > 0
            ? $"Peak {DisplayFormat.Number(peak.Value)} on {DisplayFormat.ShortDate(peak.Key)}"
            : "No threats blocked in this period";
    }

    private void BuildStatusCodesTab(IReadOnlyList<StatusCodeDay> rows)
    {
        var insight = BuildStatusCodeInsight(rows);

        StatusCodesSeries = insight.Groups
                .Select(group => ChartTheme.StyleStackedColumnSeries(new StackedColumnSeries<long>
                {
                    Name = group.Label,
                    Values = group.Values,
                    Fill = new SolidColorPaint(StatusCodeGroupColor(group.Group)),
                }))
                .ToArray();
        StatusCodesXAxes = new[] { ChartTheme.StyleXAxis(new Axis { Labels = insight.Labels }) };
        StatusCodesYAxes = new[] { ChartTheme.StyleYAxis(new Axis { MinLimit = 0 }) };
        StatusSuccessRateText = insight.SuccessRateText;
        StatusClientErrorsText = insight.ClientErrorsText;
        StatusClientErrorsShareText = insight.ClientErrorsShareText;
        StatusServerErrorsText = insight.ServerErrorsText;
        StatusServerErrorsShareText = insight.ServerErrorsShareText;
        StatusTopIssueText = insight.TopIssueText;
        StatusTopIssueDetailText = insight.TopIssueDetailText;
        StatusTopCodes = insight.TopCodes;
    }

    public static StatusCodeInsight BuildStatusCodeInsight(IReadOnlyList<StatusCodeDay> rows)
    {
        var dates = rows.Select(r => r.Date).Distinct().OrderBy(d => d).ToArray();
        var labels = DateSeries.Labels(dates);
        var totalRequests = rows.Sum(r => r.Requests);

        var groups = new[]
        {
            StatusCodeGroup.Success,
            StatusCodeGroup.Redirect,
            StatusCodeGroup.ClientError,
            StatusCodeGroup.ServerError,
            StatusCodeGroup.Other,
        }.Where(group => group != StatusCodeGroup.Other || rows.Any(row => ToStatusCodeGroup(row.StatusCode) == group))
        .Select(group =>
        {
            var values = dates
                .Select(date => rows
                    .Where(row => row.Date == date && ToStatusCodeGroup(row.StatusCode) == group)
                    .Sum(row => row.Requests))
                .ToArray();

            return new StatusCodeGroupTrend
            {
                Group = group,
                Label = StatusCodeGroupLabel(group),
                Total = values.Sum(),
                Values = values,
            };
        }).ToList();

        var issueCodes = rows
            .Where(row => row.StatusCode is >= 400 and <= 599)
            .GroupBy(row => row.StatusCode)
            .Select(group => new
            {
                Code = group.Key,
                Requests = group.Sum(row => row.Requests),
            })
            .OrderByDescending(row => row.Requests)
            .ThenBy(row => row.Code)
            .ToList();

        var topCodes = issueCodes
            .Take(6)
            .Select(row => new StatusCodeIssueRow
            {
                Code = row.Code.ToString(CultureInfo.InvariantCulture),
                Description = StatusCodeDescription(row.Code),
                RequestsText = DisplayFormat.Number(row.Requests),
                ShareText = DisplayFormat.Share(row.Requests, totalRequests),
            })
            .ToList();

        var successRequests = groups.First(group => group.Group == StatusCodeGroup.Success).Total;
        var clientErrors = groups.First(group => group.Group == StatusCodeGroup.ClientError).Total;
        var serverErrors = groups.First(group => group.Group == StatusCodeGroup.ServerError).Total;
        var topIssue = issueCodes.FirstOrDefault();
        var hasRequests = totalRequests > 0;

        return new StatusCodeInsight
        {
            Labels = labels,
            Groups = groups,
            TopCodes = topCodes,
            SuccessRateText = hasRequests ? DisplayFormat.Share(successRequests, totalRequests) : DisplayFormat.Missing,
            ClientErrorsText = hasRequests ? DisplayFormat.Number(clientErrors) : DisplayFormat.Missing,
            ClientErrorsShareText = hasRequests ? $"{DisplayFormat.Share(clientErrors, totalRequests)} of requests" : "",
            ServerErrorsText = hasRequests ? DisplayFormat.Number(serverErrors) : DisplayFormat.Missing,
            ServerErrorsShareText = hasRequests ? $"{DisplayFormat.Share(serverErrors, totalRequests)} of requests" : "",
            TopIssueText = topIssue is null
                ? "None"
                : topIssue.Code.ToString(CultureInfo.InvariantCulture),
            TopIssueDetailText = topIssue is null
                ? "No 4xx or 5xx responses"
                : $"{StatusCodeDescription(topIssue.Code)}, {DisplayFormat.Number(topIssue.Requests)} requests",
        };
    }

    private static StatusCodeGroup ToStatusCodeGroup(int statusCode) => statusCode switch
    {
        >= 200 and <= 299 => StatusCodeGroup.Success,
        >= 300 and <= 399 => StatusCodeGroup.Redirect,
        >= 400 and <= 499 => StatusCodeGroup.ClientError,
        >= 500 and <= 599 => StatusCodeGroup.ServerError,
        _ => StatusCodeGroup.Other,
    };

    private static string StatusCodeGroupLabel(StatusCodeGroup group) => group switch
    {
        StatusCodeGroup.Success => "2xx Success",
        StatusCodeGroup.Redirect => "3xx Redirects",
        StatusCodeGroup.ClientError => "4xx Client errors",
        StatusCodeGroup.ServerError => "5xx Server / edge errors",
        _ => "Other",
    };

    private static SKColor StatusCodeGroupColor(StatusCodeGroup group) => group switch
    {
        StatusCodeGroup.Success => ChartPalette.Success.WithAlpha(178),
        StatusCodeGroup.Redirect => ChartPalette.Muted.WithAlpha(128),
        StatusCodeGroup.ClientError => ChartPalette.Warning.WithAlpha(196),
        StatusCodeGroup.ServerError => ChartPalette.Danger.WithAlpha(206),
        _ => ChartPalette.Muted.WithAlpha(112),
    };

    private static string StatusCodeDescription(int statusCode) => statusCode switch
    {
        200 => "OK",
        204 => "No Content",
        206 => "Partial Content",
        301 => "Moved Permanently",
        302 => "Found",
        304 => "Not Modified",
        308 => "Permanent Redirect",
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not Found",
        405 => "Method Not Allowed",
        429 => "Too Many Requests",
        499 => "Client Closed Request",
        500 => "Internal Server Error",
        502 => "Bad Gateway",
        503 => "Service Unavailable",
        504 => "Gateway Timeout",
        520 => "Cloudflare Unknown Error",
        521 => "Origin Refused Connection",
        522 => "Origin Connection Timed Out",
        523 => "Origin Unreachable",
        524 => "Origin Timeout",
        525 => "SSL Handshake Failed",
        526 => "Invalid SSL Certificate",
        530 => "Cloudflare Origin Error",
        _ => ToStatusCodeGroup(statusCode) switch
        {
            StatusCodeGroup.Success => "Success",
            StatusCodeGroup.Redirect => "Redirect",
            StatusCodeGroup.ClientError => "Client error",
            StatusCodeGroup.ServerError => "Server / edge error",
            _ => "Status code",
        },
    };

    private void BuildWebAnalyticsTab(
        IReadOnlyList<WebAnalyticsDay> daily,
        IReadOnlyList<WebAnalyticsReferrer> referrers,
        IReadOnlyList<WebAnalyticsPage> pages,
        IReadOnlyList<CountryData> countries)
    {
        var dates = DateSeries.ContinuousDates(daily.Select(row => row.Date));
        var visits = DateSeries.Align(dates, DateSeries.SumByDate(daily, row => row.Date, row => row.Visits));
        var pageViews = DateSeries.Align(dates, DateSeries.SumByDate(daily, row => row.Date, row => row.PageViews));
        WaSeries = new ISeries[]
            {
                ChartTheme.CreateVolumeSeries("Visits", visits, SeriesEmphasis.Primary, DateSeries.LatestIndex(visits)),
                ChartTheme.CreateVolumeSeries("Page views", pageViews, SeriesEmphasis.Secondary),
            };
        WaXAxes = new[] { ChartTheme.StyleXAxis(new Axis { Labels = DateSeries.Labels(dates) }) };
        WaYAxes = new[] { ChartTheme.StyleYAxis(new Axis { MinLimit = 0 }) };

        WaReferrers = referrers.Select(r => new BarRow { Label = DisplayFormat.Referrer(r.Referrer), Value = r.Visits }).ToList();
        WaPages = pages.Select(p => new BarRow { Label = p.Path, Value = p.PageViews }).ToList();
        WaCountries = countries.Select(c => new BarRow { Label = DisplayFormat.CountryName(c.Country), Value = c.Value }).ToList();
    }
}
