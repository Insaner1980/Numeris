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

public sealed class PostHogClient(AppReportHttp http)
{
    private const string Root = "https://eu.posthog.com";
    private const string ProjectPath = $"/api/projects/{AppReportCatalog.PostHogProject}/";
    private const string Results = "results";
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById(AppReportCatalog.Helsinki);
    private const int PageSize = 500;

    public async Task VerifyAsync(string token, CancellationToken ct)
    {
        var result = await QueryAsync("SELECT 1", token, ct).ConfigureAwait(false);
        if (Get(result, Results).ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("Could not verify the KnitTools PostHog query scope.");
    }

    internal async Task<DateOnly?> FirstDayAsync(string token, CancellationToken ct)
    {
        var result = await QueryAsync("SELECT min(timestamp) FROM events", token, ct).ConfigureAwait(false);
        var first = Items(Get(result, Results)).FirstOrDefault();
        return Items(first).FirstOrDefault() is var cell && TryTimestamp(Text(cell), out var timestamp)
            && timestamp.Year > 1970
            ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(timestamp, Zone).DateTime) : null;
    }

    internal async IAsyncEnumerable<(IReadOnlyList<AppReportRow> Rows, string? Cursor)> ReadEventsAsync(
        DateOnly from, DateOnly until, string token, [EnumeratorCancellation] CancellationToken ct)
    {
        var start = ToUtc(from);
        var end = ToUtc(until);
        string? cursor = null;
        while (true)
        {
            var filter = cursor is null ? "" : $" AND (timestamp, uuid) > ({cursor})";
            var result = await QueryAsync($"""
                SELECT toString(timestamp, 'UTC'), toString(uuid), event, distinct_id, properties
                FROM events WHERE timestamp >= {DateSql(start)} AND timestamp < {DateSql(end)}{filter}
                ORDER BY timestamp ASC, uuid ASC LIMIT {PageSize}
                """, token, ct).ConfigureAwait(false);
            if (Get(result, Results).ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("PostHog did not return event rows.");
            var rows = new List<AppReportRow>();
            var last = cursor;
            foreach (var item in PageItems(result, Results))
            {
                var (row, next) = ReadEvent(item, start, end);
                last = next;
                rows.Add(row);
            }
            if (rows.Count == PageSize && last == cursor)
                throw new InvalidOperationException("PostHog returned a repeated event cursor.");
            yield return (rows, rows.Count < PageSize ? null : last);
            if (rows.Count < PageSize) yield break;
            cursor = last;
        }
    }

    private static (AppReportRow Row, string Cursor) ReadEvent(JsonElement item, DateTimeOffset start, DateTimeOffset end)
    {
        var values = Items(item).ToArray();
        if (values.Length != 5 || !TryTimestamp(Text(values[0]), out var timestamp)
            || !Guid.TryParse(Text(values[1]), out var uuid) || Text(values[2]) is not { } name
            || timestamp < start || timestamp >= end)
            throw new InvalidOperationException("PostHog returned an invalid event identity.");
        var properties = values[4];
        if (properties.ValueKind == JsonValueKind.String)
        {
            using var parsed = JsonDocument.Parse(properties.GetString()!);
            properties = parsed.RootElement.Clone();
        }
        var day = AppReportPeriod.Format(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(timestamp, Zone).DateTime));
        var verification = Text(properties, "traffic") == "verification";
        var row = new AppReportRow(uuid.ToString("D"), name, JsonSerializer.Serialize(new
        {
            uuid,
            timestamp,
            @event = name,
            distinct_id = Text(values[3]),
            properties,
        }), day, timestamp.ToString("O", CultureInfo.InvariantCulture), verification ? "Verification" : "Product",
            Text(values[3]), Text(properties, "$app_version"), Text(properties, "$app_build"), verification);
        return (row, $"{DateSql(timestamp)}, toUUID('{uuid:D}')");
    }

    internal async IAsyncEnumerable<(IReadOnlyList<AppReportRow> Rows, string? Cursor)> ReadResourceAsync(
        AppReport report, string token, [EnumeratorCancellation] CancellationToken ct)
    {
        var first = Url(Root, $"{ProjectPath}{report.Operation}/");
        var next = first;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (visited.Add(next.AbsoluteUri))
        {
            var result = await http.ReadAsync(next, token, null, ct).ConfigureAwait(false);
            var items = result.ValueKind == JsonValueKind.Array ? Items(result) : PageItems(result, report.Items);
            var rows = items.Select(item =>
            {
                var id = Text(item, report.KeyField) ?? throw new InvalidOperationException("PostHog returned a row without a stable identifier.");
                var title = Text(item, "name") ?? Text(item, "title") ?? Text(item, "key") ?? id;
                var time = Text(item, "start_time") ?? Text(item, "created_at");
                var day = report.Grain == AppReportGrain.Event && TryTimestamp(time, out var timestamp)
                    ? AppReportPeriod.Format(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(timestamp, Zone).DateTime)) : null;
                return new AppReportRow(id, title, item.GetRawText(), day, time);
            }).ToArray();
            var address = Text(result, "next");
            yield return (rows, address);
            if (address is null) yield break;
            if (!Uri.TryCreate(first, address, out next) || next.Scheme != Uri.UriSchemeHttps
                || next.Host != first.Host || next.Port != first.Port || next.AbsolutePath != first.AbsolutePath
                || next.UserInfo.Length != 0 || next.Fragment.Length != 0)
                throw new InvalidOperationException("PostHog pagination left the verified report endpoint.");
        }
        throw new InvalidOperationException("PostHog returned a repeated page.");
    }

    private async Task<JsonElement> QueryAsync(string sql, string token, CancellationToken ct)
    {
        var result = await http.ReadAsync(Url(Root, ProjectPath + "query/"), token,
            new { query = new { kind = "HogQLQuery", query = sql } }, ct).ConfigureAwait(false);
        var status = Get(result, "query_status");
        if (Get(result, Results).ValueKind == JsonValueKind.Array || status.ValueKind == JsonValueKind.Undefined)
            return result;
        var id = Text(status, "id") ?? Text(status, "query_id");
        if (!Guid.TryParseExact(id, "N", out _) && !Guid.TryParseExact(id, "D", out _))
            throw new InvalidOperationException("PostHog returned an invalid query status.");
        for (var request = 0; request < 30; request++)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
            result = await http.ReadAsync(Url(Root, ProjectPath + $"query/{id}/"), token, null, ct).ConfigureAwait(false);
            if (Get(result, Results).ValueKind == JsonValueKind.Array) return result;
            status = Get(result, "query_status");
            var response = Get(status, "response");
            if (Get(response, Results).ValueKind == JsonValueKind.Array) return response;
            if (Get(status, "complete").ValueKind == JsonValueKind.True) break;
        }
        throw new InvalidOperationException("PostHog did not complete the query.");
    }

    private static DateTimeOffset ToUtc(DateOnly date)
        => TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), Zone);

    private static string DateSql(DateTimeOffset value)
        => $"toDateTime64('{value.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture)}', 6, 'UTC')";

    private static bool TryTimestamp(string? value, out DateTimeOffset timestamp)
        => DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out timestamp);
}
