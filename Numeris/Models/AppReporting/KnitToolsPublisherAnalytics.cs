using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace Numeris.Models.AppReporting;

public static class KnitToolsPublisherAnalytics
{
    private static readonly TimeZoneInfo Helsinki = TimeZoneInfo.FindSystemTimeZoneById(AppReportCatalog.Helsinki);
    private static readonly string[] Steps = ["onboarding_craft", "onboarding_needs", "onboarding_counter",
        "onboarding_toolbox", "onboarding_project", "onboarding_ready", "onboarding_price"];
    private static readonly string[] ValueEvents = ["project created", "calculator result shown", "work session saved"];

    public static IReadOnlyList<AppReportRow> Calculate(IReadOnlyList<AppUsageEvent> source, AppReportPeriod period,
        IReadOnlySet<string> days, DateTimeOffset cutoff, string version, string build)
    {
        if (source.Count == 0) return [];
        var events = source.DistinctBy(item => item.Id).Select(item => DateTimeOffset.TryParse(item.Timestamp,
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? new Observed(item, time) : null)
            .OfType<Observed>().Where(item => item.Time < cutoff).OrderBy(item => item.Time).ToArray();
        return new CohortMetrics(period, days, cutoff, version, build).BuildReport(events);
    }

    private sealed class CohortMetrics(AppReportPeriod period, IReadOnlySet<string> days, DateTimeOffset cutoff,
        string version, string build)
    {
        private const string Unknown = "unknown";
        private readonly Dictionary<string, long> _counts = new(StringComparer.Ordinal);
        private readonly Dictionary<(string Group, string Label), (long Count, long Population)> _rates = new();

        public List<AppReportRow> BuildReport(Observed[] events)
        {
            foreach (var cohort in events.GroupBy(item => item.Event.Installation, StringComparer.Ordinal))
                CountInstallation(cohort.ToArray());
            var selectedEvents = events.Where(item => InPeriod(item.Day)).ToArray();
            var rows = _counts.Select(item => Create("Onboarding and follow-up", item.Key, item.Value, null)).ToList();
            rows.AddRange(_rates.Select(item => Create(item.Key.Group, item.Key.Label, item.Value.Count, item.Value.Population)));
            AddProjectMetrics(selectedEvents, rows);
            AddActionMetrics(selectedEvents, rows);
            return rows;
        }

        private void CountInstallation(Observed[] sequence)
        {
            var entry = sequence.FirstOrDefault(IsOnboardingScreen);
            if (entry is not null && InPeriod(entry.Day))
                CountOnboarding(entry, Follow(sequence, entry));
            if (entry is null && sequence.FirstOrDefault(item => item.Event.Name == "app opened") is { } opened && InPeriod(opened.Day))
                AddValue("First value without observed onboarding", Follow(sequence, opened));
            CountRetention(sequence);
            CountDemo(sequence);
        }

        private void CountOnboarding(Observed entry, Observed[] window)
        {
            Increment(entry.Event.Screen == Steps[0] ? "Craft entries" : "Entries first observed after Craft");
            if (entry.Event.Screen == Steps[0]) CountSteps(window);
            CountPricePath(window);
            var completion = window.FirstOrDefault(item => item.Event.Name == "onboarding completed");
            AddRate("Onboarding", "Completed within seven elapsed days", completion is not null);
            if (completion is not null)
            {
                Increment(completion.Day == entry.Day ? "Completed on entry day" : "Completed on a later day");
                Increment("Completed path " + (completion.Event.Path is "guided" or "skipped" ? completion.Event.Path : Unknown));
            }
            else
            {
                var last = window.LastOrDefault(IsOnboardingScreen);
                Increment("Last observed at " + (last?.Event.Screen is { } screen ? StepLabel(screen) : Unknown));
                if (!CompleteWindow(entry)) Increment("Onboarding follow-up still incomplete");
            }
            AddValue("First value after onboarding", window);
        }

        private void CountSteps(Observed[] window)
        {
            var stepNumber = 0;
            foreach (var item in window.Select(item => item.Event))
            {
                if (stepNumber >= Steps.Length || item.Name != "$screen" || item.Screen != Steps[stepNumber]) continue;
                Increment("Reached " + StepLabel(Steps[stepNumber++]));
            }
        }

        private void CountPricePath(Observed[] window)
        {
            var ready = window.FirstOrDefault(item => IsScreen(item, "onboarding_ready"));
            var price = window.FirstOrDefault(item => IsScreen(item, "onboarding_price"));
            var starter = window.FirstOrDefault(IsStarter);
            if (price is not null)
                Increment(ready is null || ready.Time > price.Time ? "Price with no observed Ready before it"
                    : starter is null || starter.Time > ready.Time ? "Ready to Price without an observed starter before Ready"
                    : "Ready to Price after starter project");
            if (window.Any(item => item.Event.Name == "onboarding skipped") && price is not null)
                Increment("Explicit skip and observed Price");
        }

        private void CountRetention(Observed[] sequence)
        {
            if (sequence.FirstOrDefault(item => ValueEvents.Contains(item.Event.Name)) is { } first && InPeriod(first.Day))
            {
                var returnDay = first.Day.AddDays(7);
                if (EndOfDay(returnDay) <= cutoff && Covers(first.Day, returnDay))
                    AddRate("Retention", "Meaningful action on Helsinki day 7", sequence.Any(item =>
                        item.Day == returnDay && ValueEvents.Contains(item.Event.Name)));
                else Increment("Day 7 follow-up still incomplete");
            }
        }

        private void CountDemo(Observed[] sequence)
        {
            var counter = sequence.FirstOrDefault(item => IsScreen(item, "onboarding_counter"));
            if (counter is not null && InPeriod(counter.Day))
            {
                var window = Follow(sequence, counter);
                var created = window.FirstOrDefault(IsStarter);
                var tried = window.Any(item => item.Event.Name == "onboarding demo used" && (created is null || item.Time < created.Time));
                AddRate("Onboarding demo", tried ? "Starter project after observed demo" : "Starter project without observed demo",
                    created is not null);
                if (!CompleteWindow(counter)) Increment("Demo follow-up still incomplete");
            }
        }

        private static Observed[] Follow(Observed[] sequence, Observed anchor)
            => sequence.Where(item => item.Time >= anchor.Time && item.Time < anchor.Time.AddDays(7)).ToArray();

        private void AddProjectMetrics(Observed[] selectedEvents, List<AppReportRow> rows)
        {
            var projects = selectedEvents.Where(item => item.Event.Origin == "onboarding").ToArray();
            var submits = projects.LongCount(item => item.Event.Name == "project creation submitted");
            if (submits > 0 || projects.Any(item => item.Event.Name == "project created"))
                rows.Add(Create("Project creation", "Starter projects created", projects.LongCount(IsStarter), submits));
            foreach (var group in projects.Where(item => item.Event.Name == "project creation failed")
                         .GroupBy(item => item.Event.Reason ?? Unknown, StringComparer.Ordinal))
                rows.Add(Create("Project creation", "Failed attempts / " + group.Key, group.LongCount(), submits));
        }

        private void AddActionMetrics(Observed[] selectedEvents, List<AppReportRow> rows)
        {
            foreach (var action in new[] { "pdf import", "backup export", "backup restore" })
                foreach (var channel in selectedEvents.Where(item => item.Event.Name.StartsWith(action + " ", StringComparison.Ordinal))
                             .GroupBy(item => item.Event.Origin ?? Unknown, StringComparer.Ordinal))
                {
                    var starts = channel.LongCount(item => item.Event.Name == action + " started");
                    rows.Add(Create(action, $"{channel.Key} / Starts", starts, null));
                    foreach (var outcome in channel.Where(item => item.Event.Name != action + " started")
                                 .GroupBy(item => (item.Event.Name, item.Event.Reason ?? Unknown)))
                        rows.Add(Create(action, $"{channel.Key} / {outcome.Key.Name} / {outcome.Key.Item2}", outcome.LongCount(), starts));
                }
        }

        private bool InPeriod(DateOnly day)
        {
            var value = AppReportPeriod.Format(day);
            return string.CompareOrdinal(value, period.FromDay) >= 0 && string.CompareOrdinal(value, period.ThroughDay) <= 0;
        }
        private void Increment(string title) => _counts[title] = _counts.GetValueOrDefault(title) + 1;
        private bool CompleteWindow(Observed entry) => entry.Time.AddDays(7) <= cutoff && Covers(entry.Day, HelsinkiDay(entry.Time.AddDays(7)));
        private bool Covers(DateOnly from, DateOnly through)
        {
            for (var date = from; date <= through; date = date.AddDays(1))
                if (!days.Contains(AppReportPeriod.Format(date))) return false;
            return true;
        }
        private void AddRate(string group, string name, bool qualifies)
        {
            var pair = _rates.GetValueOrDefault((group, name));
            _rates[(group, name)] = (pair.Count + (qualifies ? 1 : 0), pair.Population + 1);
        }
        private void AddValue(string group, Observed[] window)
        {
            foreach (var name in ValueEvents) AddRate(group, name, window.Any(item => item.Event.Name == name));
            AddRate(group, "Any meaningful action", window.Any(item => ValueEvents.Contains(item.Event.Name)));
        }
        private AppReportRow Create(string group, string label, long count, long? denominator)
            => new(group + "/" + label, label, JsonSerializer.Serialize(new
            {
                group,
                label,
                count,
                denominator,
                ratio = denominator > 0 ? (decimal?)count / denominator.Value : null,
                appVersion = version,
                appBuild = build,
                from = period.FromDay,
                through = period.ThroughDay,
                cutoff,
                reportingTimeZone = AppReportCatalog.Helsinki,
            }), Dimension: group, Amount: denominator > 0 ? (decimal)count / denominator.Value : count, Denominator: denominator,
                Unit: denominator > 0 ? "ratio" : null);

        private static bool IsOnboardingScreen(Observed item)
            => item.Event.Name == "$screen" && item.Event.Screen is { } screen && Steps.Contains(screen);
        private static bool IsScreen(Observed item, string name) => item.Event.Name == "$screen" && item.Event.Screen == name;
        private static bool IsStarter(Observed item) => item.Event.Name == "project created" && item.Event.Origin == "onboarding";
        private static string StepLabel(string value) => value["onboarding_".Length..];
        private static DateTimeOffset EndOfDay(DateOnly day)
            => TimeZoneInfo.ConvertTimeToUtc(day.AddDays(1).ToDateTime(TimeOnly.MinValue), Helsinki);
    }

    private static DateOnly HelsinkiDay(DateTimeOffset when) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(when, Helsinki).DateTime);
    private sealed record Observed(AppUsageEvent Event, DateTimeOffset Time)
    {
        public DateOnly Day => HelsinkiDay(Time);
    }
}
