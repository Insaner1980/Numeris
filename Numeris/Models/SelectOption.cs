using System;
using System.Collections.Generic;
using System.Linq;
using Numeris.Helpers;

namespace Numeris.Models;

/// <summary>Suodatin- ja lajitteluvalinta: tallennettava arvo erikseen käyttäjälle näkyvästä nimestä.</summary>
public sealed record SelectOption(string Value, string Label)
{
    public override string ToString() => Label;

    public static readonly IReadOnlyList<SelectOption> QuerySorts =
        new[] { "clicks", "impressions", "ctr", "position" }
            .Select(value => new SelectOption(value, "Sort: " + DisplayFormat.SortLabel(value)))
            .ToArray();

    public static readonly IReadOnlyList<SelectOption> CruxMetrics =
        new[] { "largest_contentful_paint", "interaction_to_next_paint", "cumulative_layout_shift" }
            .Select(value => new SelectOption(value, DisplayFormat.MetricName(value)))
            .ToArray();

    public static readonly IReadOnlyList<SelectOption> FormFactors =
        new[] { "PHONE", "DESKTOP", "TABLET", "ALL" }
            .Select(value => new SelectOption(value, DisplayFormat.DeviceLabel(value)))
            .ToArray();

    public static SelectOption? Find(IEnumerable<SelectOption> options, string value)
        => options.FirstOrDefault(option => string.Equals(option.Value, value, StringComparison.Ordinal));
}
