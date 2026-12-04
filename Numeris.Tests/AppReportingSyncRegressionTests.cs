using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Numeris.Models;
using Numeris.Models.AppReporting;
using Numeris.Services.Api;
using Numeris.Services.Auth;
using Numeris.Services.Database;
using Numeris.Services.Database.Repositories;
using Numeris.Services.Sync;

internal static partial class AppsReportingRegressionTests
{
    public static void PostHogSync() => PostHogSyncAsync().GetAwaiter().GetResult();

    private static async Task PostHogSyncAsync()
    {
        var deny = false;
        var emptyHistory = false;
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hold = false;
        using var fixture = new ReportingFixture(async request =>
        {
            var uri = request.RequestUri!;
            Require(uri.Host == "eu.posthog.com" && request.Headers.Authorization?.Parameter == "fixture-key",
                "Only the configured PostHog endpoint receives the source key");
            if (uri.AbsolutePath.EndsWith("/actions/", StringComparison.Ordinal))
            {
                if (hold)
                {
                    waiting.SetResult();
                    return await finish.Task;
                }
                return deny ? new(HttpStatusCode.Forbidden) : Json("""{"results":[{"id":"action1","name":"Action"}]}""");
            }
            var sql = await request.Content!.ReadAsStringAsync();
            if (sql.Contains("SELECT 1", StringComparison.Ordinal)) return Json("""{"results":[[1]]}""");
            if (sql.Contains("min(timestamp)", StringComparison.Ordinal))
                return emptyHistory ? Json("""{"results":[]}""") : Json($$"""{"results":[["{{DateTimeOffset.UtcNow:O}}"]]}""");
            return Json("""{"results":[]}""");
        });
        var sync = fixture.Sync;
        const AppReportSource source = AppReportSource.PostHog;
        const string key = "posthog.actions";
        Require((await sync.RefreshAsync(source, Period.Last7Days, false, key, null)).Contains("Connect", StringComparison.Ordinal),
            "A disconnected source must avoid HTTP requests");
        await sync.ConnectAsync(source, new(), "fixture-key", _ => throw new InvalidOperationException("Unexpected browser open"));
        Require((await sync.TestAsync(source, new(), "")).Contains("verified", StringComparison.Ordinal),
            "The saved credential must be used after connecting");
        Require((await sync.RefreshAsync(source, Period.Last7Days, false, key, null)).Contains("1 report", StringComparison.Ordinal),
            "A selected resource should complete one report");
        deny = true;
        await sync.RefreshAsync(source, Period.Last7Days, false, key, null);
        Require((await fixture.Repository.GetPartsAsync(source, key)).Single().Outcome == AppReportOutcome.Denied
            && (await fixture.ReadAsync(key)).Rows.Single().Id == "action1",
            "A denied refresh must preserve the previous active generation");

        hold = true;
        using var cancellation = new CancellationTokenSource();
        var pending = sync.RefreshAsync(source, Period.Last7Days, false, key, null, cancellation.Token);
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Require((await sync.RefreshAsync(source, Period.Last7Days, false, key, null)).Contains("already", StringComparison.Ordinal),
            "Concurrent refreshes must share the source guard");
        await cancellation.CancelAsync();
        finish.SetResult(Json("""{"results":[{"id":"canceled","name":"Incomplete"}]}"""));
        try { await pending; throw new InvalidOperationException("Expected the refresh to be canceled"); }
        catch (OperationCanceledException) { }
        Require((await fixture.ReadAsync(key)).Rows.Single().Id == "action1",
            "Cancellation must preserve the previous generation");
        hold = false;
        await sync.RefreshAsync(source, Period.All, true, AppReportCatalog.Events, null);
        emptyHistory = true;
        await sync.RefreshAsync(source, Period.All, true, AppReportCatalog.Events, null);
        Require((await fixture.Repository.GetPartsAsync(source, AppReportCatalog.Events))
            .Any(part => part.Scope == "history" && part.Outcome == AppReportOutcome.Succeeded),
            "Successful discovery of empty history must be recorded");
        await sync.DisconnectAsync(source);
        Require((await fixture.Repository.GetBindingAsync(source))?.Connected == false
            && (await fixture.ReadAsync(key)).Rows.Single().Id == "action1",
            "Disconnecting must keep locally cached reports");
    }

    public static void PlaySync() => PlaySyncAsync().GetAwaiter().GetResult();

    private static async Task PlaySyncAsync()
    {
        var forbidden = false;
        var emptyFreshness = false;
        var downloads = 0;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var date = AppReportPeriod.Format(today.AddDays(-1));
        var month = today.AddDays(-1).ToString("yyyyMM", CultureInfo.InvariantCulture);
        var filename = $"stats/store_performance/store_performance_{AppReportCatalog.Package}_{month}_country.csv";
        using var fixture = new ReportingFixture(request =>
        {
            var uri = request.RequestUri!;
            var path = Uri.UnescapeDataString(uri.AbsolutePath);
            return Task.FromResult(uri.Host switch
            {
                "oauth2.googleapis.com" => Json("""{"access_token":"fixture-google","expires_in":3600,"token_type":"Bearer"}"""),
                "playdeveloperreporting.googleapis.com" => PlayVitalsResponse(request, today, emptyFreshness, forbidden),
                "androidpublisher.googleapis.com" => PublisherResponse(path),
                "storage.googleapis.com" when path.EndsWith("/o", StringComparison.Ordinal)
                    => Json($$"""{"items":[{"name":"{{filename}}","size":"256","generation":"123"},{"name":"ignored","size":"1","generation":"4"}]}"""),
                "storage.googleapis.com" when path.EndsWith(filename, StringComparison.Ordinal)
                    => PlayDownload(ref downloads, date),
                _ => throw new InvalidOperationException($"Unexpected fixture endpoint {uri.Host} {path}"),
            });
        }, google: true);
        const AppReportSource source = AppReportSource.Play;
        var sync = fixture.Sync;
        var config = new AppSourceConfiguration(Bucket: "pubsite_prod_fixture", ClientId: ReportingFixture.ClientId);
        await fixture.BindAsync(source, config);
        Require((await sync.TestAsync(source, config, "")).Contains("Publisher API verified", StringComparison.Ordinal),
            "The Play access check must verify independent APIs with the refreshed token");
        await sync.RefreshAsync(source, Period.Last7Days, false, "play.reviews", null);
        Require((await fixture.ReadAsync("play.reviews")).Rows.Single().Amount == 5,
            "Written review ratings must reach the cache");
        await sync.RefreshAsync(source, Period.Last7Days, false, "play.product.offers", null);
        Require((await fixture.ReadAsync("play.product.offers")).Rows.Single().Id == "product/option/promo",
            "Offer identity must include its product and purchase option");
        await sync.LookupPlayOrderAsync("GPA.1234-5678-9876-12345", CancellationToken.None);
        Require((await fixture.ReadAsync("play.orders")).Rows.Single().Title == "PROCESSED",
            "Order lookup must cache the response under the requested identity");
        const string metric = "play.vitals.crashRateMetricSet";
        await sync.RefreshAsync(source, Period.Last7Days, false, metric, null);
        Require((await fixture.ReadAsync(metric)).Rows.Any(row => row.Amount == 0.02m && row.Denominator == 100),
            "Vitals ratios must retain their observed population");
        emptyFreshness = true;
        await sync.RefreshAsync(source, Period.Last7Days, false, metric, null);
        Require((await fixture.Repository.GetPartsAsync(source, metric)).Any(part => part.Outcome == AppReportOutcome.Unavailable),
            "Unavailable freshness must be recorded without overwriting existing observations");
        forbidden = true;
        await sync.RefreshAsync(source, Period.Last7Days, false, metric, null);
        Require((await fixture.Repository.GetPartsAsync(source, metric)).Any(part => part.Outcome == AppReportOutcome.Denied),
            "Provider permission errors must retain the reason in the cache status");
        await sync.RefreshAsync(source, Period.All, true, AppReportCatalog.StorePerformance, null);
        await sync.RefreshAsync(source, Period.All, true, AppReportCatalog.StorePerformance, null);
        Require(downloads == 1 && (await fixture.ReadAsync(AppReportCatalog.StorePerformance)).Rows.Any(row => row.Amount == 20),
            "Monthly files must be parsed and stored once per provider generation");
    }

    private static HttpResponseMessage PlayVitalsResponse(HttpRequestMessage request, DateOnly today, bool empty, bool forbidden)
    {
        if (forbidden) return new(HttpStatusCode.Forbidden);
        if (request.Method == HttpMethod.Post)
        {
            var day = today.AddDays(-1);
            return Json($$$"""{"rows":[{"startTime":{"year":{{{day.Year}}},"month":{{{day.Month}}},"day":{{{day.Day}}}},"metrics":[{"metric":"crashRate","decimalValue":{"value":"0.02"}},{"metric":"distinctUsers","decimalValue":{"value":"100"}}]}]}""");
        }
        return empty ? Json("{}") : Json($$$"""{"freshnessInfo":{"freshnesses":[{"aggregationPeriod":"DAILY","latestEndTime":{"year":{{{today.Year}}},"month":{{{today.Month}}},"day":{{{today.Day}}}}}]}}""");
    }

    private static HttpResponseMessage PublisherResponse(string path)
    {
        if (path.EndsWith("/reviews", StringComparison.Ordinal))
            return Json("""{"reviews":[{"reviewId":"review","comments":[{"userComment":{"starRating":"5","lastModified":{"seconds":"1767225600"}}}]}]}""");
        if (path.EndsWith("/oneTimeProducts", StringComparison.Ordinal))
            return Json("""{"oneTimeProducts":[{"productId":"product","purchaseOptions":[{"purchaseOptionId":"option"}]}]}""");
        if (path.EndsWith("/offers", StringComparison.Ordinal))
            return Json("""{"oneTimeProductOffers":[{"offerId":"promo"}]}""");
        return Json("""{"orderId":"GPA.1234-5678-9876-12345","state":"PROCESSED","createTime":"2026-01-01T00:00:00Z"}""");
    }

    private static HttpResponseMessage PlayDownload(ref int downloads, string date)
    {
        downloads++;
        return new(HttpStatusCode.OK)
        {
            Content = new StringContent(
                $"Date,Package Name,Country,Store listing visitors,Store listing acquisitions\n{date},{AppReportCatalog.Package},FI,20,5\n"),
        };
    }

    public static void FirebaseSync() => FirebaseSyncAsync().GetAwaiter().GetResult();

    public static void AppReportImports() => AppReportImportsAsync().GetAwaiter().GetResult();

    private static async Task AppReportImportsAsync()
    {
        using var fixture = new ReportingFixture(_ => throw new InvalidOperationException("File imports must be offline"));
        var directory = Directory.CreateTempSubdirectory("Numeris-app-report-tests-");
        try
        {
            var postHog = Path.Combine(directory.FullName, "events.jsonl");
            await File.WriteAllTextAsync(postHog, """
                {"team_id":274433,"uuid":"00000000-0000-0000-0000-000000000001","event":"app opened","timestamp":"2026-01-02T22:30:00Z","distinct_id":"fixture","properties":{"$app_version":"1","$app_build":"2"}}
                """);
            await fixture.Sync.ImportPostHogAsync(postHog);
            var row = (await fixture.ReadAsync(AppReportCatalog.Events)).Rows.Single();
            Require(row.Day == "2026-01-03" && row.Version == "1", "Imported events must use Helsinki dates and preserve version");
            Require((await fixture.Sync.ImportPostHogAsync(postHog)).Contains("already cached", StringComparison.Ordinal),
                "The same JSON Lines file must not create another import");
            await File.AppendAllTextAsync(postHog, "\n{bad-json}");
            await RejectImportAsync(() => fixture.Sync.ImportPostHogAsync(postHog));
            Require((await fixture.ReadAsync(AppReportCatalog.Events)).Rows.Count == 1,
                "A damaged import must leave the previous report intact");

            var play = Path.Combine(directory.FullName, "salesreport_202601.zip");
            using (var archive = ZipFile.Open(play, ZipArchiveMode.Create))
            {
                using var writer = new StreamWriter(archive.CreateEntry("sales.csv").Open());
                await writer.WriteAsync("Order Number,Package ID,Order Charged Date,Charged Amount,Currency of Sale\n"
                    + "fixture-order,com.finnvek.knittools,2026-01-02,4.125,EUR\n");
            }
            await fixture.Sync.ImportPlayAsync(play);
            Require((await fixture.ReadAsync("play.sales")).Rows.Single() is { Amount: 4.125m, Unit: "EUR" },
                "A supported ZIP must preserve the exact amount and its currency");
            await fixture.Sync.ImportPlayAsync(play);
            Require((await fixture.Repository.GetPartsAsync(AppReportSource.Play, "play.sales")).Count == 1,
                "An identical monthly import must retain a single active scope");
        }
        finally
        {
            File.Delete(Path.Combine(directory.FullName, "events.jsonl"));
            File.Delete(Path.Combine(directory.FullName, "salesreport_202601.zip"));
            directory.Delete();
        }
    }

    private static async Task RejectImportAsync(Func<Task<string>> import)
    {
        try { await import(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("The invalid export must be rejected");
    }

    private static async Task FirebaseSyncAsync()
    {
        const AppReportSource source = AppReportSource.Firebase;
        const string app = "1:123:android:fixture";
        const string resource = "projects/fixture-project/apps/" + app;
        const string report = "firebase.bigquery.crashlytics";
        var exportDate = AppReportPeriod.Format(DateOnly.FromDateTime(DateTime.UtcNow));
        var tooExpensive = false;
        var queryRuns = 0;
        using var fixture = new ReportingFixture(async request =>
        {
            var uri = request.RequestUri!;
            var path = Uri.UnescapeDataString(uri.AbsolutePath);
            return uri.Host switch
            {
                "oauth2.googleapis.com" => Json("""{"access_token":"fixture-google","expires_in":3600,"token_type":"Bearer"}"""),
                "firebasecrashlytics.googleapis.com" => FirebaseReportResponse(path, resource),
                "bigquery.googleapis.com" when request.Method == HttpMethod.Post
                    => ReadExportResponse(await request.Content!.ReadAsStringAsync(), exportDate, tooExpensive, ref queryRuns),
                "bigquery.googleapis.com" => FirebaseDatasetResponse(path),
                _ => throw new InvalidOperationException($"Unexpected fixture endpoint {uri.Host} {path}"),
            };
        }, google: true);
        var sync = fixture.Sync;
        await fixture.BindAsync(source, new(Project: "fixture-project", AppId: app, ClientId: ReportingFixture.ClientId,
            BillingProject: "fixture-billing", DatasetLocation: "EU"));
        await sync.RefreshAsync(source, Period.All, true, report, null);
        Require(queryRuns == 2 && (await fixture.ReadAsync(report)).Rows.Single().Id == "export-event",
            "An explicit export load must discover the partition, verify its query budget and cache the event");
        tooExpensive = true;
        var result = await sync.RefreshAsync(source, Period.Last7Days, false, report, null);
        Require(queryRuns == 2 && result.Contains("require attention", StringComparison.Ordinal)
            && (await fixture.ReadAsync(report)).Rows.Single().Id == "export-event",
            "A query over budget must preserve the previous result without running the paid query");
        await sync.RefreshAsync(source, Period.Last7Days, false, AppReportCatalog.Crashlytics, null);
        Require((await fixture.Repository.ReadCrashHeadlineAsync("days:7", CancellationToken.None)) is { Population: 100, Rate: "0.995" },
            "The Crashlytics headline must use the reported rate and session denominator");
        var issues = await sync.LoadFirebaseDetailAsync(resource + "/issues/issue1", false, CancellationToken.None);
        Require(issues.Any(row => row.Title == "Crash event"), "Issue details must keep the linked event");
        var detail = await sync.LoadFirebaseDetailAsync(resource + "/events/event1", true, CancellationToken.None);
        Require(detail.Single().Id.EndsWith("/event1", StringComparison.Ordinal), "The selected full event must match the request");
    }

    private static HttpResponseMessage FirebaseDatasetResponse(string path)
    {
        if (path.EndsWith("/datasets/firebase_crashlytics", StringComparison.Ordinal))
            return Json("""{"location":"EU"}""");
        if (path.EndsWith("_REALTIME", StringComparison.Ordinal))
            return new(HttpStatusCode.NotFound);
        return Json("""
            {"tableReference":{"tableId":"com_finnvek_knittools_ANDROID","datasetId":"firebase_crashlytics","projectId":"fixture-project"},
             "schema":{"fields":[{"name":"event_id"},{"name":"event_timestamp"},{"name":"bundle_identifier"}]},
             "timePartitioning":{"field":"event_timestamp"}}
            """);
    }

    private static HttpResponseMessage ReadExportResponse(string body, string date, bool tooExpensive, ref int runs)
    {
        using var query = JsonDocument.Parse(body);
        var root = query.RootElement;
        Require(root.GetProperty("maximumBytesBilled").GetString() is not null,
            "BigQuery must send a maximum number of billable bytes");
        if (root.GetProperty("dryRun").GetBoolean())
            return Json(tooExpensive ? """{"totalBytesProcessed":"999999999"}""" : """{"totalBytesProcessed":"128"}""");
        runs++;
        var row = root.GetProperty("query").GetString()!.Contains("MIN(partition_id)", StringComparison.Ordinal)
            ? $$"""{"f":[{"v":"{{date.Replace("-", "", StringComparison.Ordinal)}}"}]}"""
            : $$"""{"f":[{"v":"export-event"},{"v":"{{date}} 00:00:00"},{"v":"NON_FATAL"},{"v":"{\"bundle_identifier\":\"com.finnvek.knittools\"}"}]}""";
        return Json($$$"""{"jobReference":{"jobId":"fixture-job","projectId":"fixture-billing","location":"EU"},"jobComplete":true,"rows":[{{{row}}}]}""");
    }

    private static HttpResponseMessage FirebaseReportResponse(string path, string resource)
    {
        if (path.EndsWith("/reports", StringComparison.Ordinal))
            return Json($$"""{"reports":[{"name":"{{resource}}/reports/crashFreeSessions","displayName":"Crash-free sessions"}]}""");
        if (path.EndsWith("/reports/crashFreeSessions", StringComparison.Ordinal))
            return Json("""
                {"groups":[{"metrics":[{"startTime":"2026-01-01T00:00:00Z","endTime":"2026-01-02T00:00:00Z",
                 "crashFreeSessionsPercentage":"99.5","totalSessionsCount":"100"}]}]}
                """);
        if (path.EndsWith("/events:batchGet", StringComparison.Ordinal) || path.EndsWith("/events", StringComparison.Ordinal))
            return Json($$"""{"events":[{"name":"{{resource}}/events/event1","bundleOrPackage":"com.finnvek.knittools"}]}""");
        if (path.EndsWith("/notes", StringComparison.Ordinal))
            return Json($$"""{"notes":[{"name":"{{resource}}/issues/issue1/notes/note1"}]}""");
        return Json($$"""{"name":"{{resource}}/issues/issue1","title":"Fixture issue"}""");
    }

    private sealed partial class ReportingFixture : IDisposable
    {
        public const string ClientId = "fixture.apps.googleusercontent.com";
        private readonly SqliteDatabase _database = DatabaseReviewRegressionTests.CreateDatabase();
        private readonly HttpClient _http;
        public AppReportingRepository Repository { get; }
        public AppReportingSyncService Sync { get; }

        public ReportingFixture(Func<HttpRequestMessage, Task<HttpResponseMessage>> send, bool google = false)
        {
            _http = new HttpClient(new SyntheticHandler(send));
            Repository = new(_database);
            var http = new AppReportHttp(_http);
            var oauth = new GoogleOAuthClient(_http);
            var vault = google ? CredentialVaultRegressionTests.CreateVault((_, _) => "fixture-oauth")
                : CredentialVaultRegressionTests.CreateWritableVault();
            Sync = new(Repository, vault, new(oauth), oauth,
                new(new(http), new(http), new(http), new(http), new(http)));
        }

        public async Task BindAsync(AppReportSource source, AppSourceConfiguration config)
        {
            await Repository.SetBindingAsync(source, config, connected: true);
        }

        public Task<AppReportPage> ReadAsync(string key)
        {
            var report = AppReportCatalog.Reports.Single(report => report.Key == key);
            return Repository.ReadPageAsync(report, new(null, "2099-12-31"), "");
        }

        public void Dispose()
        {
            _http.Dispose();
            _database.Dispose();
        }
    }
}
