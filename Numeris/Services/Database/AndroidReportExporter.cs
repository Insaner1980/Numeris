using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Numeris.Services.Secrets;
using Numeris.Services.Settings;

namespace Numeris.Services.Database;

public sealed class AndroidReportExporter(SqliteDatabase database)
{
    private static readonly string[] ReportTables =
    [
        "cloudflare_traffic", "cloudflare_countries", "cloudflare_pages", "cloudflare_status_codes",
        "web_analytics_sites", "web_analytics_daily", "web_analytics_referrers", "web_analytics_pages",
        "web_analytics_countries", "search_console", "search_devices", "search_page_queries", "sitemap_urls",
        "performance_urls", "crux_metric_points", "pagespeed_runs", "pagespeed_audits", "bing_sites",
        "bing_rank_traffic", "bing_query_stats", "bing_page_stats", "bing_raw_items", "uptime_checks"
    ];

    public async Task ExportAsync(string destination, char[] passphrase,
        CredentialVault? credentials = null, ShellSettings? settings = null, CancellationToken ct = default)
    {
        var directory = Path.Combine(Path.GetTempPath(), "Numeris-export-" + Guid.NewGuid().ToString("N"));
        var temporaryOutput = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        byte[]? payload = null;
        byte[]? encrypted = null;
        AndroidConnectionExport? configuration = null;
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(destination);
            if (passphrase.Length < 12) throw new ArgumentException("Use a passphrase of at least 12 characters.");
            Directory.CreateDirectory(directory);
            var snapshot = Path.Combine(directory, "numeris.db");
            var result = await Task.Run(() => database.ReadAsync(source =>
                CopyReports(source, snapshot, credentials, settings, ct), ct), ct);
            var counts = result.Counts;
            configuration = result.Configuration;
            ct.ThrowIfCancellationRequested();
            using (var archiveBytes = new MemoryStream())
            {
                using (var archive = new ZipArchive(archiveBytes, ZipArchiveMode.Create, leaveOpen: true))
                {
                    using (var output = archive.CreateEntry("numeris.db").Open())
                    using (var input = File.OpenRead(snapshot)) await input.CopyToAsync(output, ct);
                    WriteJson(archive, "manifest.json", new
                    {
                        exportVersion = 1,
                        windowsSchemaVersion = 11,
                        createdAt = DateTimeOffset.UtcNow.ToString("O"),
                        rowCounts = counts
                    });
                    WriteJson(archive, "settings.json", configuration?.Settings ?? new { });
                    WriteJson(archive, "secrets.json", (object?)configuration?.Secrets ?? new { });
                }
                payload = archiveBytes.ToArray();
                if (archiveBytes.TryGetBuffer(out var buffer)) CryptographicOperations.ZeroMemory(buffer.AsSpan());
            }
            encrypted = await Task.Run(() => Encrypt(payload, passphrase), ct);
            ct.ThrowIfCancellationRequested();
            await File.WriteAllBytesAsync(temporaryOutput, encrypted, ct);
            ct.ThrowIfCancellationRequested();
            File.Move(temporaryOutput, destination, overwrite: true);
        }
        finally
        {
            Array.Clear(passphrase);
            configuration?.Secrets.Clear();
            if (payload is not null) CryptographicOperations.ZeroMemory(payload);
            if (encrypted is not null) CryptographicOperations.ZeroMemory(encrypted);
            if (File.Exists(temporaryOutput)) File.Delete(temporaryOutput);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static (Dictionary<string, long> Counts, AndroidConnectionExport? Configuration) CopyReports(
        SqliteConnection source, string snapshot, CredentialVault? credentials, ShellSettings? settings, CancellationToken ct)
    {
        using var sourceTransaction = source.BeginTransaction();
        using (var version = source.CreateCommand())
        {
            version.Transaction = sourceTransaction;
            version.CommandText = "PRAGMA user_version";
            if (Convert.ToInt32(version.ExecuteScalar()) is not (11 or 12 or 13))
                throw new InvalidOperationException("Android export supports desktop schemas 11 through 13.");
        }
        using var target = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = snapshot,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString());
        target.Open();
        using var targetTransaction = target.BeginTransaction();
        var counts = new Dictionary<string, long>();
        foreach (var table in ReportTables)
        {
            ct.ThrowIfCancellationRequested();
            counts.Add(table, CopyTable(sourceTransaction, targetTransaction, table, ct));
        }
        using (var version = target.CreateCommand())
        {
            version.Transaction = targetTransaction;
            version.CommandText = "PRAGMA user_version=11";
            version.ExecuteNonQuery();
        }
        targetTransaction.Commit();
        var configuration = credentials is null ? null : AndroidConnectionExport.Read(source, sourceTransaction,
            credentials, settings ?? new ShellSettings());
        return (counts, configuration);
    }

    private static long CopyTable(SqliteTransaction sourceTransaction, SqliteTransaction targetTransaction,
        string table, CancellationToken ct)
    {
        using var schema = sourceTransaction.Connection!.CreateCommand();
        schema.Transaction = sourceTransaction;
        schema.CommandText = "SELECT sql FROM sqlite_master WHERE type='table' AND name=$table";
        schema.Parameters.AddWithValue("$table", table);
        using var create = targetTransaction.Connection!.CreateCommand();
        create.Transaction = targetTransaction;
        // Copy app-managed DDL for a fixed ReportTables entry; API values are bound separately below.
        // nosemgrep: csharp.lang.security.sqli.csharp-sqli.csharp-sqli
        create.CommandText = schema.ExecuteScalar() as string
            ?? throw new InvalidOperationException("The report schema is incomplete.");
        create.ExecuteNonQuery();
        using var select = sourceTransaction.Connection.CreateCommand();
        select.Transaction = sourceTransaction;
#pragma warning disable S2077 // The sole caller takes table from the private ReportTables allowlist; identifiers cannot be parameters.
        select.CommandText = $"SELECT * FROM \"{table}\"";
#pragma warning restore S2077
        using var rows = select.ExecuteReader();
        using var insert = targetTransaction.Connection.CreateCommand();
        insert.Transaction = targetTransaction;
#pragma warning disable S2077 // Only allowlisted table and generated parameter names enter SQL; all row values are bound below.
        insert.CommandText = $"INSERT INTO \"{table}\" VALUES ({string.Join(',', Enumerable.Range(0, rows.FieldCount).Select(i => "$p" + i))})";
#pragma warning restore S2077
        for (var i = 0; i < rows.FieldCount; i++) insert.Parameters.Add(new SqliteParameter("$p" + i, DBNull.Value));
        long count = 0;
        while (rows.Read())
        {
            ct.ThrowIfCancellationRequested();
            for (var i = 0; i < rows.FieldCount; i++)
            {
                var value = rows.GetValue(i);
                if (value is string text)
                    value = rows.GetName(i) switch
                    {
                        "raw_json" => NormalizeJson(RawJsonStoragePolicy.TrimRawJson(text), RawJsonStoragePolicy.MaxRawJsonChars),
                        "details_json" or "warnings_json" => NormalizeJson(RawJsonStoragePolicy.TrimDetailsJson(text), RawJsonStoragePolicy.MaxDetailsJsonChars),
                        _ => value
                    };
                insert.Parameters[i].Value = value;
            }
            insert.ExecuteNonQuery();
            count++;
        }
        return count;
    }

    private static void WriteJson(ZipArchive archive, string name, object value)
    {
        using var output = archive.CreateEntry(name).Open();
        JsonSerializer.Serialize(output, value);
    }

    private static string NormalizeJson(string? value, int maxChars)
    {
        var normalized = string.IsNullOrWhiteSpace(value) ? "{}"
            : value.Replace(RawJsonStoragePolicy.RedactedSecret, "[REDACTED]", StringComparison.Ordinal);
        if (normalized.Length <= maxChars) return normalized;
        var prefixLength = Math.Min(normalized.Length, maxChars - 512);
        while (true)
        {
            var bounded = JsonSerializer.Serialize(new
            {
                truncated = true,
                originalChars = normalized.Length,
                prefix = normalized[..prefixLength]
            });
            if (bounded.Length <= maxChars) return bounded;
            prefixLength /= 2;
        }
    }

    private static byte[] Encrypt(byte[] payload, char[] passphrase)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var passwordBytes = Encoding.UTF8.GetBytes(passphrase);
        var key = Rfc2898DeriveBytes.Pbkdf2(passwordBytes, salt, 600_000, HashAlgorithmName.SHA256, 32);
        try
        {
            byte[] header = [(byte)'N', (byte)'M', (byte)'R', (byte)'X', 1];
            var output = new byte[33 + payload.Length + 16];
            header.CopyTo(output, 0);
            salt.CopyTo(output, 5);
            nonce.CopyTo(output, 21);
            using var aes = new AesGcm(key, 16);
            aes.Encrypt(nonce, payload, output.AsSpan(33, payload.Length), output.AsSpan(33 + payload.Length, 16), header);
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
            CryptographicOperations.ZeroMemory(key);
        }
    }
}
