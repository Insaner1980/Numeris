using System.Collections.Generic;
using System.Linq;
using Dapper;
using Microsoft.Data.Sqlite;

namespace Numeris.Services.Database.Repositories;

internal static class SitePeriodCoverage
{
    internal static bool HasCompletePeriods(SqliteConnection connection, string table, string identity,
        string filter, object parameters, IEnumerable<string>? requiredSites = null)
#pragma warning disable S2077 // All callers supply code-owned table/column/filter fragments; domains and dates are bound in parameters.
    {
        var coverage = connection.Query<(string Site, bool Complete)>(
            $"""
            SELECT {identity} AS Site,
                   COUNT(DISTINCT CASE WHEN date >= @start THEN date END) = @days
                   AND COUNT(DISTINCT CASE WHEN date < @start THEN date END) = @days AS Complete
            FROM {table}
            WHERE date >= @prevStart AND date <= @end
              {filter}
            GROUP BY {identity}
            """, parameters).AsList();
        if (coverage.Count == 0 || coverage.Any(row => !row.Complete)) return false;
        var coveredSites = coverage.Select(row => row.Site).ToHashSet();
        return requiredSites is null || requiredSites.All(coveredSites.Contains);
    }
#pragma warning restore S2077
}
