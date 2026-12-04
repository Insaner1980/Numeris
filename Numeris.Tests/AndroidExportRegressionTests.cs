using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using Dapper;
using Microsoft.Data.Sqlite;
using Numeris.Services.Database;
using Numeris.Models.AppReporting;
using Numeris.Services.Database.Repositories;
using Numeris.Services.Settings;

internal static class AndroidExportRegressionTests
{
    private static readonly string[] ExpectedArchiveEntries = ["manifest.json", "numeris.db", "secrets.json", "settings.json"];

    public static void Run(string? fixtureDestination)
    {
        var directory = Path.Combine(Path.GetTempPath(), "Numeris-export-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        using var database = (SqliteDatabase)typeof(DatabaseReviewRegressionTests)
            .GetMethod("CreateDatabase", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null)!;
        try
        {
            database.WriteAsync(c => c.Execute("""
                DELETE FROM performance_urls;
                DELETE FROM bing_sites;
                INSERT INTO connections(id,source,status,config) VALUES ('synthetic','cloudflare','configured','{"token":"synthetic-private-secret"}');
                INSERT INTO cloudflare_traffic(domain,date,pageviews,unique_visitors,requests,fetched_at)
                VALUES('fixture.com','2026-10-10',20,11,30,'2026-10-11T00:00:00Z');
                INSERT INTO search_console(id,site_url,date,kind,query,page,clicks,impressions,ctr,position,fetched_at)
                VALUES(1,'https://fixture.com/','2026-10-10','page','','https://fixture.com/article/',7,100,0.07,4,'2026-10-11T00:00:00Z');
                INSERT INTO performance_urls(id,url,origin,source,enabled,created_at)
                VALUES(1,'https://fixture.com/article/','https://fixture.com','manual',1,'2026-10-11T00:00:00Z');
                INSERT INTO bing_rank_traffic(site_url,date,clicks,impressions,raw_json,fetched_at)
                VALUES('https://fixture.com/','2026-10-10',3,90,'{"access_token":"synthetic-private-secret","Clicks":3}','2026-10-11T00:00:00Z');
                """)).GetAwaiter().GetResult();
            database.WriteAsync(c => c.Execute("UPDATE bing_rank_traffic SET raw_json=@raw",
                new { raw = JsonSerializer.Serialize(new { access_token = "synthetic-private-secret", escaped = new string('\\', 160_000) }) }))
                .GetAwaiter().GetResult();
            var mobile = new AppReportingRepository(database);
            var app = mobile.SetBindingAsync(AppReportSource.Firebase, new(Project: "app-only-fixture"), true).GetAwaiter().GetResult();
            var write = mobile.BeginAsync(app, "app-only-report", "snapshot").GetAwaiter().GetResult();
            mobile.StageAsync(write, [new("app-only-row", "app-only-title", "{}")], null).GetAwaiter().GetResult();
            mobile.CompleteAsync(write, null, null).GetAwaiter().GetResult();
            var destination = Path.Combine(directory, "reports.nmrx");
            var exporter = new AndroidReportExporter(database);
            var phrase = "synthetic fixture pässphrase".ToCharArray();
            exporter.ExportAsync(destination, phrase).GetAwaiter().GetResult();
            Require(phrase.All(c => c == '\0'), "The export must erase the supplied passphrase buffer");
            var encrypted = File.ReadAllBytes(destination);
            var decrypted = Decrypt(encrypted, "synthetic fixture pässphrase");
            using (var archive = new ZipArchive(new MemoryStream(decrypted), ZipArchiveMode.Read))
            {
                Require(archive.Entries.Select(e => e.FullName).Order().SequenceEqual(
                    ExpectedArchiveEntries), "Only supported archive entries may be exported");
                using var manifest = JsonDocument.Parse(archive.GetEntry("manifest.json")!.Open());
                Require(manifest.RootElement.GetProperty("rowCounts").EnumerateObject().Count() == 23
                    && manifest.RootElement.GetProperty("windowsSchemaVersion").GetInt32() == 11,
                    "The manifest must describe all 23 supported schema-11 report tables");
                using var secrets = new StreamReader(archive.GetEntry("secrets.json")!.Open());
                Require(secrets.ReadToEnd() == "{}", "Desktop credentials must not be exported");
                archive.GetEntry("numeris.db")!.ExtractToFile(Path.Combine(directory, "snapshot.db"));
            }
            using (var snapshot = new SqliteConnection($"Data Source={Path.Combine(directory, "snapshot.db")};Mode=ReadOnly;Pooling=False"))
            {
                snapshot.Open();
                var boundedRaw = snapshot.ExecuteScalar<string>("SELECT raw_json FROM bing_rank_traffic")!;
                using var validRaw = JsonDocument.Parse(boundedRaw);
                Require(boundedRaw.Length <= RawJsonStoragePolicy.MaxRawJsonChars,
                    "Escaped raw JSON must remain valid and within the Android character limit after serialization");
                Require(snapshot.ExecuteScalar<long>("SELECT COUNT(*) FROM sqlite_master WHERE name='connections'") == 0,
                    "The snapshot must never contain connection configuration");
                Require(snapshot.ExecuteScalar<long>("SELECT COUNT(*) FROM sqlite_master WHERE name LIKE 'app_report_%'") == 0,
                    "App reporting data and bindings must stay out of Android snapshots");
                Require(snapshot.ExecuteScalar<long>("SELECT unique_visitors FROM cloudflare_traffic") == 11
                    && snapshot.ExecuteScalar<string>("SELECT raw_json FROM bing_rank_traffic")!.Contains("[REDACTED]", StringComparison.Ordinal)
                    && !Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(directory, "snapshot.db"))).Contains("synthetic-private-secret", StringComparison.Ordinal),
                    "Report values must be retained and secret-bearing raw data redacted");
            }
            Require(database.ReadAsync(c => c.ExecuteScalar<string>("SELECT config FROM connections WHERE id='synthetic'")).Result!
                .Contains("synthetic-private-secret", StringComparison.Ordinal), "Export must not mutate source configuration");
            encrypted[^1] ^= 1;
            try { Decrypt(encrypted, "synthetic fixture pässphrase"); throw new InvalidOperationException("Tampered export was accepted"); }
            catch (CryptographicException) { }
            var before = File.ReadAllBytes(destination);
            var cancelledPhrase = "synthetic fixture pässphrase".ToCharArray();
            try { exporter.ExportAsync(destination, cancelledPhrase, ct: new CancellationToken(true)).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
            Require(before.SequenceEqual(File.ReadAllBytes(destination)) && cancelledPhrase.All(c => c == '\0'),
                "Cancellation must preserve an existing encrypted destination and clear the passphrase");
            if (fixtureDestination is not null) File.Copy(destination, fixtureDestination, overwrite: true);
            database.WriteAsync(c => c.Execute("UPDATE connections SET config=@config WHERE id='synthetic'",
                new { config = "{\"domain\":\"fixture.com\",\"zoneId\":\"synthetic_zone\"}" })).GetAwaiter().GetResult();
            var fullDestination = Path.Combine(directory, "connections.nmrx");
            exporter.ExportAsync(fullDestination, "synthetic fixture pässphrase".ToCharArray(),
                credentials: CredentialVaultRegressionTests.CreateVault((_, _) => "synthetic-import-api-key"),
                settings: new ShellSettings { SelectedDomain = "fixture.com", SelectedPeriod = Numeris.Models.Period.Last30Days, LastPage = "bing" })
                .GetAwaiter().GetResult();
            using (var archive = new ZipArchive(new MemoryStream(Decrypt(File.ReadAllBytes(fullDestination), "synthetic fixture pässphrase")), ZipArchiveMode.Read))
            {
                using var settings = JsonDocument.Parse(archive.GetEntry("settings.json")!.Open());
                using var secrets = JsonDocument.Parse(archive.GetEntry("secrets.json")!.Open());
                Require(settings.RootElement.GetProperty("connections").GetArrayLength() > 0
                    && settings.RootElement.GetProperty("selectedPeriod").GetString() == "Last30Days"
                    && secrets.RootElement.GetProperty("cloudflare:cloudflare:fixture.com:api_token").GetString() == "synthetic-import-api-key",
                    "Opt-in configuration export must translate metadata and include only Android-compatible API credentials");
                Require(!settings.RootElement.GetRawText().Contains("app-only", StringComparison.Ordinal)
                    && !secrets.RootElement.GetRawText().Contains("Firebase", StringComparison.OrdinalIgnoreCase),
                    "Opt-in transfer must omit mobile configuration and credentials");
            }
            if (fixtureDestination is not null) File.Copy(fullDestination,
                Path.Combine(Path.GetDirectoryName(fixtureDestination)!, "windows-connections.nmrx"), overwrite: true);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static byte[] Decrypt(byte[] bytes, string passphrase)
    {
        var key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(passphrase), bytes.AsSpan(5, 16), 600_000, HashAlgorithmName.SHA256, 32);
        try
        {
            var payload = new byte[bytes.Length - 49];
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(bytes.AsSpan(21, 12), bytes.AsSpan(33, payload.Length), bytes.AsSpan(33 + payload.Length, 16), payload, bytes.AsSpan(0, 5));
            return payload;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
