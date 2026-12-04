using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Numeris.Helpers;
using Numeris.Models;
using Numeris.Models.AppReporting;
using Numeris.Services.Database.Repositories;
using Numeris.Services.Sync;

namespace Numeris.ViewModels;

public sealed class AppsViewModel(AppReportingRepository repository, AppReportingSyncService sync)
{
    public Period Period { get; set; } = Period.Last30Days;
    public string AppVersion { get; set; } = "1.0.0";
    public string AppBuild { get; set; } = "1";

    public async Task<IReadOnlyList<AppReportChoice>> ReadCatalogAsync(AppReportSource source, string search,
        CancellationToken ct)
    {
        var reports = AppReportCatalog.Reports.Where(report => report.Source == source).ToList();
        if (source == AppReportSource.Firebase)
        {
            var catalog = reports.Single(report => report.Key == AppReportCatalog.Crashlytics);
            AppReportCursor? cursor = null;
            do
            {
                var page = await repository.ReadPageAsync(catalog, Range(catalog.TimeZone), "", new(After: cursor, Count: 200), ct);
                reports.AddRange(page.Rows.Select(row => AppReportCatalog.FirebaseReport(row.Id, row.Title)).OfType<AppReport>());
                cursor = page.Next;
            } while (cursor is not null);
        }
        return reports.GroupBy(report => report.Group).SelectMany(group => group)
            .Where(report => report.Title.Contains(search, StringComparison.OrdinalIgnoreCase)
                || report.Group.Contains(search, StringComparison.OrdinalIgnoreCase))
            .Select(report => new AppReportChoice(report)).ToArray();
    }

    public async Task<AppReportDisplay> ReadReportAsync(AppReport report, string search, string? dimension,
        AppReportCursor? after, bool newestFirst, CancellationToken ct)
    {
        var range = Range(report.TimeZone);
        if (report.Access == AppReportAccess.Local)
            return await ReadPublisherAsync(range, search, dimension, after, ct);
        var scope = report.Source == AppReportSource.Firebase && report.Grain == AppReportGrain.Interval
            ? FirebaseScope : null;
        var page = await repository.ReadPageAsync(report, range, search, new(dimension, after, OldestFirst: !newestFirst, Scope: scope), ct);
        var parts = (await repository.GetPartsAsync(report.Source, report.Key, ct))
            .Where(part => scope is null || part.Scope == scope).ToArray();
        var binding = await repository.GetBindingAsync(report.Source, ct);
        var dimensions = await repository.ReadDimensionsAsync(report, ct);
        var last = parts.Where(part => part.Succeeded is not null).MaxBy(part => part.Succeeded);
        var earliest = parts.Where(part => part.FromDay is not null).MinBy(part => part.FromDay)?.FromDay;
        var through = parts.Where(part => part.ThroughDay is not null).MaxBy(part => part.ThroughDay)?.ThroughDay;
        var status = report.Access switch
        {
            AppReportAccess.Pending => "Retrieval pending",
            AppReportAccess.Lookup when last is null => "Order ID required",
            AppReportAccess.Console => "Console only",
            AppReportAccess.Export when last is null => "Import file",
            _ when binding?.Connected != true => "Not connected",
            _ when last is null => "Waiting for first report",
            _ when page.Rows.Count == 0 && after is null => "No rows for these filters",
            _ => "Cached report",
        };
        var problem = parts.FirstOrDefault(part => part.Outcome is AppReportOutcome.Denied or AppReportOutcome.Unavailable or AppReportOutcome.Failed);
        var incomplete = report.Grain != AppReportGrain.Snapshot && last is not null && !Covers(parts, range);
        var coverage = FormatCoverage(report, last, earliest, through, incomplete, problem);
        return new(status, coverage, dimensions, page, binding?.Connected == true);
    }

    private static string FormatCoverage(AppReport report, AppReportPart? last, string? earliest, string? through,
        bool incomplete, AppReportPart? problem)
    {
        var startLabel = earliest is null ? "No start reported" : DisplayFormat.Date(earliest);
        var endLabel = through is null ? "No complete data-through date" : DisplayFormat.Date(through);
        var coverage = report.Grain == AppReportGrain.Snapshot && last is not null
            ? $"Snapshot as of {DisplayFormat.Date(last.Succeeded)}"
            : $"{startLabel} – {endLabel}, {report.TimeZone}";
        if (last is not null) coverage += $"\nLast successful sync {DisplayFormat.Relative(last.Succeeded)}";
        if (incomplete) coverage += "\nPartial coverage for the selected period";
        if (problem is not null)
            coverage += "\n" + (problem.Outcome switch
            {
                AppReportOutcome.Denied => "Access required. ",
                AppReportOutcome.Unavailable => "Report unavailable. ",
                _ => "Refresh failed. ",
            }) + problem.Message;
        return coverage;
    }

    public async Task<AppUsageDisplay> ReadUsageAsync(string? version, string? build, CancellationToken ct)
    {
        var range = Range(AppReportCatalog.Helsinki);
        var days = await repository.ReadDailyActivityAsync(range, version, build, ct);
        var totals = await repository.ReadUsageAsync(range, version, build, ct);
        var parts = await repository.GetPartsAsync(AppReportSource.PostHog, AppReportCatalog.Events, ct);
        var coverage = parts.Where(part => part.Succeeded is not null && part.ThroughDay is not null
            && string.CompareOrdinal(part.ThroughDay, range.FromDay) >= 0
            && string.CompareOrdinal(part.ThroughDay, range.ThroughDay) <= 0).Select(part => part.ThroughDay!).ToHashSet();
        var available = days.Count > 0;
        var latest = coverage.Max();
        return new(available ? totals.Installations : null, available ? totals.Projects : null, available ? totals.Sessions : null,
            days, latest, parts.Where(part => part.Succeeded is not null).MaxBy(part => part.Succeeded)?.Succeeded);
    }

    private async Task<AppReportDisplay> ReadPublisherAsync(AppReportPeriod range, string search, string? dimension,
        AppReportCursor? after, CancellationToken ct)
    {
        var cutoff = DateTimeOffset.UtcNow;
        var entries = await repository.ReadBehaviorAsync(AppVersion, AppBuild, range.ThroughDay, ct);
        var parts = await repository.GetPartsAsync(AppReportSource.PostHog, AppReportCatalog.Events, ct);
        var days = parts.Where(part => part.ThroughDay is not null && part.Succeeded is not null)
            .Select(part => part.ThroughDay!).ToHashSet(StringComparer.Ordinal);
        var rows = await Task.Run(() => KnitToolsPublisherAnalytics.Calculate(entries, range, days, cutoff, AppVersion, AppBuild), ct);
        var dimensions = rows.Select(row => row.Dimension!).Distinct().Order().ToArray();
        var pageRows = rows.Where(row => (dimension is null || row.Dimension == dimension)
            && (row.Title.Contains(search, StringComparison.OrdinalIgnoreCase) || row.Dimension!.Contains(search, StringComparison.OrdinalIgnoreCase))
            && (after is null || string.CompareOrdinal(row.Id, after.Id) > 0)).OrderBy(row => row.Id, StringComparer.Ordinal).Take(51).ToArray();
        var next = pageRows.Length > 50 ? new AppReportCursor("", "local", pageRows[49].Id) : null;
        var through = days.Count > 0 ? DisplayFormat.Date(days.Max()) : "—";
        return new(rows.Count == 0 ? "No observed cohort for this release" : "Calculated from cached events",
            $"Version {AppVersion}, build {AppBuild}. Complete data through {through} (Europe/Helsinki)."
                + (Covers(parts, range) ? "" : "\nPartial coverage for the selected period"), dimensions,
            new(pageRows.Take(50).ToArray(), next), false);
    }

    public Task<string> RefreshAsync(AppReportSource source, bool history, string? report,
        IProgress<string> progress, CancellationToken ct)
        => sync.RefreshAsync(source, Period, history, report, progress, ct);
    public Task<string> ImportAsync(AppReportSource source, string path, CancellationToken ct)
        => source == AppReportSource.Play ? sync.ImportPlayAsync(path, ct) : sync.ImportPostHogAsync(path, ct);
    public Task<string> LookupOrderAsync(string order, CancellationToken ct) => sync.LookupPlayOrderAsync(order, ct);
    public Task<IReadOnlyList<AppReportRow>> ReadFirebaseDetailAsync(string name, bool isEvent, CancellationToken ct)
        => sync.LoadFirebaseDetailAsync(name, isEvent, ct);
    public Task<StoreListingTotals?> ReadStoreTotalsAsync(CancellationToken ct)
        => repository.ReadStoreTotalsAsync(Range("UTC"), ct);
    public Task<CrashSessionHeadline?> ReadCrashHeadlineAsync(CancellationToken ct)
        => repository.ReadCrashHeadlineAsync(FirebaseScope, ct);
    public Task<IReadOnlyList<CrashGroupHeadline>> ReadCrashGroupsAsync(CancellationToken ct)
        => repository.ReadCrashGroupsAsync(FirebaseScope, ct);

    public Task<IReadOnlyList<(string Event, long Count)>> ReadTopEventsAsync(CancellationToken ct)
        => repository.ReadTopEventsAsync(Range(AppReportCatalog.Helsinki), ct);

    public Task<IReadOnlyList<(string Day, double Rate)>> ReadCrashTrendAsync(string report, CancellationToken ct)
        => repository.ReadCrashTrendAsync(report, FirebaseScope, ct);

    public Task<IReadOnlyList<StoreListingDay>> ReadStoreDaysAsync(CancellationToken ct)
        => repository.ReadStoreDaysAsync(Range("UTC"), ct);

    public Task<IReadOnlyList<ReviewRatingCount>> ReadReviewRatingsAsync(CancellationToken ct)
        => repository.ReadReviewRatingsAsync(Range("UTC"), ct);

    public string SummaryPeriod(AppReportSource source)
    {
        var zone = source == AppReportSource.PostHog ? AppReportCatalog.Helsinki : "UTC";
        var range = Range(zone);
        if (range.FromDay is { } start) return $"{DisplayFormat.Date(start)} – {DisplayFormat.Date(range.ThroughDay)}";
        return source == AppReportSource.Firebase ? "Up to 90 days of Crashlytics data" : "All available dates";
    }

    private string FirebaseScope => $"days:{(Period == Period.All ? 90 : Period.Days())}";

    private AppReportPeriod Range(string zone)
        => AppReportPeriod.Create(Period, DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(zone));

    private static bool Covers(IEnumerable<AppReportPart> parts, AppReportPeriod range)
    {
        var intervals = parts.Where(part => part.FromDay is not null && part.ThroughDay is not null)
            .OrderBy(part => part.FromDay, StringComparer.Ordinal).ToArray();
        if (intervals.Length == 0) return false;
        var current = DateOnly.Parse(range.FromDay ?? intervals[0].FromDay!, System.Globalization.CultureInfo.InvariantCulture);
        var end = DateOnly.Parse(range.ThroughDay, System.Globalization.CultureInfo.InvariantCulture);
        foreach (var interval in intervals)
        {
            var from = DateOnly.Parse(interval.FromDay!, System.Globalization.CultureInfo.InvariantCulture);
            var through = DateOnly.Parse(interval.ThroughDay!, System.Globalization.CultureInfo.InvariantCulture);
            if (through < current) continue;
            if (from > current) return false;
            if (through >= end) return true;
            current = through.AddDays(1);
        }
        return false;
    }
}

public sealed record AppReportChoice(AppReport Report)
{
    public string Label => $"{Report.Title}, {Report.Group}";
}
public sealed record CrashIssueDisplay(string Title, string Users, string Events);
public sealed record AppReportDisplay(string Status, string Coverage, IReadOnlyList<string> Dimensions, AppReportPage Page, bool Connected);
public sealed record AppUsageDisplay(long? Installations, long? Projects, long? Sessions,
    IReadOnlyList<(string Day, long Count)> Days, string? ThroughDay, string? LastSync);
