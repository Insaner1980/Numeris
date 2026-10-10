using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Numeris.Helpers;

/// <summary>
/// Päiväsarjojen aikajana: puuttuvat päivät täytetään, jotta kaavion akseli etenee tasaisesti
/// eikä harva data näytä virheellisesti tiheältä.
/// </summary>
public static class DateSeries
{
    private const string IsoDateFormat = "yyyy-MM-dd";

    /// <summary>Jatkuva päivälista datan ensimmäisestä viimeiseen päivään.</summary>
    public static string[] ContinuousDates(IEnumerable<string> isoDates)
    {
        var parsed = isoDates
            .Select(value => DateOnly.TryParseExact(value, IsoDateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : (DateOnly?)null)
            .Where(date => date.HasValue)
            .Select(date => date!.Value)
            .Distinct()
            .ToArray();
        if (parsed.Length == 0) return Array.Empty<string>();

        var first = parsed.Min();
        var last = parsed.Max();
        var days = last.DayNumber - first.DayNumber + 1;
        return Enumerable.Range(0, days)
            .Select(offset => first.AddDays(offset).ToString(IsoDateFormat, CultureInfo.InvariantCulture))
            .ToArray();
    }

    /// <summary>Samat päivät siirrettynä; vertailujakson arvot kohdistetaan näin nykyisen jakson aikajanalle.</summary>
    public static string[] ShiftDays(IEnumerable<string> isoDates, int days)
        => isoDates
            .Select(value => DateOnly.ParseExact(value, IsoDateFormat, CultureInfo.InvariantCulture).AddDays(days).ToString(IsoDateFormat, CultureInfo.InvariantCulture))
            .ToArray();

    public static string[] Labels(IEnumerable<string> isoDates) => isoDates.Select(DisplayFormat.ShortDate).ToArray();

    /// <summary>Arvot aikajanalle; puuttuva päivä on null (aukko), ei keksitty nolla.</summary>
    public static T?[] Align<T>(IReadOnlyList<string> dates, IReadOnlyDictionary<string, T> values) where T : struct
        => dates.Select(date => values.TryGetValue(date, out var value) ? value : (T?)null).ToArray();

    public static Dictionary<string, long> SumByDate<TRow>(IEnumerable<TRow> rows, Func<TRow, string> date, Func<TRow, long> value)
        => rows.GroupBy(date).ToDictionary(group => group.Key, group => group.Sum(value));

    /// <summary>Viimeisin päivä, jolla on mitattu arvo; kaavion korostus kohdistuu aina siihen.</summary>
    public static int? LatestIndex<T>(IReadOnlyList<T?> values) where T : struct
    {
        for (var index = values.Count - 1; index >= 0; index--)
        {
            if (values[index].HasValue) return index;
        }
        return null;
    }

    public static double[] Trend<T>(IEnumerable<T?> values) where T : struct, IConvertible
        => values.Where(value => value.HasValue).Select(value => Convert.ToDouble(value!.Value, CultureInfo.InvariantCulture)).ToArray();
}
