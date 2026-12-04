using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.WinUI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Numeris.Controls;
using Numeris.Helpers;
using Numeris.Models.AppReporting;
using Numeris.Services.Sync;
using Numeris.Themes;
using Numeris.ViewModels;

namespace Numeris.Views;

public sealed partial class AppsPage : Page
{
    private const string AllBreakdowns = "All breakdown values";
    private static readonly JsonSerializerOptions DetailFormatting = new() { WriteIndented = true };
    private readonly AppsViewModel _viewModel;
    private readonly ShellViewModel _shell;
    private readonly CartesianChart _activity;
    private readonly CartesianChart _postHogActivity;
    private readonly CartesianChart _stability;
    private readonly CartesianChart _acquisitions;
    private readonly Dictionary<AppReportSource, BrowserState> _browsers = new();
    private readonly List<AppReportCursor?> _pages = [null];
    private CancellationTokenSource? _lifetime;
    private CancellationTokenSource? _load;
    private AppReportSource? _active;
    private AppReport? _selected;
    private AppReportCursor? _next;
    private AppReportRow? _detail;
    private string? _crashReport;
    private string? _dimension;
    private bool _ignoreEvents;
    private bool _busy;
    private bool _wide;
    private bool _browsing;
    private bool _showReport;
    private bool _newestFirst = true;
    private long _detailVersion;
    private long _catalogVersion;

    public AppsPage()
    {
        _viewModel = App.Services.GetRequiredService<AppsViewModel>();
        _shell = App.Services.GetRequiredService<ShellViewModel>();
        NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Required;
        InitializeComponent();
        _activity = ChartTheme.AttachChart(ActivityChart, bars: false);
        _postHogActivity = ChartTheme.AttachChart(PostHogChart, bars: false);
        _stability = ChartTheme.AttachChart(FirebaseChart, bars: false);
        _acquisitions = ChartTheme.AttachChart(AcquisitionChart, bars: true);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        _lifetime?.Dispose();
        _lifetime = new CancellationTokenSource();
        _ignoreEvents = true;
        ReportPeriod.SelectedPeriod = _viewModel.Period;
        var pending = _shell.TakePendingTab("apps");
        if (pending is not null || AppTabs.SelectedItem is null) AppTabs.SelectTab(pending);
        _ignoreEvents = false;
        await LoadTabAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        _lifetime?.Cancel();
        _load?.Cancel();
        HideDetail();
    }

    private async void TabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (!_ignoreEvents) await LoadTabAsync();
    }

    private async Task LoadTabAsync(string? requested = null, bool browse = false)
    {
        if (_lifetime is null || _lifetime.IsCancellationRequested) return;
        _catalogVersion++;
        if (_browsing && _active is { } previous)
            _browsers[previous] = new(_selected?.Key, CatalogSearch.Text, RowSearch.Text, _dimension, _newestFirst);
        HideDetail();
        _active = Enum.TryParse<AppReportSource>(AppTabs.SelectedItem?.Tag as string, out var selected) ? selected : null;
        _browsing = _active is not null && (browse || requested is not null);
        Overview.Visibility = _active is null ? Visibility.Visible : Visibility.Collapsed;
        Browser.Visibility = _browsing ? Visibility.Visible : Visibility.Collapsed;
        SourceSummary.Visibility = _active is not null && !_browsing ? Visibility.Visible : Visibility.Collapsed;
        if (_active is null)
        {
            await LoadOverviewAsync();
            return;
        }
        if (!_browsing)
        {
            SourceSummary.ChangeView(null, 0, null, disableAnimation: true);
            await LoadSummaryAsync();
            return;
        }
        await RestoreBrowserAsync(_active.Value, requested);
    }

    private Task RestoreBrowserAsync(AppReportSource source, string? requested)
    {
        var state = _browsers.GetValueOrDefault(source) ?? new(null, "", "", null, true);
        _ignoreEvents = true;
        CatalogSearch.Text = requested is null ? state.CatalogSearch : "";
        RowSearch.Text = requested is null ? state.RowSearch : "";
        _dimension = requested is null ? state.Dimension : null;
        _newestFirst = state.NewestFirst;
        SortDate.Content = _newestFirst ? "Newest first" : "Oldest first";
        ImportFile.Visibility = source == AppReportSource.Firebase ? Visibility.Collapsed : Visibility.Visible;
        ImportFile.Content = source == AppReportSource.Play ? "Import Play report" : "Import PostHog events";
        ReportPane.Visibility = Visibility.Collapsed;
        _ignoreEvents = false;
        return LoadCatalogAsync(requested ?? state.Key, selectDefault: requested is null && state.Key is null);
    }

    private async Task LoadCatalogAsync(string? key, bool selectDefault = false)
    {
        if (_active is not { } source) return;
        var request = ++_catalogVersion;
        var search = CatalogSearch.Text.Trim();
        await LoadAsync(async ct =>
        {
            var choices = await _viewModel.ReadCatalogAsync(source, search, ct);
            if (ct.IsCancellationRequested) return;
            _ignoreEvents = true;
            ReportCatalog.ItemsSource = choices;
            var choice = choices.FirstOrDefault(item => item.Report.Key == key);
            if (choice is null && selectDefault && _wide && search.Length == 0)
                choice = choices.Count > 0 ? choices[0] : null;
            ReportCatalog.SelectedItem = choice;
            CatalogEmpty.Visibility = choices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _selected = choice?.Report;
            _showReport = choice is not null;
            _ignoreEvents = false;
            ApplyLayout();
        });
        if (request == _catalogVersion && _active == source && _selected is not null)
            await LoadReportAsync(resetPage: true);
    }

    private async Task LoadReportAsync(bool resetPage)
    {
        if (_selected is not { } report) return;
        if (resetPage)
        {
            _pages.Clear();
            _pages.Add(null);
        }
        ReportTitle.Text = report.Title;
        ReportLimitation.Text = report.Limitation;
        ReadDocumentation.NavigateUri = new Uri(report.Documentation);
        HideDetail();
        ReportRows.ItemsSource = null;
        ReportEmpty.Visibility = Visibility.Collapsed;
        PreviousPage.IsEnabled = NextPage.IsEnabled = false;
        ReportPagination.Visibility = Visibility.Collapsed;
        await LoadAsync(async ct =>
        {
            var display = await _viewModel.ReadReportAsync(report, RowSearch.Text.Trim(), _dimension, _pages[^1], _newestFirst, ct);
            if (ct.IsCancellationRequested) return;
            ApplyReport(report, display);
        });
    }

    private void ApplyReport(AppReport report, AppReportDisplay display)
    {
        _ignoreEvents = true;
        string[] all = [AllBreakdowns, .. display.Dimensions];
        RowDimension.ItemsSource = all;
        RowDimension.SelectedItem = _dimension is not null && all.Contains(_dimension) ? _dimension : all[0];
        RowDimension.Visibility = all.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        ReportStatus.Status = display.Status;
        ReportCoverage.Text = display.Coverage;
        ReportRows.ItemsSource = display.Page.Rows;
        ReportEmpty.Text = display.Status == "Waiting for first report"
            ? "Use Refresh at the top of the page to load report data."
            : "No records to display.";
        ReportEmpty.Visibility = display.Page.Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _next = display.Page.Next;
        PreviousPage.IsEnabled = _pages.Count > 1;
        NextPage.IsEnabled = _next is not null;
        ReportPagination.Visibility = PreviousPage.IsEnabled || NextPage.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        ReadHistory.Visibility = display.Connected && report.Access is AppReportAccess.Api or AppReportAccess.Export
            ? Visibility.Visible : Visibility.Collapsed;
        LookupOrder.Visibility = display.Connected && report.Access == AppReportAccess.Lookup
            ? Visibility.Visible : Visibility.Collapsed;
        _ignoreEvents = false;
    }

    private Task LoadOverviewAsync() => LoadAsync(async ct =>
    {
        _viewModel.AppVersion = BuildVersion.Text.Trim();
        _viewModel.AppBuild = BuildCode.Text.Trim();
        var usage = await _viewModel.ReadUsageAsync(_viewModel.AppVersion, _viewModel.AppBuild, ct);
        var store = await _viewModel.ReadStoreTotalsAsync(ct);
        var crash = await _viewModel.ReadCrashHeadlineAsync(ct);
        var groups = await _viewModel.ReadCrashGroupsAsync(ct);
        if (ct.IsCancellationRequested) return;
        ActiveCard.Value = Count(usage.Installations);
        ProjectsCard.Value = Count(usage.Projects);
        SessionsCard.Value = Count(usage.Sessions);
        ApplyOverviewCrash(crash, groups);
        ApplyOverviewStore(store);
        var through = usage.ThroughDay is null
            ? "Observed events may have incomplete date coverage."
            : $"Complete daily reads through {DisplayFormat.Date(usage.ThroughDay)}.";
        UsageCoverage.Text = usage.LastSync is null ? "PostHog data appears here after the first refresh."
            : $"Consenting installations, Helsinki time. Last successful sync {DisplayFormat.Relative(usage.LastSync)}. {through}";
        var dates = DateSeries.ContinuousDates(usage.Days.Select(item => item.Day));
        var values = DateSeries.Align(dates, usage.Days.ToDictionary(item => item.Day, item => item.Count));
        ChartTheme.ApplyData(_activity,
            [ChartTheme.CreateLineSeries("Active installations", values, ChartPalette.Accent, area: true)],
            [ChartTheme.StyleXAxis(new Axis { Labels = DateSeries.Labels(dates) })],
            [ChartTheme.StyleYAxis(new Axis { MinLimit = 0, Labeler = DisplayFormat.AxisNumber })],
            "No daily observations for the selected release");
    });

    private void ApplyOverviewCrash(CrashSessionHeadline? crash, IReadOnlyList<CrashGroupHeadline> groups)
    {
        _crashReport = crash?.Report;
        CrashFreeCard.Value = decimal.TryParse(crash?.Rate, NumberStyles.Number, CultureInfo.InvariantCulture, out var rate)
            ? rate.ToString("P2", CultureInfo.GetCultureInfo("en-US")) : "—";
        CrashFreeCard.Detail = crash is null ? "A reported session denominator is needed."
            : $"{Count(crash.Population)} observed sessions, through {DisplayFormat.Date(crash.ThroughDay)}";
        CrashGroups.Visibility = groups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        CrashGroupList.Text = string.Join("\n", groups.Select(group => $"{group.Title} ({Count(group.Events)})"));
    }

    private void ApplyOverviewStore(StoreListingTotals? store)
    {
        StoreSummary.Visibility = store is null ? Visibility.Collapsed : Visibility.Visible;
        if (store is not null)
        {
            StoreValues.Text = $"{Count(store.Visitors)} listing visitors\n{Count(store.Acquisitions)} listing acquisitions\n"
                + (store.Visitors > 0 && store.Acquisitions is { } acquisitions
                    ? $"{((decimal)acquisitions / store.Visitors.Value).ToString("P2", CultureInfo.GetCultureInfo("en-US"))} conversion\n"
                    : "Conversion unavailable\n")
                + $"Country breakdown, through {DisplayFormat.Date(store.ThroughDay)}";
        }
    }

    private Task LoadSummaryAsync() => LoadAsync(async ct =>
    {
        if (_active is not { } source) return;
        SummaryTitle.Text = source switch
        {
            AppReportSource.PostHog => "App usage",
            AppReportSource.Firebase => "App stability",
            _ => "Store performance",
        };
        SummaryPeriod.Text = _viewModel.SummaryPeriod(source);
        PostHogSummary.Visibility = source == AppReportSource.PostHog ? Visibility.Visible : Visibility.Collapsed;
        FirebaseSummary.Visibility = source == AppReportSource.Firebase ? Visibility.Visible : Visibility.Collapsed;
        PlaySummary.Visibility = source == AppReportSource.Play ? Visibility.Visible : Visibility.Collapsed;
        switch (source)
        {
            case AppReportSource.PostHog:
                await LoadPostHogSummaryAsync(ct);
                break;
            case AppReportSource.Firebase:
                await LoadFirebaseSummaryAsync(ct);
                break;
            case AppReportSource.Play:
                await LoadPlaySummaryAsync(ct);
                break;
        }
    });

    private async Task LoadPostHogSummaryAsync(CancellationToken ct)
    {
        var usage = await _viewModel.ReadUsageAsync(null, null, ct);
        var events = await _viewModel.ReadTopEventsAsync(ct);
        if (ct.IsCancellationRequested) return;
        PostHogActive.Value = Count(usage.Installations);
        PostHogProjects.Value = Count(usage.Projects);
        PostHogSessions.Value = Count(usage.Sessions);
        var through = usage.ThroughDay is null ? "" : $" Latest complete daily read {DisplayFormat.Date(usage.ThroughDay)}.";
        PostHogCoverage.Text = usage.Days.Count == 0
            ? "No events loaded for this period."
            : "Observed installations across all app versions, Helsinki time." + through;
        TopEvents.Items = events.Select(item => new BarRow
        {
            Label = item.Event.Length == 0 ? "Unnamed event" : char.ToUpperInvariant(item.Event[0]) + item.Event[1..],
            Value = item.Count,
        }).ToArray();
        DrawDaily(_postHogActivity, "Active installations",
            usage.Days.ToDictionary(item => item.Day, item => (double)item.Count));
    }

    private async Task LoadFirebaseSummaryAsync(CancellationToken ct)
    {
        var headline = await _viewModel.ReadCrashHeadlineAsync(ct);
        var groups = await _viewModel.ReadCrashGroupsAsync(ct);
        var trend = headline is null ? [] : await _viewModel.ReadCrashTrendAsync(headline.Report, ct);
        if (ct.IsCancellationRequested) return;
        FirebaseRate.Text = double.TryParse(headline?.Rate, NumberStyles.Number, CultureInfo.InvariantCulture, out var rate)
            ? DisplayFormat.Percent(rate, 2) : "—";
        FirebaseCoverage.Text = headline is null ? "No session metrics loaded for this period."
            : $"{Count(headline.Population)} observed sessions since {DisplayFormat.Date(headline.FromDay)}. Complete days through {DisplayFormat.Date(headline.ThroughDay)} (UTC).";
        IssueRows.ItemsSource = groups.Select(group => new CrashIssueDisplay(
            group.Title.EndsWith(" / Events", StringComparison.Ordinal) ? group.Title[..^9] : group.Title,
            Count(group.AffectedUsers), Count(group.Events))).ToArray();
        IssuesTable.Visibility = groups.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        IssuesEmpty.Visibility = groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DrawDaily(_stability, "Crash-free sessions", trend.GroupBy(item => item.Day)
            .ToDictionary(group => group.Key, group => group.First().Rate), ratio: true);
    }

    private async Task LoadPlaySummaryAsync(CancellationToken ct)
    {
        var days = await _viewModel.ReadStoreDaysAsync(ct);
        var ratings = await _viewModel.ReadReviewRatingsAsync(ct);
        if (ct.IsCancellationRequested) return;
        var visitors = days.Select(day => day.Visitors).OfType<long>().ToArray();
        var acquisitions = days.Select(day => day.Acquisitions).OfType<long>().ToArray();
        var totals = new List<BarRow>();
        if (visitors.Length > 0) totals.Add(new() { Label = "Store listing visitors", Value = visitors.Sum() });
        if (acquisitions.Length > 0) totals.Add(new() { Label = "Store listing acquisitions", Value = acquisitions.Sum(), Highlight = true });
        ConversionBars.Items = totals;
        StoreCoverage.Text = days.Count == 0 ? "No store listing reports loaded for this period."
            : $"Daily counts from the country breakdown, through {DisplayFormat.Date(days[^1].Day)}.";
        ConversionRate.Value = days.Count > 0 && visitors.Length == days.Count && acquisitions.Length == days.Count && visitors.Sum() > 0
            ? DisplayFormat.Percent((double)acquisitions.Sum() / visitors.Sum()) : "—";
        DrawDaily(_acquisitions, "Acquisitions", days.Where(day => day.Acquisitions.HasValue)
            .ToDictionary(day => day.Day, day => (double)day.Acquisitions!.Value), bars: true);

        // The API and export use different review IDs. Keep their distributions separate.
        var reviewSource = ratings.GroupBy(row => row.Report).OrderByDescending(group => group.Sum(row => row.Count))
            .ThenBy(group => group.Key, StringComparer.Ordinal).FirstOrDefault();
        var count = reviewSource?.Sum(row => row.Count) ?? 0;
        var stars = reviewSource?.ToDictionary(row => row.Stars, row => row.Count);
        RatingAverage.Text = count == 0 ? "—" : $"{(reviewSource!.Sum(row => row.Stars * row.Count) / (double)count).ToString("0.0", CultureInfo.InvariantCulture)} / 5";
        var reviewType = reviewSource?.Key == "play.reviews" ? "recent" : "imported";
        RatingCoverage.Text = count == 0 ? "No review ratings loaded for this period."
            : $"{Count(count)} ratings from {reviewType} written reviews";
        RatingBars.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
        RatingBars.Items = stars is null ? null : Enumerable.Range(1, 5).Reverse()
            .Select(star => new BarRow { Label = $"{star} ★", Value = stars.GetValueOrDefault(star) }).ToArray();
        ReviewsSummary.Text = count == 0 ? "No written reviews loaded for this period."
            : $"Browse {Count(count)} reviews with ratings.";
        ReviewsLink.Tag = reviewSource?.Key ?? "play.reviews";
    }

    private static void DrawDaily(CartesianChart chart, string name, IReadOnlyDictionary<string, double> days,
        bool bars = false, bool ratio = false)
    {
        var dates = DateSeries.ContinuousDates(days.Keys);
        var values = DateSeries.Align(dates, days);
        var y = new Axis { MinLimit = 0, Labeler = DisplayFormat.AxisNumber };
        if (ratio)
        {
            y.MinLimit = days.Count == 0 ? 0 : Math.Max(0, Math.Floor(days.Values.Min() * 100 - 1) / 100);
            y.MaxLimit = 1;
            y.Labeler = value => DisplayFormat.Percent(value, 1);
        }
        var series = bars ? ChartTheme.CreateVolumeSeries(name, values, SeriesEmphasis.Primary)
            : ChartTheme.CreateLineSeries(name, values, ChartPalette.Accent, area: false);
        ChartTheme.ApplyData(chart, [series], [ChartTheme.StyleXAxis(new Axis { Labels = DateSeries.Labels(dates) })],
            [ChartTheme.StyleYAxis(y)], "No daily data for this period.");
    }

    private async Task LoadAsync(Func<CancellationToken, Task> read)
    {
        if (_lifetime is null || _lifetime.IsCancellationRequested) return;
        var previous = _load;
        using var load = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _load = load;
        try
        {
            if (previous is not null) await previous.CancelAsync();
            if (!load.IsCancellationRequested) await read(load.Token);
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested)
        {
            // A newer page load or navigation superseded this read.
        }
        catch (Exception ex) { if (!load.IsCancellationRequested) SetStatus(AppReportingSyncService.SafeMessage(ex)); }
        finally { if (_load == load) _load = null; }
    }

    private async void PeriodChanged(object? sender, EventArgs args)
    {
        if (_ignoreEvents) return;
        _viewModel.Period = ReportPeriod.SelectedPeriod;
        if (_active is null) await LoadOverviewAsync();
        else if (_browsing) await LoadReportAsync(resetPage: true);
        else await LoadSummaryAsync();
    }

    private async void ReleaseChanged(object sender, RoutedEventArgs args)
    {
        if (_active is null) await LoadOverviewAsync();
    }

    private async void CatalogSearchChanged(object sender, TextChangedEventArgs args)
    {
        if (!_ignoreEvents) await LoadCatalogAsync(_selected?.Key);
    }

    private async void CatalogSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_ignoreEvents || ReportCatalog.SelectedItem is not AppReportChoice choice) return;
        HideDetail();
        _selected = choice.Report;
        _catalogVersion++;
        _dimension = null;
        _ignoreEvents = true;
        RowSearch.Text = "";
        _ignoreEvents = false;
        _showReport = true;
        ApplyLayout();
        await LoadReportAsync(resetPage: true);
        if (!_wide && _showReport) BackToReports.Focus(FocusState.Programmatic);
    }

    private async void RowSearchChanged(object sender, TextChangedEventArgs args)
    {
        if (!_ignoreEvents) await LoadReportAsync(resetPage: true);
    }

    private async void DimensionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_ignoreEvents) return;
        _dimension = RowDimension.SelectedIndex > 0 ? RowDimension.SelectedItem as string : null;
        await LoadReportAsync(resetPage: true);
    }

    private async void Sort_Click(object sender, RoutedEventArgs args)
    {
        _newestFirst = !_newestFirst;
        SortDate.Content = _newestFirst ? "Newest first" : "Oldest first";
        await LoadReportAsync(resetPage: true);
    }

    private async void Next_Click(object sender, RoutedEventArgs args)
    {
        if (_next is null) return;
        _pages.Add(_next);
        await LoadReportAsync(resetPage: false);
    }

    private async void Previous_Click(object sender, RoutedEventArgs args)
    {
        if (_pages.Count <= 1) return;
        _pages.RemoveAt(_pages.Count - 1);
        await LoadReportAsync(resetPage: false);
    }

    private async void BrowseReports_Click(object sender, RoutedEventArgs args)
    {
        await LoadTabAsync(browse: true);
        BackToSummary.Focus(FocusState.Programmatic);
    }

    private async void BackToSummary_Click(object sender, RoutedEventArgs args)
    {
        await LoadTabAsync();
        BrowseReports.Focus(FocusState.Programmatic);
    }

    private async void SummaryReport_Click(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: string report })
        {
            await LoadTabAsync(report);
            BackToSummary.Focus(FocusState.Programmatic);
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs args) => await RefreshAsync(history: false);
    private async void History_Click(object sender, RoutedEventArgs args) => await RefreshAsync(history: true);

    private Task RefreshAsync(bool history) => RunOperationAsync(async ct =>
    {
        var progress = new Progress<string>(message => { if (!ct.IsCancellationRequested) SetStatus(message); });
        if (_active is { } source)
            return await _viewModel.RefreshAsync(source, history, history ? _selected?.Key : null, progress, ct);
        var results = await Task.WhenAll(
            _viewModel.RefreshAsync(AppReportSource.PostHog, history, AppReportCatalog.Events, progress, ct),
            _viewModel.RefreshAsync(AppReportSource.Firebase, history, AppReportCatalog.Crashlytics, progress, ct),
            _viewModel.RefreshAsync(AppReportSource.Play, history, AppReportCatalog.StorePerformance, progress, ct));
        return $"PostHog {results[0]} Firebase {results[1]} Google Play {results[2]}";
    });

    private async void Import_Click(object sender, RoutedEventArgs args)
    {
        if (_active is not (AppReportSource.PostHog or AppReportSource.Play) || _active is not { } source) return;
        var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(XamlRoot.ContentIslandEnvironment.AppWindowId);
        if (source == AppReportSource.Play)
        {
            picker.FileTypeFilter.Add(".csv");
            picker.FileTypeFilter.Add(".zip");
        }
        else
        {
            picker.FileTypeFilter.Add(".jsonl");
            picker.FileTypeFilter.Add(".ndjson");
        }
        var file = await picker.PickSingleFileAsync();
        if (file is not null) await RunOperationAsync(ct => _viewModel.ImportAsync(source, file.Path, ct));
    }

    private async void LookupOrder_Click(object sender, RoutedEventArgs args)
    {
        var order = new TextBox { Header = "Google Play order ID" };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "KnitTools order lookup",
            Content = order,
            PrimaryButtonText = "Look up",
            CloseButtonText = "Cancel",
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await RunOperationAsync(ct => _viewModel.LookupOrderAsync(order.Text, ct));
    }

    private async Task RunOperationAsync(Func<CancellationToken, Task<string>> operation)
    {
        if (_busy || _lifetime is null || _lifetime.IsCancellationRequested) return;
        var ct = _lifetime.Token;
        _busy = true;
        RefreshButton.IsEnabled = ReadHistory.IsEnabled = ImportFile.IsEnabled = false;
        LoadingLogo.Visibility = Visibility.Visible;
        LoadingLogo.IsAnimating = true;
        try
        {
            var message = await operation(ct);
            if (!ct.IsCancellationRequested) SetStatus(message);
        }
        catch (Exception ex) { if (!ct.IsCancellationRequested) SetStatus(AppReportingSyncService.SafeMessage(ex)); }
        finally
        {
            _busy = false;
            RefreshButton.IsEnabled = ReadHistory.IsEnabled = ImportFile.IsEnabled = true;
            LoadingLogo.IsAnimating = false;
            LoadingLogo.Visibility = Visibility.Collapsed;
        }
        if (!ct.IsCancellationRequested) await LoadTabAsync(browse: _browsing);
    }

    private async void UsageLink_Click(object sender, RoutedEventArgs args) => await OpenAsync(AppReportSource.PostHog, AppReportCatalog.Events);
    private async void PublisherLink_Click(object sender, RoutedEventArgs args) => await OpenAsync(AppReportSource.PostHog, AppReportCatalog.PublisherAnalytics);
    private async void FirebaseLink_Click(object sender, RoutedEventArgs args) => await OpenAsync(AppReportSource.Firebase, _crashReport ?? AppReportCatalog.Crashlytics);
    private async void CrashGroupsLink_Click(object sender, RoutedEventArgs args)
        => await OpenAsync(AppReportSource.Firebase, "firebase.crashlytics.report.topIssues");
    private async void StoreLink_Click(object sender, RoutedEventArgs args) => await OpenAsync(AppReportSource.Play, AppReportCatalog.StorePerformance);

    private async Task OpenAsync(AppReportSource source, string key)
    {
        _ignoreEvents = true;
        AppTabs.SelectTab(source.ToString());
        _ignoreEvents = false;
        await LoadTabAsync(key);
    }

    private void Back_Click(object sender, RoutedEventArgs args)
    {
        _showReport = false;
        _ignoreEvents = true;
        ReportCatalog.SelectedItem = null;
        _ignoreEvents = false;
        ApplyLayout();
        ReportCatalog.Focus(FocusState.Programmatic);
    }

    private void AppsRoot_SizeChanged(object sender, SizeChangedEventArgs args) => ApplyLayout();

    private void ApplyLayout()
    {
        if (CatalogColumn is null) return;
        _wide = AppsRoot.ActualWidth >= 820;
        var narrowWidth = _showReport ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        CatalogColumn.Width = _wide ? new GridLength(275) : narrowWidth;
        Grid.SetColumnSpan(CatalogPane, _wide ? 1 : 2);
        CatalogPane.Visibility = _wide || !_showReport ? Visibility.Visible : Visibility.Collapsed;
        ReportPane.Visibility = _showReport ? Visibility.Visible : Visibility.Collapsed;
        ReportSelectionPrompt.Visibility = _wide && !_showReport && ReportCatalog.Items.Count > 0
            ? Visibility.Visible : Visibility.Collapsed;
        BackToReports.Visibility = _wide ? Visibility.Collapsed : Visibility.Visible;
        ArrangeUsageCards(ActiveCard, ProjectsCard, SessionsCard);
        ArrangeUsageCards(PostHogActive, PostHogProjects, PostHogSessions);
        ArrangeSummaryPanels();
    }

    private void ArrangeUsageCards(KpiCard active, KpiCard projects, KpiCard sessions)
    {
        Grid.SetRow(projects, _wide ? 0 : 1);
        Grid.SetColumn(projects, _wide ? 1 : 0);
        Grid.SetRow(sessions, _wide ? 0 : 2);
        Grid.SetColumn(sessions, _wide ? 2 : 0);
        var span = _wide ? 1 : 3;
        Grid.SetColumnSpan(active, span);
        Grid.SetColumnSpan(projects, span);
        Grid.SetColumnSpan(sessions, span);
    }

    private void ArrangeSummaryPanels()
    {
        Grid.SetRow(FirebaseChart, _wide ? 0 : 1);
        Grid.SetColumn(FirebaseChart, _wide ? 1 : 0);
        Grid.SetColumnSpan(FirebaseChart, _wide ? 1 : 2);
        Grid.SetColumnSpan(SessionHeadline, _wide ? 1 : 2);
        Grid.SetRow(RatingsPanel, _wide ? 0 : 2);
        Grid.SetColumn(RatingsPanel, _wide ? 1 : 0);
        Grid.SetRow(ReviewsPanel, _wide ? 1 : 3);
        Grid.SetColumn(ReviewsPanel, _wide ? 1 : 0);
        var span = _wide ? 1 : 2;
        Grid.SetColumnSpan(ConversionPanel, span);
        Grid.SetColumnSpan(AcquisitionsPanel, span);
        Grid.SetColumnSpan(RatingsPanel, span);
        Grid.SetColumnSpan(ReviewsPanel, span);
    }

    private void ReportRowClicked(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is not AppReportRow row) return;
        _detail = row;
        _detailVersion++;
        DetailTitle.Text = row.Title;
        DetailText.Text = FormatDetails(row.Details);
        RelatedEvents.Visibility = Visibility.Collapsed;
        RemoteDetail.Visibility = _active == AppReportSource.Firebase && row.Subject?.Contains("/issues/", StringComparison.Ordinal) == true
            ? Visibility.Visible : Visibility.Collapsed;
        DetailsPanel.Visibility = Visibility.Visible;
        CloseDetails.Focus(FocusState.Programmatic);
    }

    private async void RemoteDetail_Click(object sender, RoutedEventArgs args)
    {
        if (_detail?.Subject is { } issue) await LoadRemoteDetailAsync(issue, false);
    }

    private async void RelatedEventClicked(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is not AppReportRow item) return;
        DetailText.Text = FormatDetails(item.Details);
        if (item.Subject is { } name && name.Contains("/events/", StringComparison.Ordinal))
            await LoadRemoteDetailAsync(name, true);
    }

    private async Task LoadRemoteDetailAsync(string name, bool isEvent)
    {
        if (_lifetime is null) return;
        var version = ++_detailVersion;
        var ct = _lifetime.Token;
        RemoteDetail.IsEnabled = false;
        try
        {
            var rows = await _viewModel.ReadFirebaseDetailAsync(name, isEvent, ct);
            if (version != _detailVersion || ct.IsCancellationRequested) return;
            if (!isEvent)
            {
                RelatedEvents.ItemsSource = rows;
                RelatedEvents.Visibility = Visibility.Visible;
            }
            DetailText.Text = FormatDetails(rows[0].Details);
        }
        catch (Exception ex) { if (version == _detailVersion && !ct.IsCancellationRequested) SetStatus(AppReportingSyncService.SafeMessage(ex)); }
        finally { RemoteDetail.IsEnabled = true; }
    }

    private void CloseDetails_Click(object sender, RoutedEventArgs args) => HideDetail(restoreFocus: true);
    private void DetailEscape(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (DetailsPanel.Visibility != Visibility.Visible) return;
        HideDetail(restoreFocus: true);
        args.Handled = true;
    }

    private void HideDetail(bool restoreFocus = false)
    {
        var row = _detail;
        _detail = null;
        _detailVersion++;
        DetailsPanel.Visibility = Visibility.Collapsed;
        RelatedEvents.ItemsSource = null;
        if (restoreFocus && row is not null)
        {
            if (ReportRows.ContainerFromItem(row) is Control container) container.Focus(FocusState.Programmatic);
            else ReportRows.Focus(FocusState.Programmatic);
        }
    }

    private void SetStatus(string message)
    {
        OperationStatus.Message = message;
        OperationStatus.IsOpen = !string.IsNullOrWhiteSpace(message);
        OperationStatus.Visibility = OperationStatus.IsOpen ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string Count(long? value) => value is { } number ? DisplayFormat.Number(number) : "—";

    private static string FormatDetails(string json)
    {
        using var document = JsonDocument.Parse(json);
        return JsonSerializer.Serialize(document.RootElement, DetailFormatting);
    }

    private sealed record BrowserState(string? Key, string CatalogSearch, string RowSearch, string? Dimension, bool NewestFirst);
}
