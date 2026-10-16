using Dapper;
using Microsoft.Data.Sqlite;

namespace Numeris.Services.Database.Repositories;

internal static class SitePeriodCoverage
{
    internal static bool HasCompletePeriods(SqliteConnection connection, string table, string identity,
        string filter, object parameters)
#pragma warning disable S2077 // All callers supply code-owned table/column/filter fragments; domains and dates are bound in parameters.
        => connection.ExecuteScalar<bool>(
            $"""
            SELECT COUNT(*) > 0 AND MIN(CurrentDays) = @days AND MIN(PreviousDays) = @days
            FROM (
                SELECT COUNT(DISTINCT CASE WHEN date >= @start THEN date END) AS CurrentDays,
                       COUNT(DISTINCT CASE WHEN date < @start THEN date END) AS PreviousDays
                FROM {table}
                WHERE date >= @prevStart AND date <= @end
                  {filter}
                GROUP BY {identity}
            )
            """, parameters);
#pragma warning restore S2077
}
