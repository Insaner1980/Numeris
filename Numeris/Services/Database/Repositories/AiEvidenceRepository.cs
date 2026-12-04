using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using Microsoft.Data.Sqlite;
using Numeris.Helpers;
using Numeris.Models;
using Numeris.Services.Ai;
using Numeris.Services.Insights;

namespace Numeris.Services.Database.Repositories;

public sealed class AiEvidenceLimitException() : InvalidOperationException("Choose fewer sites to keep mandatory evidence within the analysis limit.");

public sealed class AiEvidenceRepository(SqliteDatabase database)
{
    private const string CountUnit = "count";
    private const string PartialCoverage = "partial";
    private const string CloudflareZone = "cloudflare_zone";
    private const string CloudflarePage = "cloudflare";
    private const string RequestsMetric = "requests";
    private const string QueriesTab = "queries";
    private const string GoogleSearch = "google_search";
    private const string BingSearch = "bing_search";
    private const string SearchPage = "search";
    private const string GoogleSource = "google";
    private const string WebAnalytics = "web_analytics";
    private const string GoogleClicks = "google_clicks";
    private const string DashboardPage = "dashboard";
    private const string PageDetailsLabel = "Page details";
    private const string PageViews = "page_views";
    private const string BingClicks = "bing_clicks";
    private const string InspectionScope = "inspection_scope";
    private const string PageSpeedSource = "pagespeed";
    private const string PerformancePage = "performance";
    private const string SnapshotCoverage = "snapshot";
    private const string GoogleImpressions = "google_impressions";
    private const string ServerErrors = "server_errors";
    private const string ClientErrors = "client_errors";
    private const string ActiveSitemapUrls = "active_sitemap_urls";
    private const string InspectedUrls = "inspected_urls";
    private const string IndexedUrls = "indexed_urls";
    private const string LabSnapshot = "lab_snapshot";
    private const string StoredPages = "stored_pages";
    private const string SampledUptime = "sampled_uptime";
    private const string DateFormat = "yyyy-MM-dd";
    private const string PortfolioSite = "portfolio";
    private const string GoogleIndexingLabel = "Google Indexing";

    public Task<AiEvidenceSnapshot> ReadSnapshotAsync(AiRequest request, AiPrivacyPolicy policy, CancellationToken ct)
    {
        var captured = AiAnalysisPolicy.Normalize(request);
        return Task.Run(() => database.ReadAsync(connection => Read(connection, captured, policy, ct), ct), ct);
    }

    private static AiEvidenceSnapshot Read(SqliteConnection connection, AiRequest request, AiPrivacyPolicy policy, CancellationToken ct)
    {
        connection.CreateFunction<string, string, string?, bool>("numeris_ai_page_matches", MatchesScopePage, isDeterministic: true);
        connection.CreateFunction<string, string>("numeris_ai_page_path", SiteIdentity.PagePath, isDeterministic: true);
        using var transaction = connection.BeginTransaction(deferred: true);
        var result = new SnapshotReader(connection, transaction, request, policy, ct).Build();
        transaction.Commit();
        return result;
    }

    private sealed class SnapshotReader(SqliteConnection connection, SqliteTransaction transaction, AiRequest request, AiPrivacyPolicy policy, CancellationToken ct)
    {
        private readonly AiScope scope = request.Scope;
        private List<AiFact> facts = [];
        private readonly List<AiCandidate> candidates = [];
        private readonly HashSet<string> optionalFacts = new(StringComparer.Ordinal);
        private readonly List<(AiCandidate Candidate, double Lost, double Impressions, string Key)> opportunities = [];
        private readonly List<AiFact[]> contributorGroups = [];
        private int auditCount;
        private readonly List<InsightMetrics> insightInputs = [];
        private readonly Dictionary<string, string> limitations = new(StringComparer.Ordinal)
        {
            ["interpretation"] = "AI interpretation can be wrong. Check the supporting reports.",
            ["cause"] = "The stored reports do not establish the cause."
        };
        private readonly int days = request.Scope.End.DayNumber - request.Scope.Start.DayNumber + 1;
        private readonly bool openDay = request.Scope.End >= DateOnly.FromDateTime(DateTime.Today);

        private string domain = "";
        private string siteId = "";
        private SiteParameters p = null!;
        private Daily[] cf = [], wa = [], google = [], bing = [];
        private PageRow[] pageRows = [];
        private AiFact visitors = null!, clicks = null!, bingClicks = null!;
        private AiFact? cache, threats, mobileClicks, mobileImpressions, bingImpressions, siteBingClicks;
        private int newQueries;
        private (int Active, int Inspected, int Indexed, string? Observed) inspection;
        private Performance[] performance = [];

        public AiEvidenceSnapshot Build()
        {
            if (openDay) limitations["open_day"] = "The selected interval includes an unfinished day. Full-period changes are unavailable.";
            if (scope.PagePath is not null) limitations["unseen_content"] = "The page title, description and body have not been read.";

            for (var index = 0; index < scope.Domains.Length; index++)
            {
                ReadSite(index);
            }
            MarkIncompleteSites();
            AddPortfolio();
            AddFreshness();
            return SelectEvidence();
        }

        private void ReadSite(int index)
        {
            ct.ThrowIfCancellationRequested();
            domain = scope.Domains[index];
            siteId = "site_" + index.ToString(CultureInfo.InvariantCulture);
            var home = SiteIdentity.NormalizeHomePageUrl(domain);
            p = new(domain, home, scope.PagePath, days, home + "%", scope.Start.ToString(DateFormat), scope.End.ToString(DateFormat), scope.PreviousStart.ToString(DateFormat));
            cf = connection.Query<Daily>("SELECT date AS Date, unique_visitors AS Value, requests AS Requests, cached_requests AS Cached, threats AS Threats, fetched_at AS Fetched FROM cloudflare_traffic WHERE domain=@Domain AND date BETWEEN @Previous AND @End ORDER BY date", p, transaction).ToArray();
            wa = connection.Query<Daily>("SELECT date AS Date, page_views AS Value, fetched_at AS Fetched FROM web_analytics_daily WHERE domain=@Domain AND date BETWEEN @Previous AND @End ORDER BY date", p, transaction).ToArray();
            google = connection.Query<Daily>("SELECT date AS Date, SUM(clicks) AS Value, SUM(impressions) AS Impressions, MAX(fetched_at) AS Fetched FROM search_console WHERE site_url=@Domain AND kind='daily' AND date BETWEEN @Previous AND @End GROUP BY date ORDER BY date", p, transaction).ToArray();
            bing = connection.Query<Daily>("SELECT date AS Date, CASE WHEN COUNT(*)=COUNT(clicks) THEN SUM(clicks) END AS Value, CASE WHEN COUNT(*)=COUNT(impressions) THEN SUM(impressions) END AS Impressions, MAX(fetched_at) AS Fetched FROM bing_rank_traffic WHERE (site_url=@Home OR site_url LIKE @Prefix) AND date BETWEEN @Previous AND @End GROUP BY date ORDER BY date", p, transaction).ToArray();

            visitors = Add(CloudflareZone, "visitors", cf, Target(CloudflarePage, "traffic", "Cloudflare visitors"));
            cache = threats = mobileClicks = mobileImpressions = bingImpressions = siteBingClicks = null;
            AddCloudflareDetails();
            AddSearchDeviceDetails();
            pageRows = ReadPages(connection, transaction, p, GoogleSource);
            AddPageTraffic();
            AddNewQueries();
            AddInspection();
            AddPageSpeed();
            AddCrux();
            AddUptime();
            AddInsights();
        }

        private void AddCloudflareDetails()
        {
            if (cf.Length > 0)
            {
                threats = Add(CloudflareZone, "threats", cf, Target(CloudflarePage, "security", "Cloudflare security"), selector: row => row.Threats);
                var cached = Add(CloudflareZone, "cached_requests", cf, Target(CloudflarePage, "cache", "Cloudflare cache"), selector: row => row.Cached);
                var total = Add(CloudflareZone, RequestsMetric, cf, cached.Target, selector: row => row.Requests);
                var now = total.Current > 0 ? cached.Current / total.Current : null;
                var before = total.Previous > 0 ? cached.Previous / total.Previous : null;
                cache = cached with
                {
                    Id = Id(CloudflareZone, "cache_hit_ratio", siteId, null),
                    Metric = "cache_hit_ratio",
                    Unit = "ratio",
                    Current = now,
                    Previous = before,
                    Delta = cached.ComparisonState == AiComparison.Comparable && before > 0 ? (now - before) / before : null,
                    Difference = cached.ComparisonState == AiComparison.Comparable && now.HasValue && before.HasValue ? now - before : null,
                    ComparisonState = now.HasValue && before.HasValue ? cached.ComparisonState : AiComparison.Partial
                };
                facts.Add(cache);
            }
        }

        private void AddSearchDeviceDetails()
        {
            if (bing.Length > 0) bingImpressions = Add(BingSearch, "bing_impressions", bing, Target("bing", QueriesTab, "Bing"), selector: row => row.Impressions);
            if (scope.PagePath is not null && bing.Length > 0)
                siteBingClicks = Add(BingSearch, BingClicks, bing, Target("bing", QueriesTab, "Bing"));
            var mobile = connection.Query<Daily>("SELECT date AS Date, SUM(clicks) AS Value, SUM(impressions) AS Impressions FROM search_devices WHERE site_url=@Domain AND LOWER(device)='mobile' AND date BETWEEN @Previous AND @End GROUP BY date ORDER BY date", p, transaction).ToArray();
            if (mobile.Length > 0)
            {
                mobileClicks = Add(GoogleSearch, "google_mobile_clicks", mobile, Target(SearchPage, "devices", "Google devices"));
                mobileImpressions = Add(GoogleSearch, "google_mobile_impressions", mobile, mobileClicks.Target, selector: row => row.Impressions);
            }
        }

        private void AddPageTraffic()
        {
            if (scope.PagePath is not null) AddSelectedPageTraffic();
            else AddSiteTraffic();
        }

        private void AddNewQueries()
        {
            newQueries = scope.PagePath is not null ? 0 : connection.ExecuteScalar<int>("""
                WITH previous AS (SELECT DISTINCT query FROM search_console WHERE site_url=@Domain AND kind='query'
                  AND date>=@Previous AND date<@Start AND query NOT IN ('','(not set)')),
                current AS (SELECT query,SUM(clicks) AS clicks FROM search_console WHERE site_url=@Domain AND kind='query'
                  AND date BETWEEN @Start AND @End AND query NOT IN ('','(not set)') GROUP BY query)
                SELECT COUNT(*) FROM current WHERE clicks>0 AND EXISTS(SELECT 1 FROM previous)
                  AND NOT EXISTS(SELECT 1 FROM previous WHERE previous.query=current.query)
                """, p, transaction);
            if (newQueries > 0)
            {
                limitations["new_queries"] = "New query counts mean first seen among the stored query rows, not proof of new demand or complete query coverage.";
                Snapshot(GoogleSearch, "new_stored_queries", newQueries, CountUnit, Target(SearchPage, QueriesTab, "Google queries"), null, new(scope.Start, scope.End, Limitation: "new_queries"));
            }
        }

        private void AddInspection()
        {
            inspection = connection.QuerySingle<(int Active, int Inspected, int Indexed, string? Observed)>("""
                SELECT COUNT(*) AS Active,
                  COALESCE(SUM(last_inspected_at IS NOT NULL AND (verdict IS NOT NULL OR coverage_state IS NOT NULL OR indexing_state IS NOT NULL)),0) AS Inspected,
                  COALESCE(SUM(last_inspected_at IS NOT NULL AND (UPPER(COALESCE(verdict,''))='PASS' OR coverage_state LIKE 'Indexed%')),0) AS Indexed,
                  MAX(last_inspected_at) AS Observed
                FROM sitemap_urls WHERE domain=@Domain AND removed_at IS NULL AND numeris_ai_page_matches(url,@Domain,@Page)
                """, p, transaction);
            if (inspection.Active > 0)
            {
                limitations[InspectionScope] = "Indexing describes inspected active sitemap URLs, not the entire website. An uninspected URL has unknown indexing status.";
                Snapshot("google_inspection", ActiveSitemapUrls, inspection.Active, CountUnit, Target(SearchPage, "indexing", GoogleIndexingLabel, scope.PagePath), inspection.Observed, new(scope.Start, scope.End, Limitation: InspectionScope));
                Snapshot("google_inspection", InspectedUrls, inspection.Inspected, CountUnit, Target(SearchPage, "indexing", GoogleIndexingLabel, scope.PagePath), inspection.Observed, new(scope.Start, scope.End, Limitation: InspectionScope));
                Snapshot("google_inspection", IndexedUrls, inspection.Inspected == 0 ? null : inspection.Indexed, CountUnit, Target(SearchPage, "indexing", GoogleIndexingLabel, scope.PagePath), inspection.Observed, new(scope.Start, scope.End, Limitation: InspectionScope));
            }
        }

        private void AddPageSpeed()
        {
            performance = connection.Query<Performance>("""
                WITH latest AS (SELECT url AS Url,strategy AS Device,analysis_utc AS Observed,performance_score AS Value,
                  ROW_NUMBER() OVER(PARTITION BY numeris_ai_page_path(url),strategy ORDER BY analysis_utc DESC,url) AS rn
                  FROM pagespeed_runs WHERE url LIKE @Prefix AND numeris_ai_page_matches(url,@Domain,@Page))
                SELECT * FROM latest WHERE rn=1 ORDER BY Observed DESC,Url,Device LIMIT 3
                """, p, transaction).ToArray();
            foreach (var run in performance)
            {
                limitations[LabSnapshot] = "PageSpeed is a stored lab snapshot for the shown device and timestamp, not a traffic cause or a speed trend.";
                Snapshot(PageSpeedSource, "performance_" + run.Device.ToLowerInvariant(), run.Value, "score", Target(PerformancePage, PageSpeedSource, "PageSpeed", SiteIdentity.PagePath(run.Url)), run.Observed, new(scope.Start, scope.End, "page_" + AiAnalysisPolicy.Hash(SiteIdentity.PagePath(run.Url))[..12], Limitation: LabSnapshot));
                if (policy.AuditText)
                {
                    var audits = connection.Query<(string Text, double? Value)>("SELECT title AS Text,numeric_value AS Value FROM pagespeed_audits WHERE url=@Url AND strategy=@Device AND analysis_utc=@Observed ORDER BY score,audit_id LIMIT 5", run, transaction);
                    foreach (var audit in audits.Take(Math.Max(0, 5 - auditCount)))
                    {
                        auditCount++;
                        Snapshot("pagespeed_audit", "audit_context", audit.Value, "context", Target(PerformancePage, PageSpeedSource, "PageSpeed", SiteIdentity.PagePath(run.Url)), run.Observed, new(scope.Start, scope.End, Text: AiAnalysisPolicy.MinimizeText(audit.Text ?? ""), Limitation: LabSnapshot));
                    }
                }
            }
            if (scope.PagePath is not null && performance.Length == 0) limitations["no_performance"] = "No stored PageSpeed run is available for this page. Manage tracked URLs in Sources.";

        }

        private void AddCrux()
        {
            var crux = connection.Query<Crux>("""
                WITH latest AS (SELECT target_type AS Kind,target AS Target,form_factor AS Device,collection_start AS Start,collection_end AS End,metric AS Metric,p75 AS Value,fetched_at AS Observed,
                  ROW_NUMBER() OVER(PARTITION BY target,form_factor,metric ORDER BY collection_end DESC,fetched_at DESC) AS rn
                  FROM crux_metric_points WHERE (target=@origin OR target LIKE @Prefix) AND (target_type='origin' OR numeris_ai_page_matches(target,@Domain,@Page)))
                SELECT * FROM latest WHERE rn=1 ORDER BY End DESC,Target,Device,Metric LIMIT 6
                """,
                new { origin = SiteIdentity.NormalizeOriginUrl(domain), p.Prefix, p.Domain, p.Page }, transaction)
                .Take(scope.PagePath is null ? 3 : 6).ToArray();
            foreach (var point in crux)
            {
                limitations["field_window"] = "CrUX is field data for its own collection interval and device. Origin data is site context, not a measurement of one page.";
                Snapshot("crux", point.Metric + "_" + point.Device.ToLowerInvariant() + "_" + point.Kind, point.Value, point.Metric is "largest_contentful_paint" or "interaction_to_next_paint" or "experimental_time_to_first_byte" or "round_trip_time" ? "milliseconds" : "number", Target(PerformancePage, "crux", "CrUX", point.Kind == "url" ? SiteIdentity.PagePath(point.Target) : null), point.Observed, new(DateOnly.Parse(point.Start, CultureInfo.InvariantCulture), DateOnly.Parse(point.End, CultureInfo.InvariantCulture), Limitation: "field_window"));
            }
        }

        private void AddUptime()
        {
            var uptime = connection.Query<Uptime>("SELECT checked_at AS Observed,status AS Status FROM uptime_checks WHERE domain=@Domain AND substr(checked_at,1,10) BETWEEN @Start AND @End ORDER BY checked_at LIMIT 10001", p, transaction).ToArray();
            if (uptime.Length > 0)
            {
                limitations[SampledUptime] = "Uptime describes stored checks in the displayed sampled interval, not continuous availability.";
                Snapshot("uptime", SampledUptime, (double)uptime.Count(row => row.Status.Equals("up", StringComparison.OrdinalIgnoreCase)) / uptime.Length, "ratio", Target("health", "uptime", "Health uptime"), uptime[^1].Observed, new(DateOnly.Parse(uptime[0].Observed[..10], CultureInfo.InvariantCulture), DateOnly.Parse(uptime[^1].Observed[..10], CultureInfo.InvariantCulture), Limitation: SampledUptime));
            }

        }

        private void AddInsights()
        {
            var errors = connection.QuerySingle<(long ClientErrors, long ServerErrors)>("SELECT COALESCE(SUM(CASE WHEN status_code BETWEEN 400 AND 499 THEN requests ELSE 0 END),0) AS ClientErrors,COALESCE(SUM(CASE WHEN status_code BETWEEN 500 AND 599 THEN requests ELSE 0 END),0) AS ServerErrors FROM cloudflare_status_codes WHERE domain=@Domain AND date BETWEEN @Start AND @End", p, transaction);
            var requests = cf.Where(row => string.CompareOrdinal(row.Date, p.Start) >= 0).Sum(row => row.Requests ?? 0);
            var unknown = new MetricWindow(0, 0, false, false, false);
            var gi = facts.LastOrDefault(f => f.SiteId == siteId && f.Metric == GoogleImpressions
                && (scope.PagePath is null ? f.PageId is null : f.Target.Path == scope.PagePath));
            var mobileRun = performance.FirstOrDefault(r => r.Device.Equals("MOBILE", StringComparison.OrdinalIgnoreCase));
            var mobileScore = mobileRun?.Value is double score ? new MetricWindow(score, 0, true, false, false) : unknown;
            var measuredPages = facts.Where(f => f.SiteId == siteId && f.PageId is not null && f.Metric == GoogleClicks && f.ComparisonState == AiComparison.Comparable)
                .OrderBy(f => f.Current - f.Previous).FirstOrDefault();
            var worstPage = measuredPages is not null && measuredPages.Current < measuredPages.Previous
                ? new SearchPageTrend(measuredPages.Target.Path!, (long)measuredPages.Current.Value, (long)measuredPages.Previous.Value) : null;
            var metrics = new InsightMetrics(Window(visitors), Window(gi), Window(clicks), Window(mobileClicks), Window(mobileImpressions), mobileScore,
                Window(bingImpressions), Window(siteBingClicks ?? (scope.PagePath is null ? bingClicks : null)), Window(cache), Window(threats), new((long)requests, errors.ClientErrors, errors.ServerErrors),
                new(inspection.Active, inspection.Inspected, inspection.Indexed), new(0, 0, 0), null, newQueries, true);
            metrics = metrics with { WorstDecliningPage = worstPage };
            insightInputs.Add(metrics);
            if (errors.ServerErrors > 0 || errors.ClientErrors > 0)
            {
                Snapshot(CloudflareZone, ServerErrors, errors.ServerErrors, CountUnit, Target(CloudflarePage, "status", "Status codes"), null, new(scope.Start, scope.End));
                Snapshot(CloudflareZone, ClientErrors, errors.ClientErrors, CountUnit, Target(CloudflarePage, "status", "Status codes"), null, new(scope.Start, scope.End));
            }
            AddInsightCandidates(metrics, gi, measuredPages, mobileRun);
        }

        private static MetricWindow Window(AiFact? fact)
        {
            if (fact is null) return new(0, 0, false, false, false);
            return new(fact.Current ?? 0, fact.Previous ?? 0, fact.Current.HasValue, fact.Previous.HasValue,
                fact.ComparisonState is AiComparison.Comparable or AiComparison.NewActivity);
        }

        private void AddInsightCandidates(InsightMetrics metrics, AiFact? gi, AiFact? measuredPages, Performance? mobileRun)
        {
            foreach (var card in InsightEngine.Generate(metrics))
            {
                AiFact? Find(string metric) => facts.FirstOrDefault(f => f.SiteId == siteId && f.Metric == metric && f.PageId is null);
                var required = card.Priority switch
                {
                    5 or 30 => new AiFact?[] { Find(ServerErrors), Find(RequestsMetric) },
                    55 => [Find(ClientErrors), Find(RequestsMetric)],
                    20 => [threats],
                    25 or 90 => [Find(ActiveSitemapUrls), Find(InspectedUrls), Find(IndexedUrls)],
                    40 => [clicks, gi],
                    45 => [measuredPages],
                    50 => [mobileClicks, mobileImpressions, facts.FirstOrDefault(f => f.SiteId == siteId && f.Metric == "performance_mobile"
                        && mobileRun is not null && f.Target.Path == SiteIdentity.PagePath(mobileRun.Url) && f.ObservedAtUtc == mobileRun.Observed)],
                    70 => [cache, Find(RequestsMetric)],
                    120 => [Find("new_stored_queries")],
                    130 => [siteBingClicks ?? bingClicks, bingImpressions],
                    _ => Array.Empty<AiFact?>()
                };
                var evidence = required.Where(f => f?.Current.HasValue == true).Select(f => f!.Id).Distinct(StringComparer.Ordinal).ToArray();
                if (evidence.Length > 0) candidates.Add(new("alert_" + siteId + "_" + card.Priority, card.Title, card.Severity, card.Priority, evidence, $"{card.Severity}, existing report rule"));
            }


        }

        private void AddSelectedPageTraffic()
        {
            var path = scope.PagePath!;
            var pageId = "page_" + AiAnalysisPolicy.Hash(path)[..12];
            var pageGoogle = pageRows;
            var pageViews = ReadPages(connection, transaction, p, WebAnalytics);
            var pageBing = ReadPages(connection, transaction, p, "bing");
            bool CompletePage(PageRow[] rows) => rows.Length > 0 && !openDay
                && rows.Where(row => string.CompareOrdinal(row.Date, p.Start) >= 0).Select(row => row.Date).Distinct().Count() == days
                && rows.Where(row => string.CompareOrdinal(row.Date, p.Start) < 0).Select(row => row.Date).Distinct().Count() == days;
            clicks = Add(GoogleSearch, GoogleClicks, Combine(pageGoogle), Target(DashboardPage, "", PageDetailsLabel, path), pageId: pageId, partial: !CompletePage(pageGoogle));
            Add(WebAnalytics, PageViews, Combine(pageViews), Target(DashboardPage, "", PageDetailsLabel, path), pageId: pageId, partial: !CompletePage(pageViews));
            bingClicks = Add(BingSearch, BingClicks, Combine(pageBing), Target(DashboardPage, "", PageDetailsLabel, path), pageId: pageId, partial: !CompletePage(pageBing));
            Add(GoogleSearch, GoogleImpressions, Combine(pageGoogle), clicks.Target, selector: row => row.Impressions, pageId: pageId, partial: !CompletePage(pageGoogle));
            limitations["site_context"] = "Cloudflare Zone visitors and site-level health facts describe the site, not visits to this individual page.";
            var weighted = pageGoogle.Where(row => string.CompareOrdinal(row.Date, p.Start) >= 0 && row.Impressions > 0 && row.Position.HasValue).ToArray();
            if (weighted.Length > 0) Snapshot(GoogleSearch, "google_position", weighted.Sum(row => row.Position!.Value * row.Impressions!.Value) / weighted.Sum(row => row.Impressions!.Value), "position", clicks.Target, null, new(scope.Start, scope.End, pageId));
            var queryRows = connection.Query<QueryRow>("SELECT period_start AS Start,period_end AS End,page AS Path,query AS Text,clicks AS Clicks FROM search_page_queries WHERE site_url=@Domain AND numeris_ai_page_matches(page,@Domain,@Page) ORDER BY period_end DESC,period_start DESC,clicks DESC,query LIMIT 2001", p, transaction).ToArray();
            var latest = queryRows.FirstOrDefault();
            if (latest is not null)
            {
                limitations["query_interval"] = "Query context uses its displayed stored interval, which may differ from the report period.";
                foreach (var q in queryRows.Where(q => q.Start == latest.Start && q.End == latest.End).Take(20))
                    Snapshot("google_queries", "query_clicks", q.Clicks, CountUnit, Target(SearchPage, QueriesTab, "Google queries", path), null, new(DateOnly.Parse(q.Start, CultureInfo.InvariantCulture), DateOnly.Parse(q.End, CultureInfo.InvariantCulture), pageId, policy.QueryText ? AiAnalysisPolicy.MinimizeText(q.Text) : null, "query_interval"));
            }
        }

        private void AddSiteTraffic()
        {
            clicks = Add(GoogleSearch, GoogleClicks, google, Target(SearchPage, QueriesTab, "Google Search"));
            bingClicks = Add(BingSearch, BingClicks, bing, Target("bing", QueriesTab, "Bing"));
            Add(WebAnalytics, PageViews, wa, Target(CloudflarePage, "traffic", "Web Analytics page views"));
            if (google.Length > 0) Add(GoogleSearch, GoogleImpressions, google, clicks.Target, selector: row => row.Impressions);
            // Rank only measured page pairs; a missing top-N row never contributes a fabricated zero.
            var pageSource = request.TargetMetric switch { PageViews => WebAnalytics, BingClicks => "bing", _ => GoogleSource };
            var sourceRows = pageSource == GoogleSource ? pageRows : ReadPages(connection, transaction, p, pageSource);
            var pages = sourceRows.GroupBy(row => row.Path);
            foreach (var page in pages) AddContributor(pageSource, page);
        }

        private void AddContributor(string pageSource, IGrouping<string, PageRow> page)
        {
            var pageId = "page_" + AiAnalysisPolicy.Hash(page.Key)[..12];
            var rows = Combine(page);
            var countBefore = rows.Where(row => string.CompareOrdinal(row.Date, p.Start) < 0).Select(row => row.Date).Distinct().Count();
            var countNow = rows.Where(row => string.CompareOrdinal(row.Date, p.Start) >= 0).Select(row => row.Date).Distinct().Count();
            var comparable = countNow == days && countBefore == days && !openDay;
            var metric = pageSource switch { WebAnalytics => PageViews, "bing" => BingClicks, _ => GoogleClicks };
            var source = pageSource == WebAnalytics ? pageSource : pageSource + "_search";
            var pageClicks = Add(source, metric, rows, Target(DashboardPage, "", PageDetailsLabel, page.Key), pageId: pageId, partial: !comparable);
            var impressions = pageSource == WebAnalytics ? null : Add(source, pageSource + "_impressions", rows, pageClicks.Target, pageId: pageId, selector: row => row.Impressions, partial: !comparable);
            optionalFacts.Add(pageClicks.Id);
            if (impressions is not null) optionalFacts.Add(impressions.Id);
            contributorGroups.Add(impressions is null ? [pageClicks] : [pageClicks, impressions]);
            limitations[StoredPages] = "Among the stored pages only. The selected top-page breakdown is not complete attribution of site traffic.";
            if (pageSource == GoogleSource && impressions is not null && AiAnalysisPolicy.Opportunity(impressions.Current, impressions.Previous, pageClicks.Current, pageClicks.Previous, comparable))
                opportunities.Add((new("opportunity_" + siteId + "_" + pageId, "Review visibility without more clicks", InsightSeverity.Info, int.MaxValue,
                    [pageClicks.Id, impressions.Id], "Suggested check, complete measured page intervals and minimum search volume"),
                    pageClicks.Previous!.Value - pageClicks.Current!.Value, impressions.Current!.Value, domain + page.Key));
        }

        private void MarkIncompleteSites()
        {
            // A complete union of dates must never mask a missing participating site.
            foreach (var group in facts.Where(f => f.PageId is null && f.Coverage.ExpectedDays > 0).GroupBy(f => (f.Source, f.Metric)))
            {
                var missing = group.Where(f => f.Coverage.CurrentDays != days || f.Coverage.PreviousDays != days).Select(f => f.SiteId).ToArray();
                if (missing.Length == 0 || scope.Domains.Length == 1) continue;
                foreach (var fact in group.ToArray()) facts[facts.IndexOf(fact)] = fact with { ComparisonState = AiComparison.Partial, Delta = null, DeltaUnit = null, Difference = null, Coverage = fact.Coverage with { MissingSites = missing, Availability = PartialCoverage } };
            }
        }

        private void AddPortfolio()
        {
            if (scope.Domains.Length <= 1 || scope.PagePath is not null) return;
            foreach (var metric in AiAnalysisPolicy.Metrics) AddPortfolioMetric(metric);
            limitations["portfolio_sum"] = "Portfolio totals sum the explicitly selected sites within each source. They are not unique people across sites or across providers.";
            // Preserve aggregate HTTP/indexing alerts even when each individual site falls below a threshold.
            var empty = new MetricWindow(0, 0, false, false, false);
            var aggregate = new InsightMetrics(empty, empty, empty, empty, empty, empty, empty, empty, empty, empty,
                new(insightInputs.Sum(m => m.HttpStatus.TotalRequests), insightInputs.Sum(m => m.HttpStatus.ClientErrorResponses), insightInputs.Sum(m => m.HttpStatus.ServerErrorResponses)),
                new(insightInputs.Sum(m => m.Indexing.ActiveSitemapUrls), insightInputs.Sum(m => m.Indexing.InspectedUrls), insightInputs.Sum(m => m.Indexing.IndexedUrls)), new(0, 0, 0), null, 0, false);
            foreach (var card in InsightEngine.Generate(aggregate)) AddPortfolioCandidate(card);
        }

        private void AddPortfolioMetric(string metric)
        {
            var components = facts.Where(f => f.PageId is null && f.Metric == metric).ToArray();
            if (components.Length != scope.Domains.Length) return;
            var paired = components.All(f => f.ComparisonState is AiComparison.Comparable or AiComparison.NewActivity or AiComparison.NotApplicable && f.Coverage.CurrentDays == days && f.Coverage.PreviousDays == days);
            var now = components.All(f => f.Current.HasValue) ? components.Sum(f => f.Current) : null;
            var before = components.All(f => f.Previous.HasValue) ? components.Sum(f => f.Previous) : null;
            var sample = components[0];
            facts.Add(sample with
            {
                Id = "portfolio_" + metric,
                SiteId = PortfolioSite,
                Current = now,
                Previous = before,
                Delta = paired && before > 0 ? (now - before) / before : null,
                Difference = paired ? now - before : null,
                ComparisonState = PortfolioComparison(paired, before, now),
                Target = sample.Target with { Domain = "all" },
                Coverage = sample.Coverage with { MissingSites = components.Where(f => !f.Current.HasValue || !f.Previous.HasValue).Select(f => f.SiteId).ToArray() }
            });
        }

        private void AddPortfolioCandidate(InsightCard card)
        {
            var requiredMetrics = card.Target.Page == CloudflarePage
                ? new[] { ErrorMetric(card.Priority), RequestsMetric }
                : new[] { ActiveSitemapUrls, InspectedUrls, IndexedUrls };
            var evidence = new List<string>();
            foreach (var metric in requiredMetrics)
            {
                var id = AddPortfolioFact(metric);
                if (id is not null) evidence.Add(id);
            }
            if (evidence.Count > 0)
            {
                candidates.RemoveAll(c => card.Target.Page == CloudflarePage ? c.Priority is 5 or 30 or 55 : c.Priority == card.Priority);
                candidates.Add(new("alert_portfolio_" + card.Priority, card.Title, card.Severity, card.Priority, evidence.ToArray(), $"{card.Severity}, existing portfolio report rule"));
            }
        }

        private string? AddPortfolioFact(string metric)
        {
            var components = facts.Where(f => f.SiteId != PortfolioSite && f.Metric == metric).ToArray();
            if (components.Length == 0) return null;
            var sample = components[0];
            var id = "portfolio_" + metric;
            var missing = Enumerable.Range(0, scope.Domains.Length).Select(i => "site_" + i.ToString(CultureInfo.InvariantCulture))
                .Where(site => !components.Any(f => f.SiteId == site && f.Current.HasValue)).ToArray();
            facts.Add(sample with
            {
                Id = id,
                SiteId = PortfolioSite,
                Current = components.Any(f => f.Current.HasValue) ? components.Sum(f => f.Current ?? 0) : null,
                Previous = null,
                PreviousStart = null,
                PreviousEnd = null,
                Delta = null,
                DeltaUnit = null,
                Difference = null,
                ComparisonState = AiComparison.NotApplicable,
                Target = sample.Target with { Domain = "all" },
                Coverage = new(0, 0, 0, missing.Length == 0 ? SnapshotCoverage : PartialCoverage, missing, openDay)
            });
            return id;
        }

        private void AddFreshness()
        {
            // This existing alert is about application-wide connection metadata, never connection configuration or credentials.
            var freshness = connection.QuerySingle<(int Connected, int Missing, int Stale)>("""
            SELECT COUNT(*) AS Connected,COALESCE(SUM(last_sync IS NULL OR last_sync=''),0) AS Missing,
              COALESCE(SUM(last_sync IS NOT NULL AND last_sync!='' AND last_sync<@cutoff),0) AS Stale
            FROM connections WHERE (id IN ('cf','wa','sc','crux','pagespeed','bing') OR source='cloudflare') AND status!='disconnected'
            """, new { cutoff = DateTime.Now.AddHours(-48).ToString("s", CultureInfo.InvariantCulture) }, transaction);
            if (freshness.Missing + freshness.Stale > 0)
            {
                limitations["connection_scope"] = "Source freshness describes application-wide connection status, not a metric for one selected site. No connection configuration is included.";
                var fact = new AiFact("connection_freshness", "source_status", "stale_or_unsynced_sources", "configuration", null, CountUnit, freshness.Missing + freshness.Stale, null,
                    scope.Start, scope.End, null, null, null, new(0, 0, 0, SnapshotCoverage, [], false), AiComparison.NotApplicable, null, null,
                    new("all", null, "sources", "", "Sources"), ["connection_scope"]);
                facts.Add(fact);
                var card = InsightEngine.Generate(insightInputs[0] with { Freshness = new(freshness.Connected, freshness.Missing, freshness.Stale) }).First(c => c.Priority == 10);
                candidates.Add(new("alert_configuration_10", card.Title, card.Severity, card.Priority, [fact.Id], "Warning, existing source freshness rule"));
            }
        }

        private AiEvidenceSnapshot SelectEvidence()
        {
            if (request.FindingId is not null && !candidates.Any(c => c.Priority.ToString(CultureInfo.InvariantCulture) == request.FindingId))
                limitations["finding_unavailable"] = "The selected attention finding cannot be re-established from this bounded snapshot. Review the original report; do not infer its cause.";
            foreach (var id in candidates.SelectMany(c => c.EvidenceIds)) optionalFacts.Remove(id);
            var selectedContributors = contributorGroups.OrderByDescending(g => g[0].Difference.HasValue)
                .ThenByDescending(g => Math.Abs(g[0].Difference ?? 0)).ThenBy(g => g[0].Target.Domain, StringComparer.Ordinal)
                .ThenBy(g => g[0].Target.Path, StringComparer.Ordinal).Take(20).ToArray();
            var selectedContributorIds = selectedContributors.SelectMany(g => g.Select(f => f.Id)).ToHashSet(StringComparer.Ordinal);
            facts.RemoveAll(f => optionalFacts.Contains(f.Id) && !selectedContributorIds.Contains(f.Id));
            limitations["contributors"] = "Contributors are ranked locally by absolute change within the selected metric. Increases and decreases keep their signs; partial page lists do not establish complete attribution.";
            var mandatory = facts.Where(f => !optionalFacts.Contains(f.Id)).ToArray();
            if (mandatory.Length > 80) throw new AiEvidenceLimitException();
            var optional = selectedContributors.SelectMany(g => g).Where(f => optionalFacts.Contains(f.Id)).Take(80 - mandatory.Length).ToArray();
            if (optional.Length < optionalFacts.Count) limitations["fact_bound"] = "Optional page evidence was reduced to fit the request limit. Mandatory coverage was retained.";
            facts = mandatory.Concat(optional).ToList();
            var availableIds = facts.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
            candidates.AddRange(opportunities.OrderByDescending(o => o.Lost).ThenByDescending(o => o.Impressions).ThenBy(o => o.Key, StringComparer.Ordinal).Select(o => o.Candidate).Where(c => c.EvidenceIds.All(availableIds.Contains)));
            var ranked = candidates.OrderByDescending(c => c.Severity).ThenBy(c => c.Priority);
            var selectedCandidates = request.Feature == AiFeature.Change && request.FindingId is not null
                ? ranked.Where(c => c.Priority.ToString(CultureInfo.InvariantCulture) == request.FindingId).ToArray() : ranked.Take(3).ToArray();
            return new(request, facts.ToArray(), selectedCandidates,
                limitations.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new AiLimitation(p.Key, p.Value)).ToArray(), "Daily totals by explicit site; up to twenty contributors ranked by absolute measured change across selected sites; signed differences remain separate; page lists are non-exhaustive; latest snapshots keep their own dates.");
        }

        private AiFact Add(string source, string metric, Daily[] rows, AiTarget target, Func<Daily, double?>? selector = null, string? pageId = null, bool partial = false)
        {
            selector ??= row => row.Value;
            var current = rows.Where(row => string.CompareOrdinal(row.Date, p.Start) >= 0).ToArray();
            var previous = rows.Where(row => string.CompareOrdinal(row.Date, p.Start) < 0).ToArray();
            double? Sum(Daily[] period) => period.Length == 0 || period.Any(row => selector(row) is null) ? null : period.Sum(row => selector(row)!.Value);
            var now = Sum(current);
            var before = Sum(previous);
            var currentDays = current.Where(row => selector(row).HasValue).Select(row => row.Date).Distinct().Count();
            var previousDays = previous.Where(row => selector(row).HasValue).Select(row => row.Date).Distinct().Count();
            var complete = !openDay && !partial && currentDays == days && previousDays == days;
            var comparison = DailyComparison(complete, before, now);
            if (before is null && !openDay && !partial) comparison = AiComparison.MissingBaseline;
            var ids = new List<string>();
            if (!complete) { limitations[PartialCoverage] = "Some sources, sites or dates are missing. Changes require paired complete coverage for every selected site."; ids.Add(PartialCoverage); }
            if (partial) { limitations[StoredPages] = "Among the stored pages only. Missing top-page rows are unknown, not zero; the breakdown does not prove complete attribution."; ids.Add(StoredPages); }
            if (openDay) ids.Add("open_day");
            var fact = new AiFact(Id(source, metric, siteId, pageId), source, metric, siteId, pageId, CountUnit, now, before,
                scope.Start, scope.End, scope.PreviousStart, scope.PreviousEnd, rows.Select(row => row.Fetched).Where(s => s is not null).Order(StringComparer.Ordinal).LastOrDefault(),
                new(currentDays, previousDays, days, Availability(now, complete), [], openDay), comparison,
                complete ? PeriodComparison.CompleteChange(before ?? 0, now ?? 0, previousDays, currentDays, days) / 100 : null, complete && before > 0 ? "ratio" : null,
                target, ids.ToArray(), Difference: complete ? now - before : null);
            facts.Add(fact);
            return fact;
        }


        private AiTarget Target(string page, string tab, string label, string? path = null) => new(domain, path, page, tab, label);
        private void Snapshot(string source, string metric, double? value, string unit, AiTarget target, string? observed, SnapshotDetails details)
        {
            facts.Add(new(Id(source, metric, siteId, details.PageId) + "_" + facts.Count, source, metric, siteId, details.PageId, unit, value, null, details.Start, details.End, null, null, observed,
                new(0, 0, 0, value.HasValue ? SnapshotCoverage : "unavailable", [], openDay), AiComparison.NotApplicable, null, null, target,
                details.Limitation is null ? [] : [details.Limitation], details.Text));
        }
        private static string ErrorMetric(int priority) => priority == 55 ? ClientErrors : ServerErrors;
        private static AiComparison DailyComparison(bool complete, double? before, double? now)
        {
            if (!complete) return AiComparison.Partial;
            if (before == 0 && now > 0) return AiComparison.NewActivity;
            return before > 0 ? AiComparison.Comparable : AiComparison.NotApplicable;
        }
        private static AiComparison PortfolioComparison(bool paired, double? before, double? now)
        {
            if (!paired) return AiComparison.Partial;
            return before == 0 && now > 0 ? AiComparison.NewActivity : AiComparison.Comparable;
        }
        private static string Availability(double? value, bool complete)
        {
            if (value is null) return "unavailable";
            return complete ? "complete" : PartialCoverage;
        }

        private static string Id(string source, string metric, string site, string? page) => "e_" + AiAnalysisPolicy.Hash(new { source, metric, site, page })[..16];

        private static PageRow[] ReadPages(SqliteConnection connection, SqliteTransaction transaction, object parameters, string source)
        {
            if (source is not (GoogleSource or "bing" or WebAnalytics)) throw new ArgumentException("Unsupported page source.", nameof(source));
            var queryParameters = new DynamicParameters(parameters);
            queryParameters.Add("source", source);
            return connection.Query<PageRow>("""
            WITH raw AS (
              SELECT page AS path,date,clicks AS value,impressions,position FROM search_console
                WHERE @source='google' AND site_url=@Domain AND kind='page' AND page IS NOT NULL
              UNION ALL
              SELECT page_url AS path,date,clicks AS value,impressions,NULL AS position FROM bing_page_stats
                WHERE @source='bing' AND (site_url=@Home OR site_url LIKE @Prefix)
              UNION ALL
              SELECT path,date,page_views AS value,NULL AS impressions,NULL AS position FROM web_analytics_pages
                WHERE @source='web_analytics' AND domain=@Domain
            ), daily AS (
              SELECT numeris_ai_page_path(path) AS Path,date AS Date,
                CASE WHEN COUNT(*)=COUNT(value) THEN SUM(value) END AS Value,
                CASE WHEN COUNT(*)=COUNT(impressions) THEN SUM(impressions) END AS Impressions,
                CASE WHEN SUM(impressions)>0 THEN SUM(position*impressions)/SUM(impressions) END AS Position
              FROM raw WHERE date BETWEEN @Previous AND @End AND numeris_ai_page_matches(path,@Domain,@Page)
              GROUP BY numeris_ai_page_path(path),date
            ), ranked AS (
              SELECT Path,SUM(CASE WHEN Date>=@Start THEN Value ELSE -Value END) AS Difference,
                COUNT(DISTINCT CASE WHEN Date>=@Start AND Value IS NOT NULL THEN Date END)=@Days
                AND COUNT(DISTINCT CASE WHEN Date<@Start AND Value IS NOT NULL THEN Date END)=@Days AS Complete
              FROM daily GROUP BY Path ORDER BY Complete DESC,ABS(Difference) DESC,Path LIMIT 20
            ) SELECT daily.* FROM daily JOIN ranked ON daily.Path=ranked.Path
              ORDER BY ranked.Complete DESC,ABS(ranked.Difference) DESC,daily.Path,daily.Date
            """, queryParameters, transaction).ToArray();
        }
        private static Daily[] Combine(IEnumerable<PageRow> rows) => rows.GroupBy(row => row.Date).Select(g => new Daily
        { Date = g.Key, Value = g.All(r => r.Value.HasValue) ? g.Sum(r => r.Value) : null, Impressions = g.All(r => r.Impressions.HasValue) ? g.Sum(r => r.Impressions) : null }).ToArray();
    }

    private sealed record SnapshotDetails(DateOnly Start, DateOnly End, string? PageId = null, string? Text = null, string? Limitation = null);

    private sealed record SiteParameters(string Domain, string Home, string? Page, int Days, string Prefix, string Start, string End, string Previous);

    private static bool MatchesScopePage(string value, string domain, string? path)
    {
        try { return (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") || SiteIdentity.NormalizeDomain(value) == domain) && (path is null || SiteIdentity.PagePath(value) == path); }
        catch (ArgumentException) { return false; }
    }
    internal sealed class Daily { public string Date { get; set; } = ""; public double? Value { get; set; } public double? Impressions { get; set; } public double? Requests { get; set; } public double? Cached { get; set; } public double? Threats { get; set; } public string? Fetched { get; set; } }
    internal sealed class PageRow { public string Path { get; set; } = ""; public string Date { get; set; } = ""; public double? Value { get; set; } public double? Impressions { get; set; } public double? Position { get; set; } }
    internal sealed class QueryRow { public string Start { get; set; } = ""; public string End { get; set; } = ""; public string Path { get; set; } = ""; public string Text { get; set; } = ""; public long Clicks { get; set; } }
    internal sealed class Performance { public string Url { get; set; } = ""; public string Device { get; set; } = ""; public string Observed { get; set; } = ""; public double? Value { get; set; } }
    internal sealed class Crux { public string Kind { get; set; } = ""; public string Target { get; set; } = ""; public string Device { get; set; } = ""; public string Start { get; set; } = ""; public string End { get; set; } = ""; public string Metric { get; set; } = ""; public double? Value { get; set; } public string Observed { get; set; } = ""; }
    internal sealed class Uptime { public string Observed { get; set; } = ""; public string Status { get; set; } = ""; }
}
