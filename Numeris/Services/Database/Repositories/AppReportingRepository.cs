using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using Numeris.Models.AppReporting;
using static Numeris.Services.Database.RawJsonStoragePolicy;

namespace Numeris.Services.Database.Repositories;

public sealed class AppReportingRepository(SqliteDatabase database)
{
    private const string ActiveRows = """
        FROM app_report_rows AS r
        INNER JOIN app_report_parts AS p USING(source, binding, report, scope)
        INNER JOIN app_report_bindings AS b ON b.source=r.source AND b.identity=r.binding
        WHERE r.source=@source AND r.report=@report AND p.active=r.generation
        AND (r.report<>'posthog.events' OR NOT EXISTS(
            SELECT 1 FROM app_report_rows AS duplicate
            INNER JOIN app_report_parts AS other USING(source, binding, report, scope)
            WHERE duplicate.source=r.source AND duplicate.binding=r.binding AND duplicate.report=r.report
                AND duplicate.row_id=r.row_id AND other.active=duplicate.generation AND duplicate.scope<r.scope))
        """;

    public async Task<AppReportBinding> SetBindingAsync(AppReportSource source, AppSourceConfiguration configuration,
        bool connected, string? epoch = null, CancellationToken ct = default)
    {
        var binding = CreateBinding(source, configuration, connected, epoch);
        await database.WriteTransactionAsync((connection, transaction) =>
        {
            var previous = ReadBinding(connection, source, transaction);
            if (previous is { Connected: true } && previous.Epoch != binding.Epoch)
                connection.Execute("INSERT OR IGNORE INTO app_report_vault_cleanup(source, account) VALUES(@source, @account)",
                    new { source = source.ToString(), account = previous.Epoch }, transaction);

            connection.Execute(InsertBinding + """

                ON CONFLICT(source) DO UPDATE SET identity=excluded.identity, epoch=excluded.epoch,
                    configuration=excluded.configuration, connected=excluded.connected;
                """, BindingParameters(binding), transaction);

            if (source == AppReportSource.Play && previous is not null && previous.Configuration.Bucket.Length == 0
                && configuration.Bucket.Length != 0)
            {
                // Only package-verified imports can exist in an empty-bucket monthly scope.
                connection.Execute("""
                    INSERT OR IGNORE INTO app_report_parts(source, binding, report, scope, active, outcome,
                        attempted, succeeded, from_day, through_day, revision)
                    SELECT source, @target, report, scope, active, 'Succeeded', succeeded, succeeded, from_day, through_day, revision
                    FROM app_report_parts WHERE source='Play' AND binding=@offline AND scope LIKE 'monthly:%' AND active IS NOT NULL;

                    INSERT OR IGNORE INTO app_report_rows(source, binding, report, scope, generation, row_id, day, timestamp,
                        title, dimension, subject, version, build, verification, metric, amount, denominator, unit, details, behavior)
                    SELECT r.source, @target, r.report, r.scope, r.generation, r.row_id, r.day, r.timestamp, r.title,
                        r.dimension, r.subject, r.version, r.build, r.verification, r.metric, r.amount, r.denominator, r.unit, r.details, r.behavior
                    FROM app_report_rows r JOIN app_report_parts p ON p.source=r.source AND p.report=r.report
                        AND p.scope=r.scope AND p.binding=@target AND p.active=r.generation
                    WHERE r.source='Play' AND r.binding=@offline AND r.scope LIKE 'monthly:%';

                    INSERT OR IGNORE INTO app_report_revisions(source, binding, report, scope, content_hash)
                    SELECT r.source, @target, r.report, r.scope, r.content_hash
                    FROM app_report_revisions r JOIN app_report_parts o USING(source, binding, report, scope)
                    JOIN app_report_parts p ON p.source=r.source AND p.report=r.report
                        AND p.scope=r.scope AND p.binding=@target AND p.active=o.active
                    WHERE r.source='Play' AND r.binding=@offline AND r.scope LIKE 'monthly:%';
                    """, new { offline = previous.Identity, target = binding.Identity }, transaction);
            }
        }, ct).ConfigureAwait(false);
        return binding;
    }

    public async Task<AppReportBinding> GetOrCreateBindingAsync(AppReportSource source, AppSourceConfiguration configuration,
        CancellationToken ct)
    {
        var binding = CreateBinding(source, configuration, false, null);
        await database.WriteTransactionAsync((connection, transaction) =>
        {
            var existing = ReadBinding(connection, source, transaction);
            if (existing is not null) binding = existing;
            else connection.Execute(InsertBinding, BindingParameters(binding), transaction);
        }, ct).ConfigureAwait(false);
        return binding;
    }

    private static AppReportBinding CreateBinding(AppReportSource source, AppSourceConfiguration configuration,
        bool connected, string? epoch)
    {
        var identifiers = source switch
        {
            AppReportSource.PostHog => new[] { configuration.Project },
            AppReportSource.Firebase => new[] { configuration.Project, configuration.AppId },
            AppReportSource.Play => new[] { configuration.Bucket },
            _ => throw new ArgumentOutOfRangeException(nameof(source)),
        };
        var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new[] { AppReportCatalog.Package, source.ToString() }.Concat(identifiers)))));
        return new(source, identity, epoch ?? Guid.NewGuid().ToString("N"), configuration, connected);
    }

    private const string InsertBinding = """
        INSERT INTO app_report_bindings(source, identity, epoch, package, configuration, connected)
        VALUES (@source, @Identity, @Epoch, @package, @configuration, @Connected)
        """;

    private static object BindingParameters(AppReportBinding binding) => new
    {
        source = binding.Source.ToString(), binding.Identity, binding.Epoch, binding.Connected,
        package = AppReportCatalog.Package, configuration = JsonSerializer.Serialize(binding.Configuration),
    };

    public Task<AppReportBinding?> GetBindingAsync(AppReportSource source, CancellationToken ct = default)
        => database.ReadAsync(connection => ReadBinding(connection, source), ct);

    private static AppReportBinding? ReadBinding(System.Data.IDbConnection connection, AppReportSource source,
        System.Data.IDbTransaction? transaction = null)
        => connection.QuerySingleOrDefault<BindingRow>("""
            SELECT identity, epoch, configuration, connected FROM app_report_bindings WHERE source=@source
            """, new { source = source.ToString() }, transaction) is { } row
            ? new AppReportBinding(source, row.Identity, row.Epoch,
                JsonSerializer.Deserialize<AppSourceConfiguration>(row.Configuration)!, row.Connected)
            : null;

    public Task<IReadOnlyList<string>> ReadVaultCleanupAsync(AppReportSource source, CancellationToken ct)
        => database.ReadAsync<IReadOnlyList<string>>(connection => connection.Query<string>(
            "SELECT account FROM app_report_vault_cleanup WHERE source=@source", new { source = source.ToString() }).AsList(), ct);

    public Task CompleteVaultCleanupAsync(AppReportSource source, string account)
        => database.WriteTransactionAsync((connection, transaction) => connection.Execute(
            "DELETE FROM app_report_vault_cleanup WHERE source=@source AND account=@account",
            new { source = source.ToString(), account }, transaction));

    public async Task<AppReportWrite> BeginAsync(AppReportBinding binding, string report, string scope,
        bool retainActiveRows = false, CancellationToken ct = default)
    {
        var write = new AppReportWrite(binding, report, scope, Guid.NewGuid().ToString("N"));
        await database.WriteTransactionAsync((connection, transaction) =>
        {
            var args = Parameters(write);
            args.Add("now", Now());
            var changed = connection.Execute("""
                INSERT INTO app_report_parts(source, binding, report, scope, staging, outcome, attempted)
                SELECT @source, @binding, @report, @scope, @generation, 'Running', @now FROM app_report_bindings
                WHERE source=@source AND identity=@binding AND epoch=@epoch
                ON CONFLICT(source, binding, report, scope) DO UPDATE SET staging=excluded.staging, cursor=NULL,
                    outcome='Running', attempted=excluded.attempted, message=NULL;
                """, args, transaction);
            EnsureCurrent(changed);
            connection.Execute("""
                DELETE FROM app_report_rows WHERE source=@source AND binding=@binding AND report=@report AND scope=@scope
                  AND generation<>COALESCE((SELECT active FROM app_report_parts
                    WHERE source=@source AND binding=@binding AND report=@report AND scope=@scope), '');
                """, args, transaction);
            if (retainActiveRows)
                connection.Execute("""
                    INSERT INTO app_report_rows(source, binding, report, scope, generation, row_id, day, timestamp,
                        title, dimension, subject, version, build, verification, metric, amount, denominator, unit, details, behavior)
                    SELECT r.source, r.binding, r.report, r.scope, @generation, r.row_id, r.day, r.timestamp, r.title,
                        r.dimension, r.subject, r.version, r.build, r.verification, r.metric, r.amount, r.denominator, r.unit, r.details, r.behavior
                    FROM app_report_rows r INNER JOIN app_report_parts p USING(source, binding, report, scope)
                    WHERE r.source=@source AND r.binding=@binding AND r.report=@report AND r.scope=@scope AND r.generation=p.active
                    """, args, transaction);
        }, ct).ConfigureAwait(false);
        return write;
    }

    public Task StageAsync(AppReportWrite write, IReadOnlyList<AppReportRow> rows, string? cursor,
        CancellationToken ct = default)
    {
        // Redact before taking the database gate.
        var batch = rows.Select(row =>
        {
            var args = Parameters(write);
            args.AddDynamicParams(new
            {
                row.Id,
                Title = RedactSecretText(row.Title),
                row.Day,
                row.Timestamp,
                Dimension = RedactOptionalSecretText(row.Dimension),
                Subject = RedactOptionalSecretText(row.Subject),
                Version = RedactOptionalSecretText(row.Version),
                Build = RedactOptionalSecretText(row.Build),
                row.Verification,
                Metric = RedactOptionalSecretText(row.Metric),
                Amount = row.Amount?.ToString(CultureInfo.InvariantCulture),
                row.Denominator,
                Unit = RedactOptionalSecretText(row.Unit),
                Details = TrimAppDetails(row.Details),
                Behavior = write.Report == AppReportCatalog.Events ? ReadBehaviorFields(row.Details) ?? "{}" : null,
            });
            return args;
        }).ToArray();
        return database.WriteTransactionAsync((connection, transaction) =>
        {
            var args = Parameters(write);
            args.Add("cursor", cursor);
            EnsureCurrent(connection.Execute($"UPDATE app_report_parts SET cursor=@cursor WHERE {StagingMatch}", args, transaction));
            connection.Execute("""
                INSERT OR REPLACE INTO app_report_rows(source, binding, report, scope, generation, row_id, day, timestamp,
                    title, dimension, subject, version, build, verification, metric, amount, denominator, unit, details, behavior)
                VALUES(@source, @binding, @report, @scope, @generation, @Id, @Day, @Timestamp, @Title, @Dimension,
                    @Subject, @Version, @Build, @Verification, @Metric, @Amount, @Denominator, @Unit, @Details, @Behavior)
                """, batch, transaction);
        }, ct);
    }

    public Task CompleteAsync(AppReportWrite write, string? fromDay, string? throughDay, string? revision = null,
        CancellationToken ct = default)
        => database.WriteTransactionAsync((connection, transaction) =>
        {
            var args = Parameters(write);
            args.AddDynamicParams(new { fromDay, throughDay, revision, now = Now() });
            EnsureCurrent(connection.Execute($"""
                UPDATE app_report_parts SET active=staging, staging=NULL, cursor=NULL, outcome='Succeeded',
                    succeeded=@now, from_day=@fromDay, through_day=@throughDay, revision=@revision, message=NULL
                WHERE {StagingMatch};
                """, args, transaction));
            if (revision is not null)
            {
                args.Add("digest", revision[(revision.LastIndexOf(':') + 1)..]);
                connection.Execute("""
                    INSERT OR IGNORE INTO app_report_revisions(source,binding,report,scope,content_hash)
                    VALUES(@source,@binding,@report,@scope,@digest)
                    """, args, transaction);
            }
            connection.Execute("""
                DELETE FROM app_report_rows WHERE source=@source AND binding=@binding AND report=@report
                    AND scope=@scope AND generation<>@generation;
                """, args, transaction);
        }, ct);

    public Task FailAsync(AppReportWrite write, AppReportOutcome outcome, string message)
        => database.WriteTransactionAsync((connection, transaction) =>
        {
            var args = Parameters(write);
            args.AddDynamicParams(new { outcome = outcome.ToString(), message });
            var changed = connection.Execute($"""
                UPDATE app_report_parts SET staging=NULL, cursor=NULL, outcome=@outcome, message=@message WHERE {StagingMatch};
                """, args, transaction);
            if (changed != 0)
                connection.Execute("""
                    DELETE FROM app_report_rows WHERE source=@source AND binding=@binding AND report=@report
                        AND scope=@scope AND generation=@generation;
                    """, args, transaction);
        });

    public Task ClearAttemptAsync(AppReportBinding binding, string report, string scope, CancellationToken ct)
        => database.WriteTransactionAsync((connection, transaction) => connection.Execute("""
            DELETE FROM app_report_parts WHERE source=@source AND binding=@identity AND report=@report AND scope=@scope
              AND active IS NULL AND EXISTS (SELECT 1 FROM app_report_bindings
                  WHERE source=@source AND identity=@identity AND epoch=@epoch)
            """, new { source = binding.Source.ToString(), identity = binding.Identity, epoch = binding.Epoch, report, scope }, transaction), ct);

    public Task<bool> HasFileRevisionAsync(AppReportBinding binding, string report, string scope, string digest, CancellationToken ct)
        => database.ReadAsync(connection => connection.ExecuteScalar<int>("""
            SELECT EXISTS(SELECT 1 FROM app_report_revisions WHERE source=@source AND binding=@identity
                AND report=@report AND scope=@scope AND content_hash=@digest)
            """, new { source = binding.Source.ToString(), identity = binding.Identity, report, scope, digest }) != 0, ct);

    public Task<IReadOnlyList<AppReportPart>> GetPartsAsync(AppReportSource source, string report,
        CancellationToken ct = default)
        => database.ReadAsync<IReadOnlyList<AppReportPart>>(connection => connection.Query<AppReportPart>("""
            SELECT p.scope AS Scope, p.outcome AS Outcome, p.attempted AS Attempted, p.succeeded AS Succeeded,
                p.from_day AS FromDay, p.through_day AS ThroughDay, p.message AS Message, p.revision AS Revision
            FROM app_report_parts AS p INNER JOIN app_report_bindings AS b ON b.source=p.source AND b.identity=p.binding
            WHERE p.source=@source AND p.report=@report ORDER BY p.attempted DESC, p.scope
            """, new { source = source.ToString(), report }).AsList(), ct);

    public Task<AppReportPage> ReadPageAsync(AppReport report, AppReportPeriod period, string search,
        AppReportPageOptions options = default, CancellationToken ct = default)
    {
        var count = Math.Clamp(options.Count ?? 50, 1, 200);
        return database.ReadAsync(connection =>
        {
            var rows = connection.Query<StoredRow>($"""
                SELECT r.row_id AS Id, r.scope AS Scope, r.day AS Day, r.timestamp AS Timestamp, r.title AS Title,
                    r.dimension AS Dimension, r.subject AS Subject, r.version AS Version, r.build AS Build,
                    r.verification AS Verification, r.metric AS Metric, r.amount AS Amount, r.denominator AS Denominator,
                    r.unit AS Unit, r.details AS Details
                {ActiveRows}
                AND (@intervalScope OR r.day IS NULL OR (r.day<=@through AND (@from IS NULL OR r.day>=@from)))
                AND (@search='' OR instr(lower(r.title),lower(@search))>0 OR instr(lower(r.details),lower(@search))>0)
                AND (@dimension IS NULL OR r.dimension=@dimension)
                AND (@scope IS NULL OR r.scope=@scope)
                AND (@afterId IS NULL OR
                    (@newestFirst AND (COALESCE(r.day,''),r.scope,r.row_id)<(@afterDay,@afterScope,@afterId))
                    OR (NOT @newestFirst AND (COALESCE(r.day,''),r.scope,r.row_id)>(@afterDay,@afterScope,@afterId)))
                ORDER BY
                    CASE WHEN @newestFirst THEN COALESCE(r.day,'') END DESC,
                    CASE WHEN @newestFirst THEN r.scope END DESC,
                    CASE WHEN @newestFirst THEN r.row_id END DESC,
                    CASE WHEN NOT @newestFirst THEN COALESCE(r.day,'') END,
                    CASE WHEN NOT @newestFirst THEN r.scope END,
                    CASE WHEN NOT @newestFirst THEN r.row_id END
                LIMIT @limit
                """, new
            {
                source = report.Source.ToString(),
                report = report.Key,
                from = period.FromDay,
                through = period.ThroughDay,
                search,
                dimension = options.Dimension,
                scope = options.Scope,
                intervalScope = report.Grain == AppReportGrain.Interval && options.Scope is not null,
                newestFirst = !options.OldestFirst,
                afterDay = options.After?.Day,
                afterScope = options.After?.Scope,
                afterId = options.After?.Id,
                limit = count + 1,
            }).AsList();
            var next = rows.Count > count ? new AppReportCursor(rows[count - 1].Day ?? "", rows[count - 1].Scope, rows[count - 1].Id) : null;
            return new AppReportPage(rows.Take(count).Select(row => row.ToModel()).ToArray(), next);
        }, ct);
    }

    public Task<IReadOnlyList<string>> ReadDimensionsAsync(AppReport report, CancellationToken ct = default)
        => database.ReadAsync<IReadOnlyList<string>>(connection => connection.Query<string>($"""
            SELECT DISTINCT r.dimension {ActiveRows} AND r.dimension IS NOT NULL ORDER BY r.dimension LIMIT 200
            """, new { source = report.Source.ToString(), report = report.Key }).Select(RedactSecretText).Distinct().ToArray(), ct);

    public Task<IReadOnlyList<(string Day, long Count)>> ReadDailyActivityAsync(AppReportPeriod period,
        string? version, string? build, CancellationToken ct = default)
        => database.ReadAsync<IReadOnlyList<(string Day, long Count)>>(connection => connection.Query<(string, long)>($"""
            SELECT r.day, COUNT(DISTINCT CASE WHEN r.title='app opened' THEN r.subject END)
            {ActiveRows}
            AND (@version IS NULL OR r.version=@version) AND (@build IS NULL OR r.build=@build) AND r.verification=0
            AND r.day<=@through AND (@from IS NULL OR r.day>=@from)
            GROUP BY r.day ORDER BY r.day
            """, new
        {
            source = AppReportSource.PostHog.ToString(),
            report = AppReportCatalog.Events,
            from = period.FromDay,
            through = period.ThroughDay,
            version,
            build
        }).AsList(), ct);

    public Task<(long Installations, long Projects, long Sessions)> ReadUsageAsync(AppReportPeriod period,
        string? version, string? build, CancellationToken ct = default)
        => database.ReadAsync(connection => connection.QuerySingle<(long, long, long)>($"""
            SELECT COUNT(DISTINCT CASE WHEN r.title='app opened' THEN r.subject END),
                   COUNT(DISTINCT CASE WHEN r.title='project created' THEN r.row_id END),
                   COUNT(DISTINCT CASE WHEN r.title='work session saved' THEN r.row_id END)
            {ActiveRows} AND r.verification=0 AND (@version IS NULL OR r.version=@version) AND (@build IS NULL OR r.build=@build)
                AND r.day<=@through AND (@from IS NULL OR r.day>=@from)
            """, new
        {
            source = AppReportSource.PostHog.ToString(),
            report = AppReportCatalog.Events,
            from = period.FromDay,
            through = period.ThroughDay,
            version,
            build
        }), ct);

    public Task<IReadOnlyList<(string Event, long Count)>> ReadTopEventsAsync(AppReportPeriod period, CancellationToken ct)
        => database.ReadAsync<IReadOnlyList<(string Event, long Count)>>(connection => connection.Query<(string, long)>($"""
            SELECT r.title, COUNT(*)
            {ActiveRows} AND r.verification=0 AND r.title NOT LIKE '$%'
            AND r.day<=@through AND (@from IS NULL OR r.day>=@from)
            GROUP BY r.title ORDER BY COUNT(*) DESC, r.title LIMIT 5
            """, new
        {
            source = AppReportSource.PostHog.ToString(),
            report = AppReportCatalog.Events,
            from = period.FromDay,
            through = period.ThroughDay
        }).AsList(), ct);

    public Task<IReadOnlyList<AppUsageEvent>> ReadBehaviorAsync(string version, string build, string through, CancellationToken ct)
        => database.ReadAsync<IReadOnlyList<AppUsageEvent>>(connection => connection.Query<AppUsageEvent>($"""
            SELECT r.row_id AS Id, r.subject AS Installation, r.title AS Name, r.timestamp AS Timestamp,
                CAST(json_extract(COALESCE(r.behavior, r.details), '$.properties."$screen_name"') AS TEXT) AS Screen,
                CAST(json_extract(COALESCE(r.behavior, r.details), '$.properties.source') AS TEXT) AS Origin,
                CAST(json_extract(COALESCE(r.behavior, r.details), '$.properties.path') AS TEXT) AS Path,
                CAST(json_extract(COALESCE(r.behavior, r.details), '$.properties.reason') AS TEXT) AS Reason
            {ActiveRows} AND r.subject IS NOT NULL AND r.subject<>'' AND r.timestamp IS NOT NULL
                AND r.verification=0 AND r.version=@version AND r.build=@build AND r.day<=@through
                AND (r.title IN ('$screen','app opened','project created','calculator result shown','work session saved',
                    'onboarding completed','onboarding demo used','onboarding skipped',
                    'project creation submitted','project creation failed') OR r.title LIKE 'pdf import %'
                    OR r.title LIKE 'backup export %' OR r.title LIKE 'backup restore %')
            ORDER BY r.subject, r.timestamp, r.row_id
            """, new { source = AppReportSource.PostHog.ToString(), report = AppReportCatalog.Events, version, build, through }).AsList(), ct);

    private static string? ReadBehaviorFields(string details)
    {
        try
        {
            using var document = JsonDocument.Parse(details);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("properties", out var properties)
                || properties.ValueKind != JsonValueKind.Object) return null;
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var key in new[] { "$screen_name", "source", "path", "reason" })
                if (properties.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String
                    && item.GetString() is { Length: <= 256 } value)
                    fields.Add(key, RedactSecretText(value));
            return JsonSerializer.Serialize(new { properties = fields });
        }
        catch (JsonException) { return null; }
    }

    public Task<StoreListingTotals?> ReadStoreTotalsAsync(AppReportPeriod period, CancellationToken ct)
        => database.ReadAsync(connection => connection.Query<StoreListingTotals>($"""
            SELECT SUM(CASE WHEN lower(r.metric)='store listing visitors' THEN CAST(r.amount AS INTEGER) END) AS Visitors,
                   SUM(CASE WHEN lower(r.metric)='store listing acquisitions' THEN CAST(r.amount AS INTEGER) END) AS Acquisitions,
                   MAX(r.day) AS ThroughDay
            {ActiveRows}
            AND r.dimension LIKE 'country / %' AND r.amount IS NOT NULL
            AND lower(r.metric) IN ('store listing visitors','store listing acquisitions')
            AND r.day<=@through AND (@from IS NULL OR r.day>=@from)
            HAVING COUNT(*)>0
            """, new
        {
            source = AppReportSource.Play.ToString(),
            report = AppReportCatalog.StorePerformance,
            from = period.FromDay,
            through = period.ThroughDay
        }).SingleOrDefault(), ct);

    public Task<IReadOnlyList<StoreListingDay>> ReadStoreDaysAsync(AppReportPeriod period, CancellationToken ct)
        => database.ReadAsync<IReadOnlyList<StoreListingDay>>(connection => connection.Query<StoreListingDay>($"""
            SELECT r.day AS Day,
                SUM(CASE WHEN lower(r.metric)='store listing visitors' THEN CAST(r.amount AS INTEGER) END) AS Visitors,
                SUM(CASE WHEN lower(r.metric)='store listing acquisitions' THEN CAST(r.amount AS INTEGER) END) AS Acquisitions
            {ActiveRows}
            AND r.dimension LIKE 'country / %' AND r.amount IS NOT NULL
            AND lower(r.metric) IN ('store listing visitors','store listing acquisitions')
            AND r.day<=@through AND (@from IS NULL OR r.day>=@from)
            GROUP BY r.day ORDER BY r.day
            """, new
        {
            source = AppReportSource.Play.ToString(),
            report = AppReportCatalog.StorePerformance,
            from = period.FromDay,
            through = period.ThroughDay
        }).AsList(), ct);

    public Task<IReadOnlyList<ReviewRatingCount>> ReadReviewRatingsAsync(AppReportPeriod period, CancellationToken ct)
        => database.ReadAsync<IReadOnlyList<ReviewRatingCount>>(connection => connection.Query<ReviewRatingCount>("""
            SELECT r.report AS Report, CAST(r.amount AS INTEGER) AS Stars, COUNT(DISTINCT r.row_id) AS Count
            FROM app_report_rows AS r
            INNER JOIN app_report_parts AS p USING(source, binding, report, scope)
            INNER JOIN app_report_bindings AS b ON b.source=r.source AND b.identity=r.binding
            WHERE r.source='Play' AND r.report IN ('play.reviews','play.reviews.history') AND p.active=r.generation
            AND r.metric='rating' AND CAST(r.amount AS REAL) IN (1,2,3,4,5)
            AND r.day<=@through AND (@from IS NULL OR r.day>=@from)
            GROUP BY r.report, CAST(r.amount AS INTEGER)
            """, new { from = period.FromDay, through = period.ThroughDay }).AsList(), ct);

    public Task<CrashSessionHeadline?> ReadCrashHeadlineAsync(string scope, CancellationToken ct)
        => database.ReadAsync(connection => connection.Query<CrashSessionHeadline>("""
            SELECT r.report AS Report, r.amount AS Rate, r.denominator AS Population,
                p.from_day AS FromDay, p.through_day AS ThroughDay
            FROM app_report_rows AS r
            INNER JOIN app_report_parts AS p USING(source, binding, report, scope)
            INNER JOIN app_report_bindings AS b ON b.source=r.source AND b.identity=r.binding
            WHERE r.source='Firebase' AND p.active=r.generation AND r.scope=@scope
                AND r.metric='crashFreeSessionsPercentage' AND r.dimension IS NULL AND r.denominator>0 AND r.amount IS NOT NULL
            ORDER BY p.succeeded DESC, r.report, r.row_id LIMIT 1
            """, new { scope }).SingleOrDefault(), ct);

    public Task<IReadOnlyList<(string Day, double Rate)>> ReadCrashTrendAsync(string report, string scope, CancellationToken ct)
        => database.ReadAsync<IReadOnlyList<(string Day, double Rate)>>(connection => connection.Query<(string, double)>($"""
            SELECT r.day, CAST(r.amount AS REAL)
            {ActiveRows} AND r.scope=@scope AND r.metric='crashFreeSessionsPercentage'
            AND r.dimension IS NULL AND r.denominator>0 AND r.amount IS NOT NULL
            AND r.day BETWEEN p.from_day AND p.through_day
            ORDER BY r.day
            """, new { source = AppReportSource.Firebase.ToString(), report, scope = "daily:" + scope }).AsList(), ct);

    public Task<IReadOnlyList<CrashGroupHeadline>> ReadCrashGroupsAsync(string scope, CancellationToken ct)
        => database.ReadAsync<IReadOnlyList<CrashGroupHeadline>>(connection => connection.Query<CrashGroupHeadline>("""
            SELECT r.title AS Title, CAST(r.amount AS INTEGER) AS Events, r.report AS Report,
                (SELECT CAST(users.amount AS INTEGER) FROM app_report_rows AS users
                 WHERE users.source=r.source AND users.binding=r.binding AND users.report=r.report
                 AND users.scope=r.scope AND users.generation=r.generation AND users.dimension='issue'
                 AND users.metric='impactedUsersCount' AND users.timestamp IS r.timestamp
                 AND json_extract(users.details, '$.group')=json_extract(r.details, '$.group')
                 LIMIT 1) AS AffectedUsers
            FROM app_report_rows AS r
            INNER JOIN app_report_parts AS p USING(source, binding, report, scope)
            INNER JOIN app_report_bindings AS b ON b.source=r.source AND b.identity=r.binding
            WHERE r.source='Firebase' AND p.active=r.generation AND r.scope=@scope
                AND r.report='firebase.crashlytics.report.topIssues' AND r.metric='eventsCount'
                AND r.dimension='issue' AND r.amount IS NOT NULL
            ORDER BY CAST(r.amount AS INTEGER) DESC, r.row_id LIMIT 5
            """, new { scope }).AsList(), ct);

    private const string StagingMatch = """
        source=@source AND binding=@binding AND report=@report AND scope=@scope AND staging=@generation
        AND EXISTS(SELECT 1 FROM app_report_bindings WHERE source=@source AND identity=@binding AND epoch=@epoch)
        """;

    private static DynamicParameters Parameters(AppReportWrite write) => new(new
    {
        source = write.Binding.Source.ToString(),
        binding = write.Binding.Identity,
        epoch = write.Binding.Epoch,
        report = write.Report,
        scope = write.Scope,
        generation = write.Generation,
    });

    private static void EnsureCurrent(int affected)
    {
        if (affected != 1) throw new OperationCanceledException("The report source changed during the operation.");
    }

    private static string Now() => DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

    internal sealed class BindingRow
    {
        public string Identity { get; set; } = "";
        public string Epoch { get; set; } = "";
        public string Configuration { get; set; } = "";
        public bool Connected { get; set; }
    }
    internal sealed class StoredRow
    {
        public string Id { get; set; } = "";
        public string Scope { get; set; } = "";
        public string Title { get; set; } = "";
        public string Details { get; set; } = "";
        public string? Day { get; set; }
        public string? Timestamp { get; set; }
        public string? Dimension { get; set; }
        public string? Subject { get; set; }
        public string? Version { get; set; }
        public string? Build { get; set; }
        public bool Verification { get; set; }
        public string? Metric { get; set; }
        public string? Amount { get; set; }
        public long? Denominator { get; set; }
        public string? Unit { get; set; }

        public AppReportRow ToModel() => new(Id, RedactSecretText(Title), TrimAppDetails(Details), Day, Timestamp,
            RedactOptionalSecretText(Dimension), RedactOptionalSecretText(Subject), RedactOptionalSecretText(Version),
            RedactOptionalSecretText(Build), Verification, RedactOptionalSecretText(Metric),
            decimal.TryParse(Amount, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : null,
            Denominator, RedactOptionalSecretText(Unit));
    }
}
