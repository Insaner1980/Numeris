using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using Dapper;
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
        var denyHistory = false;
        var timeout = false;
        var oldDay = DateTimeOffset.UtcNow.AddDays(-9);
        var eventReads = 0;
        var failVaultRemoval = true;
        var vaultDeletes = new List<(string Resource, string Account)>();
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
                if (timeout) throw new TaskCanceledException("Fixture deadline", new TimeoutException());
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
                return denyHistory ? new(HttpStatusCode.Forbidden)
                    : emptyHistory ? Json("""{"results":[]}""") : Json($$"""{"results":[["{{oldDay:O}}"]]}""");
            eventReads++;
            return Json("""{"results":[]}""");
        }, beforeVaultDelete: (resource, account) =>
        {
            vaultDeletes.Add((resource, account));
            if (failVaultRemoval && resource.EndsWith(".Key", StringComparison.Ordinal))
                throw new IOException("Synthetic vault removal failure");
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
        timeout = true;
        await sync.RefreshAsync(source, Period.Last7Days, false, key, null);
        Require((await fixture.Repository.GetPartsAsync(source, key)).Single().Outcome == AppReportOutcome.Failed,
            "A provider deadline must be recorded as a failure");
        timeout = false;
        denyHistory = true;
        await sync.RefreshAsync(source, Period.All, true, AppReportCatalog.Events, null);
        denyHistory = false;
        var oldScope = AppReportPeriod.Format(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(oldDay,
            TimeZoneInfo.FindSystemTimeZoneById(AppReportCatalog.Helsinki)).DateTime));
        var activeBinding = (await fixture.Repository.GetBindingAsync(source))!;
        var partial = await fixture.Repository.BeginAsync(activeBinding, AppReportCatalog.Events, oldScope);
        await fixture.Repository.CompleteAsync(partial, oldScope, null);
        await sync.RefreshAsync(source, Period.All, true, AppReportCatalog.Events, null);
        var history = await fixture.Repository.GetPartsAsync(source, AppReportCatalog.Events);
        Require(eventReads >= 10 && history.Any(part => part.Scope == oldScope && part.ThroughDay == oldScope),
            "A partial older day must be read again during full history refresh");
        Require(!history.Any(part => part.Scope == "history" && part.Outcome == AppReportOutcome.Denied),
            "Successful nonempty discovery must remove the earlier history failure");
        emptyHistory = true;
        await sync.RefreshAsync(source, Period.All, true, AppReportCatalog.Events, null);
        Require((await fixture.Repository.GetPartsAsync(source, AppReportCatalog.Events))
            .Any(part => part.Scope == "history" && part.Outcome == AppReportOutcome.Succeeded),
            "Successful discovery of empty history must be recorded");
        try
        {
            await sync.DisconnectAsync(source);
            throw new Exception("A failed vault removal must be reported");
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("Disconnected.", StringComparison.Ordinal)) { }
        Require(vaultDeletes.Any(attempt => attempt.Account == activeBinding.Epoch
                && attempt.Resource.EndsWith(".RefreshToken", StringComparison.Ordinal))
            && (await fixture.Repository.ReadVaultCleanupAsync(source, CancellationToken.None)).Contains(activeBinding.Epoch),
            "A failed key removal must still attempt refresh cleanup and preserve the original account for retry");
        failVaultRemoval = false;
        await sync.DisconnectAsync(source);
        Require((await fixture.Repository.GetBindingAsync(source))?.Connected == false
            && (await fixture.ReadAsync(key)).Rows.Single().Id == "action1"
            && (await fixture.Repository.ReadVaultCleanupAsync(source, CancellationToken.None)).Count == 0,
            "Disconnecting must keep locally cached reports");
    }

    public static void PlaySync() => PlaySyncAsync().GetAwaiter().GetResult();

    private static async Task PlaySyncAsync()
    {
        var forbidden = false;
        var denyAll = true;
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
            if (denyAll && uri.Host != "oauth2.googleapis.com") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            return Task.FromResult(uri.Host switch
            {
                "oauth2.googleapis.com" => Json("""{"access_token":"fixture-google","refresh_token":"fixture-refresh","expires_in":3600,"token_type":"Bearer"}"""),
                "playdeveloperreporting.googleapis.com" => PlayVitalsResponse(request, today, emptyFreshness, forbidden),
                "androidpublisher.googleapis.com" => PublisherResponse(path),
                "storage.googleapis.com" when path.EndsWith("/o", StringComparison.Ordinal)
                    => Json($$"""{"items":[{"name":"{{filename}}","size":"256","generation":"123"},{"name":"ignored","size":"1","generation":"4"}]}"""),
                "storage.googleapis.com" when path.EndsWith(filename, StringComparison.Ordinal)
                    => PlayDownload(ref downloads, date),
                _ => throw new InvalidOperationException($"Unexpected fixture endpoint {uri.Host} {path}"),
            });
        });
        const AppReportSource source = AppReportSource.Play;
        var sync = fixture.Sync;
        var config = new AppSourceConfiguration(Bucket: "pubsite_prod_fixture", ClientId: ReportingFixture.ClientId);
        var rejected = await sync.ConnectAsync(source, config, "fixture-secret", CompleteFixtureSignInAsync);
        Require(!rejected.Succeeded && rejected.Message.Contains("HTTP 403", StringComparison.Ordinal)
            && await fixture.Repository.GetBindingAsync(source) is null,
            "Denied Play access must be reported as a rejected connection without creating a binding");
        denyAll = false;
        forbidden = true;
        var accepted = await sync.ConnectAsync(source, config, "fixture-secret", CompleteFixtureSignInAsync);
        Require(accepted.Succeeded
            && (await fixture.Repository.GetBindingAsync(source))?.Connected == true,
            "A grant that passes an independent Play check must be accepted");
        forbidden = false;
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

    private static async Task CompleteFixtureSignInAsync(Uri authorization)
    {
        var query = HttpUtility.ParseQueryString(authorization.Query);
        var redirect = new Uri(query["redirect_uri"]!);
        using var browser = new TcpClient();
        await browser.ConnectAsync(IPAddress.Loopback, redirect.Port);
        var callback = $"GET /oauth2callback?state={Uri.EscapeDataString(query["state"]!)}&code=fixture-code HTTP/1.1\r\n"
            + $"Host: 127.0.0.1:{redirect.Port}\r\n\r\n";
        await browser.GetStream().WriteAsync(Encoding.ASCII.GetBytes(callback));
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
            var stagedEvents = Enumerable.Range(2, 500).Select(index =>
                $$$"""{"team_id":274433,"uuid":"00000000-0000-0000-0000-{{{index:D12}}}","event":"app opened","timestamp":"2026-01-02T22:30:00Z","properties":{}}""");
            await File.AppendAllTextAsync(postHog, "\n" + string.Join('\n', stagedEvents) + "\n{bad-json}");
            await RejectImportAsync(() => fixture.Sync.ImportPostHogAsync(postHog));
            Require((await fixture.ReadAsync(AppReportCatalog.Events)).Rows.Single().Id == row.Id,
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
            var generation = await fixture.PlaySalesGenerationAsync();
            await fixture.Sync.ImportPlayAsync(play);
            Require((await fixture.Repository.GetPartsAsync(AppReportSource.Play, "play.sales")).Count == 1
                && await fixture.PlaySalesGenerationAsync() == generation,
                "An identical monthly import must retain a single active scope");
            File.Delete(play);
            using (var archive = ZipFile.Open(play, ZipArchiveMode.Create))
            {
                using var writer = new StreamWriter(archive.CreateEntry("sales.csv").Open());
                await writer.WriteAsync("Order Number,Package ID,Order Charged Date,Charged Amount,Currency of Sale\n"
                    + "foreign-order,com.example.other,2026-01-02,4.125,EUR\n");
            }
            await RejectImportAsync(() => fixture.Sync.ImportPlayAsync(play));
            Require(await fixture.PlaySalesGenerationAsync() == generation, "A foreign Play report must not replace the active file");
            await fixture.BindAsync(AppReportSource.Play, new(Bucket: "pubsite_prod_fixture"));
            Require((await fixture.ReadAsync("play.sales")).Rows.Count == 1, "Adding a bucket must retain offline Play imports");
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
        Require((await fixture.Repository.GetPartsAsync(source, report)).Any(part => part.FromDay is null && part.ThroughDay is null),
            "An export containing today's rows alone cannot claim any complete days");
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
        var maximum = long.Parse(root.GetProperty("maximumBytesBilled").GetString()!, CultureInfo.InvariantCulture);
        Require(maximum == (runs == 1 ? 128 : 108) * 1024L * 1024,
            "A completed job must charge its billed bytes to the cumulative reservation");
        return Json($$$"""{"jobReference":{"jobId":"fixture-job","projectId":"fixture-billing","location":"EU"},"jobComplete":true,"totalBytesBilled":"20971520","rows":[{{{row}}}]}""");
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

        public ReportingFixture(Func<HttpRequestMessage, Task<HttpResponseMessage>> send, bool google = false,
            Action<string, string>? beforeVaultDelete = null)
        {
            _http = new HttpClient(new SyntheticHandler(send));
            Repository = new(_database);
            var http = new AppReportHttp(_http);
            var oauth = new GoogleOAuthClient(_http);
            var vault = google ? CredentialVaultRegressionTests.CreateVault((_, _) => "fixture-oauth")
                : CredentialVaultRegressionTests.CreateWritableVault(beforeVaultDelete);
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

        public Task<string?> PlaySalesGenerationAsync() => _database.ReadAsync(connection =>
            connection.ExecuteScalar<string>("SELECT active FROM app_report_parts WHERE report='play.sales'"));

        public void Dispose()
        {
            _http.Dispose();
            _database.Dispose();
        }
    }
}
