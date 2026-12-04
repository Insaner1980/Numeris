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

public sealed class PlayReportingClient(AppReportHttp http)
{
    private const string Vitals = "https://playdeveloperreporting.googleapis.com";
    private const string Publisher = "https://androidpublisher.googleapis.com";
    private const string VitalsPath = $"/v1beta1/apps/{AppReportCatalog.Package}/";
    private const string PublisherPath = $"/androidpublisher/v3/applications/{AppReportCatalog.Package}/";

    internal async Task CheckVitalsAsync(string token, CancellationToken ct)
        => await http.ReadAsync(Url(Vitals, VitalsPath + "crashRateMetricSet"), token, null, ct).ConfigureAwait(false);

    internal async Task CheckPublisherAsync(string token, CancellationToken ct)
        => await http.ReadAsync(Url(Publisher, PublisherPath + "reviews", ("maxResults", "1")), token, null, ct).ConfigureAwait(false);

    internal async Task<DateOnly?> GetLatestEndAsync(AppReport report, string token, CancellationToken ct)
    {
        var response = await http.ReadAsync(Url(Vitals, VitalsPath + report.Operation), token, null, ct).ConfigureAwait(false);
        var daily = Items(Get(Get(response, "freshnessInfo"), "freshnesses")).FirstOrDefault(item => Text(item, "aggregationPeriod") == "DAILY");
        return ReadDate(Get(daily, "latestEndTime"));
    }

    internal async Task<AppReportRow> GetOrderAsync(string id, string token, CancellationToken ct)
    {
        if (id.Length is < 12 or > 64 || !id.StartsWith("GPA.", StringComparison.Ordinal)
            || !id[4..].All(character => char.IsAsciiDigit(character) || character is '-' or '.'))
            throw new System.IO.InvalidDataException("Enter an existing Google Play order ID.");
        var order = await http.ReadAsync(Url(Publisher, PublisherPath + "orders/" + id), token, null, ct).ConfigureAwait(false);
        if (Text(order, "orderId") != id)
            throw new InvalidOperationException("The returned Google Play order did not match the requested ID.");
        var created = Text(order, "createTime");
        var date = DateTimeOffset.TryParse(created, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
            ? AppReportPeriod.Format(DateOnly.FromDateTime(time.UtcDateTime)) : null;
        return new(id, Text(order, "state") ?? "Order", order.GetRawText(), date, created);
    }

    internal async IAsyncEnumerable<(IReadOnlyList<AppReportRow> Rows, string? Cursor)> ReadOffersAsync(
        AppReport report, AppReport parent, string token, [EnumeratorCancellation] CancellationToken ct)
    {
        var subscription = report.Key == "play.subscription.offers";
        var collection = subscription ? "basePlans" : "purchaseOptions";
        var key = subscription ? "basePlanId" : "purchaseOptionId";
        await foreach (var page in ReadAsync(parent, null, null, token, ct).ConfigureAwait(false))
        {
            foreach (var product in page.Rows)
            {
                using var json = JsonDocument.Parse(product.Details);
                foreach (var plan in Items(Get(json.RootElement, collection)))
                {
                    var planId = Text(plan, key);
                    await foreach (var offers in ReadOfferPagesAsync(report, collection, product.Id, planId, token, ct).ConfigureAwait(false))
                        yield return offers;
                }
            }
        }
    }

    private async IAsyncEnumerable<(IReadOnlyList<AppReportRow> Rows, string? Cursor)> ReadOfferPagesAsync(
        AppReport report, string collection, string productId, string? planId, string token,
        [EnumeratorCancellation] CancellationToken ct)
    {
        if (!IsProductId(productId) || planId is null || !IsProductId(planId))
            throw new InvalidOperationException("Play returned an invalid product or plan ID.");
        var path = $"{PublisherPath}{report.Operation}/{productId}/{collection}/{planId}/offers";
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        do
        {
            var result = await http.ReadAsync(Url(Publisher, path, ("pageSize", "100"), ("pageToken", cursor)),
                token, null, ct).ConfigureAwait(false);
            var rows = PageItems(result, report.Items).Select(item =>
            {
                var row = ReadResource(item, report);
                return row with { Id = $"{productId}/{planId}/{row.Id}", Dimension = productId };
            }).ToArray();
            cursor = Text(result, "nextPageToken");
            if (cursor is not null && !seen.Add(cursor))
                throw new InvalidOperationException("Play returned a repeated offers page.");
            yield return (rows, cursor);
        } while (!string.IsNullOrEmpty(cursor));
    }

    private static bool IsProductId(string value)
        => value.Length is > 0 and < 256 && value is not ("." or "..")
            && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.');

    internal async IAsyncEnumerable<(IReadOnlyList<AppReportRow> Rows, string? Cursor)> ReadAsync(
        AppReport report, DateOnly? start, DateOnly? until, string token,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var isVitals = report.Key.StartsWith("play.vitals.", StringComparison.Ordinal);
        var metricSet = report.Items == "rows";
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        do
        {
            var response = metricSet
                ? await ReadMetricPageAsync(report, start!.Value, until!.Value, cursor, token, ct).ConfigureAwait(false)
                : await ReadResourcePageAsync(report, isVitals, cursor, token, ct).ConfigureAwait(false);
            var items = PageItems(response, report.Items);
            var rows = metricSet ? items.SelectMany(ReadMetrics).ToArray() : items.Select(item => ReadResource(item, report)).ToArray();
            cursor = Text(response, "nextPageToken") ?? Text(Get(response, "tokenPagination"), "nextPageToken");
            if (string.IsNullOrWhiteSpace(cursor)) cursor = null;
            if (cursor is not null && !seen.Add(cursor)) throw new InvalidOperationException("Play returned a repeated page.");
            yield return (rows, cursor);
        } while (cursor is not null);
    }

    private Task<JsonElement> ReadMetricPageAsync(AppReport report, DateOnly start, DateOnly until,
        string? cursor, string token, CancellationToken ct)
        => http.ReadAsync(Url(Vitals, VitalsPath + report.Operation + ":query"), token, new
        {
            timelineSpec = new { aggregationPeriod = "DAILY", startTime = DateBody(start), endTime = DateBody(until) },
            metrics = report.KeyField.Split(','),
            pageSize = 100,
            pageToken = cursor ?? "",
        }, ct);

    private Task<JsonElement> ReadResourcePageAsync(AppReport report, bool isVitals, string? cursor,
        string token, CancellationToken ct)
    {
        (string Key, string? Value)[] options = [];
        if (report.Key is "play.reviews" or "play.voided")
            options = [("token", cursor)];
        else if (isVitals || report.Key is "play.products" or "play.subscriptions")
            options = [("pageSize", "100"), ("pageToken", cursor)];
        return http.ReadAsync(Url(isVitals ? Vitals : Publisher,
            (isVitals ? VitalsPath : PublisherPath) + report.Operation, options), token, null, ct);
    }

    private static AppReportRow ReadResource(JsonElement item, AppReport report)
    {
        if (Text(item, "packageName") is { } package && package != AppReportCatalog.Package)
            throw new InvalidOperationException("Play returned a row for an unexpected package.");
        var id = Text(item, report.KeyField) ?? Text(item, "name")
            ?? throw new InvalidOperationException("Play returned a row without a stable identifier.");
        var label = Text(item, "title") ?? Text(item, "cause") ?? Text(item, "exceptionMessage") ?? id;
        int? stars = null;
        DateTimeOffset? time = null;
        if (report.Key == "play.reviews")
        {
            var review = Items(Get(item, "comments")).Select(c => Get(c, "userComment"))
                .LastOrDefault(c => c.ValueKind == JsonValueKind.Object);
            var timestamp = Get(review, "lastModified");
            if (long.TryParse(Text(timestamp, "seconds"), out var seconds))
                time = DateTimeOffset.FromUnixTimeSeconds(seconds);
            label = "Written review";
            if (int.TryParse(Text(review, "starRating"), out var rating)) stars = rating;
        }
        if (report.Key == "play.voided" && long.TryParse(Text(item, "voidedTimeMillis"), out var millis))
            time = DateTimeOffset.FromUnixTimeMilliseconds(millis);
        if (time is null && DateTimeOffset.TryParse(Text(item, "eventTime"), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var eventTime))
            time = eventTime;
        var day = time is { } actual ? AppReportPeriod.Format(DateOnly.FromDateTime(actual.UtcDateTime)) : null;
        return new(id, label, item.GetRawText(), day, time?.ToString("O", CultureInfo.InvariantCulture),
            Text(item, "type"), Metric: stars is not null ? "rating" : null, Amount: stars, Unit: stars is null ? null : "stars");
    }

    private static IEnumerable<AppReportRow> ReadMetrics(JsonElement row)
    {
        var day = ReadDate(Get(row, "startTime"))
            ?? throw new InvalidOperationException("Play returned a metric without a reporting date.");
        var date = AppReportPeriod.Format(day);
        var dimensions = Items(Get(row, "dimensions")).OrderBy(item => Text(item, "dimension"), StringComparer.Ordinal).ToArray();
        var identity = string.Join("|", dimensions.Select(item => item.GetRawText()));
        var dimension = string.Join(", ", dimensions.Select(item => Text(item, "valueLabel") ?? Text(item, "stringValue")
            ?? Text(item, "int64Value")));
        var metrics = Items(Get(row, "metrics")).ToArray();
        var users = ReadAmount(metrics.FirstOrDefault(item => Text(item, "metric") == "distinctUsers"));
        foreach (var metric in metrics)
        {
            var name = Text(metric, "metric") ?? throw new InvalidOperationException("Play returned an unnamed metric.");
            var value = ReadAmount(metric);
            var unit = name.Contains("MemoryUsage", StringComparison.Ordinal) ? "KiB" : null;
            if (name.Contains("Rate", StringComparison.Ordinal)) unit = "ratio";
            var details = JsonSerializer.Serialize(new { row = Get(row, "startTime"), dimensions, metric });
            yield return new AppReportRow(Key($"{date}|{identity}|{name}"), SeparateWords(name), details, date,
                Dimension: dimension.Length == 0 ? "All" : dimension, Metric: name, Amount: value,
                Denominator: unit == "ratio" && users is >= 0 and <= long.MaxValue ? (long)users.Value : null, Unit: unit);
        }
    }

    private static decimal? ReadAmount(JsonElement value)
        => decimal.TryParse(Text(Get(value, "decimalValue"), "value"), NumberStyles.Float,
            CultureInfo.InvariantCulture, out var count) ? count : null;

    private static object DateBody(DateOnly date) => new { year = date.Year, month = date.Month, day = date.Day };

    private static DateOnly? ReadDate(JsonElement value)
        => DateOnly.TryParseExact($"{Text(value, "year")}-{Text(value, "month")?.PadLeft(2, '0')}-{Text(value, "day")?.PadLeft(2, '0')}",
            "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

    private static string SeparateWords(string name)
        => string.Concat(name.Select((character, index) =>
        {
            if (index == 0) return char.ToUpperInvariant(character).ToString();
            return char.IsUpper(character) ? $" {char.ToLowerInvariant(character)}" : character.ToString();
        }));
}
