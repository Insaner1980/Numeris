using System;
using System.Reflection;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.IO;
using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using Dapper;
using Numeris.Models;
using Numeris.Services.Ai;
using Numeris.Services.Database;
using Numeris.Services.Database.Repositories;

internal static class AiEvidenceRegressionTests
{
    private static readonly int[] ExpectedPriorities = [5, 20, 25];
    public static void Run()
    {
        using var db = Database();
        var request = Request();
        var reader = new AiEvidenceRepository(db);
        var missing = reader.ReadSnapshotAsync(request, new(), CancellationToken.None).GetAwaiter().GetResult();
        Require(!missing.HasData && missing.Facts.All(f => f.Current is null), "MissingRowsStayMissing");
        db.WriteAsync(c => c.Execute("""
            INSERT INTO cloudflare_traffic(domain,date,unique_visitors,fetched_at) VALUES
            ('example.test','2026-10-01',0,'2026-10-05'),('example.test','2026-10-02',0,'2026-10-05'),
            ('example.test','2026-10-03',10,'2026-10-05'),('example.test','2026-10-04',20,'2026-10-05'),
            ('other.test','2026-10-03',9,'2026-10-05');
            INSERT INTO web_analytics_daily(domain,date,page_views,fetched_at) VALUES('example.test','2026-10-03',80,'2026-10-05');
            INSERT INTO search_console(site_url,date,kind,query,clicks,impressions,fetched_at) VALUES
            ('example.test','2026-10-03','daily','',3,100,'2026-10-05'),
            ('example.test','2026-10-03','query','context',300,10000,'2026-10-05');
            INSERT INTO search_page_queries(site_url,period_start,period_end,page,query,clicks,impressions) VALUES
            ('example.test','2026-09-01','2026-09-28','https://example.test/guide/','synthetic query',2,12);
            """)).GetAwaiter().GetResult();
        var single = reader.ReadSnapshotAsync(request, new(), CancellationToken.None).GetAwaiter().GetResult();
        var visitors = single.Facts.Single(f => f.Metric == "visitors");
        Require(visitors.Current == 30 && visitors.Previous == 0 && visitors.ComparisonState == AiComparison.NewActivity && visitors.Delta is null, "NewActivityHasNoPercent");
        Require(single.Facts.Single(f => f.Metric == "google_clicks").Current == 3, "Search totals use only daily rows");
        Require(single.Facts.Single(f => f.Metric == "page_views").Current == 80, "DifferentMetricPopulationsStaySeparate");
        var multiple = reader.ReadSnapshotAsync(request with { Scope = request.Scope with { Domains = ["example.test", "other.test"] } }, new(), CancellationToken.None).GetAwaiter().GetResult();
        Require(multiple.Facts.Where(f => f.Metric == "visitors").All(f => f.ComparisonState == AiComparison.Partial), "CoverageIsPerSite");
        var today = DateOnly.FromDateTime(DateTime.Today);
        var current = reader.ReadSnapshotAsync(request with { Scope = new(["example.test"], null, today, today, today.AddDays(-1), today.AddDays(-1)) }, new(), CancellationToken.None).GetAwaiter().GetResult();
        Require(current.Facts.All(f => f.Coverage.OpenDay && f.ComparisonState != AiComparison.Comparable), "CurrentDayIsNotAssumedComplete");
        var page = reader.ReadSnapshotAsync(request with { Feature = AiFeature.Page, Scope = request.Scope with { PagePath = "/guide/" } }, new(QueryText: true), CancellationToken.None).GetAwaiter().GetResult();
        Require(page.Facts.Any(f => f.Source == "google_queries" && f.Start == new DateOnly(2026, 9, 1) && f.End == new DateOnly(2026, 9, 28)), "LatestQueriesKeepTheirOwnRange");
        Require(page.Facts.Where(f => f.Metric == "page_views").All(f => f.Current is null), "PartialPageListsDoNotClaimCompleteAttribution");
        Require(!AiAnalysisPolicy.Outbound(single).Contains("example.test", StringComparison.Ordinal), "Site names stay local");
        Require(Numeris.Helpers.DisplayFormat.AiFactValue(0.15, "number") == "0.15"
            && Numeris.Helpers.DisplayFormat.AiFactValue(0.85, "score") == "85", "CLS remains dimensionless while PageSpeed scores use score points");
        foreach (var small in new[] { 0.004, -0.004, 0.0000004 })
            Require(double.Parse(Numeris.Helpers.DisplayFormat.AiFactValue(small, "number"), System.Globalization.CultureInfo.InvariantCulture) == small,
                "Small dimensionless measurements must not round to zero");
        Require(Numeris.Helpers.DisplayFormat.AiFactValue(0, "number") == "0.00"
            && Numeris.Helpers.DisplayFormat.AiFactValue(12.345, "number") == "12.35", "Zero and larger dimensionless values retain their formatting");
        Require(Numeris.Helpers.DisplayFormat.AiMetric("cumulative_layout_shift_phone_origin") == "CrUX CLS (Mobile, site context)", "AI evidence uses readable CrUX scope and device labels");
        db.WriteAsync(c => c.Execute("""
            INSERT INTO search_console(site_url,date,kind,query,page,clicks,impressions,position,fetched_at) VALUES
            ('example.test','2026-10-01','page','','https://example.test/guide/',5,40,2.0,'2026-10-05'),
            ('example.test','2026-10-02','page','','https://example.test/guide/',5,40,2.0,'2026-10-05'),
            ('example.test','2026-10-03','page','','https://example.test/guide/',4,60,2.0,'2026-10-05'),
            ('example.test','2026-10-04','page','','https://example.test/guide/',5,60,2.0,'2026-10-05');
            """)).GetAwaiter().GetResult();
        var completePage = reader.ReadSnapshotAsync(request with { Feature = AiFeature.Page, Scope = request.Scope with { PagePath = "/guide/" } }, new(), CancellationToken.None).GetAwaiter().GetResult();
        Require(completePage.Facts.Single(f => f.Metric == "google_clicks").ComparisonState == AiComparison.Comparable
            && completePage.Facts.Single(f => f.Metric == "google_clicks").Current == 9, "Complete measured page pairs remain eligible for comparison");
        var opportunity = reader.ReadSnapshotAsync(request with { Feature = AiFeature.Actions }, new(), CancellationToken.None).GetAwaiter().GetResult();
        Require(opportunity.Candidates.Any(c => c.Id.StartsWith("opportunity_", StringComparison.Ordinal)), "Eligible visibility opportunity uses page observations");
        Require(!AiAnalysisPolicy.Opportunity(99, 50, 9, 10, true) && !AiAnalysisPolicy.Opportunity(100, 50, 9, 9, true)
            && AiAnalysisPolicy.Opportunity(100, 50, 9, 10, true) && !AiAnalysisPolicy.Opportunity(100, 50, 9, 10, false), "Opportunity thresholds require comparable history");
        try { AiAnalysisPolicy.Normalize(request with { Scope = request.Scope with { Domains = Enumerable.Range(0, 21).Select(i => $"site{i}.test").ToArray() } }); throw new InvalidOperationException("Expected narrowing"); }
        catch (ArgumentException) { }
        PageScopePrecedesLimits();
        ContributorsUseGlobalChanges();
        AttentionKeepsExactEvidence();
        PortfolioAlertUsesWholeScope();
        PageBingAlertsUseSiteTotals();
        SnapshotDoesNotMixSyncVersions();
    }

    private static void PageBingAlertsUseSiteTotals()
    {
        using var db = Database();
        db.WriteAsync(c => c.Execute("""
            INSERT INTO bing_rank_traffic(site_url,date,clicks,impressions,raw_json,fetched_at)
            VALUES('https://example.test/','2026-10-03',10,100,'{}','2026-10-05');
            INSERT INTO bing_page_stats(site_url,date,page_url,clicks,impressions,raw_json,fetched_at)
            VALUES('https://example.test/','2026-10-03','https://example.test/guide/',0,0,'{}','2026-10-05');
            """)).GetAwaiter().GetResult();
        var reader = new AiEvidenceRepository(db);
        var request = Request() with { Feature = AiFeature.Page, Scope = Request().Scope with { PagePath = "/guide/" } };
        var snapshot = reader.ReadSnapshotAsync(request, new(), default).GetAwaiter().GetResult();
        Require(snapshot.Candidates.All(c => c.Priority != 130), "A zero-click page must not trigger a site-wide Bing alert when the site has clicks");
        Require(snapshot.Facts.Single(f => f.Metric == "bing_clicks" && f.PageId is not null).Current == 0,
            "Site context must preserve the page's measured zero");
        db.WriteAsync(c => c.Execute("UPDATE bing_rank_traffic SET clicks=0")).GetAwaiter().GetResult();
        snapshot = reader.ReadSnapshotAsync(request, new(), default).GetAwaiter().GetResult();
        var alert = snapshot.Candidates.Single(c => c.Priority == 130);
        Require(alert.EvidenceIds.All(id => snapshot.Facts.Single(f => f.Id == id).PageId is null),
            "Bing visibility alerts must reference matching site-level impressions and clicks");
        db.WriteAsync(c => c.Execute("UPDATE bing_rank_traffic SET clicks=NULL")).GetAwaiter().GetResult();
        Require(reader.ReadSnapshotAsync(request, new(), default).GetAwaiter().GetResult().Candidates.All(c => c.Priority != 130),
            "Missing site clicks must not fall back to page clicks");
    }

    private static void PortfolioAlertUsesWholeScope()
    {
        using var db = Database();
        var domains = new[] { "a.test", "b.test", "c.test" };
        db.WriteAsync(c =>
        {
            foreach (var domain in domains)
            {
                for (var day = 1; day <= 4; day++)
                    c.Execute("INSERT INTO cloudflare_traffic(domain,date,unique_visitors,requests,cached_requests,fetched_at) VALUES(@domain,@date,20,100,@cached,'2026-10-05')",
                        new { domain, date = $"2026-10-0{day}", cached = day <= 2 ? 90 : 10 });
                c.Execute("INSERT INTO cloudflare_status_codes(domain,date,status_code,requests) VALUES(@domain,'2026-10-03',500,4)", new { domain });
            }
        }).GetAwaiter().GetResult();
        var snapshot = new AiEvidenceRepository(db).ReadSnapshotAsync(Request() with { Feature = AiFeature.Actions, Scope = Request().Scope with { Domains = domains } }, new(), default).GetAwaiter().GetResult();
        var alert = snapshot.Candidates.Single(c => c.Priority == 5);
        var evidence = snapshot.Facts.Where(f => alert.EvidenceIds.Contains(f.Id)).ToArray();
        Require(evidence.Single(f => f.Metric == "server_errors").Current == 12 && evidence.Single(f => f.Metric == "requests").Current == 600,
            "Portfolio alert evidence contains all selected sites, not a truncated subset of site references");
        Require(snapshot.Candidates.Any(c => c.Priority == 70) && snapshot.Candidates.All(c => c.Id != "alert_portfolio_70"),
            "Site cache-efficiency alerts coexist with the aggregate HTTP alert; no aggregate cache window is supplied");
        Require(snapshot.Facts.Select(f => f.Id).Distinct(StringComparer.Ordinal).Count() == snapshot.Facts.Length
            && snapshot.Candidates.SelectMany(c => c.EvidenceIds).All(id => snapshot.Facts.Count(f => f.Id == id) == 1),
            "Simultaneous HTTP and cache alerts have unique evidence identifiers");
    }

    private static void PageScopePrecedesLimits()
    {
        using var db = Database();
        db.WriteAsync(c =>
        {
            c.Execute("INSERT INTO cloudflare_traffic(domain,date,unique_visitors,fetched_at) VALUES('example.test','2026-10-03',5,'2026-10-05')");
            for (var i = 0; i < 110; i++)
                c.Execute("INSERT INTO pagespeed_runs(url,strategy,analysis_utc,performance_score,raw_json,fetched_at) VALUES(@url,'MOBILE','2026-10-04',0.9,'{}','2026-10-05')", new { url = $"https://example.test/other-{i}/" });
            c.Execute("INSERT INTO pagespeed_runs(url,strategy,analysis_utc,performance_score,raw_json,fetched_at) VALUES('https://example.test/guide/','DESKTOP','2026-09-01',0.8,'{}','2026-10-05')");
            for (var i = 0; i < 110; i++)
                c.Execute("INSERT INTO pagespeed_runs(url,strategy,analysis_utc,performance_score,raw_json,fetched_at) VALUES('https://example.test/guide/','MOBILE',@date,0.7,'{}','2026-10-05')", new { date = new DateTime(2026, 10, 4).AddMinutes(i).ToString("s") });
        }).GetAwaiter().GetResult();
        var reader = new AiEvidenceRepository(db);
        var request = Request() with { Feature = AiFeature.Page, Scope = Request().Scope with { PagePath = "/guide/" } };
        var page = reader.ReadSnapshotAsync(request, new(), CancellationToken.None).GetAwaiter().GetResult();
        Require(page.Facts.Count(f => f.Source == "pagespeed") == 2 && page.Facts.Where(f => f.Source == "pagespeed").All(f => f.Target.Path == "/guide/"), "Page scope and latest device selection precede row bounds");
        Require(!reader.ReadSnapshotAsync(request with { Scope = request.Scope with { PagePath = "/missing/" } }, new(), CancellationToken.None).GetAwaiter().GetResult().HasData,
            "Site traffic alone is not usable page evidence");
    }

    private static void ContributorsUseGlobalChanges()
    {
        using var db = Database();
        var domains = new[] { "a.test", "b.test", "c.test", "d.test", "z.test" };
        db.WriteAsync(c =>
        {
            foreach (var domain in domains)
                for (var day = 1; day <= 4; day++)
                {
                    c.Execute("INSERT INTO cloudflare_traffic(domain,date,unique_visitors,requests,fetched_at) VALUES(@domain,@date,20,100,'2026-10-05')", new { domain, date = $"2026-10-0{day}" });
                    for (var page = 0; page < 25; page++)
                        c.Execute("INSERT INTO search_console(site_url,date,kind,query,page,clicks,impressions,fetched_at) VALUES(@domain,@date,'page','',@path,@clicks,10000,'2026-10-05')",
                            new { domain, date = $"2026-10-0{day}", path = $"https://{domain}/page-{page}/", clicks = day <= 2 ? 10 : 11 });
                }
            for (var day = 1; day <= 4; day++)
                c.Execute("INSERT INTO search_console(site_url,date,kind,query,page,clicks,impressions,fetched_at) VALUES('z.test',@date,'page','','https://z.test/largest/',@clicks,1000,'2026-10-05')", new { date = $"2026-10-0{day}", clicks = day <= 2 ? 10 : 210 });
        }).GetAwaiter().GetResult();
        var snapshot = new AiEvidenceRepository(db).ReadSnapshotAsync(Request() with { Scope = Request().Scope with { Domains = domains }, TargetMetric = "google_clicks" }, new(), CancellationToken.None).GetAwaiter().GetResult();
        var pages = snapshot.Facts.Where(f => f.PageId is not null && f.Metric == "google_clicks").ToArray();
        Require(pages[0].Target.Domain == "z.test" && pages[0].Target.Path == "/largest/" && pages[0].Difference == 400,
            "Largest contributor survives both per-site ranking and the total fact budget");
        Require(pages.Length <= 20 && snapshot.Facts.Length <= 80, "Contributor and fact budgets are bounded");
    }

    private static void AttentionKeepsExactEvidence()
    {
        using var db = Database();
        db.WriteAsync(c =>
        {
            for (var day = 1; day <= 4; day++)
            {
                c.Execute("INSERT INTO cloudflare_traffic(domain,date,unique_visitors,requests,threats,fetched_at) VALUES('example.test',@date,20,100,@threats,'2026-10-05')", new { date = $"2026-10-0{day}", threats = day <= 2 ? 1 : 20 });
                c.Execute("INSERT INTO search_console(site_url,date,kind,query,clicks,impressions,fetched_at) VALUES('example.test',@date,'daily','',10,@impressions,'2026-10-05')", new { date = $"2026-10-0{day}", impressions = day <= 2 ? 50 : 100 });
            }
            c.Execute("INSERT INTO cloudflare_status_codes(domain,date,status_code,requests) VALUES('example.test','2026-10-03',500,10)");
            c.Execute("INSERT INTO sitemap_urls(domain,url,discovered_at,last_seen_at,last_inspected_at,verdict) VALUES('example.test','https://example.test/guide/','2026-10-01','2026-10-04','2026-10-04','FAIL')");
        }).GetAwaiter().GetResult();
        var reader = new AiEvidenceRepository(db);
        var actions = reader.ReadSnapshotAsync(Request() with { Feature = AiFeature.Actions }, new(), CancellationToken.None).GetAwaiter().GetResult();
        Require(actions.Candidates.Select(c => c.Priority).SequenceEqual(ExpectedPriorities), "Actions retain deterministic severity and priority");
        var fourth = reader.ReadSnapshotAsync(Request() with { Feature = AiFeature.Change, FindingId = "40" }, new(), CancellationToken.None).GetAwaiter().GetResult();
        Require(fourth.Candidates.Single().Priority == 40 && fourth.Candidates[0].EvidenceIds.All(id => fourth.Facts.Single(f => f.Id == id).PageId is null), "Fourth attention finding remains explainable using site totals");
        db.WriteAsync(c =>
        {
            c.Execute("DELETE FROM cloudflare_status_codes; DELETE FROM sitemap_urls; DELETE FROM cloudflare_traffic;");
            for (var day = 1; day <= 4; day++)
                for (var page = 0; page < 8; page++)
                    c.Execute("INSERT INTO search_console(site_url,date,kind,query,page,clicks,impressions,fetched_at) VALUES('example.test',@date,'page','',@path,@clicks,100,'2026-10-05')",
                        new { date = $"2026-10-0{day}", path = $"https://example.test/page-{page}/", clicks = page == 7 && day > 2 ? 1 : 20 });
        }).GetAwaiter().GetResult();
        var decline = reader.ReadSnapshotAsync(Request() with { Feature = AiFeature.Change, FindingId = "45" }, new(), CancellationToken.None).GetAwaiter().GetResult();
        Require(decline.Candidates.Single().EvidenceIds.All(id => decline.Facts.Single(f => f.Id == id).Target.Path == "/page-7/"), "Declining-page evidence points to the actual worst page");
    }

    private static void SnapshotDoesNotMixSyncVersions()
    {
        var directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Numeris-ai-snapshot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = System.IO.Path.Combine(directory, "reports.db");
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            connection.Open();
            typeof(SqliteDatabase).Assembly.GetType("Numeris.Services.Database.Migrations")!.GetMethod("RunAll", BindingFlags.Static | BindingFlags.Public)!.Invoke(null, [connection]);
            connection.Execute("PRAGMA journal_mode=WAL;");
            connection.Execute("""
                INSERT INTO cloudflare_traffic(domain,date,unique_visitors,fetched_at) VALUES('example.test','2026-10-03',1,'same');
                INSERT INTO web_analytics_daily(domain,date,page_views,fetched_at) VALUES('example.test','2026-10-03',1,'same');
                """);
            using var db = (SqliteDatabase)RuntimeHelpers.GetUninitializedObject(typeof(SqliteDatabase));
            typeof(SqliteDatabase).GetField("_connection", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(db, connection);
            typeof(SqliteDatabase).GetField("_gate", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(db, new SemaphoreSlim(1, 1));
            var writer = Task.Run(() =>
            {
                using var other = new SqliteConnection(connection.ConnectionString); other.Open();
                for (var version = 2; version < 40; version++)
                {
                    using var tx = other.BeginTransaction();
                    other.Execute("UPDATE cloudflare_traffic SET unique_visitors=@version; UPDATE web_analytics_daily SET page_views=@version", new { version }, tx);
                    tx.Commit();
                }
            });
            var reader = new AiEvidenceRepository(db);
            for (var i = 0; i < 20; i++)
            {
                var snapshot = reader.ReadSnapshotAsync(Request(), new(), CancellationToken.None).GetAwaiter().GetResult();
                Require(snapshot.Facts.Single(f => f.Metric == "visitors").Current == snapshot.Facts.Single(f => f.Metric == "page_views").Current,
                    "SnapshotDoesNotMixSyncVersions: independent committed provider rows must stay coherent");
            }
            writer.GetAwaiter().GetResult();
        }
        finally { Directory.Delete(directory, true); }
    }

    internal static AiRequest Request() => new(AiFeature.Briefing, new(["example.test"], null, new(2026, 10, 3), new(2026, 10, 4), new(2026, 10, 1), new(2026, 10, 2)));

    internal static SqliteDatabase Database() => (SqliteDatabase)typeof(DatabaseReviewRegressionTests)
        .GetMethod("CreateDatabase", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null)!;

    internal static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
