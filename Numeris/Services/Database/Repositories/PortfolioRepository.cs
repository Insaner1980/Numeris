using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Dapper;
using Numeris.Helpers;
using Numeris.Models;

namespace Numeris.Services.Database.Repositories;

/// <summary>
/// Sivutason luvut kaikkien lähteiden yli. Lähteet tunnistavat sivun eri muodoissa (polku, täysi URL),
/// joten rivit yhdistetään <see cref="SiteIdentity.PagePath"/>-avaimella.
/// </summary>
public sealed class PortfolioRepository
{
    private readonly SqliteDatabase _db;

    public PortfolioRepository(SqliteDatabase db) => _db = db;

    public Task<List<PortfolioPageRow>> GetTopPagesAsync(string domainOrAll, string start, string end, int limit)
        => _db.ReadAsync(connection =>
        {
            var all = IsAll(domainOrAll);
            var domain = all ? "" : SiteIdentity.NormalizeDomain(domainOrAll);
            var siteUrl = all ? "" : SiteIdentity.NormalizeHomePageUrl(domainOrAll);
            var parameters = new { start, end, all, domain, siteUrl };

            var views = connection.Query<(string Domain, string Path, long Value)>(
                """
                SELECT domain AS Domain, path AS Path, SUM(page_views) AS Value
                FROM web_analytics_pages
                WHERE date >= @start AND date <= @end AND (@all OR domain = @domain)
                GROUP BY domain, path
                """, parameters);
            var google = connection.Query<(string Domain, string Url, long Value)>(
                """
                SELECT site_url AS Domain, page AS Url, SUM(clicks) AS Value
                FROM search_console
                WHERE kind = 'page' AND page IS NOT NULL
                  AND date >= @start AND date <= @end AND (@all OR site_url = @domain)
                GROUP BY site_url, page
                """, parameters);
            var bing = connection.Query<(string Url, long Value)>(
                """
                SELECT page_url AS Url, COALESCE(SUM(clicks), 0) AS Value
                FROM bing_page_stats
                WHERE date >= @start AND date <= @end AND (@all OR site_url LIKE @siteUrl || '%')
                GROUP BY page_url
                """, parameters);

            var pages = new Dictionary<(string Domain, string Path), (long Views, long Google, long Bing)>();
            foreach (var row in views) AddPage(pages, TryDomain(row.Domain), row.Path, row.Value, 0, 0);
            foreach (var row in google) AddPage(pages, TryDomain(row.Domain), row.Url, 0, row.Value, 0);
            foreach (var row in bing) AddPage(pages, TryDomain(row.Url), row.Url, 0, 0, row.Value);

            return pages
                .Select(pair => new PortfolioPageRow
                {
                    Domain = pair.Key.Domain,
                    Path = pair.Key.Path,
                    PageViews = pair.Value.Views,
                    GoogleClicks = pair.Value.Google,
                    BingClicks = pair.Value.Bing,
                })
                .Where(row => row.PageViews + row.GoogleClicks + row.BingClicks > 0)
                .OrderByDescending(row => row.PageViews)
                .ThenByDescending(row => row.GoogleClicks + row.BingClicks)
                .ThenBy(row => row.Domain, StringComparer.Ordinal)
                .ThenBy(row => row.Path, StringComparer.Ordinal)
                .Take(limit)
                .ToList();
        });

    /// <summary>Sivun päiväsarjat jaksoilta <paramref name="previousStart"/>…<paramref name="end"/>; kutsuja jakaa ne nykyiseen ja edelliseen.</summary>
    public Task<PageTrafficData> GetPageTrafficAsync(string domain, string path, string previousStart, string start, string end)
        => _db.ReadAsync(connection =>
        {
            var normalizedDomain = SiteIdentity.NormalizeDomain(domain);
            var pagePath = SiteIdentity.PagePath(path);
            var parameters = new
            {
                domain = normalizedDomain,
                siteUrl = SiteIdentity.NormalizeHomePageUrl(normalizedDomain),
                previousStart,
                start,
                end,
            };

            var views = connection.Query<(string Date, string Path, long Value)>(
                """
                SELECT date AS Date, path AS Path, page_views AS Value
                FROM web_analytics_pages
                WHERE domain = @domain AND date >= @previousStart AND date <= @end
                """, parameters);
            var google = connection.Query<(string Date, string Url, long Clicks, long Impressions, double Position)>(
                """
                SELECT date AS Date, page AS Url, clicks AS Clicks, impressions AS Impressions, position AS Position
                FROM search_console
                WHERE kind = 'page' AND page IS NOT NULL AND site_url = @domain
                  AND date >= @previousStart AND date <= @end
                """, parameters).Where(row => SiteIdentity.PagePath(row.Url) == pagePath).ToList();
            var bing = connection.Query<(string Date, string Url, long Value)>(
                """
                SELECT date AS Date, page_url AS Url, COALESCE(clicks, 0) AS Value
                FROM bing_page_stats
                WHERE site_url LIKE @siteUrl || '%' AND date >= @previousStart AND date <= @end
                """, parameters);
            var webAnalyticsDays = connection.QuerySingle<(int Current, int Previous)>(
                """
                SELECT COUNT(DISTINCT CASE WHEN date >= @start THEN date END) AS Current,
                       COUNT(DISTINCT CASE WHEN date < @start THEN date END) AS Previous
                FROM web_analytics_daily
                WHERE domain = @domain AND date >= @previousStart AND date <= @end
                """, parameters);
            var searchDays = connection.QuerySingle<(int Current, int Previous)>(
                """
                SELECT COUNT(DISTINCT CASE WHEN date >= @start THEN date END) AS Current,
                       COUNT(DISTINCT CASE WHEN date < @start THEN date END) AS Previous
                FROM search_console
                WHERE kind = 'daily' AND site_url = @domain AND date >= @previousStart AND date <= @end
                """, parameters);

            var currentGoogle = google.Where(row => string.CompareOrdinal(row.Date, start) >= 0).ToList();
            var impressions = currentGoogle.Sum(row => row.Impressions);
            return new PageTrafficData
            {
                PageViews = ByDate(views.Where(row => SiteIdentity.PagePath(row.Path) == pagePath).Select(row => (row.Date, row.Value))),
                GoogleClicks = ByDate(google.Select(row => (row.Date, row.Clicks))),
                BingClicks = ByDate(bing.Where(row => SiteIdentity.PagePath(row.Url) == pagePath).Select(row => (row.Date, row.Value))),
                GoogleImpressions = impressions,
                GooglePosition = impressions > 0 ? currentGoogle.Sum(row => row.Position * row.Impressions) / impressions : null,
                WebAnalyticsCurrentDays = webAnalyticsDays.Current,
                WebAnalyticsPreviousDays = webAnalyticsDays.Previous,
                SearchCurrentDays = searchDays.Current,
                SearchPreviousDays = searchDays.Previous,
            };
        });

    private static void AddPage(
        Dictionary<(string Domain, string Path), (long Views, long Google, long Bing)> pages,
        string? pageDomain, string pathOrUrl, long viewsValue, long googleValue, long bingValue)
    {
        if (pageDomain is null || string.IsNullOrWhiteSpace(pathOrUrl)) return;
        var key = (pageDomain, SiteIdentity.PagePath(pathOrUrl));
        pages.TryGetValue(key, out var total);
        pages[key] = (total.Views + viewsValue, total.Google + googleValue, total.Bing + bingValue);
    }

    private static List<DatedValue> ByDate(IEnumerable<(string Date, long Value)> rows)
        => rows.GroupBy(row => row.Date)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new DatedValue { Date = group.Key, Value = group.Sum(row => row.Value) })
            .ToList();

    private static string? TryDomain(string value)
    {
        try { return SiteIdentity.NormalizeDomain(value); }
        catch (ArgumentException) { return null; }
    }

    private static bool IsAll(string domainOrAll)
        => string.Equals(domainOrAll, "all", StringComparison.OrdinalIgnoreCase);
}
