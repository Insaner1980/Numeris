using System;
using System.Linq;
using System.Reflection;
using Dapper;
using Numeris.Helpers;
using Numeris.Services.Database;
using Numeris.Services.Database.Repositories;

/// <summary>Overview'n portfolio-näkymän sivutason yhdistäminen lähteiden yli.</summary>
internal static class PortfolioRegressionTests
{
    private static readonly string[] LatestQueryNames = ["first", "second"];

    public static void NormalizesPagePathsAcrossSources()
    {
        Require(SiteIdentity.PagePath("https://knittoolsapp.com/fi/tyokalut/silmukkalaskuri/") == "/fi/tyokalut/silmukkalaskuri/", "Full URLs must reduce to their path");
        Require(SiteIdentity.PagePath("/fi/tyokalut/silmukkalaskuri") == "/fi/tyokalut/silmukkalaskuri/", "Paths must gain the trailing slash used by sitemap URLs");
        Require(SiteIdentity.PagePath("https://knittoolsapp.com/about/?ref=x#top") == "/about/", "Query strings and fragments must not split a page");
        Require(SiteIdentity.PagePath("https://knittoolsapp.com") == "/", "The home page must map to the root path");
        Require(SiteIdentity.PagePath("/site.webmanifest") == "/site.webmanifest", "File paths must keep their exact name");
        Require(SiteIdentity.PagePath("/guide#section") == "/guide/", "A relative path fragment must not become part of the page key");
        Require(SiteIdentity.PagePath("guide?ref=x#section") == "/guide/", "Relative paths must discard both query strings and fragments");
        Require(SiteIdentity.PagePath("/café") == SiteIdentity.PagePath("https://test.example/caf%C3%A9/"),
            "Raw Unicode and escaped URLs must share a page key");
        foreach (var path in new[] { "/caf%C3%A9/", "/a%2Fb/", "/a%23b/", "/a%3Fb/", "/a%252Fb/" })
        {
            Require(SiteIdentity.PagePath(path) == path && SiteIdentity.PagePath("https://test.example" + path) == path,
                "Page keys must stay stable without decoding reserved separators or a second encoding layer");
        }
        Require(SiteIdentity.PagePath("/a%2Fb/") != SiteIdentity.PagePath("/a/b/"),
            "An encoded slash must not merge distinct pages");
    }

    public static void MergesEncodedPagePaths()
    {
        using var database = CreateDatabase();
        database.WriteAsync(connection => connection.Execute("""
            INSERT INTO web_analytics_pages (domain, date, path, page_views) VALUES
              ('test.example', '2026-10-01', '/café', 30);
            INSERT INTO search_console (site_url, date, kind, query, page, clicks, impressions, position, fetched_at) VALUES
              ('test.example', '2026-10-01', 'page', '', 'https://test.example/caf%C3%A9/', 7, 70, 3.0, 'now');
            INSERT INTO bing_page_stats (site_url, page_url, date, clicks, impressions, raw_json, fetched_at) VALUES
              ('https://test.example/', 'https://test.example/caf%c3%a9/', '2026-10-01', 2, 20, '{}', 'now');
            """)).GetAwaiter().GetResult();
        var repository = new PortfolioRepository(database);
        var pages = repository.GetTopPagesAsync("all", "2026-10-01", "2026-10-01", 10).GetAwaiter().GetResult();
        Require(pages.Count == 1 && pages[0].PageViews == 30 && pages[0].GoogleClicks == 7 && pages[0].BingClicks == 2,
            "Non-ASCII paths must merge across all three sources");
        var traffic = repository.GetPageTrafficAsync("test.example", pages[0].Path,
            "2026-09-30", "2026-10-01", "2026-10-01").GetAwaiter().GetResult();
        Require(traffic.PageViews.Sum(row => row.Value) == 30 && traffic.GoogleClicks.Sum(row => row.Value) == 7
            && traffic.BingClicks.Sum(row => row.Value) == 2,
            "Opening a normalized page key must retain every source's traffic");
    }

    public static void MergesTopPagesFromEverySource()
    {
        using var database = CreateDatabase();
        database.WriteAsync(connection => connection.Execute("""
            INSERT INTO web_analytics_pages (domain, date, path, page_views) VALUES
              ('test.example', '2026-10-01', '/guide', 30),
              ('test.example', '2026-10-02', '/guide/', 10),
              ('other.example', '2026-10-02', '/', 5);
            INSERT INTO search_console (site_url, date, kind, query, page, clicks, impressions, position, fetched_at) VALUES
              ('test.example', '2026-10-01', 'page', '', 'https://test.example/guide/', 7, 70, 3.0, 'now'),
              ('test.example', '2026-10-02', 'page', '', 'https://test.example/search-only/', 9, 90, 2.0, 'now');
            INSERT INTO bing_page_stats (site_url, page_url, date, clicks, impressions, raw_json, fetched_at) VALUES
              ('https://test.example/', 'https://test.example/guide/', '2026-10-02', 2, 20, '{}', 'now');
            """)).GetAwaiter().GetResult();
        var repository = new PortfolioRepository(database);

        var all = repository.GetTopPagesAsync("all", "2026-10-01", "2026-10-02", 10).GetAwaiter().GetResult();
        var guide = all.Single(row => row.Domain == "test.example" && row.Path == "/guide/");
        Require(guide.PageViews == 40 && guide.GoogleClicks == 7 && guide.BingClicks == 2,
            "A page must combine Web Analytics, Google and Bing rows even when they spell the path differently");
        Require(all[0] == guide, "Pages must be ordered by page views first");
        Require(all.Any(row => row.Path == "/search-only/" && row.PageViews == 0 && row.GoogleClicks == 9),
            "Pages seen only in search must still be listed");

        var site = repository.GetTopPagesAsync("test.example", "2026-10-01", "2026-10-02", 10).GetAwaiter().GetResult();
        Require(site.All(row => row.Domain == "test.example") && site.Count == 2, "A selected site must not include other sites' pages");
    }

    public static void ReadsOnePageAcrossPeriods()
    {
        using var database = CreateDatabase();
        database.WriteAsync(connection => connection.Execute("""
            INSERT INTO web_analytics_pages (domain, date, path, page_views) VALUES
              ('test.example', '2026-09-30', '/guide/', 4),
              ('test.example', '2026-10-01', '/guide/', 6),
              ('test.example', '2026-10-01', '/other/', 99);
            INSERT INTO web_analytics_daily (domain, date, visits, page_views, fetched_at) VALUES
              ('test.example', '2026-09-30', 1, 1, 'now'), ('test.example', '2026-10-01', 1, 1, 'now');
            INSERT INTO search_console (site_url, date, kind, query, page, clicks, impressions, position, fetched_at) VALUES
              ('test.example', '2026-10-01', 'page', '', 'https://test.example/guide/', 3, 10, 2.0, 'now'),
              ('test.example', '2026-10-02', 'page', '', 'https://test.example/guide', 1, 30, 6.0, 'now');
            """)).GetAwaiter().GetResult();

        var data = new PortfolioRepository(database)
            .GetPageTrafficAsync("test.example", "/guide/", "2026-09-30", "2026-10-01", "2026-10-02").GetAwaiter().GetResult();
        Require(data.PageViews.Sum(row => row.Value) == 10 && data.PageViews.All(row => row.Value != 99),
            "Page series must exclude other paths and keep the previous period for comparison");
        Require(data.GoogleClicks.Sum(row => row.Value) == 4 && data.GoogleImpressions == 40,
            "Google rows must match the page with or without a trailing slash");
        Require(data.GooglePosition is double position && Math.Abs(position - 5.0) < 0.0001,
            "Average position must be weighted by impressions");
        Require(data.WebAnalyticsCurrentDays == 1 && data.WebAnalyticsPreviousDays == 1,
            "Coverage must come from the site's daily rows so missing page rows count as zero, not as missing days");
    }

    public static void ReadsLatestStoredPageQueries()
    {
        using var database = CreateDatabase();
        database.WriteAsync(connection => connection.Execute("""
            INSERT INTO search_page_queries (site_url, period_start, period_end, page, query, clicks, impressions, ctr, position) VALUES
              ('test.example', '2026-08-01', '2026-08-28', 'https://test.example/guide/', 'old query', 50, 100, 0.5, 1.0),
              ('test.example', '2026-09-01', '2026-09-28', 'https://test.example/guide/', 'second', 1, 10, 0.1, 4.0),
              ('test.example', '2026-09-01', '2026-09-28', 'https://test.example/guide/', 'first', 5, 20, 0.25, 2.5);
            """)).GetAwaiter().GetResult();

        var data = new SearchConsoleRepository(database).GetLatestPageQueriesAsync("test.example").GetAwaiter().GetResult();
        Require(data.PeriodEnd == "2026-09-28" && data.Rows.Select(row => row.Query).SequenceEqual(LatestQueryNames),
            "Only the newest stored period must be shown, most clicked first");
        Require(data.Rows[0].Position == 2.5 && data.Rows[0].Ctr == 0.25, "Query metrics must keep their fractional values");
    }

    private static SqliteDatabase CreateDatabase()
        => (SqliteDatabase)typeof(DatabaseReviewRegressionTests)
            .GetMethod("CreateDatabase", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null)!;

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
