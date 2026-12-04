using System;
using System.Collections.Generic;
using System.Globalization;

namespace Numeris.Models.AppReporting;

public enum AppReportSource { PostHog, Firebase, Play }
public enum AppReportAccess { Api, Export, Lookup, Local, Pending, Console }
public enum AppReportGrain { Snapshot, Event, Daily, Interval, Transaction }
public enum AppReportOutcome { Never, Running, Succeeded, Denied, Unavailable, Failed }

public sealed record AppReport(
    string Key, AppReportSource Source, string Group, string Title, AppReportGrain Grain,
    AppReportAccess Access, string Operation, string Items, string KeyField, string Permission,
    string Documentation, string Limitation, string TimeZone = "UTC");

public sealed record AppSourceConfiguration(string Project = "", string AppId = "", string Bucket = "",
    string ClientId = "", string BillingProject = "", string DatasetLocation = "");

public sealed record AppReportBinding(AppReportSource Source, string Identity, string Epoch,
    AppSourceConfiguration Configuration, bool Connected);

public sealed record AppReportRow(string Id, string Title, string Details, string? Day = null,
    string? Timestamp = null, string? Dimension = null, string? Subject = null,
    string? Version = null, string? Build = null, bool Verification = false,
    string? Metric = null, decimal? Amount = null, long? Denominator = null, string? Unit = null)
{
    public string ValueLabel
    {
        get
        {
            if (Amount is not { } amount) return "—";

            var culture = CultureInfo.GetCultureInfo("en-US");
            return Unit == "ratio"
                ? amount.ToString("P2", culture)
                : $"{amount.ToString("#,0.############################", culture)} {Unit}".TrimEnd();
        }
    }

    public string DayLabel => Day is null ? "—" : Helpers.DisplayFormat.Date(Day);
}

public sealed record AppReportCursor(string Day, string Scope, string Id);
public readonly record struct AppReportPageOptions(string? Dimension = null, AppReportCursor? After = null,
    bool OldestFirst = false, int? Count = null, string? Scope = null);

public sealed record AppReportPage(IReadOnlyList<AppReportRow> Rows, AppReportCursor? Next);
public sealed record AppReportPart(string Scope, AppReportOutcome Outcome, string Attempted, string? Succeeded,
    string? FromDay, string? ThroughDay, string? Message, string? Revision);
public sealed record AppReportWrite(AppReportBinding Binding, string Report, string Scope, string Generation);
public sealed record AppUsageEvent(string Id, string Installation, string Name, string Timestamp,
    string? Screen, string? Origin, string? Path, string? Reason)
{
    public AppUsageEvent() : this("", "", "", "", null, null, null, null) { }
}
public sealed class StoreListingTotals
{
    public long? Visitors { get; set; }
    public long? Acquisitions { get; set; }
    public string? ThroughDay { get; set; }
}
public sealed class StoreListingDay
{
    public string Day { get; set; } = "";
    public long? Visitors { get; set; }
    public long? Acquisitions { get; set; }
}
public sealed class ReviewRatingCount
{
    public string Report { get; set; } = "";
    public int Stars { get; set; }
    public long Count { get; set; }
}
public sealed class CrashSessionHeadline
{
    public string Report { get; set; } = "";
    public string Rate { get; set; } = "";
    public long Population { get; set; }
    public string? FromDay { get; set; }
    public string? ThroughDay { get; set; }
}
public sealed class CrashGroupHeadline
{
    public string Title { get; set; } = "";
    public long Events { get; set; }
    public long? AffectedUsers { get; set; }
    public string Report { get; set; } = "";
}

public readonly record struct AppReportPeriod(string? FromDay, string ThroughDay)
{
    public static AppReportPeriod Create(Period period, DateTimeOffset now, TimeZoneInfo zone)
    {
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        return new(period == Period.All ? null : Format(date.AddDays(1 - period.Days())), Format(date));
    }

    public static string Format(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
