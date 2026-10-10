using System;

namespace Numeris.Helpers;

/// <summary>
/// Jaksovertailun yksi totuus: muutos edelliseen jaksoon näytetään vain, kun molemmat jaksot ovat täydet.
/// </summary>
public static class PeriodComparison
{
    public static double PctChange(double previous, double current)
    {
        if (previous == 0.0)
        {
            return current > 0.0 ? 100.0 : 0.0;
        }
        return Math.Round(((current - previous) / previous) * 1000.0) / 10.0;
    }

    public static double? CompleteChange(double previous, double current, int previousDays, int currentDays, int days, bool completeSites = true)
        => completeSites && previousDays == days && currentDays == days && previous > 0
            ? PctChange(previous, current) : null;
}
