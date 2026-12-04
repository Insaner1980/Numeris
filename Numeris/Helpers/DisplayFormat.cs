using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Numeris.Helpers;

/// <summary>
/// Yksi totuus kaikelle käyttäjälle näytettävälle muotoilulle: numerot, prosentit, päivämäärät,
/// suhteellinen aika ja raakojen API-arvojen näyttönimet. Englanninkielinen UI käyttää en-US-muotoa.
/// </summary>
public static partial class DisplayFormat
{
    private const string DateWithYearFormat = "MMM d, yyyy";
    public const string Missing = "—";
    public static string Usd(decimal value) => "USD " + value.ToString("0.00", Culture);
    public static string AppReportAmount(decimal? amount, string? unit) => amount is not { } value ? Missing
        : unit == "ratio" ? value.ToString("P2", Culture)
        : $"{value.ToString("#,0.############################", Culture)} {unit}".TrimEnd();
    public static string AiDates(DateOnly start, DateOnly end) => start.ToString(DateWithYearFormat, Culture) + " – " + end.ToString(DateWithYearFormat, Culture);
    public static string AiFactValue(double? value, string unit) => value is null ? Missing : unit switch
    {
        "ratio" => Percent(value.Value),
        "score" => Number(value.Value * 100),
        "position" => Decimal(value.Value),
        "milliseconds" => Milliseconds(value.Value),
        "number" when value.Value != 0 && Math.Abs(value.Value) < 0.01 => value.Value.ToString("G", Culture),
        "number" => Number(value.Value, 2),
        _ => Number(value.Value)
    };
    public static string AiMetric(string metric)
    {
        if (metric.EndsWith("_origin", StringComparison.Ordinal) || metric.EndsWith("_url", StringComparison.Ordinal))
        {
            var scopeIndex = metric.LastIndexOf('_');
            var deviceIndex = metric.LastIndexOf('_', scopeIndex - 1);
            if (deviceIndex > 0)
                return "CrUX " + MetricLabel(metric[..deviceIndex]) + " (" + DeviceLabel(metric[(deviceIndex + 1)..scopeIndex])
                    + (metric.EndsWith("_origin", StringComparison.Ordinal) ? ", site context)" : ", URL)");
        }
        return metric switch
        {
            "visitors" => "Cloudflare visitors",
            "google_clicks" => "Google clicks",
            "bing_clicks" => "Bing clicks",
            "page_views" => "Web Analytics page views",
            "google_impressions" => "Google impressions",
            "google_position" => "Google position",
            "query_clicks" => "Query clicks",
            "active_sitemap_urls" => "Active sitemap URLs",
            "inspected_urls" => "Inspected URLs",
            "indexed_urls" => "Indexed inspected URLs",
            "performance_mobile" => "PageSpeed mobile",
            "performance_desktop" => "PageSpeed desktop",
            "audit_context" => "Lab audit",
            "server_errors" => "Server errors",
            "client_errors" => "Client errors",
            "requests" => "Requests",
            "new_stored_queries" => "New queries in stored reports",
            "stale_or_unsynced_sources" => "Sources needing an update",
            _ => Humanize(metric)
        };
    }

    [GeneratedRegex("(?<=[a-z])(?=[A-Z])", RegexOptions.None, 1000)]
    private static partial Regex WordBoundaryPattern();

    public static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-US");

    public static string Number(long value) => value.ToString("N0", Culture);

    public static string Number(double value, int decimals = 0)
        => double.IsFinite(value) ? value.ToString("N" + decimals, Culture) : Missing;

    /// <summary>Lyhyt muoto KPI-arvoille: 950, 1.6k, 12.4k, 1.2M.</summary>
    public static string Compact(long value)
    {
        var abs = Math.Abs(value);
        return abs switch
        {
            >= 1_000_000 => (value / 1_000_000.0).ToString("0.#", Culture) + "M",
            >= 10_000 => (value / 1_000.0).ToString("0", Culture) + "k",
            >= 1_000 => (value / 1_000.0).ToString("0.#", Culture) + "k",
            _ => value.ToString("N0", Culture),
        };
    }

    /// <summary>Suhdeluku 0.149 → "14.9%".</summary>
    public static string Percent(double ratio, int decimals = 1)
        => double.IsFinite(ratio) ? (ratio * 100.0).ToString("F" + decimals, Culture) + "%" : Missing;

    /// <summary>Valmiiksi prosenttiyksikössä oleva arvo 14.9 → "14.9%".</summary>
    public static string PercentValue(double percent, int decimals = 1)
        => double.IsFinite(percent) ? percent.ToString("F" + decimals, Culture) + "%" : Missing;

    public static string Share(long part, long total, int decimals = 1)
        => total > 0 ? Percent((double)part / total, decimals) : Missing;

    public static string Decimal(double value, int decimals = 1)
        => double.IsFinite(value) ? value.ToString("F" + decimals, Culture) : Missing;

    public static string Milliseconds(double value) => Number(Math.Round(value)) + " ms";

    public static string Bytes(long bytes)
    {
        if (bytes < 0) return Missing;
        const long Kb = 1024;
        const long Mb = 1024 * Kb;
        const long Gb = 1024 * Mb;
        return bytes switch
        {
            >= Gb => ((double)bytes / Gb).ToString("0.00", Culture) + " GB",
            >= Mb => ((double)bytes / Mb).ToString("0.0", Culture) + " MB",
            >= Kb => ((double)bytes / Kb).ToString("0.0", Culture) + " KB",
            _ => bytes.ToString(Culture) + " B",
        };
    }

    /// <summary>Kaavion akseliarvo ilman turhia desimaaleja.</summary>
    public static string AxisNumber(double value)
    {
        if (!double.IsFinite(value)) return "";
        var abs = Math.Abs(value);
        if (abs >= 10_000) return Compact((long)Math.Round(value));
        return abs >= 10 || double.IsInteger(value)
            ? value.ToString("N0", Culture)
            : value.ToString("0.##", Culture);
    }

    public static bool TryParseDate(string? value, out DateTimeOffset parsed)
    {
        parsed = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            parsed = new DateTimeOffset(day);
            return true;
        }

        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out parsed);
    }

    /// <summary>Kaavioakselin päivä: "Sep 24".</summary>
    public static string ShortDate(string isoDate)
        => TryParseDate(isoDate, out var parsed) ? parsed.ToLocalTime().ToString("MMM d", Culture) : isoDate;

    /// <summary>Päivämäärä: "Oct 8, 2026".</summary>
    public static string Date(string? isoDate)
        => TryParseDate(isoDate, out var parsed) ? parsed.ToLocalTime().ToString(DateWithYearFormat, Culture) : Fallback(isoDate);

    /// <summary>Aikaleima: "Oct 8, 2026, 19:29".</summary>
    public static string Timestamp(string? iso)
        => TryParseDate(iso, out var parsed) ? Timestamp(parsed) : Fallback(iso);

    public static string Timestamp(DateTimeOffset value) => value.ToLocalTime().ToString("MMM d, yyyy, HH:mm", Culture);

    /// <summary>Suhteellinen aika: "just now", "12 min ago", "3 h ago", "2 days ago"; vanhemmat päivämääränä.</summary>
    public static string Relative(string? iso, DateTimeOffset? now = null)
        => TryParseDate(iso, out var parsed) ? Relative(parsed, now) : Fallback(iso);

    public static string Relative(DateTimeOffset value, DateTimeOffset? now = null)
    {
        var elapsed = (now ?? DateTimeOffset.Now) - value;
        if (elapsed < TimeSpan.Zero) return Timestamp(value);
        if (elapsed < TimeSpan.FromMinutes(1)) return "just now";
        if (elapsed < TimeSpan.FromHours(1)) return $"{(int)elapsed.TotalMinutes} min ago";
        if (elapsed < TimeSpan.FromDays(1)) return $"{(int)elapsed.TotalHours} h ago";
        if (elapsed < TimeSpan.FromDays(2)) return "yesterday";
        if (elapsed < TimeSpan.FromDays(14)) return $"{(int)elapsed.TotalDays} days ago";
        return value.ToLocalTime().ToString(DateWithYearFormat, Culture);
    }

    /// <summary>CrUX-metriikan lyhenne: largest_contentful_paint → LCP.</summary>
    public static string MetricLabel(string? metric) => metric switch
    {
        "largest_contentful_paint" => "LCP",
        "interaction_to_next_paint" => "INP",
        "cumulative_layout_shift" => "CLS",
        "first_contentful_paint" => "FCP",
        "experimental_time_to_first_byte" => "TTFB",
        null or "" => Missing,
        _ => Humanize(metric),
    };

    public static string MetricName(string? metric) => metric switch
    {
        "largest_contentful_paint" => "Largest Contentful Paint (LCP)",
        "interaction_to_next_paint" => "Interaction to Next Paint (INP)",
        "cumulative_layout_shift" => "Cumulative Layout Shift (CLS)",
        _ => MetricLabel(metric),
    };

    /// <summary>Laite- ja strategianimet: PHONE → Mobile, DESKTOP → Desktop, ALL → All devices.</summary>
    public static string DeviceLabel(string? value) => value?.ToUpperInvariant() switch
    {
        "PHONE" or "MOBILE" => "Mobile",
        "DESKTOP" => "Desktop",
        "TABLET" => "Tablet",
        "ALL" or "" or null => "All devices",
        _ => Humanize(value),
    };

    /// <summary>CrUX-arvion näyttöteksti: Pass / Needs work / Fail; puuttuva data on viiva.</summary>
    public static string VitalsStatus(string? status) => status switch
    {
        "Pass" => "Pass",
        "Warn" => "Needs work",
        "Fail" => "Fail",
        _ => Missing,
    };

    /// <summary>Lighthouse-pisteen arvio (0–1): 0.9+ Good, 0.5+ Needs work, muuten Poor.</summary>
    public static string ScoreRating(double? score) => score switch
    {
        null => "No data",
        >= 0.9 => "Good",
        >= 0.5 => "Needs work",
        _ => "Poor",
    };

    /// <summary>Bing Webmaster -metodin nimi: GetCrawlStats → Crawl stats.</summary>
    public static string BingMethodLabel(string? method)
    {
        if (string.IsNullOrWhiteSpace(method)) return Missing;
        var name = method.StartsWith("Get", StringComparison.Ordinal) ? method[3..] : method;
        var spaced = WordBoundaryPattern().Replace(name, " ");
        return Humanize(spaced);
    }

    public static string SortLabel(string? value) => value switch
    {
        "ctr" => "CTR",
        "position" => "Position",
        "impressions" => "Impressions",
        "clicks" => "Clicks",
        _ => Humanize(value ?? ""),
    };

    public static string DomainLabel(string? domain)
        => string.Equals(domain, "all", StringComparison.OrdinalIgnoreCase) ? "All domains" : domain ?? "";

    /// <summary>Täysi URL → polku valitun domainin sisällä: https://site.com/a/b → /a/b.</summary>
    public static string PathFromUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return Missing;
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            var path = uri.PathAndQuery;
            return string.IsNullOrEmpty(path) ? "/" : path;
        }

        return url;
    }

    /// <summary>Ilman skeemaa: https://knittoolsapp.com/fr/ → knittoolsapp.com/fr/.</summary>
    public static string UrlWithoutScheme(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return Missing;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return url;
        var path = uri.PathAndQuery == "/" ? "" : uri.PathAndQuery;
        return uri.Host + path;
    }

    public static string CountryName(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return "Unknown";
        var trimmed = code.Trim();
        if (trimmed.Length is 2 or 3)
        {
            try
            {
                return new RegionInfo(trimmed).EnglishName;
            }
            catch (ArgumentException)
            {
                return trimmed.ToUpperInvariant();
            }
        }

        return trimmed;
    }

    public static string Referrer(string? referrer)
        => string.IsNullOrWhiteSpace(referrer) ? "Direct" : referrer;

    /// <summary>Pitkä tunniste lyhyeksi: 5aa0a952c8ac11fe7f0a505aff498dae → 5aa0a9…8dae.</summary>
    public static string ShortId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return Missing;
        return id.Length <= 14 ? id : $"{id[..6]}…{id[^4..]}";
    }

    /// <summary>Raaka tila- tai enum-arvo luettavaksi: not_found → Not found, PHONE → Phone.</summary>
    public static string Humanize(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var spaced = value.Replace('_', ' ').Replace('-', ' ').Trim().ToLowerInvariant();
        return char.ToUpperInvariant(spaced[0]) + spaced[1..];
    }

    private static string Fallback(string? value) => string.IsNullOrWhiteSpace(value) ? Missing : value;
}
