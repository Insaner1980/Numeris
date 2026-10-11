using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web;

namespace Numeris.Helpers;

public sealed partial record SiteIdentity(string Domain, string OriginUrl, string HomePageUrl)
{
    private const string RootPagePath = "/";
    private static readonly char[] PageSuffixSeparators = ['?', '#'];

    [GeneratedRegex(
        @"^(?=.{1,253}$)([a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex HostPattern();

    public static SiteIdentity FromDomainOrUrl(string value)
    {
        var domain = NormalizeDomain(value);
        return new SiteIdentity(domain, $"https://{domain}", $"https://{domain}/");
    }

    public static string NormalizeDomain(string value)
    {
        var trimmed = value.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            throw new ArgumentException("Domain or URL is required", nameof(value));
        }

        string host;
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            if ((uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || string.IsNullOrWhiteSpace(uri.Host))
            {
                throw new ArgumentException("URL must use http:// or https:// and include a host", nameof(value));
            }
            host = uri.Host;
        }
        else
        {
            host = trimmed.TrimEnd('/');
            if (host.Contains('/', StringComparison.Ordinal) || host.Contains(':', StringComparison.Ordinal))
            {
                throw new ArgumentException("Domain must be a bare host name", nameof(value));
            }
        }

        host = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (!HostPattern().IsMatch(host))
        {
            throw new ArgumentException("Domain must be a valid host name", nameof(value));
        }
        return host;
    }

    public static string NormalizeOriginUrl(string value)
        => FromDomainOrUrl(value).OriginUrl;

    public static string NormalizeHomePageUrl(string value)
        => FromDomainOrUrl(value).HomePageUrl;

    /// <summary>
    /// Sivun tunniste lähteiden välillä: polku ilman queryä ja fragmenttia, kauttaviiva lopussa kuten
    /// <see cref="NormalizeHttpsPageUrl"/>issa. Hyväksyy täyden URL:n tai pelkän polun.
    /// </summary>
    public static string PagePath(string urlOrPath)
    {
        var value = urlOrPath.Trim();
        var path = Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? uri.AbsolutePath
            : value.Split(PageSuffixSeparators)[0];
        path = string.Join("/", path.Split('/').Select(segment => Uri.EscapeDataString(Uri.UnescapeDataString(segment))));
        if (!path.StartsWith('/')) path = RootPagePath + path;
        if (!path.EndsWith('/') && !path.Split('/')[^1].Contains('.', StringComparison.Ordinal)) path += "/";
        return path;
    }

    public static string NormalizeHttpsPageUrl(string value)
    {
        var uri = ParseAbsoluteHttpsUrl(value);
        var builder = new UriBuilder(uri)
        {
            Fragment = "",
            Query = uri.Query.TrimStart('?'),
        };

        if (!builder.Path.EndsWith('/')
            && !uri.AbsolutePath.Split('/')[^1].Contains('.', StringComparison.Ordinal))
        {
            builder.Path += "/";
        }

        return builder.Uri.ToString();
    }

    private static Uri ParseAbsoluteHttpsUrl(string value)
    {
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("URL must be an absolute https:// URL", nameof(value));
        }
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new ArgumentException("Target URLs must not contain credentials", nameof(value));
        }
        if (HttpUtility.ParseQueryString(uri.Query).AllKeys.Any(SecretQueryNames.IsSecret))
        {
            throw new ArgumentException("Target URLs must not contain secret query parameters", nameof(value));
        }
        return uri;
    }
}
