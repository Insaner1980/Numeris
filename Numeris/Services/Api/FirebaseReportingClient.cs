using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Numeris.Models.AppReporting;
using static Numeris.Services.Api.AppReportHttp;

namespace Numeris.Services.Api;

public sealed class FirebaseReportingClient(AppReportHttp http)
{
    internal const string ManagementApiName = "Firebase Management API";
    internal const string CrashlyticsApiName = "Firebase Crashlytics API";
    private const string Management = "https://firebase.googleapis.com";
    private const string Root = "https://firebasecrashlytics.googleapis.com";
    private const string Events = "events";
    private static readonly string[] Dimensions =
        ["issue", "variant", "version", "device", "operatingSystem", "browser", "webMetricsGroup", "customAttribute"];
    private static readonly string[] Metrics =
        ["eventsCount", "impactedUsersCount", "impactedSessionsCount", "sessionsCount", "totalUsersCount",
            "totalSessionsCount", "crashFreeSessionsPercentage", "crashFreeUsersPercentage"];
    private static string Resource(AppSourceConfiguration config) => $"projects/{config.Project}/apps/{config.AppId}";

    public async Task VerifyAsync(AppSourceConfiguration config, string token, CancellationToken ct)
    {
        var app = await http.ReadAsync(Url(Management, $"/v1beta1/projects/{config.Project}/androidApps/{config.AppId}"),
            token, null, ct, ManagementApiName).ConfigureAwait(false);
        if (Text(app, "appId") != config.AppId || Text(app, "packageName") != AppReportCatalog.Package)
            throw new InvalidOperationException("This Firebase Android app does not match the KnitTools package.");
        await http.ReadAsync(Url(Root, $"/v1alpha/{Resource(config)}/reports"),
            token, null, ct, CrashlyticsApiName).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AppReportRow>> DiscoverAsync(AppSourceConfiguration config, string token, CancellationToken ct)
    {
        var prefix = Resource(config) + "/reports/";
        var response = await http.ReadAsync(Url(Root, $"/v1alpha/{prefix.TrimEnd('/')}"), token, null, ct).ConfigureAwait(false);
        return PageItems(response, "reports").Select(item =>
        {
            var name = Text(item, "name");
            if (name is null || !IsAppResource(config, name, "reports"))
                throw new InvalidOperationException("Crashlytics returned a report for an unexpected app.");
            var report = AppReportCatalog.FirebaseReport(name, Text(item, "displayName") ?? name[(name.LastIndexOf('/') + 1)..]);
            return new AppReportRow(name, report?.Title ?? "New Crashlytics report", item.GetRawText(), Subject: report?.Key);
        }).ToArray();
    }

    internal async IAsyncEnumerable<(IReadOnlyList<AppReportRow> Rows, string? Cursor)> ReadReportAsync(
        AppSourceConfiguration config, AppReport report, DateTimeOffset start, DateTimeOffset end, string token,
        [EnumeratorCancellation] CancellationToken ct, bool daily = false)
    {
        var path = $"/v1alpha/{Resource(config)}/{report.Operation}";
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        do
        {
            var response = await http.ReadAsync(Url(Root, path, ("pageSize", "100"), ("pageToken", cursor),
                ("filter.interval.startTime", Timestamp(start)), ("filter.interval.endTime", Timestamp(end)),
                ("metricsMode", "METRICS_MODE_OBSERVED"), ("granularity", daily ? "TIME_GRANULARITY_DAY" : null)),
                token, null, ct).ConfigureAwait(false);
            var rows = PageItems(response, "groups").SelectMany(group => ReadGroup(group, "")).ToArray();
            cursor = Text(response, "nextPageToken");
            if (cursor is not null && !seen.Add(cursor)) throw new InvalidOperationException("Crashlytics returned a repeated page.");
            yield return (rows, cursor);
        } while (cursor is not null);
    }

    public async Task<IReadOnlyList<AppReportRow>> ReadIssueAsync(AppSourceConfiguration config, string issue,
        string token, CancellationToken ct)
    {
        var resource = Resource(config);
        if (!IsAppResource(config, issue, "issues"))
            throw new InvalidOperationException("The issue belongs to an unexpected app.");
        var metadata = await http.ReadAsync(Url(Root, "/v1alpha/" + issue), token, null, ct).ConfigureAwait(false);
        var rows = new List<AppReportRow> { Detail(metadata, issue, "Issue details") };
        await AddPagesAsync("/v1alpha/" + issue + "/notes", "notes", []).ConfigureAwait(false);
        await AddPagesAsync("/v1alpha/" + resource + "/events", Events,
            [("filter.issue.id", issue[(issue.LastIndexOf('/') + 1)..]), ("readMask", "name,eventId,eventTime,bundleOrPackage,issue,version,device,operatingSystem")])
            .ConfigureAwait(false);
        return rows;

        async Task AddPagesAsync(string path, string field, (string Key, string? Value)[] options)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string? cursor = null;
            do
            {
                var page = await http.ReadAsync(Url(Root, path, [.. options, ("pageSize", "25"), ("pageToken", cursor)]),
                    token, null, ct).ConfigureAwait(false);
                rows.AddRange(PageItems(page, field).Select(item => ReadIssueDetail(config, item, field == Events)));
                cursor = Text(page, "nextPageToken");
                if (cursor is not null && !seen.Add(cursor)) throw new InvalidOperationException("Crashlytics returned a repeated detail page.");
            } while (cursor is not null && rows.Count < 250);
            if (cursor is not null) rows.Add(new("detail-limit", "More details are available in Crashlytics", "{}"));
        }
    }

    private static AppReportRow ReadIssueDetail(AppSourceConfiguration config, JsonElement item, bool isEvent)
    {
        var name = Text(item, "name") ?? throw new InvalidOperationException("Crashlytics detail has no identity.");
        if (isEvent && (Text(item, "bundleOrPackage") is { } package && package != AppReportCatalog.Package
            || !IsAppResource(config, name, Events)))
            throw new InvalidOperationException("Crashlytics returned a detail for an unexpected app.");
        return Detail(item, name, isEvent ? "Crash event" : "Issue note");
    }

    public async Task<AppReportRow> ReadEventAsync(AppSourceConfiguration config, string name, string token, CancellationToken ct)
    {
        var resource = Resource(config);
        if (!IsAppResource(config, name, Events))
            throw new InvalidOperationException("The event belongs to an unexpected app.");
        var response = await http.ReadAsync(Url(Root, $"/v1alpha/{resource}/events:batchGet", ("names", name)),
            token, null, ct).ConfigureAwait(false);
        var item = PageItems(response, Events).SingleOrDefault(candidate =>
            Text(candidate, "name") == name && Text(candidate, "bundleOrPackage") is null or AppReportCatalog.Package);
        if (item.ValueKind == JsonValueKind.Undefined)
            throw new InvalidOperationException("Crashlytics did not return the selected event.");
        return Detail(item, name, "Crash event stack and context");
    }

    private static IEnumerable<AppReportRow> ReadGroup(JsonElement group, string parent)
    {
        var dimensionName = Dimensions.FirstOrDefault(key => Get(group, key).ValueKind == JsonValueKind.Object);
        var dimensionInfo = dimensionName is null ? default : Get(group, dimensionName);
        var label = Text(dimensionInfo, "title") ?? Text(dimensionInfo, "displayName") ?? Text(dimensionInfo, "id") ?? dimensionName ?? "All";
        var identity = parent + "/" + dimensionName + ":" + (dimensionName is null ? "" :
            Text(dimensionInfo, "name") ?? Text(dimensionInfo, "id") ?? dimensionInfo.GetRawText());
        var issue = dimensionName == "issue" ? Text(dimensionInfo, "name") : null;
        foreach (var interval in Items(Get(group, "metrics")))
            foreach (var row in ReadMetrics(interval, dimensionInfo, dimensionName, label, identity, issue))
                yield return row;
        foreach (var subgroup in Items(Get(group, "subgroups")))
            foreach (var row in ReadGroup(subgroup, identity))
                yield return row;
    }

    private static IEnumerable<AppReportRow> ReadMetrics(JsonElement interval, JsonElement dimensionInfo,
        string? dimensionName, string label, string identity, string? issue)
    {
        var time = Text(interval, "startTime");
        var day = DateTimeOffset.TryParse(time, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var start)
            ? AppReportPeriod.Format(DateOnly.FromDateTime(start.UtcDateTime)) : null;
        var details = JsonSerializer.Serialize(new { group = dimensionInfo.ValueKind == JsonValueKind.Undefined ? (JsonElement?)null : dimensionInfo, interval });
        foreach (var name in Metrics)
        {
            if (!decimal.TryParse(Text(interval, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var amount))
                continue;
            var rate = name.EndsWith("Percentage", StringComparison.Ordinal);
            var denominator = rate ? ReadDenominator(interval, name) : null;
            decimal? value = amount;
            if (rate) value = denominator is null ? null : amount / 100m;
            yield return new AppReportRow(Key($"{identity}|{time}|{Text(interval, "endTime")}|{name}"),
                $"{label} / {MetricLabel(name)}", details, day, time, dimensionName, issue,
                Metric: name, Amount: value, Denominator: denominator, Unit: rate ? "ratio" : null);
        }
    }

    private static long? ReadDenominator(JsonElement interval, string metric)
    {
        var field = metric == "crashFreeSessionsPercentage" ? "totalSessionsCount" : "totalUsersCount";
        return long.TryParse(Text(interval, field), CultureInfo.InvariantCulture, out var count) && count > 0 ? count : null;
    }

    private static string MetricLabel(string key) => key switch
    {
        "eventsCount" => "Events",
        "impactedUsersCount" => "Affected users",
        "impactedSessionsCount" => "Affected sessions",
        "sessionsCount" or "totalSessionsCount" => "Sessions",
        "totalUsersCount" => "Users",
        "crashFreeSessionsPercentage" => "Crash-free sessions",
        "crashFreeUsersPercentage" => "Crash-free users",
        _ => key,
    };

    private static AppReportRow Detail(JsonElement item, string name, string fallback)
        => new(name, Text(item, "title") ?? Text(item, "issueTitle") ?? fallback, item.GetRawText(), Subject: name);

    private static bool IsWithin(string name, string prefix)
        => name.StartsWith(prefix, StringComparison.Ordinal) && name.Length > prefix.Length
            && name[prefix.Length..].All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    private static bool IsAppResource(AppSourceConfiguration config, string name, string collection)
    {
        if (IsWithin(name, $"{Resource(config)}/{collection}/")) return true;
        var parts = config.AppId.Split(':');
        return parts.Length == 4 && parts[1].Length > 0 && parts[1].All(char.IsAsciiDigit)
            && IsWithin(name, $"projects/{parts[1]}/apps/{config.AppId}/{collection}/");
    }

    internal static string Timestamp(DateTimeOffset value)
        => value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
}
