using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Numeris.Models.AppReporting;
using static Numeris.Services.Api.AppReportHttp;

namespace Numeris.Services.Api;

public sealed class FirebaseBigQueryClient(AppReportHttp http)
{
    private const string Root = "https://bigquery.googleapis.com";
    private const string Table = "com_finnvek_knittools_ANDROID";
    private const string Crashlytics = "firebase_crashlytics";
    private const string Messaging = "firebase_messaging";
    private static readonly string[] MessagingFields = ["app_name", "sdk_platform", "instance_id", "event"];

    internal async Task<FirebaseExportTable?> DiscoverAsync(AppSourceConfiguration config, AppReport report, string token, CancellationToken ct)
    {
        if (config.BillingProject.Length == 0 || config.DatasetLocation.Length == 0) return null;
        var path = $"/bigquery/v2/projects/{config.Project}/datasets/{report.Operation}";
        JsonElement dataset;
        try { dataset = await http.ReadAsync(Url(Root, path), token, null, ct).ConfigureAwait(false); }
        catch (ApiRequestException ex) when (ex.IsNotFound) { return null; }
        if (!string.Equals(Text(dataset, "location"), config.DatasetLocation, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("BigQuery dataset location does not match the configured location.");
        var checkedTables = new List<(string Name, string Partition)>();
        var messaging = report.Operation == Messaging;
        var allowed = messaging ? new[] { "data" } : [Table, Table + "_REALTIME"];
        foreach (var table in allowed)
        {
            JsonElement tableInfo;
            try { tableInfo = await http.ReadAsync(Url(Root, path + "/tables/" + table), token, null, ct).ConfigureAwait(false); }
            catch (ApiRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { continue; }
            var partitionField = ReadPartitionField(config, report, table, tableInfo);
            checkedTables.Add((table, partitionField));
        }
        return checkedTables.Count == 0 ? null : new(report, checkedTables);
    }

    private static string ReadPartitionField(AppSourceConfiguration config, AppReport report, string table, JsonElement tableInfo)
    {
        var names = Items(Get(Get(tableInfo, "schema"), "fields")).Select(field => Text(field, "name")).ToHashSet(StringComparer.Ordinal);
        var reference = Get(tableInfo, "tableReference");
        if (Text(reference, "tableId") != table
            || Text(reference, "datasetId") != report.Operation
            || Text(reference, "projectId") != config.Project
            || !names.Contains("event_timestamp") || !names.Contains(report.KeyField)
            || (report.Operation == Messaging && !MessagingFields.All(names.Contains))
            || (report.Operation == Crashlytics && !names.Contains("bundle_identifier")))
            throw new InvalidOperationException("The Firebase export table is missing its documented app identity or schema.");
        var partition = Get(tableInfo, "timePartitioning");
        var fieldName = Text(partition, "field");
        if (fieldName == "event_timestamp" || partition.ValueKind == JsonValueKind.Undefined) return "event_timestamp";
        if (fieldName is null) return "_PARTITIONTIME";
        throw new InvalidOperationException("The Firebase export has an unsupported partition field.");
    }

    internal async Task<DateOnly?> GetFirstDayAsync(AppSourceConfiguration config, FirebaseExportTable tables, string token,
        FirebaseExportBudget budget, CancellationToken ct)
    {
        var qualified = $"`{config.Project}.{tables.Report.Operation}.INFORMATION_SCHEMA.PARTITIONS`";
        var identifiers = string.Join(", ", tables.Tables.Select(table => $"'{table.Name}'"));
        var statement = $"SELECT MIN(partition_id) FROM {qualified} WHERE table_name IN ({identifiers}) AND REGEXP_CONTAINS(partition_id, r'^\\d{{8}}$')";
        DateOnly? firstPartition = null;
        await foreach (var page in QueryAsync(config, statement, [], 1, token, budget, ct).ConfigureAwait(false))
        {
            var first = Items(Get(PageItems(page, "rows").FirstOrDefault(), "f")).FirstOrDefault();
            var date = Text(first, "v");
            if (DateOnly.TryParseExact(date, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var earliest))
                firstPartition = earliest;
        }
        if (tables.Report.Operation == Messaging)
        {
            if (firstPartition is null) return null;
            statement = $"""
                SELECT CAST(DATE(MIN(event_timestamp)) AS STRING)
                FROM `{config.Project}.firebase_messaging.data`
                WHERE (_PARTITIONTIME>=TIMESTAMP(@from) OR _PARTITIONTIME IS NULL)
                    AND app_name=@package AND sdk_platform='ANDROID'
                """;
            return await QueryDateAsync(config, statement,
                [Parameter("from", "DATE", AppReportPeriod.Format(firstPartition.Value)), Parameter("package", "STRING", AppReportCatalog.Package)],
                1, token, budget, ct).ConfigureAwait(false);
        }
        if (firstPartition is not null) return firstPartition;
        if (tables.Tables.Any(table => table.Partition == "_PARTITIONTIME")) return null;
        statement = "SELECT CAST(DATE(MIN(first_event)) AS STRING) FROM ("
            + string.Join(" UNION ALL ", tables.Tables.Select(table => $"SELECT MIN(event_timestamp) AS first_event FROM `{config.Project}.{tables.Report.Operation}.{table.Name}`"))
            + ")";
        return await QueryDateAsync(config, statement, [], tables.Tables.Count, token, budget, ct).ConfigureAwait(false);
    }

    private async Task<DateOnly?> QueryDateAsync(AppSourceConfiguration config, string statement, IReadOnlyList<object> parameters,
        int tableCount, string token, FirebaseExportBudget budget, CancellationToken ct)
    {
        await foreach (var page in QueryAsync(config, statement, parameters, tableCount, token, budget, ct).ConfigureAwait(false))
        {
            var first = Items(Get(PageItems(page, "rows").FirstOrDefault(), "f")).FirstOrDefault();
            if (DateOnly.TryParseExact(Text(first, "v"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var earliest))
                return earliest;
        }
        return null;
    }

    internal async IAsyncEnumerable<(IReadOnlyList<AppReportRow> Rows, string? Cursor)> ReadAsync(
        AppSourceConfiguration config, FirebaseExportTable export, DateOnly from, DateOnly until, string token, FirebaseExportBudget budget,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var crash = export.Report.Operation == Crashlytics;
        var messaging = export.Report.Operation == Messaging;
        var sources = export.Tables.Select(table => SelectEvents(config.Project, export.Report.Operation, table));
        var query = "SELECT row_id,event_date,event_label,details FROM ("
            + string.Join(" UNION ALL ", sources) + ") QUALIFY ROW_NUMBER() OVER(PARTITION BY row_id ORDER BY priority ASC, event_date DESC)=1";
        var parameters = new List<object>
        {
            Parameter("from", "DATE", AppReportPeriod.Format(from)),
            Parameter("until", "DATE", AppReportPeriod.Format(until)),
        };
        if (crash || messaging) parameters.Add(Parameter("package", "STRING", AppReportCatalog.Package));
        await foreach (var page in QueryAsync(config, query, parameters, export.Tables.Count, token, budget, ct).ConfigureAwait(false))
        {
            var rows = PageItems(page, "rows").Select(item => ReadEvent(item, from, until, crash, messaging)).ToArray();
            yield return (rows, Text(page, "pageToken"));
        }
    }

    private static string SelectEvents(string project, string dataset, (string Name, string Partition) table)
    {
        var (id, label, packageFilter) = dataset switch
        {
            Crashlytics => ("t.event_id", "t.error_type", " AND t.bundle_identifier=@package"),
            Messaging => ("TO_HEX(SHA256(TO_JSON_STRING(STRUCT(t.message_id, t.instance_id, t.event, t.event_timestamp))))",
                "t.event", " AND t.app_name=@package AND t.sdk_platform='ANDROID'"),
            _ => ("CONCAT(t.session_id,'/',t.event_type)", "t.event_type", ""),
        };
        var partitionFilter = table.Partition == "_PARTITIONTIME"
            ? " AND (t._PARTITIONTIME>=TIMESTAMP(@from) OR t._PARTITIONTIME IS NULL)" : "";
        var priority = table.Name.EndsWith("_REALTIME", StringComparison.Ordinal) ? 1 : 0;
        return $"""
            SELECT {id} AS row_id, CAST(t.event_timestamp AS STRING) AS event_date,
                {label} AS event_label, TO_JSON_STRING(t) AS details, {priority} AS priority
            FROM `{project}.{dataset}.{table.Name}` AS t
            WHERE t.event_timestamp>=TIMESTAMP(@from) AND t.event_timestamp<TIMESTAMP(@until){packageFilter}{partitionFilter}
            """;
    }

    private static AppReportRow ReadEvent(JsonElement item, DateOnly from, DateOnly until, bool crash, bool messaging)
    {
        var cells = Items(Get(item, "f")).Select(cell => Text(cell, "v")).ToArray();
        if (cells.Length != 4 || string.IsNullOrWhiteSpace(cells[0]) || cells[3] is null
            || cells[1] is not { Length: >= 10 } date
            || !DateOnly.TryParseExact(date[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            || day < from || day >= until)
            throw new InvalidOperationException("BigQuery returned a row with an invalid event identity.");
        using var detail = JsonDocument.Parse(cells[3]!);
        if ((crash && Text(detail.RootElement, "bundle_identifier") != AppReportCatalog.Package)
            || (messaging && (Text(detail.RootElement, "app_name") != AppReportCatalog.Package
                || Text(detail.RootElement, "sdk_platform") != "ANDROID")))
            throw new InvalidOperationException("BigQuery returned a row for an unexpected app.");
        var version = Get(detail.RootElement, "application");
        return new AppReportRow(cells[0]!, cells[2] ?? "Event", cells[3]!, AppReportPeriod.Format(day), date,
            cells[2], Version: Text(version, "display_version"), Build: Text(version, "build_version"));
    }

    private async IAsyncEnumerable<JsonElement> QueryAsync(AppSourceConfiguration config, string query, IReadOnlyList<object> parameters,
        int tableCount, string token, FirebaseExportBudget budget, [EnumeratorCancellation] CancellationToken ct)
    {
        var path = $"/bigquery/v2/projects/{config.BillingProject}/queries";
        var endpoint = Url(Root, path);
        var reservation = budget.Remaining;
        object Body(bool dryRun) => new
        {
            query,
            dryRun,
            location = config.DatasetLocation,
            useLegacySql = false,
            parameterMode = "NAMED",
            queryParameters = parameters,
            maxResults = 100,
            timeoutMs = 4_000,
            maximumBytesBilled = reservation.ToString(CultureInfo.InvariantCulture),
        };
        const long mib = 1024L * 1024;
        if (reservation < 10 * mib * tableCount) throw new InvalidOperationException("The BigQuery reporting budget was reached.");
        var dry = await http.ReadAsync(endpoint, token, Body(true), ct).ConfigureAwait(false);
        var wholeMibAllowance = reservation / mib * mib;
        if (!long.TryParse(Text(dry, "totalBytesProcessed"), out var estimate) || estimate < 0 || estimate > wholeMibAllowance)
            throw new InvalidOperationException("BigQuery estimate is unavailable or exceeds the remaining reporting budget.");
        // Until billing is known, the job may consume its entire server-side limit.
        budget.Remaining -= reservation;
        var result = await http.ReadAsync(endpoint, token, Body(false), ct).ConfigureAwait(false);
        var id = ReadJobId(config, result);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var reconciled = false;
        for (var pending = 0; ;)
        {
            ct.ThrowIfCancellationRequested();
            var complete = Get(result, "jobComplete").ValueKind == JsonValueKind.True;
            string? cursor = null;
            if (complete)
            {
                cursor = CompletedPageCursor(result, visited);
                if (!reconciled)
                {
                    var billed = Text(result, "totalBytesBilled");
                    if (billed is null && Get(result, "cacheHit").ValueKind != JsonValueKind.True)
                    {
                        try
                        {
                            var job = await http.ReadAsync(Url(Root, $"/bigquery/v2/projects/{config.BillingProject}/jobs/{id}",
                                ("location", config.DatasetLocation)), token, null, ct).ConfigureAwait(false);
                            if (ReadJobId(config, job) == id)
                                billed = Text(Get(Get(job, "statistics"), "query"), "totalBytesBilled");
                        }
                        catch (Exception ex) when (ex is ApiRequestException
                            || (!ct.IsCancellationRequested && ex is OperationCanceledException { InnerException: TimeoutException }))
                        {
                            // Keep the reservation if billing details are unavailable.
                        }
                    }
                    if (Get(result, "cacheHit").ValueKind == JsonValueKind.True) budget.Remaining += reservation;
                    else if (long.TryParse(billed, out var bytes) && bytes >= 0 && bytes <= reservation)
                        budget.Remaining += reservation - bytes;
                    reconciled = true;
                }
                yield return result;
                if (cursor is null) yield break;
            }
            else
            {
                if (++pending > 30) throw new TimeoutException("The BigQuery reporting job did not finish in time.");
                await Task.Delay(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
            }
            result = await http.ReadAsync(Url(Root, $"{path}/{id}", ("location", config.DatasetLocation), ("pageToken", cursor),
                ("maxResults", "100"), ("timeoutMs", "4000")), token, null, ct).ConfigureAwait(false);
        }
    }

    private static string? CompletedPageCursor(JsonElement result, HashSet<string> visited)
    {
        if (PageItems(result, "errors").Any())
            throw new InvalidOperationException("The BigQuery job did not complete successfully.");
        var cursor = Text(result, "pageToken");
        if (cursor is not null && !visited.Add(cursor))
            throw new InvalidOperationException("BigQuery returned a repeated page.");
        return cursor;
    }

    private static string ReadJobId(AppSourceConfiguration config, JsonElement result)
    {
        var job = Get(result, "jobReference");
        var id = Text(job, "jobId");
        if (id is null || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            || Text(job, "projectId") != config.BillingProject
            || !string.Equals(Text(job, "location"), config.DatasetLocation, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("BigQuery returned an unexpected job identity.");
        return id;
    }

    private static object Parameter(string name, string type, string value)
        => new { name, parameterType = new { type }, parameterValue = new { value } };
}

internal sealed record FirebaseExportTable(AppReport Report, IReadOnlyList<(string Name, string Partition)> Tables);
internal sealed class FirebaseExportBudget
{
    public long Remaining { get; set; } = 128L * 1024 * 1024;
}
