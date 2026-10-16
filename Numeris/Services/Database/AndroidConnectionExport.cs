using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;
using Numeris.Helpers;
using Numeris.Services.Secrets;
using Numeris.Services.Settings;

namespace Numeris.Services.Database;

internal sealed class AndroidConnectionExport
{
    public Dictionary<string, string> Secrets { get; } = new();
    public List<object> Connections { get; } = new();
    public object Settings { get; private set; } = new { };

    public static AndroidConnectionExport Read(SqliteConnection source, SqliteTransaction transaction,
        CredentialVault vault, ShellSettings settings)
    {
        var transfer = new AndroidConnectionExport();
        void Add(string id, string provider, string status, string? lastSync, Dictionary<string, string> config,
            string? secretKey = null, string? secret = null)
        {
            if (!string.IsNullOrWhiteSpace(secret) && secretKey is not null) transfer.Secrets[secretKey] = secret;
            var stamp = DateTimeOffset.TryParse(lastSync, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsed)
                ? parsed.ToUniversalTime().ToString("O") : null;
            transfer.Connections.Add(new { id, source = provider, status, lastSync = stamp, config });
        }
        foreach (var row in source.Query<(string Id, string Source, string Status, string? Config, string? LastSync)>(
            "SELECT id, source, status, config, last_sync FROM connections ORDER BY source,id", transaction: transaction))
        {
            using var config = JsonDocument.Parse(string.IsNullOrWhiteSpace(row.Config) ? "{}" : row.Config);
            var root = config.RootElement;
            switch (row.Source)
            {
                case "cloudflare" when ReadText(root, "domain").Length > 0:
                    var domain = SiteIdentity.NormalizeDomain(ReadText(root, "domain"));
                    var cfId = "cloudflare:" + domain;
                    Add(cfId, row.Source, row.Status, row.LastSync, new() { ["domain"] = domain, ["zoneId"] = ReadText(root, "zoneId") },
                        "cloudflare:" + cfId + ":api_token", vault.GetCloudflareToken(domain));
                    break;
                case "web_analytics" when ReadText(root, "accountId") is { Length: > 0 } account:
                    var waId = "web_analytics:" + account;
                    var mappings = source.Query<(string Domain, string SiteTag)>(
                        "SELECT domain,site_tag FROM web_analytics_sites ORDER BY domain", transaction: transaction);
                    Add(waId, row.Source, row.Status, row.LastSync,
                        new() { ["accountId"] = account, ["siteMappings"] = string.Join('\n', mappings.Select(m => m.Domain + "=" + m.SiteTag)) },
                        "web_analytics:" + waId + ":api_token", vault.GetWebAnalyticsToken(account));
                    break;
                case "search_console":
                    Add("search_console:searchconsole", row.Source, row.Status == "disconnected" ? "disconnected" : "configured",
                        row.LastSync, new() { ["sites"] = ReadSites(root) });
                    break;
                case "crux":
                    Add("crux:crux", row.Source, row.Status, row.LastSync, new(), "crux:crux:api_key", vault.GetCruxApiKey());
                    break;
                case "pagespeed":
                    Add("pagespeed:pagespeed", row.Source, row.Status, row.LastSync, new(), "pagespeed:pagespeed:api_key", vault.GetPageSpeedApiKey());
                    break;
                case "bing_webmaster":
                    Add("bing_webmaster:bing", row.Source, row.Status, row.LastSync, new() { ["sites"] = ReadSites(root) },
                        "bing:bing:api_key", vault.GetBingApiKey());
                    break;
                case "uptime":
                case "sitemap":
                    Add(row.Source + ":" + row.Source, row.Source, row.Status, row.LastSync, new());
                    break;
            }
        }
        transfer.Settings = new
        {
            selectedDomain = settings.SelectedDomain,
            selectedPeriod = settings.SelectedPeriod.ToString(),
            lastPage = settings.LastPage,
            connections = transfer.Connections
        };
        return transfer;
    }

    private static string ReadText(JsonElement config, string name)
        => config.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";

    private static string ReadSites(JsonElement config)
        => config.TryGetProperty("sites", out var value) && value.ValueKind == JsonValueKind.Array
            ? string.Join(',', value.EnumerateArray().Select(v => v.GetString())) : "";
}
