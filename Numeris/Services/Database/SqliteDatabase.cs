using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Numeris.Helpers;

namespace Numeris.Services.Database;

public sealed partial class SqliteDatabase : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;

    public SqliteDatabase()
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = AppPaths.DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            ForeignKeys = true
        }.ToString();

        _connection = new SqliteConnection(connectionString);
        _connection.Open();
        Migrations.RunAll(_connection);
    }

    public async Task<T> ReadAsync<T>(Func<SqliteConnection, T> work, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return work(_connection);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task WriteAsync(Action<SqliteConnection> work, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            work(_connection);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<T> WriteAsync<T>(Func<SqliteConnection, T> work, CancellationToken ct = default)
        => ReadAsync(work, ct);

    public async Task WriteTransactionAsync(Action<SqliteConnection, SqliteTransaction> work, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var transaction = (SqliteTransaction)await _connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            try
            {
                work(_connection, transaction);
                await transaction.CommitAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public void ClearAllData()
    {
        _gate.Wait();
        try
        {
            using var transaction = _connection.BeginTransaction();
            using var cmd = _connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = """
                DELETE FROM cloudflare_traffic;
                DELETE FROM cloudflare_countries;
                DELETE FROM cloudflare_pages;
                DELETE FROM cloudflare_status_codes;
                DELETE FROM search_console;
                DELETE FROM search_devices;
                DELETE FROM search_page_queries;
                DELETE FROM sitemap_urls;
                DELETE FROM play_installs;
                DELETE FROM play_ratings;
                DELETE FROM play_revenue;
                DELETE FROM play_crashes;
                DELETE FROM web_analytics_daily;
                DELETE FROM web_analytics_referrers;
                DELETE FROM web_analytics_pages;
                DELETE FROM web_analytics_countries;
                DELETE FROM web_analytics_sites;
                DELETE FROM uptime_checks;
                DELETE FROM crux_metric_points;
                DELETE FROM pagespeed_runs;
                DELETE FROM pagespeed_audits;
                DELETE FROM bing_rank_traffic;
                DELETE FROM bing_query_stats;
                DELETE FROM bing_page_stats;
                DELETE FROM bing_raw_items;
                DELETE FROM app_report_parts;
                INSERT OR IGNORE INTO app_report_vault_cleanup(source, account)
                SELECT source, epoch FROM app_report_bindings WHERE connected=1;
                UPDATE app_report_bindings SET connected = 0, epoch = lower(hex(randomblob(16)));
                UPDATE connections SET status = 'disconnected', last_sync = NULL;
                """;
            cmd.ExecuteNonQuery();
            transaction.Commit();
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _connection.Dispose();
        _gate.Dispose();
    }
}
