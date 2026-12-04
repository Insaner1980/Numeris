using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using Microsoft.Data.Sqlite;
using Numeris.Models;
using Numeris.Models.AppReporting;
using Numeris.Services.Api;
using Numeris.Services.Auth;
using Numeris.Services.Database;
using Numeris.Services.Database.Repositories;
using Numeris.Services.Sync;

internal static partial class AppsReportingRegressionTests
{
    public static void Upgrade()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        Migrate(connection);
        connection.Execute("""
            DROP TABLE IF EXISTS app_report_vault_cleanup;
            DROP TABLE IF EXISTS app_report_revisions;
            DROP TABLE IF EXISTS app_report_rows;
            DROP TABLE IF EXISTS app_report_parts;
            DROP TABLE IF EXISTS app_report_bindings;
            PRAGMA user_version=11;
            UPDATE meta SET value='11' WHERE key='schema_version';
            INSERT INTO cloudflare_traffic (domain,date,unique_visitors,fetched_at)
                VALUES ('fixture.example','2026-09-01',7,'2026-09-02');
            """);
        Migrate(connection);
        Migrate(connection);
        Require(connection.ExecuteScalar<int>("PRAGMA user_version") == 13
            && connection.ExecuteScalar<string>("SELECT value FROM meta WHERE key='schema_version'") == "13",
            "Both desktop schema markers must advance to 13");
        Require(connection.ExecuteScalar<int>("SELECT unique_visitors FROM cloudflare_traffic") == 7
            && connection.ExecuteScalar<int>("SELECT COUNT(*) FROM app_report_rows") == 0,
            "The upgrade must preserve website reports and initialize an empty app cache");
    }

    private static void Migrate(SqliteConnection connection)
        => typeof(SqliteDatabase).Assembly.GetType("Numeris.Services.Database.Migrations")!
            .GetMethod("RunAll")!.Invoke(null, [connection]);

    public static void Cache() => CacheAsync().GetAwaiter().GetResult();

    private static async Task CacheAsync()
    {
        using var database = (SqliteDatabase)typeof(DatabaseReviewRegressionTests)
            .GetMethod("CreateDatabase", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null)!;
        var repository = new AppReportingRepository(database);
        var report = AppReportCatalog.Reports.Single(item => item.Key == AppReportCatalog.Events);
        var binding = await repository.SetBindingAsync(AppReportSource.PostHog, new(Project: "synthetic"), true);
        Require(await repository.GetBindingAsync(AppReportSource.PostHog) == binding,
            "The checked binding and its credential epoch must round-trip through SQLite");
        var write = await repository.BeginAsync(binding, report.Key, "2024-10-26");
        await repository.StageAsync(write,
            [new("original", "app opened", """{"token":"SECRET","extra":"known field"}""", "2024-10-26", Subject: "installation", Version: "1", Build: "2")], "next");
        var full = AppReportPeriod.Create(Period.All, new DateTimeOffset(2026, 11, 30, 0, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc);
        Require((await repository.ReadPageAsync(report, full, "")).Rows.Count == 0, "Incomplete staging must stay invisible");
        await repository.CompleteAsync(write, "2024-10-26", "2024-10-26");
        var visible = (await repository.ReadPageAsync(report, full, "")).Rows.Single();
        Require(visible.Id == "original" && !visible.Details.Contains("SECRET") && visible.Details.Contains("known field"),
            "All history and structured redaction must both work");
        var secondDay = await repository.BeginAsync(binding, report.Key, "2024-10-27");
        await repository.StageAsync(secondDay,
            [new("repeat", "app opened", "{}", "2024-10-27", Subject: "installation", Version: "1", Build: "2"),
             new("dev", "app opened", "{}", "2024-10-27", Subject: "dev", Version: "1", Build: "2", Verification: true),
             new("other-build", "app opened", "{}", "2024-10-27", Subject: "other", Version: "1", Build: "3")], null);
        await repository.CompleteAsync(secondDay, "2024-10-27", "2024-10-27");
        var historical = await repository.BeginAsync(binding, report.Key, "import:sample");
        await repository.StageAsync(historical,
            [new("original", "Duplicate imported event", "{}", "2024-10-26", Subject: "installation", Version: "1", Build: "2")], null);
        await repository.CompleteAsync(historical, null, null, "sample");
        Require((await repository.ReadPageAsync(report, full, "")).Rows.Count == 4
            && await repository.HasFileRevisionAsync(binding, report.Key, "import:sample", "sample", CancellationToken.None),
            "An overlapping export must share an event identity and keep import provenance");
        foreach (var oldestFirst in new[] { false, true })
        {
            var options = new AppReportPageOptions(OldestFirst: oldestFirst, Count: 2);
            var first = await repository.ReadPageAsync(report, full, "", options);
            var second = await repository.ReadPageAsync(report, full, "", options with { After = first.Next });
            var ordered = new[] { "original", "dev", "other-build", "repeat" };
            Require(first.Next is not null && second.Next is null
                && first.Rows.Concat(second.Rows).Select(row => row.Id).SequenceEqual(oldestFirst ? ordered : Enumerable.Reverse(ordered)),
                "Both sort directions must page through every row exactly once, including rows on the same day");
        }
        var scoped = await repository.ReadPageAsync(report, full, "app 'opened'", new(Scope: "2024-10-27"));
        Require(scoped.Rows.Count == 0, "Search and scope must be independent literal inputs");
        var usage = await repository.ReadUsageAsync(full, "1", "2");
        var trend = await repository.ReadDailyActivityAsync(full, "1", "2");
        Require(usage.Installations == 1 && trend.Count == 2 && trend.Sum(day => day.Count) == 2,
            "The whole period deduplicates across days and excludes verification traffic and other builds");
        Require(await repository.ReadStoreTotalsAsync(full, CancellationToken.None) is null
            && await repository.ReadCrashHeadlineAsync("days:90", CancellationToken.None) is null
            && (await repository.ReadCrashGroupsAsync("days:90", CancellationToken.None)).Count == 0,
            "Overview summaries must represent independent, unavailable providers as missing");
        Require((await repository.ReadBehaviorAsync("1", "2", full.ThroughDay, CancellationToken.None)).Count == 0,
            "Local publisher analytics can open an empty population");
        var interrupted = await repository.BeginAsync(binding, report.Key, "2024-10-26");
        await repository.StageAsync(interrupted, [new("replacement", "staged row", "{}", "2024-10-26")], null);
        await repository.FailAsync(interrupted, AppReportOutcome.Denied, "Synthetic 403");
        var part = (await repository.GetPartsAsync(report.Source, report.Key)).Single(item => item.Scope == "2024-10-26");
        Require(part.Outcome == AppReportOutcome.Denied && part.Succeeded is not null
            && (await repository.ReadPageAsync(report, full, "")).Rows.Any(row => row.Id == "original"),
            "A newer failed generation and a retained complete result must coexist");
        Require(await database.ReadAsync(c => c.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM app_report_rows WHERE generation=@Generation", new { interrupted.Generation })) == 0,
            "A failed staging generation must be reclaimed");
        await repository.SetBindingAsync(AppReportSource.PostHog, new(Project: "synthetic"), false);
        Require((await repository.ReadPageAsync(report, full, "")).Rows.Count == 4, "Disconnect must preserve cache");
        var newBinding = await repository.SetBindingAsync(AppReportSource.PostHog, new(Project: "different project"), true);
        Require((await repository.ReadPageAsync(report, full, "")).Rows.Count == 0, "Different project must not see old cached rows");
        try
        {
            await repository.CompleteAsync(interrupted, "2024-10-26", "2024-10-26");
            throw new InvalidOperationException("A previous connection cannot activate staged data");
        }
        catch (OperationCanceledException) { }
        var behavior = await repository.BeginAsync(newBinding, report.Key, "import:behavior");
        var longPreview = JsonSerializer.Serialize(new { properties = new Dictionary<string, string>
        {
            ["$screen_name"] = "onboarding_ready", ["path"] = "guided", ["unused"] = new('x', 50_000),
        } });
        await repository.StageAsync(behavior,
            [new("long-preview", "$screen", longPreview, "2024-10-28", "2024-10-28T07:00:00Z", Subject: "fixture", Version: "1", Build: "2"),
             new("redacted", "app opened", """{"nested":{"Key":"access_token","Value":"FIXTURE_NAMED_VALUE"}}""",
                "2024-10-28", Version: "Bearer FIXTURE_COLUMN_VALUE")], null);
        await repository.CompleteAsync(behavior, null, null);
        var observations = await repository.ReadBehaviorAsync("1", "2", full.ThroughDay, CancellationToken.None);
        Require(observations.Single() is { Screen: "onboarding_ready", Path: "guided" },
            "Truncating the details preview must preserve publisher fields");
        var safeRows = (await repository.ReadPageAsync(report, full, "")).Rows;
        Require(safeRows.Single(row => row.Id == "long-preview").Details.Length <= RawJsonStoragePolicy.MaxDetailsJsonChars,
            "Independent analytics fields must not expand the details preview");
        var safeRow = safeRows.Single(row => row.Id == "redacted");
        Require(safeRow.Version == "Bearer [redacted]" && !safeRow.Details.Contains("FIXTURE_NAMED_VALUE", StringComparison.Ordinal)
            && await database.ReadAsync(c => c.ExecuteScalar<int>("""
                SELECT COUNT(*) FROM app_report_rows WHERE instr(version, 'FIXTURE_COLUMN_VALUE')>0 OR instr(details, 'FIXTURE_NAMED_VALUE')>0
                """)) == 0, "Named values and extracted columns must both be sanitized before storage");
        var play = await repository.SetBindingAsync(AppReportSource.Play, new(), true);
        Require(await repository.GetOrCreateBindingAsync(AppReportSource.Play, new(), CancellationToken.None) == play,
            "Import initialization must preserve a connection that already exists");
        var firebase = await repository.SetBindingAsync(AppReportSource.Firebase, new(Project: "fixture"), true);
        var interval = AppReportCatalog.FirebaseReport("projects/fixture/apps/fixture/reports/crashFreeSessions", "Crash-free sessions")!;
        var intervalWrite = await repository.BeginAsync(firebase, interval.Key, "days:7");
        await repository.StageAsync(intervalWrite, [new("snapshot", "Crash-free sessions", "{}", "2026-10-01")], null);
        await repository.CompleteAsync(intervalWrite, "2026-10-01", "2026-10-07");
        Require((await repository.ReadPageAsync(interval, new("2026-10-02", "2026-10-08"), "", new(Scope: "days:7")))
            .Rows.SingleOrDefault()?.Id == "snapshot", "Cached interval rows must remain visible after the rolling period advances");
        var reviews = AppReportCatalog.Reports.Single(item => item.Key == "play.reviews");
        var recent = await repository.BeginAsync(play, reviews.Key, "snapshot");
        await repository.StageAsync(recent, [new("older", "Older review", "{}", "2026-10-01"),
            new("edited", "Earlier edit", "{}", "2026-10-02")], null);
        await repository.CompleteAsync(recent, null, null);
        var newer = await repository.BeginAsync(play, reviews.Key, "snapshot", retainActiveRows: true);
        await repository.StageAsync(newer, [new("edited", "Latest edit", "{}", "2026-10-06")], null);
        await repository.CompleteAsync(newer, null, null);
        var retainedReviews = (await repository.ReadPageAsync(reviews, full, "")).Rows;
        Require(retainedReviews.Count == 2 && retainedReviews[0].Title == "Latest edit" && retainedReviews[1].Id == "older",
            "Rolling Publisher windows must retain old reviews and merge updated ones by identity");
        database.ClearAllData();
        Require((await repository.ReadVaultCleanupAsync(AppReportSource.Play, CancellationToken.None)).Contains(play.Epoch)
            && (await repository.GetBindingAsync(AppReportSource.Play)) is { Connected: false } cleared && cleared.Epoch != play.Epoch,
            "A data reset must retain retired vault accounts while invalidating their writes");
        Require(await database.ReadAsync(c => c.ExecuteScalar<int>("SELECT COUNT(*) FROM app_report_rows")) == 0,
            "Existing data reset must clear completed and staged app rows");
    }

    public static void PlayCsv()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("""
            Order Number,Package ID,Order Charged Date,Charged Amount,Currency of Sale,Extra,Financial Status
            owned,com.finnvek.knittools,2026-10-01,-1.012345,EUR,"test
            text",Refund
            unrelated,com.example.other,2026-10-01,999.00,USD,"foreign private text",Charged
            """.ReplaceLineEndings("\n")));
        var file = PlayReportFile.Open("salesreport_202610.csv", stream);
        var row = file.ReadRows().Single();
        Require(row.Amount == -1.012345m && row.Unit == "EUR" && row.Details.Contains("test\\ntext")
            && !row.Details.Contains("foreign private text"), "Only the verified app's multiline record and exact amount should be retained");
        using var ambiguous = new MemoryStream(Encoding.UTF8.GetBytes("Date,Store listing visitors,Country\n2026-10-01,20,FI\n"));
        try
        {
            _ = PlayReportFile.Open("store_performance_com.finnvek.knittools_202610_country.csv", ambiguous).ReadRows().ToArray();
            throw new InvalidOperationException("A file name alone cannot establish package ownership");
        }
        catch (InvalidDataException) { }
        using var installs = new MemoryStream(Encoding.UTF8.GetBytes("Date,Package Name,Daily Device Installs\n"));
        Require(PlayReportFile.Open("Installs_com.finnvek.knittools_202610_country.csv", installs).Report.Key == "play.installs",
            "Case-insensitive Play names must select the same report");
    }

    public static void PostHogHttp() => PostHogHttpAsync().GetAwaiter().GetResult();

    private static async Task PostHogHttpAsync()
    {
        var requests = 0;
        using var handler = new SyntheticHandler(async request =>
        {
            Require(request.RequestUri?.Host == "eu.posthog.com"
                && request.RequestUri.AbsolutePath.StartsWith("/api/projects/274433/", StringComparison.Ordinal)
                && request.Headers.Authorization?.Parameter == "fixture-read-key", "Requests must stay on the verified project endpoint");
            requests++;
            if (request.Method == HttpMethod.Get)
                return Json("""{"results":[{"id":"safe"}],"next":"https://example.invalid/api/projects/274433/feature_flags/?offset=1"}""");
            var payload = await request.Content!.ReadAsStringAsync();
            if (requests == 2)
                Require(payload.Contains("uuid) \\u003E", StringComparison.Ordinal) || payload.Contains("uuid) >", StringComparison.Ordinal),
                    "Equal timestamps must use a UUID tie-breaker");
            const string time = "2026-10-25 00:30:00.000000";
            var rows = Enumerable.Range(requests == 1 ? 1 : 501, requests == 1 ? 500 : 1).Select(index =>
                new object[] { time, $"00000000-0000-0000-0000-{index:D12}", "app opened", "installation",
                    new Dictionary<string, string> { ["$app_version"] = "1", ["$app_build"] = "2", ["new_field"] = "kept" } });
            return Json(JsonSerializer.Serialize(new { results = rows }));
        });
        using var http = new HttpClient(handler);
        var client = new PostHogClient(new AppReportHttp(http));
        var events = (IAsyncEnumerable<(IReadOnlyList<AppReportRow> Rows, string? Cursor)>)typeof(PostHogClient)
            .GetMethod("ReadEventsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(client,
                [new DateOnly(2026, 10, 25), new DateOnly(2026, 10, 26), "fixture-read-key", CancellationToken.None])!;
        var all = new List<AppReportRow>();
        await foreach (var page in events) all.AddRange(page.Rows);
        Require(all.Count == 501 && all.All(row => row.Day == "2026-10-25" && !row.Verification)
            && all[0].Details.Contains("new_field"), "Pagination must preserve missing traffic fields, days and newly observed properties");
        var flag = AppReportCatalog.Reports.Single(report => report.Key == "posthog.flags");
        var pages = (IAsyncEnumerable<(IReadOnlyList<AppReportRow> Rows, string? Cursor)>)typeof(PostHogClient)
            .GetMethod("ReadResourceAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(client,
                [flag, "fixture-read-key", CancellationToken.None])!;
        try
        {
            await foreach (var page in pages) { }
            throw new Exception("Foreign paging links must be rejected");
        }
        catch (InvalidOperationException) { }
        Require(requests == 3, "A foreign page must never receive a request");
    }

    public static void Publisher()
    {
        AppUsageEvent E(string id, string name, string date, string? screen = null, string? origin = null, string? reason = null)
            => new(id, "one", name, date, screen, origin, null, reason);
        var cutoff = DateTimeOffset.Parse("2026-11-02T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var period = new AppReportPeriod("2026-10-25", "2026-11-02");
        var days = Enumerable.Range(0, 9).Select(offset => AppReportPeriod.Format(new DateOnly(2026, 10, 25).AddDays(offset))).ToHashSet();
        AppUsageEvent[] events =
        [
            E("craft", "$screen", "2026-10-24T21:20:00Z", "onboarding_craft"),
            E("counter", "$screen", "2026-10-24T21:21:00Z", "onboarding_counter"),
            E("demo", "onboarding demo used", "2026-10-24T21:22:00Z"),
            E("value", "calculator result shown", "2026-10-24T21:23:00Z"),
            E("submit", "project creation submitted", "2026-10-24T21:24:00Z", origin: "onboarding"),
            E("failed", "project creation failed", "2026-10-24T21:25:00Z", origin: "onboarding"),
            E("project", "project created", "2026-10-24T21:26:00Z", origin: "onboarding"),
            E("completed", "onboarding completed", "2026-10-24T21:27:00Z"),
            E("return", "work session saved", "2026-11-01T08:00:00Z"),
        ];
        var rows = KnitToolsPublisherAnalytics.Calculate(events, period, days, cutoff, "1", "2");
        var union = rows.Single(row => row.Title == "Any meaningful action");
        Require(union.Amount == 1 && union.Denominator == 1 && !rows.Any(row => row.Title == "Reached counter"),
            "The first-value union counts one installation and a skipped step cannot complete the ordered funnel");
        Require(rows.Single(row => row.Title == "Meaningful action on Helsinki day 7").Amount == 1
            && rows.Any(row => row.Title == "Failed attempts / unknown")
            && rows.Single(row => row.Title == "Starter project after observed demo").Denominator == 1,
            "Helsinki day 7 tracks its mature cohort and missing failure reasons remain visible");
        Require(!KnitToolsPublisherAnalytics.Calculate(events, period, days, cutoff.AddDays(-1), "1", "2")
                .Any(row => row.Title == "Meaningful action on Helsinki day 7"),
            "A cohort with an unfinished local day 7 has no retention rate yet");
        var imported = events.Where(item => item.Id != "project").Concat([
            E("ready", "$screen", "2026-10-24T21:24:30Z", "onboarding_ready"),
            E("price", "$screen", "2026-10-24T21:25:30Z", "onboarding_price"),
        ]).ToArray();
        var observed = KnitToolsPublisherAnalytics.Calculate(imported, period, new HashSet<string>(), cutoff, "1", "2");
        Require(observed.Any(row => row.Title == "Ready to Price without an observed starter before Ready")
            && observed.Any(row => row.Title == "Day 7 follow-up still incomplete")
            && !observed.Any(row => row.Title == "Meaningful action on Helsinki day 7"),
            "Imported events remain visible without implying complete retention coverage or missing Ready");
    }

    public static void FirebaseHttp() => FirebaseHttpAsync().GetAwaiter().GetResult();

    private static async Task FirebaseHttpAsync()
    {
        const string appId = "1:123:android:abc";
        const string path = "projects/fixture/apps/" + appId;
        var reportPages = 0;
        using var handler = new SyntheticHandler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.Host == "firebase.googleapis.com")
                return Task.FromResult(Json($$"""{"appId":"{{appId}}","packageName":"com.finnvek.knittools"}"""));
            Require(uri.Host == "firebasecrashlytics.googleapis.com" && uri.AbsolutePath.StartsWith("/v1alpha/" + path, StringComparison.Ordinal),
                "Crashlytics calls must belong to the verified Firebase Android app");
            if (uri.AbsolutePath.EndsWith("/reports", StringComparison.Ordinal))
                return Task.FromResult(Json($$"""{"reports":[{"name":"{{path}}/reports/newUsageReport","displayName":"Fixture report"}]}"""));
            Require(uri.Query.Contains("granularity=TIME_GRANULARITY_DAY", StringComparison.Ordinal),
                "The stability trend must explicitly request daily metrics");
            reportPages++;
            if (reportPages == 2) Require(uri.Query.Contains("pageToken=next", StringComparison.Ordinal), "The report token must be followed");
            return Task.FromResult(reportPages == 1
                ? Json("""{"groups":[{"metrics":[{"startTime":"2026-10-01T00:00:00Z","endTime":"2026-10-02T00:00:00Z","crashFreeSessionsPercentage":88}]}],"nextPageToken":"next"}""")
                : Json("""{"groups":[{"metrics":[{"startTime":"2026-10-02T00:00:00Z","totalSessionsCount":"8","impactedSessionsCount":"8","crashFreeSessionsPercentage":0}]}]}"""));
        });
        using var http = new HttpClient(handler);
        var client = new FirebaseReportingClient(new AppReportHttp(http));
        var config = new AppSourceConfiguration(Project: "fixture", AppId: appId);
        await client.VerifyAsync(config, "fixture", CancellationToken.None);
        var catalog = await client.DiscoverAsync(config, "fixture", CancellationToken.None);
        var report = AppReportCatalog.FirebaseReport(catalog.Single().Id, catalog.Single().Title)!;
        Require(report.Key == "firebase.crashlytics.report.newUsageReport", "Unfamiliar reports must remain discoverable");
        var pages = (IAsyncEnumerable<(IReadOnlyList<AppReportRow> Rows, string? Cursor)>)typeof(FirebaseReportingClient)
            .GetMethod("ReadReportAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(client,
                [config, report, new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero),
                    new DateTimeOffset(2026, 10, 3, 0, 0, 0, TimeSpan.Zero), "fixture", CancellationToken.None, true])!;
        var rows = new List<AppReportRow>();
        await foreach (var page in pages) rows.AddRange(page.Rows);
        var rates = rows.Where(row => row.Metric == "crashFreeSessionsPercentage").ToArray();
        Require(reportPages == 2 && rates[0].Amount is null && rates[0].Denominator is null
            && rates[1].Amount == 0 && rates[1].Denominator == 8,
            "Missing denominator and a measured zero with a positive denominator must remain different states");

        var safeMessage = typeof(AppReportingSyncService).GetMethod("SafeMessage", BindingFlags.Static | BindingFlags.NonPublic)!;
        foreach (var (host, expectedStage) in new[]
        {
            ("oauth2.googleapis.com", "Google OAuth"),
            ("firebase.googleapis.com", "Firebase Management API"),
            ("firebasecrashlytics.googleapis.com", "Firebase Crashlytics API"),
        })
        {
            using var denied = new SyntheticHandler(request => Task.FromResult(request.RequestUri!.Host == host
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                { Content = new StringContent("""{"error":"invalid_client","error_description":"synthetic-private-value"}""") }
                : Json($$"""{"appId":"{{appId}}","packageName":"com.finnvek.knittools"}""")));
            using var deniedHttp = new HttpClient(denied);
            try
            {
                if (host == "oauth2.googleapis.com")
                    await new GoogleOAuthClient(deniedHttp).ExchangeCodeAsync("fixture", "fixture", "fixture", "http://127.0.0.1:12345/oauth2callback");
                else
                    await new FirebaseReportingClient(new AppReportHttp(deniedHttp)).VerifyAsync(config, "fixture", CancellationToken.None);
                throw new InvalidOperationException($"Expected {expectedStage} to reject the request.");
            }
            catch (ApiRequestException error)
            {
                var message = (string)safeMessage.Invoke(null, [error])!;
                Require(message.Contains(expectedStage, StringComparison.Ordinal) && message.Contains("401", StringComparison.Ordinal)
                    && !message.Contains("synthetic-private-value", StringComparison.Ordinal),
                    $"The connection error must identify {expectedStage} and omit the provider response body");
            }
        }
    }

    private static HttpResponseMessage Json(string value)
        => new(HttpStatusCode.OK) { Content = new StringContent(value, Encoding.UTF8, "application/json") };

    private sealed partial class SyntheticHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => reply(request);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
