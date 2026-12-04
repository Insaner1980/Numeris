using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Numeris.Helpers;
using Numeris.Models;

namespace Numeris.Services.Insights;

public static class InsightEngine
{
    private const string GoogleNextStep = "Open Google Search and review Queries, Pages, and Indexing.";
    private const string CloudflareNextStep = "Open Cloudflare and review Traffic, Cache, or Status Codes.";

    // Huomiolistan rivi vie suoraan siihen näkymään, jossa havainnon data on.
    private static readonly InsightTarget SourcesTarget = new("sources", "", "Sources");
    private static readonly InsightTarget GoogleQueriesTarget = new("search", "queries", "Google Search, Queries");
    private static readonly InsightTarget GooglePagesTarget = new("search", "pages", "Google Search, Pages");
    private static readonly InsightTarget GoogleIndexingTarget = new("search", "indexing", "Google Search, Indexing");
    private static readonly InsightTarget PageSpeedTarget = new("performance", "pagespeed", "Performance, PageSpeed");
    private static readonly InsightTarget StatusCodesTarget = new("cloudflare", "status", "Cloudflare, Status codes");
    private static readonly InsightTarget CacheTarget = new("cloudflare", "cache", "Cloudflare, Cache");
    private static readonly InsightTarget SecurityTarget = new("cloudflare", "security", "Cloudflare, Security");
    private static readonly InsightTarget BingQueriesTarget = new("bing", "queries", "Bing, Queries");

    private const int MaxInsightRows = 4;
    private const double FlatTrafficTolerance = 0.05;
    private const double GoogleImpressionIncreaseThreshold = 0.25;
    private const double DecliningPageRatioThreshold = 0.25;
    private const long DecliningPageClickThreshold = 5;
    private const double MobileDemandIncreaseThreshold = 0.20;
    private const double PageSpeedDropThreshold = 0.10;
    private const double WeakMobileScoreThreshold = 0.70;
    private const int IndexingIssueCountThreshold = 3;
    private const double IndexingIssueRatioThreshold = 0.20;
    private const int IndexingMissingActiveUrlThreshold = 5;
    private const long HttpRequestMinimum = 100;
    private const double ServerErrorShareThreshold = 0.01;
    private const long ServerErrorCountThreshold = 10;
    private const double ClientErrorShareThreshold = 0.05;
    private const long BingImpressionMinimum = 50;
    private const double CacheHitDropThreshold = 0.15;
    private const double WeakCacheHitRatioThreshold = 0.50;
    private const double ThreatIncreaseThreshold = 0.50;
    private const long ThreatMinimum = 10;

    public static IReadOnlyList<InsightCard> Generate(InsightMetrics metrics)
    {
        var cards = new List<InsightCard>();

        AddIfPresent(cards, DataStale(metrics));
        AddIfPresent(cards, GoogleVisibilityWithoutClicks(metrics));
        AddIfPresent(cards, DecliningPage(metrics));
        AddIfPresent(cards, NewSearchQueries(metrics));
        AddIfPresent(cards, MobileDemandRisk(metrics));
        AddIfPresent(cards, IndexingIssue(metrics));
        AddIfPresent(cards, IndexingDataMissing(metrics));
        AddIfPresent(cards, HttpErrors(metrics));
        AddIfPresent(cards, BingVisibilityWithoutClicks(metrics));
        AddIfPresent(cards, CacheEfficiency(metrics));
        AddIfPresent(cards, ThreatSpike(metrics));

        return cards
            .OrderByDescending(card => card.Severity)
            .ThenBy(card => card.Priority)
            .Take(MaxInsightRows)
            .ToList();
    }

    public static string GetEmptyStateText(InsightMetrics metrics)
    {
        return metrics.Freshness.HasConnectedSources && HasAnyData(metrics)
            ? "No insight rules were triggered by the stored data for this period."
            : "Connect or refresh sources to generate insights.";
    }

    private static InsightCard? DataStale(InsightMetrics metrics)
    {
        if (!metrics.Freshness.HasConnectedSources || !metrics.Freshness.HasStaleData)
        {
            return null;
        }

        return new InsightCard(
            "Some data may be out of date",
            "One or more connected sources have not synced recently, so the insights may not reflect the latest traffic.",
            FreshnessDetail(metrics.Freshness),
            "Open Sources and check connected source status.",
            InsightSeverity.Warning,
            10,
            SourcesTarget);
    }

    /// <summary>Kertoo vain ne lähdemäärät, jotka eivät ole nollia, jotta rivi ei ala "0 sources" -lauseella.</summary>
    private static string FreshnessDetail(SourceFreshnessSummary freshness)
    {
        static string Sources(int count) => count == 1 ? "1 connected source" : $"{count.ToString(CultureInfo.InvariantCulture)} connected sources";
        var parts = new List<string>();
        if (freshness.MissingLastSyncSources > 0) parts.Add($"{Sources(freshness.MissingLastSyncSources)} never synced");
        if (freshness.StaleSources > 0) parts.Add($"{Sources(freshness.StaleSources)} last synced more than 48 hours ago");
        return string.Join(", and ", parts) + ".";
    }

    private static InsightCard? GoogleVisibilityWithoutClicks(InsightMetrics metrics)
    {
        if (!HasWindow(metrics.GoogleImpressions)
            || !HasWindow(metrics.GoogleClicks)
            || metrics.GoogleImpressions.Current < 100
            || !IsUp(metrics.GoogleImpressions, GoogleImpressionIncreaseThreshold)
            || !IsFlat(metrics.GoogleClicks, FlatTrafficTolerance))
        {
            return null;
        }

        return new InsightCard(
            "People see your pages, but do not click",
            "Google impressions are rising, but clicks are not. Your result may need a better title, snippet, or ranking position.",
            $"Google impressions increased by {PositiveRatio(metrics.GoogleImpressions)}, while clicks changed by {ChangedRatio(metrics.GoogleClicks)}.",
            GoogleNextStep,
            InsightSeverity.Warning,
            40,
            GoogleQueriesTarget);
    }

    private static InsightCard? DecliningPage(InsightMetrics metrics)
    {
        var page = metrics.WorstDecliningPage;
        if (page is null || page.PreviousClicks < DecliningPageClickThreshold || page.CurrentClicks >= page.PreviousClicks)
        {
            return null;
        }

        var lostClicks = page.PreviousClicks - page.CurrentClicks;
        var lostEnough = lostClicks >= DecliningPageClickThreshold
            || ((double)lostClicks / page.PreviousClicks) >= DecliningPageRatioThreshold;
        if (!lostEnough)
        {
            return null;
        }

        return new InsightCard(
            "A previously useful page is losing search traffic",
            "One page that used to bring Google clicks is now bringing fewer clicks.",
            $"{ShortPage(page.Page)} changed from {page.PreviousClicks.ToString(CultureInfo.InvariantCulture)} to {page.CurrentClicks.ToString(CultureInfo.InvariantCulture)} Google clicks.",
            GoogleNextStep,
            InsightSeverity.Warning,
            45,
            GooglePagesTarget,
            SiteIdentity.PagePath(page.Page));
    }

    private static InsightCard? NewSearchQueries(InsightMetrics metrics)
    {
        if (!metrics.IsSingleDomain || metrics.NewSearchQueryCount <= 0)
        {
            return null;
        }

        return new InsightCard(
            "New search queries are bringing traffic",
            "Google is sending clicks from queries that were not visible in the previous period.",
            $"{metrics.NewSearchQueryCount.ToString(CultureInfo.InvariantCulture)} new queries brought Google clicks in this period.",
            GoogleNextStep,
            InsightSeverity.Info,
            120,
            GoogleQueriesTarget);
    }

    private static InsightCard? MobileDemandRisk(InsightMetrics metrics)
    {
        var mobileDemandGrowing = IsUp(metrics.GoogleMobileClicks, MobileDemandIncreaseThreshold)
            || IsUp(metrics.GoogleMobileImpressions, MobileDemandIncreaseThreshold);
        var mobilePerformanceWeak = IsDown(metrics.PageSpeedMobileScore, PageSpeedDropThreshold)
            || (metrics.PageSpeedMobileScore.HasCurrent && metrics.PageSpeedMobileScore.Current > 0
                && metrics.PageSpeedMobileScore.Current < WeakMobileScoreThreshold);

        if (!mobileDemandGrowing || !mobilePerformanceWeak)
        {
            return null;
        }

        return new InsightCard(
            "Mobile traffic may need attention",
            "Mobile search demand is growing while mobile performance looks weak or is getting worse.",
            $"Mobile impressions changed by {ChangedRatio(metrics.GoogleMobileImpressions)}, mobile clicks changed by {ChangedRatio(metrics.GoogleMobileClicks)}, and mobile score is {Score(metrics.PageSpeedMobileScore.Current)}.",
            "Open Performance and review PageSpeed and Core Web Vitals.",
            InsightSeverity.Warning,
            50,
            PageSpeedTarget);
    }

    private static InsightCard? IndexingIssue(InsightMetrics metrics)
    {
        var indexing = metrics.Indexing;
        if (indexing.ActiveSitemapUrls <= 0 || indexing.InspectedUrls <= 0)
        {
            return null;
        }

        if (indexing.NotIndexedUrls < IndexingIssueCountThreshold
            && indexing.NotIndexedRatio < IndexingIssueRatioThreshold)
        {
            return null;
        }

        return new InsightCard(
            "Some sitemap pages may not be indexed",
            "Numeris found sitemap URLs that do not currently have a passing Google URL Inspection result.",
            $"{indexing.IndexedUrls.ToString(CultureInfo.InvariantCulture)} of {indexing.InspectedUrls.ToString(CultureInfo.InvariantCulture)} inspected sitemap URLs are indexed.",
            GoogleNextStep,
            InsightSeverity.Warning,
            25,
            GoogleIndexingTarget);
    }

    private static InsightCard? IndexingDataMissing(InsightMetrics metrics)
    {
        var indexing = metrics.Indexing;
        if (indexing.ActiveSitemapUrls < IndexingMissingActiveUrlThreshold || indexing.InspectedUrls != 0)
        {
            return null;
        }

        return new InsightCard(
            "Indexing data is missing",
            "Numeris knows about sitemap URLs, but they have not been inspected through Google URL Inspection yet.",
            $"{indexing.ActiveSitemapUrls.ToString(CultureInfo.InvariantCulture)} active sitemap URLs have no inspection result yet.",
            GoogleNextStep,
            InsightSeverity.Info,
            90,
            GoogleIndexingTarget);
    }

    private static InsightCard? HttpErrors(InsightMetrics metrics)
    {
        var status = metrics.HttpStatus;
        if (status.TotalRequests < HttpRequestMinimum)
        {
            return null;
        }

        // Muutama 5xx kuuluu viiden sivuston normaaliin taustakohinaan. Critical vaatii sekä määrän että osuuden,
        // pelkkä määrä jää varoitukseksi, jotta punainen hälytys erottuu oikeasta katkoksesta.
        if (status.ServerErrorResponses >= ServerErrorCountThreshold)
        {
            var critical = status.ServerErrorShare >= ServerErrorShareThreshold;
            return new InsightCard(
                "Some visitors may be hitting errors",
                "Cloudflare recorded HTTP error responses during this period.",
                $"{Number(status.ServerErrorResponses)} server error responses, {Percent(status.ServerErrorShare)} of Cloudflare requests.",
                CloudflareNextStep,
                critical ? InsightSeverity.Critical : InsightSeverity.Warning,
                critical ? 5 : 30,
                StatusCodesTarget);
        }

        if (status.ClientErrorShare >= ClientErrorShareThreshold)
        {
            return new InsightCard(
                "Some visitors may be hitting errors",
                "Cloudflare recorded HTTP error responses during this period.",
                $"Client error responses were {Percent(status.ClientErrorShare)} of Cloudflare requests.",
                CloudflareNextStep,
                InsightSeverity.Warning,
                55,
                StatusCodesTarget);
        }

        return null;
    }

    private static InsightCard? BingVisibilityWithoutClicks(InsightMetrics metrics)
    {
        if (!metrics.BingImpressions.HasCurrent || !metrics.BingClicks.HasCurrent
            || metrics.BingImpressions.Current < BingImpressionMinimum || metrics.BingClicks.Current != 0)
        {
            return null;
        }

        return new InsightCard(
            "Bing sees the site, but brings no visitors",
            "Bing has impressions for the site, but no clicks in the selected period.",
            $"Bing recorded {Number(metrics.BingImpressions.Current)} impressions and {Number(metrics.BingClicks.Current)} clicks.",
            "Open Bing and review Queries, Pages, and Crawl.",
            InsightSeverity.Info,
            130,
            BingQueriesTarget);
    }

    private static InsightCard? CacheEfficiency(InsightMetrics metrics)
    {
        if (metrics.HttpStatus.TotalRequests < HttpRequestMinimum
            || metrics.CloudflareCacheHitRatio.Current >= WeakCacheHitRatioThreshold
            || !IsDown(metrics.CloudflareCacheHitRatio, CacheHitDropThreshold))
        {
            return null;
        }

        return new InsightCard(
            "Caching may be less effective",
            "Cloudflare is serving fewer requests from cache than before.",
            $"Cache hit ratio changed by {ChangedRatio(metrics.CloudflareCacheHitRatio)} and is now {Percent(metrics.CloudflareCacheHitRatio.Current)}.",
            CloudflareNextStep,
            InsightSeverity.Warning,
            70,
            CacheTarget);
    }

    private static InsightCard? ThreatSpike(InsightMetrics metrics)
    {
        var state = Trend.Classify(metrics.CloudflareThreats, upThreshold: ThreatIncreaseThreshold);
        if (metrics.CloudflareThreats.Current < ThreatMinimum
            || (state != TrendState.NewActivity && state != TrendState.Up))
        {
            return null;
        }

        return new InsightCard(
            "Cloudflare is blocking more suspicious traffic",
            "Threat events increased during this period.",
            $"Cloudflare threat events changed from {Number(metrics.CloudflareThreats.Previous)} to {Number(metrics.CloudflareThreats.Current)}.",
            CloudflareNextStep,
            InsightSeverity.Warning,
            20,
            SecurityTarget);
    }

    private static bool HasAnyData(InsightMetrics metrics)
    {
        return new[]
            {
                metrics.CloudflareVisitors,
                metrics.GoogleImpressions,
                metrics.GoogleClicks,
                metrics.GoogleMobileClicks,
                metrics.GoogleMobileImpressions,
                metrics.PageSpeedMobileScore,
                metrics.BingImpressions,
                metrics.BingClicks,
                metrics.CloudflareCacheHitRatio,
                metrics.CloudflareThreats,
            }
            .Any(metric => metric.HasCurrent || metric.HasPrevious)
            || metrics.HttpStatus.TotalRequests > 0
            || metrics.Indexing.ActiveSitemapUrls > 0;
    }

    private static void AddIfPresent(List<InsightCard> cards, InsightCard? card)
    {
        if (card is not null)
        {
            cards.Add(card);
        }
    }

    private static bool HasWindow(MetricWindow metric)
        => metric.HasCurrent && metric.HasPrevious && metric.HasComparison
            && (metric.Current > 0.0 || metric.Previous > 0.0);

    private static bool IsUp(MetricWindow metric, double threshold)
        => HasWindow(metric) && Trend.Classify(metric, upThreshold: threshold) == TrendState.Up;

    private static bool IsFlat(MetricWindow metric, double tolerance)
        => HasWindow(metric) && Trend.IsFlat(metric, tolerance);

    private static bool IsDown(MetricWindow metric, double threshold = 0.10)
        => HasWindow(metric) && Trend.Classify(metric, downThreshold: threshold) == TrendState.Down;

    private static string PositiveRatio(MetricWindow metric)
        => Trend.FormatRatio(Trend.ChangeRatio(metric)).TrimStart('+');

    private static string ChangedRatio(MetricWindow metric)
    {
        if (!metric.HasCurrent || !metric.HasPrevious || !metric.HasComparison) return "not available";
        if (metric.Previous == 0.0 && metric.Current > 0.0) return "new activity";
        return Trend.FormatRatio(Trend.ChangeRatio(metric));
    }

    private static string Percent(double ratio)
        => (ratio * 100.0).ToString("0.0", CultureInfo.InvariantCulture) + "%";

    private static string Score(double score)
        => score <= 0 ? "not available" : (score * 100.0).ToString("0", CultureInfo.InvariantCulture);

    private static string Number(double value)
        => value.ToString("0", CultureInfo.InvariantCulture);

    private static string ShortPage(string page)
    {
        if (page.Length <= 80)
        {
            return page;
        }

        return page[..77] + "...";
    }
}
