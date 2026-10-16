using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using Dapper;
using Numeris.Services.Api;
using Numeris.Services.Database.Repositories;

internal static partial class SearchConsoleReviewRegressionTests
{
    private const string CoverageDomain = "knittoolsapp.com";
    private const string CoveragePage = "https://knittoolsapp.com/sv/artiklar/stickmaterial-metall-tra-bambu/";
    private static readonly string[] DailyPageKeys = ["2026-09-17"];
    private static readonly string[] DetailPageKeys = ["2026-09-17", "key"];
    private static readonly int[] ExpectedPageOffsets = [0, 2];

    public static void PreservesExportCoverage(string root)
    {
        // The sole caller uses FindRepositoryRoot(); all fixture path segments are fixed test-owned literals.
        // nosemgrep: csharp.lang.security.filesystem.unsafe-path-combine.unsafe-path-combine
        using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "Numeris.Tests", "Fixtures", "search-console-coverage.json")));
        using var database = CreateDatabase();
        var repository = new SearchConsoleRepository(database);
        var datasets = new Dictionary<SearchQueryKind, List<SearchConsoleApiRow>>();
        foreach (var (kind, source) in new[]
        {
            (SearchQueryKind.Daily, "property-3months"),
            (SearchQueryKind.Page, "swedish-materials-3months"),
            (SearchQueryKind.Query, "silmukkalaskuri-query-3months"),
        })
        {
            datasets[kind] = fixture.RootElement.GetProperty(source).EnumerateArray().Select(row => new SearchConsoleApiRow
            {
                Date = row[0].GetString()!,
                Clicks = row[1].GetInt64(),
                Impressions = row[2].GetInt64(),
                Position = row[3].GetDouble(),
                Ctr = row[2].GetInt64() > 0 ? (double)row[1].GetInt64() / row[2].GetInt64() : 0,
                Query = kind == SearchQueryKind.Query ? "silmukkalaskuri" : kind == SearchQueryKind.Page ? "__page__" : "__daily__",
                Page = kind == SearchQueryKind.Page ? CoveragePage : null,
            }).ToList();
            Require(datasets[kind].Count == 56, "The fixture must contain only the two inclusive 28-day periods");
            // Reproduce an existing cache containing only click-bearing detail rows.
            repository.ReplaceSearchAnalyticsRowsAsync(CoverageDomain, kind,
                datasets[kind].Where(row => kind == SearchQueryKind.Daily || row.Clicks > 0).ToList(),
                "2026-08-20", "2026-10-14", "old").GetAwaiter().GetResult();
        }
        Require(repository.GetPagesAsync(CoverageDomain, "2026-09-17", "2026-10-14", 10).Result.Single().Impressions == 64
            && repository.GetQueriesAsync(CoverageDomain, "2026-09-17", "2026-10-14", "clicks", 10).Result.Single().Impressions == 65,
            "The source fixture must reproduce the observed incomplete totals before repair");
        database.WriteAsync(c => c.Execute("""
            INSERT INTO search_console (site_url,date,kind,query,page,clicks,impressions,fetched_at) VALUES
            (@CoverageDomain,'2026-08-19','page','__page__',@CoveragePage,999,999,'sentinel'),
            (@CoverageDomain,'2026-10-15','page','__page__',@CoveragePage,999,999,'sentinel'),
            ('unrelated.example','2026-09-17','page','__page__',@CoveragePage,999,999,'sentinel');
            """, new { CoverageDomain, CoveragePage })).GetAwaiter().GetResult();

        using var http = new HttpClient(new SyntheticHandler((request, body) =>
        {
            using var payload = JsonDocument.Parse(body);
            var json = payload.RootElement;
            Require(Uri.UnescapeDataString(request.RequestUri!.AbsolutePath).Contains("sc-domain:" + CoverageDomain, StringComparison.Ordinal),
                "Requests must retain the exact property");
            var dimensions = json.GetProperty("dimensions").EnumerateArray().Select(d => d.GetString()).ToArray();
            var kind = dimensions.Length == 1 ? SearchQueryKind.Daily : dimensions[1] == "page" ? SearchQueryKind.Page : SearchQueryKind.Query;
            var start = json.GetProperty("startDate").GetString()!;
            var end = json.GetProperty("endDate").GetString()!;
            Require((start, end) is ("2026-08-20", "2026-09-16") or ("2026-09-17", "2026-10-14"), "Do not widen either period");
            var offset = json.TryGetProperty("startRow", out var value) ? value.GetInt32() : 0;
            var rows = datasets[kind].Where(r => string.CompareOrdinal(r.Date, start) >= 0 && string.CompareOrdinal(r.Date, end) <= 0)
                .OrderByDescending(r => r.Clicks).ThenBy(r => r.Date, StringComparer.Ordinal)
                .Skip(offset).Take(json.GetProperty("rowLimit").GetInt32())
                .Select(r => new { keys = kind == SearchQueryKind.Daily ? new[] { r.Date } : new[] { r.Date, kind == SearchQueryKind.Page ? r.Page! : r.Query }, clicks = r.Clicks, impressions = r.Impressions, ctr = r.Ctr, position = r.Position });
            return JsonResponse(JsonSerializer.Serialize(new { rows }));
        }));
        var client = new SearchConsoleClient(http);
        for (var pass = 0; pass < 2; pass++)
        {
            foreach (var (start, end) in new[] { ("2026-08-20", "2026-09-16"), ("2026-09-17", "2026-10-14") })
            {
                foreach (var kind in datasets.Keys)
                {
                    var rows = client.QueryAsync("synthetic-token", "sc-domain:" + CoverageDomain, start, end, kind, 8).GetAwaiter().GetResult();
                    repository.ReplaceSearchAnalyticsRowsAsync(CoverageDomain, kind, rows, start, end, "repaired").GetAwaiter().GetResult();
                }
            }
            var page = repository.GetPagesAsync(CoverageDomain, "2026-09-17", "2026-10-14", 10).Result.Single();
            var query = repository.GetQueriesAsync(CoverageDomain, "2026-09-17", "2026-10-14", "clicks", 10).Result.Single();
            Require(page.Clicks == 9 && page.Impressions == 149 && Math.Abs((double)page.Clicks / page.Impressions * 100 - 6.040268456) < 0.000001,
                "All zero-click page days must contribute: 9/149, CTR 6.04%");
            Require(query.Clicks == 21 && query.Impressions == 94 && Math.Abs(query.Ctr * 100 - 22.340425532) < 0.000001,
                "All zero-click query days must contribute: 21/94, CTR 22.34%");
            Require(Math.Abs(query.Position - 1.46) < 0.01, "Position must weight all impressions, including zero-click days (CSV positions are rounded)");
            var previousPage = repository.GetPagesAsync(CoverageDomain, "2026-08-20", "2026-09-16", 10).Result.Single();
            Require(previousPage.Clicks == 56 && previousPage.Impressions == 603
                && repository.GetDecliningPagesAsync(CoverageDomain, "2026-09-17", "2026-10-14", "2026-08-20", "2026-09-16").Result.Single().Delta == -47,
                "Inclusive previous-period totals and the -47 click comparison must remain correct");
            var current = repository.GetSearchDailyAsync(CoverageDomain, "2026-09-17", "2026-10-14").Result;
            var previous = repository.GetSearchDailyAsync(CoverageDomain, "2026-08-20", "2026-09-16").Result;
            Require(current.Count == 28 && previous.Count == 28 && current.Sum(r => r.TotalClicks) == 997 && current.Sum(r => r.TotalImpressions) == 55316
                && previous.Sum(r => r.TotalClicks) == 634 && previous.Sum(r => r.TotalImpressions) == 37824, "Property totals must remain independent of detail totals");
            Require(database.ReadAsync(c => c.ExecuteScalar<int>("SELECT COUNT(*) FROM search_console WHERE fetched_at='repaired'")).Result == 168
                && database.ReadAsync(c => c.ExecuteScalar<int>("SELECT COUNT(*) FROM search_console WHERE fetched_at='sentinel' AND clicks=999")).Result == 3,
                "Repeating the repair must not duplicate rows or touch neighboring periods or properties");
        }
    }

    public static void PaginatesEveryDimension()
    {
        foreach (var kind in Enum.GetValues<SearchQueryKind>())
        {
            var offsets = new List<int>();
            using var http = new HttpClient(new SyntheticHandler((_, body) =>
            {
                using var payload = JsonDocument.Parse(body);
                var json = payload.RootElement;
                var offset = json.TryGetProperty("startRow", out var value) ? value.GetInt32() : 0;
                offsets.Add(offset);
                Require(offsets.Count <= 3, "Pagination must terminate");
                Require(json.GetProperty("rowLimit").GetInt32() == 2, "The page size must remain stable");
                Require(json.GetProperty("type").GetString() == "web"
                    && json.GetProperty("startDate").GetString() == "2026-09-17"
                    && json.GetProperty("endDate").GetString() == "2026-10-14", "Every page must retain Web search and the inclusive requested window");
                var keys = kind == SearchQueryKind.PageQuery ? new[] { CoveragePage, "query" }
                    : kind == SearchQueryKind.Daily ? DailyPageKeys : DetailPageKeys;
                return JsonResponse(JsonSerializer.Serialize(new
                {
                    rows = offset == 0 ? new[] { new { keys, clicks = 0, impressions = 4, ctr = 0.0, position = 2 }, new { keys, clicks = 1, impressions = 5, ctr = 0.2, position = 3 } } : Array.Empty<object>(),
                }));
            }));
            var rows = new SearchConsoleClient(http).QueryAsync("token", "sc-domain:" + CoverageDomain, "2026-09-17", "2026-10-14", kind, 2).Result;
            Require(offsets.SequenceEqual(ExpectedPageOffsets) && rows.Count == 2 && rows.Sum(r => r.Impressions) == 9,
                "An exact full page requires a final empty request for every supported dimension");
        }
    }

    public static void FailedPaginationPreservesStoredRows()
    {
        using var database = CreateDatabase();
        var today = DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        using var http = new HttpClient(new SyntheticHandler((request, body) =>
        {
            var authorization = AuthorizationOrSitesResponse(request, body);
            if (authorization is not null) return authorization;
            using var payload = JsonDocument.Parse(body);
            var json = payload.RootElement;
            if (json.GetProperty("dimensions").GetArrayLength() == 1) return JsonResponse("{}");
            var offset = json.TryGetProperty("startRow", out var value) ? value.GetInt32() : 0;
            if (offset > 0) return JsonResponse("{}", HttpStatusCode.ServiceUnavailable);
            return JsonResponse(JsonSerializer.Serialize(new { rows = Enumerable.Range(0, 5000).Select(i => new { keys = new[] { today, "query-" + i }, clicks = 1, impressions = 2, ctr = 0.5, position = 1 }) }));
        }));
        var sync = CreateConfiguredSync(database, http);
        database.WriteAsync(c => c.Execute("INSERT INTO search_console (site_url,date,kind,query,clicks,impressions,fetched_at) VALUES (@Domain,@today,'query','preserved',21,65,'old')", new { Domain, today })).GetAwaiter().GetResult();
        var failed = false;
        try { sync.SyncConfiguredAsync(1).GetAwaiter().GetResult(); }
        catch (ApiRequestException) { failed = true; }
        Require(failed, "Failure on a later page must fail the sync instead of storing a truncated result");
        var stored = new SearchConsoleRepository(database).GetQueriesAsync(Domain, today, today, "clicks", 10).Result.Single();
        Require(stored.Query == "preserved" && stored.Impressions == 65
            && database.ReadAsync(c => c.ExecuteScalar<string>("SELECT last_sync FROM connections WHERE id='sc'")).Result == OldSync,
            "Failed retrieval must retain the previous dimension and last successful sync time");
    }
}
