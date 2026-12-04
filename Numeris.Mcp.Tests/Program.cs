using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Numeris.Mcp;

var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));
var evidence = Path.Combine(root, "reports", "numeris-mcp");
var fixtureDirectory = Path.GetFullPath(Path.Combine(evidence, "test-" + Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(fixtureDirectory);
var databasePath = Path.Combine(fixtureDirectory, "fixture.db");
var serverDll = args.Length == 1 ? Path.GetFullPath(args[0]) : Path.Combine(root, "Numeris.Mcp", "bin", "Release", "net8.0", "Numeris.Mcp.dll");
var passed = 0;
try
{
    using (var setup = new SqliteConnection($"Data Source={databasePath};Pooling=False"))
    {
        setup.Open();
        var migrationSource = File.ReadAllText(Path.Combine(root, "Numeris", "Services", "Database", "Migrations.cs"));
        var match = Regex.Match(migrationSource, "private const string SchemaSql = \"\"\"(.*?)\"\"\";", RegexOptions.Singleline);
        Assert(match.Success, "Current application schema must be found.");
        Execute(setup, match.Groups[1].Value);
        Execute(setup, "PRAGMA user_version=11;");
        Execute(setup, """
            INSERT INTO connections VALUES ('secret', 'cloudflare', 'connected', 'SECRET_SENTINEL', '2026-10-10');
            INSERT INTO cloudflare_traffic (domain,date,unique_visitors,fetched_at) VALUES
                ('example.com','2026-10-08',10,'2026-10-11T10:00:00Z'),
                ('example.com','2026-10-10',20,'2026-10-11T10:00:00Z'),
                ('other.com','2026-10-10',999,'2026-10-11T10:00:00Z');
            INSERT INTO web_analytics_daily (domain,date,visits,page_views,fetched_at)
                VALUES ('example.com','2026-10-10',12,15,'2026-10-11');
            INSERT INTO web_analytics_pages (domain,date,path,page_views) VALUES
                ('example.com','2026-10-10','/guide?token=SECRET_SENTINEL',15);
            INSERT INTO search_console (site_url,date,kind,query,page,clicks,impressions,ctr,position,fetched_at) VALUES
                ('example.com','2026-10-10','daily','','',5,100,0.05,4,'2026-10-11'),
                ('example.com','2026-10-10','query','knitting','',3,50,0.06,3,'2026-10-11'),
                ('example.com','2026-10-10','page','','https://example.com/guide?token=SECRET_SENTINEL',4,60,0.0667,2,'2026-10-11'),
                ('sc-domain:other.com','2026-10-10','daily','','',88,900,0.1,1,'2026-10-11');
            INSERT INTO bing_rank_traffic VALUES ('https://example.com/section/','2026-10-10',NULL,7,'SECRET_SENTINEL','2026-10-11');
            INSERT INTO bing_query_stats VALUES ('https://example.com/','query','2026-10-10',2,20,1,2,'SECRET_SENTINEL','2026-10-11');
            INSERT INTO bing_page_stats VALUES ('https://example.com/','https://example.com/guide/','2026-10-10',2,20,'SECRET_SENTINEL','2026-10-11');
            INSERT INTO pagespeed_runs (url,strategy,analysis_utc,performance_score,raw_json,fetched_at)
                VALUES ('https://example.com/guide?token=SECRET_SENTINEL','mobile','2026-10-10T12:00:00Z',0.82,'SECRET_SENTINEL','2026-10-11');
            INSERT INTO pagespeed_audits (url,strategy,analysis_utc,audit_id,title,score,numeric_value,numeric_unit,details_json)
                VALUES ('https://example.com/guide/','mobile','2026-10-10T12:00:00Z','lcp','LCP',0.8,2200,'millisecond','SECRET_SENTINEL');
            INSERT INTO crux_metric_points (target_type,target,form_factor,collection_start,collection_end,metric,p75,raw_json,fetched_at)
                VALUES ('url','https://example.com/guide/','PHONE','2026-09-13','2026-10-10','largest_contentful_paint',2400,'SECRET_SENTINEL','2026-10-11');
            INSERT INTO sitemap_urls (domain,url,discovered_at,last_seen_at)
                VALUES ('example.com','https://example.com/guide/','2026-10-01','2026-10-10');
            INSERT INTO uptime_checks (domain,checked_at,status,status_code,response_ms,error_message)
                VALUES ('example.com','2026-10-10T12:00:00','up',200,150,'SECRET_SENTINEL');
            INSERT INTO bing_query_stats VALUES ('https://queryonly.example/','query','2026-10-10',1,2,NULL,NULL,'{}','2026-10-11');
            INSERT INTO bing_page_stats VALUES ('https://pageonly.example/','https://pageonly.example/','2026-10-10',1,2,'{}','2026-10-11');
            INSERT INTO web_analytics_pages (domain,date,path,page_views) VALUES ('analyticsonly.example','2026-10-10','/',1);
            INSERT INTO pagespeed_audits (url,strategy,analysis_utc,audit_id) VALUES ('https://auditonly.example/','mobile','2026-10-10','lcp');
            INSERT INTO bing_rank_traffic VALUES
                ('https://ports.example/','2026-10-10',1,2,'{}','2026-10-11'),
                ('https://ports.example:443/','2026-10-10',1,2,'{}','2026-10-11'),
                ('https://user:SECRET_SENTINEL@ports.example:8443/?token=SECRET_SENTINEL#fragment','2026-10-10',1,2,'{}','2026-10-11');
            """);
    }
    var originalHash = SHA256.HashData(File.ReadAllBytes(databasePath));
    var store = new NumerisReader(databasePath);
    Check("site discovery includes orphan rows from every exposed report table", () =>
    {
        var sites = Json(store.ListSites()).GetProperty("sites").EnumerateArray()
            .Select(row => row.GetProperty("domain").GetString()).ToHashSet();
        foreach (var domain in new[] { "queryonly.example", "pageonly.example", "analyticsonly.example", "auditonly.example" })
            Assert(sites.Contains(domain), "Missing report-only site: " + domain);
    });
    Check("source sites retain non-default ports without credentials or URL suffixes", () =>
    {
        var report = Json(store.ReadReport(ReportKind.BingDaily, "ports.example", "2026-10-10", "2026-10-10"));
        var sites = report.GetProperty("rows").EnumerateArray().Select(row => row.GetProperty("source_site").GetString()).ToArray();
        Assert(sites.Count(site => site == "https://ports.example/") == 2, "Default ports should stay implicit.");
        Assert(sites.Contains("https://ports.example:8443/"), "Non-default port was lost.");
        Assert(report.GetProperty("dailyCoverage").EnumerateArray().Any(row => row.GetProperty("site").GetString() == "https://ports.example:8443/"), "Coverage lost the port.");
        Assert(!report.GetRawText().Contains("SECRET_SENTINEL"), "Source site leaked credentials.");
    });
    Check("indexed single-site reads match all-site rows and preserve empty and page filters", () =>
    {
        foreach (var kind in Enum.GetValues<ReportKind>())
        {
            var all = Json(store.ReadReport(kind, "all", "2026-10-08", "2026-10-10"));
            var expected = all.GetProperty("rows").EnumerateArray()
                .Where(row => row.GetProperty("domain").GetString() == "example.com").Select(row => row.GetRawText()).ToArray();
            var actual = Report(store, kind).GetProperty("rows").EnumerateArray().Select(row => row.GetRawText()).ToArray();
            Assert(actual.SequenceEqual(expected), "Single-site rows differ for " + kind);
            var empty = Json(store.ReadReport(kind, "absent.example", "2026-10-08", "2026-10-10"));
            Assert(empty.GetProperty("rows").GetArrayLength() == 0, "Absent site returned rows for " + kind);
        }
        var page = Json(store.ReadReport(ReportKind.BingPages, "example.com", "2026-10-08", "2026-10-10", "/guide"));
        Assert(page.GetProperty("rows").GetArrayLength() == 1, "Indexed Bing page filter lost its match.");
        var missing = Json(store.ReadReport(ReportKind.BingPages, "example.com", "2026-10-08", "2026-10-10", "/missing"));
        Assert(missing.GetProperty("rows").GetArrayLength() == 0, "Indexed Bing page filter returned a different page.");
    });
    Check("all report definitions match the actual application schema and exclude protected fields", () =>
    {
        foreach (var kind in Enum.GetValues<ReportKind>())
        {
            var result = Report(store, kind);
            Assert(result.GetProperty("rows").GetArrayLength() > 0, $"No rows in {kind}.");
            Assert(!result.GetRawText().Contains("SECRET_SENTINEL", StringComparison.Ordinal), $"Secret leaked in {kind}.");
        }
    });
    Check("site and inclusive date filters retain gaps without fabricating zeros", () =>
    {
        var result = Report(store, ReportKind.CloudflareDaily);
        Assert(result.GetProperty("rows").GetArrayLength() == 2, "Wrong row count.");
        Assert(result.GetProperty("requestedDays").GetInt32() == 3, "Wrong date span.");
        Assert(result.GetProperty("dailyCoverage")[0].GetProperty("observed_days").GetInt32() == 2, "Gap hidden.");
        Assert(result.GetProperty("coverage").GetProperty("latest_fetched_at").GetString() == "2026-10-11T10:00:00Z", "Freshness missing.");
        Assert(result.GetProperty("rows")[0].GetProperty("unique_visitors").GetInt32() == 10, "Wrong metric.");
    });
    Check("search dimensions are separate and nullable metrics stay null", () =>
    {
        Assert(Report(store, ReportKind.GoogleDaily).GetProperty("rows")[0].GetProperty("clicks").GetInt32() == 5, "Dimensions double counted.");
        Assert(Report(store, ReportKind.GoogleQueries).GetProperty("rows")[0].GetProperty("clicks").GetInt32() == 3, "Wrong dimension.");
        Assert(Report(store, ReportKind.BingDaily).GetProperty("rows")[0].GetProperty("clicks").ValueKind == JsonValueKind.Null, "Null became zero.");
        var other = Json(store.ReadReport(ReportKind.GoogleDaily, "other.com", "2026-10-08", "2026-10-10"));
        Assert(other.GetProperty("rows")[0].GetProperty("clicks").GetInt32() == 88, "Domain property normalization failed.");
    });
    Check("page normalization, absent data and pagination are explicit", () =>
    {
        var page = Json(store.ReadReport(ReportKind.GooglePages, "EXAMPLE.COM", "2026-10-08", "2026-10-10", "/guide/"));
        Assert(page.GetProperty("rows").GetArrayLength() == 1, "Page normalization failed.");
        Assert(page.GetProperty("rows")[0].GetProperty("page_path").GetString() == "/guide/", "Page path mismatch.");
        var missing = Json(store.ReadReport(ReportKind.GooglePages, "example.com", "2026-10-08", "2026-10-10", "/absent"));
        Assert(missing.GetProperty("rows").GetArrayLength() == 0, "Missing page fabricated.");
        Assert(missing.GetProperty("coverage").GetProperty("latest_fetched_at").ValueKind == JsonValueKind.Null, "Missing freshness fabricated.");
        var first = Json(store.ReadReport(ReportKind.CloudflareDaily, "example.com", "2026-10-08", "2026-10-10", limit: 1));
        var last = Json(store.ReadReport(ReportKind.CloudflareDaily, "example.com", "2026-10-08", "2026-10-10", limit: 1, offset: 1));
        Assert(first.GetProperty("nextOffset").GetInt32() == 1, "Missing continuation.");
        Assert(last.GetProperty("nextOffset").ValueKind == JsonValueKind.Null, "Unexpected continuation.");
        Assert(first.GetProperty("rows")[0].GetProperty("date").GetString() != last.GetProperty("rows")[0].GetProperty("date").GetString(), "Duplicate page.");
        var sites = Json(store.ListSites(1));
        Assert(sites.GetProperty("sites").GetArrayLength() == 1 && sites.GetProperty("nextOffset").GetInt32() == 1, "Site pagination failed.");
    });
    Check("invalid requests are rejected before database access", () =>
    {
        var absent = new NumerisReader(Path.Combine(fixtureDirectory, "absent.db"));
        Throws<ArgumentException>(() => absent.ReadReport((ReportKind)999, "example.com", "2026-10-08", "2026-10-10"));
        Throws<ArgumentException>(() => absent.ReadReport(ReportKind.GoogleDaily, "example.com' OR 1=1 --", "2026-10-08", "2026-10-10"));
        Throws<ArgumentException>(() => absent.ReadReport(ReportKind.GoogleDaily, "example.com", "2026-10-11", "2026-10-10"));
        Throws<ArgumentException>(() => absent.ReadReport(ReportKind.GoogleDaily, "example.com", "2024-01-01", "2026-10-10"));
        Throws<ArgumentException>(() => absent.ReadReport(ReportKind.GoogleDaily, "example.com", "2026-10-08", "2026-10-10", limit: 501));
        Throws<ArgumentException>(() => absent.ReadReport(ReportKind.GooglePages, "example.com", "2026-10-08", "2026-10-10", "https://other.com/"));
        Throws<ArgumentException>(() => absent.ListSites(offset: -1));
        Throws<FileNotFoundException>(() => absent.ListSites());
        Assert(!File.Exists(Path.Combine(fixtureDirectory, "absent.db")), "Missing database was created.");
    });
    Check("SQLite itself rejects writes even if query_only is disabled", () =>
    {
        using var connection = store.OpenReadOnly();
        Throws<SqliteException>(() => Execute(connection, "UPDATE connections SET config='changed';"));
        Execute(connection, "PRAGMA query_only=OFF;");
        Throws<SqliteException>(() => Execute(connection, "UPDATE connections SET config='changed';"));
        Throws<SqliteException>(() => Execute(connection, "CREATE TABLE forbidden (id INTEGER);"));
    });
    Check("reads preserve database bytes", () => Assert(originalHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(databasePath))), "Database bytes changed."));

    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await using (var client = await Client(databasePath, timeout.Token))
    {
        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        Assert(tools.Count == 2 && tools.All(t => t.ProtocolTool.Annotations?.ReadOnlyHint == true), "Unexpected tool surface.");
        var response = await client.CallToolAsync("read_report", new Dictionary<string, object?>
        {
            ["report"] = "GoogleDaily", ["domain"] = "example.com", ["startDate"] = "2026-10-08", ["endDate"] = "2026-10-10"
        }, cancellationToken: timeout.Token);
        Assert(response.IsError != true, "MCP call failed: " + Text(response));
        Assert(JsonDocument.Parse(Text(response)).RootElement.GetProperty("rows")[0].GetProperty("clicks").GetInt32() == 5, "Wrong MCP result.");
        var invalid = await client.CallToolAsync("read_report", new Dictionary<string, object?>
        {
            ["report"] = "GoogleDaily", ["domain"] = "SECRET_SENTINEL'", ["startDate"] = "2026-10-08", ["endDate"] = "2026-10-10"
        }, cancellationToken: timeout.Token);
        Assert(invalid.IsError == true && !Text(invalid).Contains("SECRET_SENTINEL"), "Input leaked into MCP error.");
        Pass("real stdio discovery, read-only annotations, report invocation and safe errors");
    }
    var nonexistent = Path.Combine(fixtureDirectory, "SECRET_SENTINEL.db");
    await using (var client = await Client(nonexistent, timeout.Token))
    {
        Assert((await client.ListToolsAsync(cancellationToken: timeout.Token)).Count == 2, "Discovery needs a database.");
        var response = await client.CallToolAsync("list_sites", cancellationToken: timeout.Token);
        Assert(response.IsError == true && !Text(response).Contains("SECRET_SENTINEL"), "Database path leaked.");
        Assert(!File.Exists(nonexistent), "Discovery created a database.");
        Pass("startup and discovery do not require or create a database");
    }
    Check("WAL data can be read while the application connection is open", () =>
    {
        using var writer = new SqliteConnection($"Data Source={databasePath};Pooling=False");
        writer.Open();
        Execute(writer, "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0;");
        Execute(writer, "UPDATE cloudflare_traffic SET unique_visitors=42 WHERE domain='example.com' AND date='2026-10-10';");
        var mainBefore = SharedHash(databasePath);
        var walBefore = SharedHash(databasePath + "-wal");
        Assert(Report(store, ReportKind.CloudflareDaily).GetProperty("rows")[1].GetProperty("unique_visitors").GetInt32() == 42, "Uncheckpointed WAL data missed.");
        Assert(mainBefore.SequenceEqual(SharedHash(databasePath)), "Reader changed main database.");
        Assert(walBefore.SequenceEqual(SharedHash(databasePath + "-wal")), "Reader changed WAL.");
    });
    Check("desktop schemas 12 and 13 expose the same website reports and their actual version", () =>
    {
        using (var writer = new SqliteConnection($"Data Source={databasePath};Pooling=False"))
        {
            writer.Open();
            Execute(writer, "PRAGMA user_version=12; CREATE TABLE app_report_rows (details TEXT); INSERT INTO app_report_rows VALUES ('APP_ONLY_SENTINEL');");
        }
        foreach (var version in new[] { 12, 13 })
        {
            using (var writer = new SqliteConnection($"Data Source={databasePath};Pooling=False"))
            {
                writer.Open();
                Execute(writer, $"PRAGMA user_version={version};");
            }
            var report = Report(store, ReportKind.CloudflareDaily);
            Assert(report.GetProperty("schemaVersion").GetInt32() == version, "Actual desktop version is missing.");
            Assert(!report.GetRawText().Contains("APP_ONLY_SENTINEL", StringComparison.Ordinal), "App rows must stay outside the website report allowlist.");
        }
    });
    Check("future schemas are rejected without migration", () =>
    {
        using (var writer = new SqliteConnection($"Data Source={databasePath};Pooling=False"))
        {
            writer.Open();
            Execute(writer, "PRAGMA user_version=14;");
        }
        var before = SHA256.HashData(File.ReadAllBytes(databasePath));
        Throws<InvalidOperationException>(() => store.ListSites());
        Assert(before.SequenceEqual(SHA256.HashData(File.ReadAllBytes(databasePath))), "Future schema mutated.");
    });
    Console.WriteLine($"PASS: {passed}, FAIL: 0. Synthetic database only; no user analytics or credentials read.");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    return 1;
}
finally
{
    // Only this run's fixture directory can be removed.
    if (fixtureDirectory.StartsWith(Path.GetFullPath(evidence) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        Directory.Delete(fixtureDirectory, recursive: true);
}

void Pass(string name) { passed++; Console.WriteLine("PASS " + name); }
void Check(string name, Action action) { action(); Pass(name); }
static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
static void Throws<T>(Action action) where T : Exception
{
    try { action(); } catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}.");
}
static void Execute(SqliteConnection connection, string sql)
{
    // Test callers supply SQL literals or SchemaSql from the repository's Migrations.cs, never request data.
    // nosemgrep: csharp.lang.security.sqli.csharp-sqli.csharp-sqli
    using var command = connection.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery();
}
static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
static JsonElement Report(NumerisReader store, ReportKind report) => Json(store.ReadReport(report, "example.com", "2026-10-08", "2026-10-10"));
static string Text(CallToolResult result) => string.Join("\n", result.Content.OfType<TextContentBlock>().Select(t => t.Text));
static byte[] SharedHash(string path)
{
    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    return SHA256.HashData(stream);
}
async Task<McpClient> Client(string path, CancellationToken token)
{
    var transport = new StdioClientTransport(new StdioClientTransportOptions
    {
        Name = "Numeris regression", Command = "dotnet", Arguments = [serverDll, "--database", path],
        ShutdownTimeout = TimeSpan.FromSeconds(3)
    });
    return await McpClient.CreateAsync(transport, cancellationToken: token);
}
