namespace Numeris.Mcp;

public enum ReportKind
{
    CloudflareDaily, WebAnalyticsDaily, GoogleDaily, GoogleQueries, GooglePages,
    BingDaily, BingQueries, BingPages, WebAnalyticsPages, PageSpeed, PageSpeedAudits,
    Crux, Indexing, Uptime
}

internal sealed record ReportDefinition(string Table, string Identity, string Date, string Columns,
    string Notes, string Filter = "1 = 1", string? Page = null, string? FetchedAt = "fetched_at", bool Daily = false)
{
    /// <summary>Resolves a report to fixed SQL expressions, allowed columns and interpretation notes.</summary>
    public static ReportDefinition For(ReportKind kind) => kind switch
    {
        ReportKind.CloudflareDaily => new("cloudflare_traffic", "domain", "date",
            "pageviews, unique_visitors, requests, cached_requests, cached_bytes, total_bytes, threats",
            "Cloudflare zone/edge traffic, including bots. Daily unique visitors are not deduplicated across days. Do not add to Web Analytics visits.", Daily: true),
        ReportKind.WebAnalyticsDaily => new("web_analytics_daily", "domain", "date", "visits, page_views",
            "Cloudflare Web Analytics browser measurements; visits are not unique people. Separate from zone traffic.", Daily: true),
        ReportKind.GoogleDaily => new("search_console", "site_url", "date", "clicks, impressions, ctr, position",
            "Google Search Console daily totals only. CTR is a ratio; weight position by impressions. Legacy query/page rows are never substituted for missing daily totals.", "kind = 'daily'", Daily: true),
        ReportKind.GoogleQueries => new("search_console", "site_url", "date", "query, clicks, impressions, ctr, position",
            "Google query dimension; anonymized/omitted queries mean this is not the daily total. CTR is a ratio; weight position by impressions.", "kind = 'query'"),
        ReportKind.GooglePages => new("search_console", "site_url", "date", "clicks, impressions, ctr, position",
            "Google page dimension; do not add to query/daily totals. Multiple original URLs may normalize to the same path. CTR is a ratio; weight position by impressions.", "kind = 'page'", "page"),
        ReportKind.BingDaily => new("bing_rank_traffic", "site_url", "date", "clicks, impressions",
            "Bing stored rank/traffic daily data. Null metrics are unavailable, not zero. Keep different site properties separate.", Daily: true),
        ReportKind.BingQueries => new("bing_query_stats", "site_url", "date", "query, clicks, impressions, avg_click_position, avg_impression_position",
            "Bing query statistics using API dates. Null values are unavailable; undated legacy rows are excluded. Do not add to daily/page totals."),
        ReportKind.BingPages => new("bing_page_stats", "site_url", "date", "clicks, impressions",
            "Bing page statistics using API dates. Null values are unavailable; undated legacy rows are excluded.", Page: "page_url"),
        ReportKind.WebAnalyticsPages => new("web_analytics_pages", "domain", "date", "page_views",
            "Stored Web Analytics page breakdown, which may be limited to top pages. Missing page rows are not zero and are not proof of complete daily coverage.", Page: "path", FetchedAt: null),
        ReportKind.PageSpeed => new("pagespeed_runs", "url", "substr(analysis_utc, 1, 10)",
            "strategy, analysis_utc, performance_score, accessibility_score, best_practices_score, seo_score, lighthouse_version",
            "PageSpeed lab runs dated by analysis UTC. Category scores are 0..1 ratios (multiply by 100 for UI points). Keep mobile/desktop and runs separate; null scores are unavailable.", Page: "url"),
        ReportKind.PageSpeedAudits => new("pagespeed_audits", "url", "substr(analysis_utc, 1, 10)",
            "strategy, analysis_utc, audit_id, title, score, numeric_value, numeric_unit, score_display_mode",
            "PageSpeed audits; score is a 0..1 ratio. Numeric units come from the stored audit. Raw details and display strings are excluded.", Page: "url", FetchedAt: null),
        ReportKind.Crux => new("crux_metric_points", "target", "collection_end",
            "target_type, form_factor, collection_start, collection_end, metric, p75, good_density, needs_improvement_density, poor_density",
            "CrUX field-data collection windows, filtered by collection end. Windows overlap: never sum them. Densities are ratios; LCP/INP p75 are milliseconds, CLS is unitless.", Page: "target"),
        ReportKind.Indexing => new("sitemap_urls", "domain", "substr(last_seen_at, 1, 10)",
            "discovered_at, last_seen_at, removed_at, last_inspected_at, verdict, coverage_state, indexing_state, robots_txt_state, page_fetch_state, crawled_as, last_crawl_time",
            "Current stored sitemap/URL Inspection state, filtered by last_seen_at date, not a historical daily series. Null inspection fields mean uninspected. last_inspected_at is the inspection freshness; removed_at marks inactive URLs.", Page: "url", FetchedAt: "last_inspected_at"),
        ReportKind.Uptime => new("uptime_checks", "domain", "substr(checked_at, 1, 10)",
            "checked_at, status, status_code, response_ms",
            "Stored point-in-time probes using Numeris local timestamps. Probe success share is not continuous time-based availability; do not infer unobserved intervals.", FetchedAt: "checked_at"),
        _ => throw new ArgumentException("Unknown report.")
    };
}
