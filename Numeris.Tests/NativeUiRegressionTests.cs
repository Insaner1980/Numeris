using System;
using System.IO;
using System.Linq;
using System.Collections.ObjectModel;
using System.Globalization;
using Dapper;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Numeris.Services.Database;
using Numeris.Services.Secrets;
using Numeris.Services.Settings;
using Numeris.ViewModels;
using Numeris.Views;
using Numeris.Controls;
using Numeris.Models;
using Numeris.Models.AppReporting;
using Numeris.Services.Database.Repositories;
using Numeris.Services.Api;
using Numeris.Services.Ai;
using Numeris.Converters;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

internal static partial class NativeUiRegressionTests
{
    public static void Run(string? captureDirectory = null, bool aiOnly = false, bool chartsOnly = false)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                WinRT.ComWrappersSupport.InitializeComWrappers();
                Application.Start(parameters =>
                {
                    SynchronizationContext.SetSynchronizationContext(
                        new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                    _ = new TestApplication(error => failure = error, captureDirectory, aiOnly, chartsOnly);
                });
            }
            catch (Exception ex) { failure = ex; }
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(Environment.GetEnvironmentVariable("NUMERIS_CHAT_UI_HOLD") == "1" ? 660 : 180))) throw new TimeoutException("Isolated WinUI tests did not finish");
        if (failure is not null) throw new InvalidOperationException($"Isolated WinUI tests failed: {failure}", failure);
    }

    private sealed partial class TestApplication : Numeris.App
    {
        private readonly Action<Exception> _fail;
        private readonly string? _captureDirectory;
        private readonly bool _aiOnly;
        private readonly bool _chartsOnly;
        public TestApplication(Action<Exception> fail, string? captureDirectory, bool aiOnly, bool chartsOnly)
        {
            _fail = fail;
            _captureDirectory = captureDirectory;
            _aiOnly = aiOnly;
            _chartsOnly = chartsOnly;
            if (captureDirectory is not null) Directory.CreateDirectory(captureDirectory);
        }

        protected override async void OnLaunched(LaunchActivatedEventArgs args)
        {
            Window? window = null;
            var directory = Path.Combine(Path.GetTempPath(), "Numeris-ui-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                using var database = (SqliteDatabase)typeof(DatabaseReviewRegressionTests)
                    .GetMethod("CreateDatabase", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null)!;
                var settings = (SettingsStore)Activator.CreateInstance(typeof(SettingsStore),
                    BindingFlags.Instance | BindingFlags.NonPublic, null,
                    new object[] { Path.Combine(directory, "settings.json") }, null)!;
                var services = new ServiceCollection();
                foreach (var type in typeof(Numeris.App).Assembly.GetTypes().Where(type => type.IsPublic && !type.IsAbstract
                    && (type.Namespace?.StartsWith("Numeris.Services", StringComparison.Ordinal) == true
                        || type.Namespace?.StartsWith("Numeris.ViewModels", StringComparison.Ordinal) == true)))
                {
                    if (type.Name.EndsWith("Repository", StringComparison.Ordinal)
                        || type.Name.EndsWith("Service", StringComparison.Ordinal)
                        || type.Name.EndsWith("Client", StringComparison.Ordinal)
                        || type.Name.EndsWith("Flow", StringComparison.Ordinal)
                        || type.Name.EndsWith("ViewModel", StringComparison.Ordinal)) services.AddTransient(type);
                }
                services.AddSingleton(database);
                services.AddSingleton<AndroidReportExporter>();
                services.AddSingleton<Numeris.Services.Api.AppReportHttp>();
                services.AddSingleton<Numeris.Services.Sync.AppReportingClients>();
                services.AddSingleton(settings);
                services.AddSingleton(CredentialVaultRegressionTests.CreateVault());
                services.AddSingleton(new AiLocalStore(Path.Combine(directory, "ai-analysis-state.json")));
                services.AddSingleton<AiResponseValidator>();
                services.AddSingleton<IOpenAiAnalysisClient>(new AiAnalysisRegressionTests.FakeClient());
                services.AddSingleton<AiAnalysisService>();
                services.AddSingleton<ShellViewModel>();
                services.AddTransient<Numeris.MainWindow>();
                using var provider = services.BuildServiceProvider();
                typeof(Numeris.App).GetProperty(nameof(Services))!.SetValue(null, provider);
                window = new Window();
                window.AppWindow.Resize(new Windows.Graphics.SizeInt32(1440, 900));
                window.Activate();
                if (_chartsOnly)
                {
                    await ChartUiRegressionTests.RunAsync(window, provider, database, _captureDirectory);
                    return;
                }
                if (_aiOnly)
                {
                    await AiUiRegressionTests.RunAsync(window, provider, database, _captureDirectory);
                    return;
                }
                foreach (var report in new[] { "Cloudflare", "Bing", "Search" })
                {
                    ReportRefreshRegressionTests.HidesIncompleteSiteComparisons(report);
                    Console.WriteLine($"PASS {report} period comparisons require every site's complete coverage");
                }
                await CheckPagesAsync(window, provider, _captureDirectory, "empty");
                await CheckAppsAsync(window, false);
                await SeedReportsAsync(database);
                var apps = provider.GetRequiredService<Numeris.Services.Database.Repositories.AppReportingRepository>();
                var appBinding = await apps.SetBindingAsync(Numeris.Models.AppReporting.AppReportSource.PostHog, new(), false);
                var appDay = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-2).ToString("yyyy-MM-dd");
                var appWrite = await apps.BeginAsync(appBinding, Numeris.Models.AppReporting.AppReportCatalog.Events, appDay);
                await apps.StageAsync(appWrite,
                    [new("native-fixture", "app opened", "{}", appDay, Subject: "synthetic", Version: "1.0.0", Build: "1")], null);
                await apps.CompleteAsync(appWrite, appDay, appDay);
                var firebase = await apps.SetBindingAsync(AppReportSource.Firebase, new(), false);
                var crashReport = "firebase.crashlytics.report.stability";
                await SeedAppReportAsync(firebase, crashReport, "days:30",
                    new AppReportRow("rate", "Crash-free sessions", "{}", appDay, Metric: "crashFreeSessionsPercentage", Amount: 0.998m, Denominator: 500));
                await SeedAppReportAsync(firebase, crashReport, "daily:days:30",
                    new AppReportRow("rate-day", "Crash-free sessions", "{}", appDay, Metric: "crashFreeSessionsPercentage", Amount: 0.998m, Denominator: 500));
                await SeedAppReportAsync(firebase, "firebase.crashlytics.report.topIssues", "days:30",
                    new("issue1", "Editor / Events", """{"group":{"name":"fixture"}}""", appDay, Dimension: "issue", Metric: "eventsCount", Amount: 8),
                    new("issue-users1", "Editor / Affected users", """{"group":{"name":"fixture"}}""", appDay, Dimension: "issue", Metric: "impactedUsersCount", Amount: 3));
                var play = await apps.SetBindingAsync(AppReportSource.Play, new(), false);
                await SeedAppReportAsync(play, AppReportCatalog.StorePerformance, "monthly:fixture",
                    new("visitors", "Store listing visitors", "{}", appDay, Dimension: "country / FI", Metric: "Store listing visitors", Amount: 24),
                    new("acquired", "Store listing acquisitions", "{}", appDay, Dimension: "country / FI", Metric: "Store listing acquisitions", Amount: 6),
                    new("other-breakdown", "Store listing acquisitions", "{}", appDay, Dimension: "traffic_source / search", Metric: "Store listing acquisitions", Amount: 6));
                await SeedAppReportAsync(play, "play.reviews", "snapshot",
                    new AppReportRow("rated-review", "Written review", "{}", appDay, Metric: "rating", Amount: 5, Unit: "stars"));
                var appPeriod = new AppReportPeriod(null, appDay);
                var storeDay = (await apps.ReadStoreDaysAsync(appPeriod, CancellationToken.None)).Single();
                Require(storeDay.Visitors == 24 && storeDay.Acquisitions == 6, "Daily store totals use a single breakdown");
                var rating = (await apps.ReadReviewRatingsAsync(appPeriod, CancellationToken.None)).Single();
                Require(rating.Stars == 5 && rating.Count == 1, "Review distribution keeps the star count");
                if (_captureDirectory is not null)
                    await provider.GetRequiredService<AndroidReportExporter>().ExportAsync(
                        Path.Combine(_captureDirectory, "windows-visual.nmrx"), "synthetic fixture pässphrase".ToCharArray());
                await CheckPagesAsync(window, provider, _captureDirectory, "cached");
                await CheckAppsAsync(window, true);
                if (_captureDirectory is not null)
                    await CaptureRedesignedShellAsync(provider, _captureDirectory);
                await CheckPeriodMotionAsync(window);
                CheckControls(window);
                CheckConverters();
                await CheckLegacyImportStartupAsync(this, provider, database, directory);
                await AiUiRegressionTests.RunAsync(window, provider, database, _captureDirectory);
                window.Content = null;

                async Task SeedAppReportAsync(AppReportBinding binding, string report, string scope, params AppReportRow[] rows)
                {
                    var write = await apps.BeginAsync(binding, report, scope);
                    await apps.StageAsync(write, rows, null);
                    await apps.CompleteAsync(write, appDay, appDay);
                }
            }
            catch (Exception ex) { _fail(ex); }
            finally
            {
                window?.Close();
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                Directory.Delete(directory, recursive: true);
                Exit();
            }
        }
    }

    private static async Task CheckAppsAsync(Window window, bool cached)
    {
        var originalSize = window.AppWindow.Size;
        var page = new AppsPage();
        window.Content = page;
        var active = (KpiCard)page.FindName("ActiveCard");
        var coverage = (TextBlock)page.FindName("UsageCoverage");
        for (var attempt = 0; attempt < 30 && string.IsNullOrEmpty(coverage.Text); attempt++) await Task.Delay(50);
        Require(page.IsLoaded && active.Value == (cached ? "1" : "—") && coverage.Text.Length > 0,
            $"Apps should show the isolated Overview for cached={cached}. Saw {active.Value}. {coverage.Text} {((InfoBar)page.FindName("OperationStatus")).Message}");
        var root = (Grid)page.FindName("AppsRoot");
        var overview = (ScrollViewer)page.FindName("Overview");
        var period = (PeriodSelector)page.FindName("ReportPeriod");
        var refresh = (Button)page.FindName("RefreshButton");
        window.AppWindow.Resize(new Windows.Graphics.SizeInt32(
            (int)Math.Ceiling(1300 * page.XamlRoot.RasterizationScale), originalSize.Height));
        await Task.Delay(100);
        var widePeriod = period.TransformToVisual(root).TransformPoint(default);
        var wideRefresh = refresh.TransformToVisual(root).TransformPoint(default);
        CheckPeriodHeight(period, "Wide Apps");
        CheckToolbarAlignment(page, period, wide: true);
        Require(Math.Abs(root.ActualWidth - wideRefresh.X - refresh.ActualWidth - overview.Margin.Right) < 1,
            "The wide Apps toolbar must align with the right edge of the report content");
        var tabs = (SelectorBar)page.FindName("AppTabs");
        var catalog = (ListView)page.FindName("ReportCatalog");
        var reportPane = (Grid)page.FindName("ReportPane");
        var title = (TextBlock)page.FindName("ReportTitle");
        var summary = (ScrollViewer)page.FindName("SourceSummary");
        var browser = (Grid)page.FindName("Browser");
        var browse = (Button)page.FindName("BrowseReports");
        var backToSummary = (Button)page.FindName("BackToSummary");
        Require(page.FindName("ConfigureSource") is null, "Source configuration belongs in Sources");
        foreach (var (tab, heading, primary, other) in new[]
        {
            (1, "App usage", AppReportCatalog.Events, "posthog.event-definitions"),
            (2, "App stability", AppReportCatalog.Crashlytics, "firebase.bigquery.sessions"),
            (3, "Store performance", AppReportCatalog.StorePerformance, "play.installs"),
        })
        {
            tabs.SelectedItem = tabs.Items[tab];
            await Task.Delay(100);
            if (tab == 3 && !cached) CheckSelectedTabStates(tabs.Items[tab]);
            Require(summary.Visibility == Visibility.Visible && browser.Visibility == Visibility.Collapsed
                && ((TextBlock)page.FindName("SummaryTitle")).Text == heading, "Each source opens its summary first");
            var status = ((InfoBar)page.FindName("OperationStatus")).Message;
            if (tab == 1)
            {
                Require(((KpiCard)page.FindName("PostHogActive")).Value == (cached ? "1" : "—"), $"PostHog usage: {status}");
                Require(((HorizontalBars)page.FindName("TopEvents")).Items?.Count() == (cached ? 1 : 0), "Top event aggregates");
            }
            if (tab == 2)
            {
                Require(((TextBlock)page.FindName("FirebaseRate")).Text == (cached ? "99.80%" : "—"), $"Firebase sessions: {status}");
                Require(((ItemsControl)page.FindName("IssueRows")).Items.OfType<CrashIssueDisplay>().SingleOrDefault()?.Users
                    == (cached ? "3" : null), "Crash issues must use the corresponding affected-user metric");
            }
            if (tab == 3)
            {
                Require(((KpiCard)page.FindName("ConversionRate")).Value == (cached ? "25.0%" : "—"), $"Store conversion: {status}");
                Require(((TextBlock)page.FindName("RatingAverage")).Text == (cached ? "5.0 / 5" : "—"), $"Review ratings: {status}");
            }
            var chartName = tab == 1 ? "PostHogChart" : tab == 2 ? "FirebaseChart" : "AcquisitionChart";
            var chart = Descendants((Border)page.FindName(chartName)).OfType<LiveChartsCore.SkiaSharpView.WinUI.CartesianChart>().Single();
            Require(chart.Visibility == (cached ? Visibility.Visible : Visibility.Collapsed), $"{heading} chart visibility: {status}");
            Invoke(browse);
            await Task.Delay(100);
            Require(catalog.SelectionMode == ListViewSelectionMode.Single,
                "Report choices must be selectable by the user");
            Require(catalog.SelectedItem is AppReportChoice choice && choice.Report.Key == primary
                && reportPane.Visibility == Visibility.Visible && title.Text == choice.Report.Title,
                "Opening a wide report tab must select and show its first report");
            await SelectReportAsync(other);
            Invoke(backToSummary);
            await Task.Delay(100);
            Require(summary.Visibility == Visibility.Visible && browser.Visibility == Visibility.Collapsed,
                "Back to summary closes the report browser");
        }
        tabs.SelectedItem = tabs.Items[1];
        await Task.Delay(100);
        Invoke(browse);
        await Task.Delay(100);
        await SelectReportAsync(AppReportCatalog.Events);
        var reports = (ListView)page.FindName("ReportRows");
        Require(reports.Items.Count == (cached ? 1 : 0), "The PostHog report browser reads cached data without a connected account");
        Require(((TextBlock)page.FindName("ReportEmpty")).Visibility == (cached ? Visibility.Collapsed : Visibility.Visible),
            "The report must clearly distinguish empty and populated results");
        window.AppWindow.Resize(new Windows.Graphics.SizeInt32(680, originalSize.Height));
        await Task.Delay(100);
        var narrowPeriod = period.TransformToVisual(root).TransformPoint(default);
        var narrowRefresh = refresh.TransformToVisual(root).TransformPoint(default);
        CheckPeriodHeight(period, "Narrow Apps");
        CheckToolbarAlignment(page, period, wide: false);
        Require(Math.Abs(narrowPeriod.X - overview.Margin.Left) < 1 && narrowPeriod.Y > widePeriod.Y,
            "The narrow Apps period selector must sit below the title at the report's left edge");
        Require(Math.Abs(root.ActualWidth - narrowRefresh.X - refresh.ActualWidth - overview.Margin.Right) < 1,
            "The narrow Apps toolbar must keep the refresh button within the report margins");
        var back = (Button)page.FindName("BackToReports");
        Require(back.Visibility == Visibility.Visible,
            "Narrow Apps content provides a return path from a report");
        ((IInvokeProvider)new ButtonAutomationPeer(back).GetPattern(PatternInterface.Invoke)).Invoke();
        await Task.Delay(100);
        Require(reportPane.Visibility == Visibility.Collapsed, "Back to reports must return to the narrow catalog");
        await SelectReportAsync(AppReportCatalog.Events);
        window.AppWindow.Resize(originalSize);
        Console.WriteLine($"PASS Apps native browser ({(cached ? "cached" : "empty")})");

        static void Invoke(Button button)
            => ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();

        async Task SelectReportAsync(string key)
        {
            var report = catalog.Items.OfType<AppReportChoice>().Single(choice => choice.Report.Key == key);
            catalog.ScrollIntoView(report);
            await Task.Delay(100);
            var item = (ListViewItem)catalog.ContainerFromItem(report);
            Require(item is not null, "The report choice must have a native item container");
            var peer = new ListViewItemDataAutomationPeer(report, new ListViewAutomationPeer(catalog));
            var selection = peer.GetPattern(PatternInterface.SelectionItem) as ISelectionItemProvider;
            Require(selection is not null, "The report choice must expose native selection");
            selection!.Select();
            await Task.Delay(100);
            Require(ReferenceEquals(catalog.SelectedItem, report) && reportPane.Visibility == Visibility.Visible && title.Text == report.Report.Title,
                "Selecting the native report item must open its details");
        }
    }

    private static async Task CheckLegacyImportStartupAsync(Numeris.App app, ServiceProvider provider,
        SqliteDatabase database, string directory)
    {
        var sourcePath = Path.Combine(directory, "legacy.db");
        using (var source = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={sourcePath};Pooling=False"))
        {
            source.Open();
            source.Execute("""
                CREATE TABLE connections (id TEXT, source TEXT, status TEXT, config TEXT);
                INSERT INTO connections VALUES ('cf','cloudflare','connected','{"domain":"test.example","zone_id":"zone"}');
                """);
        }
        var privateFailure = new UnauthorizedAccessException("Synthetic private credential detail");
        var vault = CredentialVaultRegressionTests.CreateVault((_, _) => throw privateFailure);
        var migration = new Numeris.Services.Migration.LegacyDataMigrationService(database, vault);
        var import = typeof(Numeris.Services.Migration.LegacyDataMigrationService).GetMethod("ImportCloudflareAsync",
            BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(string) }, null)!;
        Exception? observedFailure = null;
        foreach (var failImport in new[] { false, true })
        {
            var importCalled = false;
            Action runImport = () =>
            {
                importCalled = true;
                if (!failImport) return;
                try { ((Task)import.Invoke(migration, new object[] { sourcePath })!).GetAwaiter().GetResult(); }
                catch (Exception ex) { observedFailure = ex; throw; }
            };
            Window? mainWindow = null;
            try
            {
                await (Task)typeof(Numeris.App).GetMethod("LaunchMainWindow", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(app, new object[] { runImport })!;
                mainWindow = (Window)typeof(Numeris.App).GetField("_window", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(app)!;
                await Task.Delay(100);
                var root = (FrameworkElement)mainWindow.Content;
                var warning = (InfoBar)root.FindName("LegacyImportInfoBar");
                Require(importCalled && root.IsLoaded && warning.IsOpen == failImport,
                    "Startup must open the native main window and warn only when the optional legacy import fails");
                if (!failImport)
                {
                    var shell = provider.GetRequiredService<ShellViewModel>();
                    var frame = (Frame)root.FindName("ContentFrame");
                    shell.NavigateTo("apps", "Play");
                    await Task.Delay(100);
                    Require(frame.Content is AppsPage appsPage
                        && ((SelectorBar)appsPage.FindName("AppTabs")).SelectedItem?.Tag as string == "Play",
                        "The main navigation must open Apps and consume its requested provider tab");
                    shell.NavigateTo("cloudflare", "traffic");
                    await Task.Delay(100);
                    Require(frame.Content is CloudflarePage trafficPage && trafficPage.ViewModel.ActiveTab == "traffic",
                        "The first navigation request must open the requested report tab");
                    shell.NavigateTo("cloudflare", "status");
                    await Task.Delay(100);
                    Require(frame.Content is CloudflarePage statusPage && statusPage.ViewModel.ActiveTab == "status"
                        && shell.TakePendingTab("cloudflare") is null,
                        "A request for the selected report page must open and consume its new tab");
                    var selectedPage = frame.Content;
                    shell.NavigateTo("unknown-page", "status");
                    await Task.Delay(100);
                    Require(ReferenceEquals(frame.Content, selectedPage) && shell.LastPage == "cloudflare",
                        "An unknown navigation target must preserve the current page");
                }
                if (failImport)
                {
                    Require(observedFailure is InvalidOperationException && ReferenceEquals(observedFailure.InnerException, privateFailure),
                        "The migration must preserve the original credential read failure");
                    Require(warning.Severity == InfoBarSeverity.Warning
                        && warning.Message.Contains("Could not read saved credentials", StringComparison.Ordinal)
                        && !warning.Message.Contains("Synthetic private credential detail", StringComparison.Ordinal),
                        "The startup warning must expose safe credential recovery text without private details");
                    provider.GetRequiredService<ShellViewModel>().SelectedPeriod = Period.Last30Days;
                    Require(warning.IsOpen, "Saving shell preferences must not clear the legacy import warning");
                }
            }
            finally { mainWindow?.Close(); }
        }
    }

    private static async Task CaptureRedesignedShellAsync(ServiceProvider provider, string directory)
    {
        var shell = provider.GetRequiredService<ShellViewModel>();
        shell.SelectedDomain = "all";
        shell.SelectedPeriod = Period.Last7Days;
        var window = provider.GetRequiredService<Numeris.MainWindow>();
        var connections = provider.GetRequiredService<ConnectionsRepository>();
        await connections.UpsertCloudflareAsync(new CloudflareConnectionConfig
        {
            Domain = "charts.example",
            ZoneId = "0123456789abcdef0123456789abcdef",
        }, "connected");
        await connections.UpdateCloudflareLastSyncAsync("charts.example", DateTime.Now.AddMinutes(-12).ToString("s"));
        try
        {
            window.Activate();
            window.CompleteStartup();
            var root = (FrameworkElement)window.Content;
            var frame = (Frame)root.FindName("ContentFrame");
            var accessibility = new Windows.UI.ViewManagement.AccessibilitySettings();
            var textScale = new Windows.UI.ViewManagement.UISettings().TextScaleFactor;
            Console.WriteLine($"Windows text scale {textScale:P0}, high contrast {accessibility.HighContrast}");
            foreach (var width in new[] { 1440, 900 })
            {
                ResizeCaptureWindow(window, width, 1000);
                foreach (var (route, tab) in new[]
                {
                    ("dashboard", ""), ("search", "indexing"), ("sources", ""),
                    ("cloudflare", "traffic"), ("bing", ""), ("performance", ""), ("health", ""), ("apps", ""),
                })
                {
                    if (width == 900 && route is not ("dashboard" or "search" or "sources" or "cloudflare")) continue;
                    shell.NavigateTo(route, tab);
                    await Task.Delay(150);
                    var page = (Page)frame.Content;
                    if (page is DashboardPage overview)
                        await overview.ViewModel.LoadAsync();
                    if (page is SearchConsolePage search)
                    {
                        await search.ViewModel.LoadAsync();
                        Require(search.ViewModel.InspectedCountText == "12"
                            && search.ViewModel.IndexedCountText == "10"
                            && search.ViewModel.NotIndexedCountText == "2",
                            "The indexing summary must exclude three uninspected URLs and the removed URL");
                    }
                    if (page is SourcesPage sources && width == 1440)
                    {
                        var field = (TextBox)sources.FindName("CloudflareDomainField");
                        var token = (PasswordBox)sources.FindName("CfTokenBox");
                        Require(Equals(field.Header, "Domain") && Equals(token.Header, "API token"),
                            "Cloudflare fields must have native labels and mask the token");
                        var actions = (StackPanel)sources.FindName("CloudflareFormActions");
                        var save = actions.Children.OfType<Button>().Single(button => Equals(button.Content, "Save"));
                        var test = actions.Children.OfType<Button>().Single(button => Equals(button.Content, "Test"));
                        Require(save.UseSystemFocusVisuals && test.UseSystemFocusVisuals,
                            "Both form actions must use the native keyboard focus rectangle");
                        foreach (var action in new[] { save, test })
                        {
                            Require(action.Focus(FocusState.Keyboard) && action.FocusState == FocusState.Keyboard,
                                "Both a filled and an outlined action must accept keyboard focus");
                        }
                    }
                    await Task.Delay(420);
                    if ((page.FindName("PeriodSelector") ?? page.FindName("ReportPeriod")) is PeriodSelector toolbarPeriod)
                        CheckToolbarAlignment(page, toolbarPeriod, wide: width == 1440);
                    if (page is SearchConsolePage indexing && width == 900)
                    {
                        var panel = (Grid)indexing.FindName("IndexingPanel");
                        var table = (ListView)indexing.FindName("IndexingUrls");
                        var tableScroll = Descendants(table).OfType<ScrollViewer>().First();
                        Require(panel.ActualWidth < 760 && tableScroll.ScrollableWidth > 0,
                            "The narrow indexing summary must fit the viewport while Coverage remains scrollable in the table");
                    }
                    await CaptureAsync(root, directory, $"shell-{route}-{width}");
                    if (page is DashboardPage dashboard && width == 1440)
                    {
                        dashboard.ViewModel.ToggleSite("knittoolsapp.com");
                        Require(shell.SelectedDomain == "knittoolsapp.com", "Selecting a site must focus the shared report domain");
                        dashboard.ViewModel.ToggleSite("knittoolsapp.com");
                        Require(shell.SelectedDomain == "all", "Selecting the same site again must return to all domains");
                        await dashboard.PageDetail.OpenAsync("knittoolsapp.com", "/");
                        await Task.Delay(170);
                        Require(dashboard.PageDetail.IsOpen, "The cached page details must open in the native shell");
                        await CaptureAsync(root, directory, "shell-page-detail-1440");
                        var close = (Button)dashboard.FindName("ClosePanelButton");
                        Require(close.KeyboardAccelerators.Any(key => key.Key == Windows.System.VirtualKey.Escape),
                            "Escape must be registered on the native detail panel close action");
                        ((IInvokeProvider)new ButtonAutomationPeer(close).GetPattern(PatternInterface.Invoke)).Invoke();
                        Require(!dashboard.PageDetail.IsOpen, "The detail panel close action must dismiss it");
                    }

                }
                Console.WriteLine($"PASS redesigned shell at {window.AppWindow.Size.Width}px window, {root.ActualWidth:0} DIP content, DPI {root.XamlRoot.RasterizationScale * 96:0}");
            }
        }
        finally { window.Close(); }
    }

    internal static void ResizeCaptureWindow(Window window, int width, int height)
    {
        window.AppWindow.Resize(new(width, height));
        if (window.AppWindow.Size.Width >= width && window.AppWindow.Size.Height >= height) return;

        // The isolated image fixture can extend off the display without changing its resolution.
        const uint noMove = 0x0002, noZOrder = 0x0004, noActivate = 0x0010, noSendChanging = 0x0400;
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
        if (!SetWindowPos(handle, 0, 0, 0, width, height, noMove | noZOrder | noActivate | noSendChanging))
            throw new InvalidOperationException("Could not resize the isolated capture window.");
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    private static void CheckPeriodHeight(PeriodSelector selector, string page)
    {
        var surface = (Border)selector.FindName("SelectorSurface");
        var segments = ((Grid)surface.Child).Children.OfType<Button>();
        var contentHeight = segments.Max(segment => segment.DesiredSize.Height)
            + surface.Padding.Top + surface.Padding.Bottom + surface.BorderThickness.Top + surface.BorderThickness.Bottom;
        var expected = Math.Max(surface.MinHeight, contentHeight);
        Require(Math.Abs(surface.ActualHeight - expected) < 1,
            $"{page} period selector must fit its segments, expected {expected:F1} DIP, got {surface.ActualHeight:F1} DIP");
    }

    private static void CheckToolbarAlignment(Page page, PeriodSelector period, bool wide)
    {
        var header = (FrameworkElement)page.FindName("HeaderControls");
        var surface = (Border)period.FindName("SelectorSurface");
        var refresh = (Button)page.FindName("RefreshButton");
        var layout = $"{page.GetType().Name} {(wide ? "wide" : "narrow")} toolbar";
        var refreshTopLeft = refresh.TransformToVisual(page).TransformPoint(default);
        Require(refreshTopLeft.X >= 0 && refreshTopLeft.X + refresh.ActualWidth <= page.ActualWidth + 1,
            $"{layout} refresh {refreshTopLeft.X:F1}–{refreshTopLeft.X + refresh.ActualWidth:F1} must be inside the {page.ActualWidth:F1} DIP page");
        var periodY = CenterY(surface, header);
        Require(Math.Abs(periodY - CenterY(refresh, header)) < 1,
            $"{layout} period center {periodY:F1} and refresh center {CenterY(refresh, header):F1} must align");

        if (page.FindName("DomainCombo") is ComboBox domain)
        {
            var domainY = CenterY(domain, header);
            Require(wide ? Math.Abs(periodY - domainY) < 1 : domainY + domain.ActualHeight / 2 < periodY - surface.ActualHeight / 2,
                $"{layout} domain center {domainY:F1} must align with the period center {periodY:F1} when wide and sit above it when stacked");
            Require(Math.Abs(surface.ActualHeight - domain.ActualHeight) < 1, $"{layout} domain and period surfaces must have matching heights");
        }
        if (wide && page.FindName("AskAiButton") is Button aiChat)
            Require(Math.Abs(periodY - CenterY(aiChat, header)) < 1, $"{layout} AI chat button must align with the period selector");
        Require(Math.Abs(surface.ActualHeight - refresh.ActualHeight) < 1, $"{layout} period and refresh surfaces must have matching heights");

        static double CenterY(FrameworkElement element, FrameworkElement ancestor)
            => element.TransformToVisual(ancestor).TransformPoint(new(0, element.ActualHeight / 2)).Y;
    }

    private static void CheckSelectedTabStates(SelectorBarItem item)
    {
        Require(item.IsSelected, "Google Play must be selected for the hover regression check");
        var root = Descendants(item).OfType<Grid>().Single(grid => grid.Name == "PART_ContainerRoot");
        Require(root.BackgroundTransition?.Duration > TimeSpan.Zero, "Tab background changes must use a WinUI transition");
        var label = Descendants(root).OfType<TextBlock>().Single(text => text.Name == "PART_TextVisual");
        var expectedBackground = (SolidColorBrush)Numeris.Themes.ThemeResources.Brush("SelectorBarItemBackgroundSelected");
        var expectedForeground = (SolidColorBrush)Numeris.Themes.ThemeResources.Brush("SelectorBarItemForegroundSelected");
        foreach (var state in new[] { "SelectedNormal", "SelectedPointerOver", "SelectedPressed", "SelectedNormal" })
        {
            Require(VisualStateManager.GoToState(item, state, true), $"The native tab must expose {state}");
            Require(root.Background is SolidColorBrush fill && fill.Color == expectedBackground.Color
                && label.Foreground is SolidColorBrush text && text.Color == expectedForeground.Color,
                $"{state} must keep the selected tab fill and text colors");
        }
        Console.WriteLine("PASS selected tab retains its colors during hover and press");
    }

    private static async Task CheckPeriodMotionAsync(Window window)
    {
        var period = new PeriodSelector();
        window.Content = period;
        await Task.Delay(100);
        Require(period.IsLoaded, "The period motion check needs a loaded toolbar");
        var highlight = (Border)period.FindName("SelectionHighlight");
        var storyboardField = typeof(PeriodSelector).GetField("_selectionMotion", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var animate = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
        foreach (var (value, column) in new[] { (Period.Last30Days, 1), (Period.Last90Days, 2), (Period.Last7Days, 0) })
        {
            period.SelectedPeriod = value;
            Require(Grid.GetColumn(highlight) == column, "The highlight must follow the latest period selection immediately");
            Require((storyboardField.GetValue(period) is Microsoft.UI.Xaml.Media.Animation.Storyboard) == animate,
                "Motion must follow the Windows animation effects setting");
        }
        if (animate)
        {
            var storyboard = (Microsoft.UI.Xaml.Media.Animation.Storyboard)storyboardField.GetValue(period)!;
            Require(storyboard.GetCurrentState() == Microsoft.UI.Xaml.Media.Animation.ClockState.Active,
                "The most recent selection must start a native animation");
        }
        await Task.Delay(210);
        Require(Grid.GetColumn(highlight) == 0 && Math.Abs(((TranslateTransform)highlight.RenderTransform).X) < 0.1,
            "Rapid changes must settle on the most recent selection without leaving an offset");
        Console.WriteLine($"PASS period selection settles after rapid changes, Windows animations enabled: {animate}");
    }

    private static async Task CheckPagesAsync(Window window, ServiceProvider provider, string? captureDirectory, string state)
    {
        foreach (var type in ReportPages)
        {
            var page = (Page)Activator.CreateInstance(type)!;
            window.Content = page;
            await Task.Delay(100);
            Require(page.IsLoaded, type.Name + " must load in the native visual tree");
            var model = type.GetProperty("ViewModel")!.GetValue(page)!;
            await (Task)model.GetType().GetMethod("LoadAsync")!.Invoke(model, null)!;
            var loading = model.GetType().GetProperty("IsLoading");
            Require(loading is null || !(bool)loading.GetValue(model)!, type.Name + " must finish loading");
            await CaptureAsync(page, captureDirectory, state + "-" + type.Name);

            if (page is CloudflarePage)
            {
                var chartHost = (Border)page.FindName("TrafficChartHost");
                var trafficChart = ((Grid)chartHost.Child).Children.OfType<LiveChartsCore.SkiaSharpView.WinUI.CartesianChart>().Single();
                Require(trafficChart.Series.Count() > 1 && trafficChart.LegendPosition == LiveChartsCore.Measure.LegendPosition.Top,
                    "The native traffic chart must expose a legend for its multiple series");
                var originalSize = window.AppWindow.Size;
                foreach (var width in new[] { 900, 1400, 900 })
                {
                    window.AppWindow.Resize(new Windows.Graphics.SizeInt32((int)Math.Ceiling(width * page.XamlRoot.RasterizationScale), originalSize.Height));
                    await Task.Delay(100);
                    foreach (var name in new[] { "TopCountriesCard", "TopPagesCard", "WaReferrersCard", "WaPagesCard", "WaCountriesCard" })
                    {
                        var card = (FrameworkElement)page.FindName(name);
                        Require(Grid.GetColumnSpan(card) == (width < 1180 ? (name.StartsWith("Wa", StringComparison.Ordinal) ? 3 : 2) : 1),
                            "Cloudflare cards must fill the narrow layout and restore separate columns in the wide layout");
                    }
                }
                window.AppWindow.Resize(originalSize);
            }
            if (page is HealthPage)
            {
                var originalSize = window.AppWindow.Size;
                var scroll = (ScrollViewer)page.FindName("HealthContentScrollViewer");
                var list = (ListView)page.FindName("SitemapUrlsList");
                foreach (var height in new[] { 650, 850 })
                {
                    window.AppWindow.Resize(new Windows.Graphics.SizeInt32(originalSize.Width, height));
                    await Task.Delay(100);
                    Require(list.MaxHeight > 0 && Math.Abs(list.MaxHeight - scroll.ActualHeight) < 0.5,
                        "Sitemap rows must retain a positive viewport bound after each native window resize");
                }
                window.AppWindow.Resize(originalSize);
            }

            if (page.FindName("TabBar") is SelectorBar tabs)
            {
                foreach (var tab in tabs.Items)
                {
                    tabs.SelectedItem = tab;
                    await Task.Delay(100);
                    var activeTab = model.GetType().GetProperty("ActiveTab");
                    if (activeTab is not null)
                        Require((string)activeTab.GetValue(model)! == (string)tab.Tag, type.Name + " must select the requested report tab");
                    await CaptureAsync(page, captureDirectory, state + "-" + type.Name + "-" + tab.Tag);
                }
            }
            if (page.FindName("PeriodSelector") is PeriodSelector period)
            {
                CheckPeriodHeight(period, type.Name);
                if (state == "empty")
                {
                    var originalSize = window.AppWindow.Size;
                    foreach (var width in new[] { 1400, 900 })
                    {
                        ResizeCaptureWindow(window, (int)Math.Ceiling(width * page.XamlRoot.RasterizationScale), originalSize.Height);
                        await Task.Delay(100);
                        CheckToolbarAlignment(page, period, wide: width == 1400);
                        if (page is CloudflarePage)
                            await CaptureAsync((FrameworkElement)page.FindName("HeaderControls"), captureDirectory, $"cloudflare-toolbar-{width}");
                    }
                    window.AppWindow.Resize(originalSize);
                    Console.WriteLine($"PASS {type.Name} toolbar alignment at wide and narrow widths");
                }
                period.SelectedPeriod = Period.Last30Days;
                InvokeHandler(page, "PeriodSelector_SelectionChanged", period, EventArgs.Empty);
                Require(provider.GetRequiredService<ShellViewModel>().SelectedPeriod == Period.Last30Days,
                    "Report period must propagate to the shared shell");
                period.SelectedPeriod = Period.Last7Days;
                InvokeHandler(page, "PeriodSelector_SelectionChanged", period, EventArgs.Empty);
            }
            foreach (var name in FilterNames)
            {
                if (page.FindName(name) is not ComboBox combo || combo.Items.Count < 2) continue;
                combo.SelectedIndex = 1;
                await Task.Delay(30);
                combo.SelectedIndex = 0;
            }
            await (Task)model.GetType().GetMethod("LoadAsync")!.Invoke(model, null)!;
            if (model is DashboardViewModel dashboard)
            {
                var comparable = dashboard.TrafficSeries.Count(series => series.IsVisibleAtLegend);
                Require(comparable == 2, "Overview must expose just the current and previous visitor series");
            }
            if (model is SourcesViewModel sources)
            {
                foreach (var expander in Descendants(page).OfType<Expander>())
                {
                    expander.IsExpanded = true;
                    await Task.Delay(100);
                    await CaptureAsync(expander, captureDirectory, state + "-Sources-form-" + Array.IndexOf(Descendants(page).OfType<Expander>().ToArray(), expander));
                }
                if (state == "empty")
                    await CheckFirebaseSetupAsync((SourcesPage)page, provider.GetRequiredService<AppReportingRepository>());
                await sources.Cloudflare.TestAsync();
                await sources.WebAnalytics.TestAsync();
                await sources.WebAnalytics.DiscoverSitesAsync();
                await sources.SearchConsole.TestAsync();
                await sources.SearchConsole.ConnectAsync();
                await sources.Bing.TestAsync();
                await sources.Performance.TestCruxAsync();
                await sources.Performance.TestPageSpeedAsync();
                Require(sources.Cloudflare.CanRun && sources.Bing.CanRun && sources.Performance.CanRun,
                    "Missing-credential validation must release busy states");
            }
            window.Content = null;
            await Task.Delay(30);
            if (model is IDisposable disposable) disposable.Dispose();
        }
    }

    private static async Task CheckFirebaseSetupAsync(SourcesPage page, AppReportingRepository repository)
    {
        var defaults = new AppSourceConfiguration(Project: "knittools-43974",
            AppId: "1:906825433664:android:26da1e83e51496fa5155a5");
        await CheckFieldsAsync(defaults, checkConnect: true);
        Require(await repository.GetBindingAsync(AppReportSource.Firebase) is null,
            "Closing the prefilled dialog must not create a connection");

        var saved = new AppSourceConfiguration(Project: "fixture-previous",
            AppId: "1:123:android:abc", ClientId: "fixture.apps.googleusercontent.com");
        await repository.SetBindingAsync(AppReportSource.Firebase, saved, connected: false);
        await CheckFieldsAsync(saved);
        Console.WriteLine("PASS Firebase settings prefill KnitTools IDs and preserve saved connection settings");

        async Task CheckFieldsAsync(AppSourceConfiguration expected, bool checkConnect = false)
        {
            var setup = (Button)page.FindName("FirebaseSetup");
            InvokeHandler(page, "MobileSetup_Click", setup, new RoutedEventArgs());
            ContentDialog? dialog = null;
            for (var attempt = 0; attempt < 30 && dialog is null; attempt++)
            {
                await Task.Delay(50);
                dialog = VisualTreeHelper.GetOpenPopupsForXamlRoot(page.XamlRoot)
                    .SelectMany(popup => popup.Child is { } child ? Descendants(child).Prepend(child) : [])
                    .OfType<ContentDialog>().SingleOrDefault();
            }
            Require(dialog is not null, "Firebase setup must open a native dialog");
            try
            {
                var panel = (StackPanel)((ScrollViewer)dialog!.Content).Content;
                var fields = panel.Children.OfType<TextBox>().ToDictionary(field => (string)field.Header);
                Require(fields["Firebase project ID"].Text == expected.Project && fields["Firebase Android app ID"].Text == expected.AppId,
                    "Firebase settings must show the expected project and Android app ID");
                var clientId = fields["Google OAuth desktop client ID"];
                Require(clientId.Text == expected.ClientId
                    && fields["BigQuery job project (optional)"].Text == expected.BillingProject
                    && fields["BigQuery dataset location (optional)"].Text == expected.DatasetLocation,
                    "Opening Firebase settings must not fill in missing OAuth or BigQuery values");
                if (checkConnect)
                {
                    clientId.Text = "\u200B123456789-fixture.apps.googleusercontent.com\u200B";
                    var connect = Descendants(dialog).OfType<Button>().Single(button => Equals(button.Content, "Connect"));
                    ((IInvokeProvider)new ButtonAutomationPeer(connect).GetPattern(PatternInterface.Invoke)).Invoke();
                    var status = panel.Children.OfType<TextBlock>().Last();
                    const string expectedMessage = "Enter the connection key or desktop client secret.";
                    for (var attempt = 0; attempt < 30 && status.Text != expectedMessage && !setup.IsEnabled; attempt++) await Task.Delay(50);
                    Require(status.Text == expectedMessage && !setup.IsEnabled,
                        "Firebase Connect must accept surrounding clipboard marks and show the missing-secret error inside the dialog");
                    Require(clientId.Text.Contains("123456789-fixture.apps.googleusercontent.com", StringComparison.Ordinal),
                        "A failed Connect attempt must keep the entered client ID available for correction");
                }
            }
            finally
            {
                dialog!.Hide();
                for (var attempt = 0; attempt < 30 && !setup.IsEnabled; attempt++) await Task.Delay(50);
            }
            Require(setup.IsEnabled, "Firebase settings must be available again after closing");
        }
    }

    internal static System.Collections.Generic.IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    internal static async Task CaptureAsync(UIElement element, string? directory, string name)
    {
        if (directory is null) return;
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        Require(bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0, name + " must have a native rendered size");
        var buffer = await bitmap.GetPixelsAsync();
        using var reader = DataReader.FromBuffer(buffer);
        var pixels = new byte[buffer.Length];
        reader.ReadBytes(pixels);
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels);
        await encoder.FlushAsync();
        using var outputReader = new DataReader(stream.GetInputStreamAt(0));
        await outputReader.LoadAsync((uint)stream.Size);
        var png = new byte[stream.Size];
        outputReader.ReadBytes(png);
        await File.WriteAllBytesAsync(Path.Combine(directory, name + ".png"), png);
    }

    private static readonly Type[] ReportPages =
    [typeof(DashboardPage), typeof(CloudflarePage), typeof(SearchConsolePage), typeof(BingPage),
        typeof(PerformancePage), typeof(HealthPage), typeof(SourcesPage)];
    private static readonly string[] FilterNames =
    ["DomainCombo", "QuerySortCombo", "QueryFilterCombo", "MetricCombo", "FormFactorCombo"];

    private static async Task SeedReportsAsync(SqliteDatabase database)
    {
        var day = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        await database.WriteAsync(connection => connection.Execute("""
            INSERT INTO cloudflare_traffic(domain,date,pageviews,unique_visitors,requests,cached_requests,cached_bytes,total_bytes,threats,fetched_at)
            VALUES ('knittoolsapp.com',@day,500,120,700,400,1000,2000,5,@day);
            INSERT INTO cloudflare_countries(domain,date,country,visitors) VALUES ('knittoolsapp.com',@day,'FI',120);
            INSERT INTO cloudflare_pages(domain,date,path,requests) VALUES ('knittoolsapp.com',@day,'/',700);
            INSERT INTO cloudflare_status_codes VALUES ('knittoolsapp.com',@day,200,680),('knittoolsapp.com',@day,500,20);
            INSERT INTO search_console(site_url,date,kind,query,page,clicks,impressions,ctr,position,country,fetched_at)
            VALUES ('knittoolsapp.com',@day,'daily','','',40,500,0.08,3,'FIN',@day),
                   ('knittoolsapp.com',@day,'query','knitting','',30,400,0.075,4,'FIN',@day),
                   ('knittoolsapp.com',@day,'page','','https://knittoolsapp.com/',40,500,0.08,3,'FIN',@day);
            INSERT INTO search_devices VALUES ('knittoolsapp.com',@day,'MOBILE',30,300,0.1,3);
            INSERT INTO search_page_queries VALUES ('knittoolsapp.com',@day,@day,'https://knittoolsapp.com/','knitting',30,300,0.1,3);
            INSERT INTO web_analytics_daily(domain,date,visits,page_views,fetched_at) VALUES ('knittoolsapp.com',@day,80,130,@day);
            INSERT INTO web_analytics_countries(domain,date,country,visits) VALUES ('knittoolsapp.com',@day,'FI',80);
            INSERT INTO web_analytics_pages(domain,date,path,page_views) VALUES ('knittoolsapp.com',@day,'/',80);
            INSERT INTO web_analytics_referrers(domain,date,referrer,visits) VALUES ('knittoolsapp.com',@day,'search.example',80);
            INSERT INTO sitemap_urls(domain,url,discovered_at,last_seen_at,verdict,coverage_state,last_inspected_at)
            VALUES ('knittoolsapp.com','https://knittoolsapp.com/',@day,@day,'PASS','Indexed',@day);
            """, new { day }));
        await database.WriteAsync(connection =>
        {
            long[] visits = [500, 610, 580, 750, 690, 810, 880];
            for (var offset = 0; offset < 14; offset++)
            {
                var reportDay = DateTime.Today.AddDays(offset - 13).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var visitors = visits[offset % 7] - (offset < 7 ? 100 : 0);
                connection.Execute("""
                    INSERT INTO cloudflare_traffic(domain,date,unique_visitors,pageviews,requests,fetched_at)
                    VALUES('charts.example',@reportDay,@visitors,@views,@views,@day)
                    """, new { reportDay, visitors, views = visitors + 220, day });
            }
            for (var row = 1; row <= 15; row++)
            {
                var url = $"https://knittoolsapp.com/page-{row:00}/";
                var verdict = row is 4 or 5 ? "FAIL" : row <= 11 || row == 15 ? "PASS" : null;
                var coverage = verdict == "FAIL" ? "Discovered - currently not indexed" : verdict == "PASS" ? "Indexed" : null;
                connection.Execute("""
                    INSERT INTO sitemap_urls(domain,url,discovered_at,last_seen_at,verdict,coverage_state,last_inspected_at,removed_at)
                    VALUES ('knittoolsapp.com',@url,@day,@day,@verdict,@coverage,@inspected,@removed)
                    """, new { url, day, verdict, coverage, inspected = verdict is null ? null : day, removed = row == 15 ? day : null });
            }
        });
        var performance = new PerformanceRepository(database);
        await performance.UpsertCruxMetricAsync(new CruxMetricPoint
        {
            TargetType = "origin",
            Target = "https://knittoolsapp.com",
            FormFactor = "PHONE",
            CollectionStart = day,
            CollectionEnd = day,
            Metric = "largest_contentful_paint",
            P75 = 2200,
            GoodDensity = 0.8,
            NeedsImprovementDensity = 0.15,
            PoorDensity = 0.05,
            RawJson = "{}",
            FetchedAt = day,
        });
        await performance.UpsertPageSpeedRunAsync(new PageSpeedRun
        {
            Url = "https://knittoolsapp.com/",
            Strategy = "MOBILE",
            AnalysisUtc = day,
            PerformanceScore = 0.85,
            AccessibilityScore = 0.95,
            BestPracticesScore = 1,
            SeoScore = 1,
            RawJson = "{}",
            FetchedAt = day,
        }, [new PageSpeedAudit { Url = "https://knittoolsapp.com/", Strategy = "MOBILE", AnalysisUtc = day,
            AuditId = "test-audit", Title = "Reduce image size", Score = 0.4, DisplayValue = "100 KiB" }]);
        await new HealthRepository(database).RecordUptimeProbeAsync(new UptimeProbeResult
        { Domain = "knittoolsapp.com", Status = "up", StatusCode = 200, ResponseMs = 120 });
        await new HealthRepository(database).RecordUptimeProbeAsync(new UptimeProbeResult
        { Domain = "knittoolsapp.com", Status = "down", StatusCode = 500 });
        var bing = new BingRepository(database);
        await bing.UpsertRankTrafficWithRawItemAsync("https://knittoolsapp.com/", day, 20, 200, "{}", day,
            new BingRawItem { Method = "GetRankAndTrafficStats", SiteUrl = "https://knittoolsapp.com/", ItemKey = day, RawJson = "{}", FetchedAt = day });
        await bing.UpsertQueryStatsWithRawItemAsync("knitting", day, 20, 200, 2, 3,
            new BingRawItem { Method = "GetQueryStats", SiteUrl = "https://knittoolsapp.com/", ItemKey = day, RawJson = "{}", FetchedAt = day });
        await bing.UpsertPageStatsWithRawItemAsync("https://knittoolsapp.com/", day, 20, 200,
            new BingRawItem { Method = "GetPageStats", SiteUrl = "https://knittoolsapp.com/", ItemKey = day, RawJson = "{}", FetchedAt = day });
    }

    private static void CheckControls(Window window)
    {
        var badge = new DeltaBadge { Value = 12.5, Suffix = "%" };
        Require(badge.DisplayText == "▲ +12.5%", "Positive deltas must retain the sign and unit");
        var positive = badge.DeltaBrush;
        badge.Invert = true;
        Require(!ReferenceEquals(positive, badge.DeltaBrush), "Inverted deltas must change semantic color");
        badge.Value = -2;
        Require(badge.DisplayText == "▼ -2%", "Negative deltas must retain their sign");
        badge.ShowSign = false;
        badge.Value = 0;
        Require(badge.DisplayText == "0%" && badge.DeltaBrush is not null, "Zero delta must be neutral");
        var card = new KpiCard { Label = "Visitors", Value = "120", Detail = "Cloudflare", ChangePct = 10 };
        Require(card.ChangeValue == 10 && card.ShowChange == Visibility.Visible && card.ChangeTooltip.StartsWith("+10%", StringComparison.Ordinal), "Card comparison must be visible");
        card.ChangePct = null;
        Require(card.ChangeValue == 0 && card.ShowChange == Visibility.Collapsed && card.ChangeTooltip == "", "Missing comparisons must remain hidden");
        var rows = new ObservableCollection<BarRow> { new() { Label = "FI", Value = 120 }, new() { Label = "SE", Value = 20 } };
        var bars = new HorizontalBars { Items = rows, Compact = true, HighlightTopValue = false };
        window.Content = bars;
        bars.Measure(new Windows.Foundation.Size(500, 300));
        bars.Arrange(new Windows.Foundation.Rect(0, 0, 500, 300));
        Require(((ItemsControl)bars.FindName("ItemsHost")).Items.Count == 2, "Every bar row must render");
        rows.Clear();
        Require(((ItemsControl)bars.FindName("ItemsHost")).Items.Count == 1, "An empty list must render its empty-state message");
        rows.Add(new BarRow { Label = "Zero", Value = 0 });
        bars.Items = null;
        var period = new PeriodSelector();
        var changes = 0;
        period.SelectionChanged += (_, _) => changes++;
        InvokeHandler(period, "Last30Button_Click", period, new RoutedEventArgs());
        InvokeHandler(period, "Last30Button_Click", period, new RoutedEventArgs());
        Require(period.SelectedPeriod == Period.Last30Days && changes == 1, "Repeated period selection must not notify twice");
        InvokeHandler(period, "Last90Button_Click", period, new RoutedEventArgs());
        InvokeHandler(period, "AllButton_Click", period, new RoutedEventArgs());
        InvokeHandler(period, "Last7Button_Click", period, new RoutedEventArgs());
        Require(period.SelectedPeriod == Period.Last7Days && changes == 4, "Each period must be selectable");
    }

    private static void CheckConverters()
    {
        Require((string)new OneDecimalConverter().Convert(1.25, typeof(string), null!, "en") == "1.3", "Decimals must use invariant formatting");
        Require((string)new OneDecimalConverter().Convert(2.5f, typeof(string), null!, "en") == "2.5", "Float values must be formatted");
        Require((string)new OneDecimalConverter().Convert(null!, typeof(string), null!, "en") == "—", "Missing decimals need a placeholder");
        Require((string)new IsoDateTimeDisplayConverter().Convert("invalid", typeof(string), null!, "en") == "invalid", "Unknown timestamps must remain visible");
        Require(((string)new IsoDateTimeDisplayConverter().Convert("2026-01-02T12:30:00Z", typeof(string), null!, "en")).Contains("2026", StringComparison.Ordinal), "ISO timestamps must render a date");
        Require((string)new IsoDateTimeDisplayConverter().Convert("", typeof(string), null!, "en") == "—", "Missing timestamps need a placeholder");
        Require((string)new StatusTextConverter().Convert("not_found", typeof(string), null!, "en") == "Not Found", "Status labels must be human-readable");
        Require((string)new StatusTextConverter().Convert(null!, typeof(string), null!, "en") == "Unknown", "Missing status must remain unknown");
        Require((string)new MillisecondsConverter().Convert(12L, typeof(string), null!, "en") == "12 ms", "Long durations need a unit");
        Require((string)new MillisecondsConverter().Convert(8, typeof(string), null!, "en") == "8 ms", "Integer durations need a unit");
        Require((string)new MillisecondsConverter().Convert(null!, typeof(string), null!, "en") == "—", "Missing durations need a placeholder");
    }

    private static void InvokeHandler(object target, string name, object sender, object args)
        => target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, [sender, args]);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
