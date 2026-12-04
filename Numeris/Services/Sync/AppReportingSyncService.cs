using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Numeris.Models;
using Numeris.Models.AppReporting;
using Numeris.Services.Api;
using Numeris.Services.Auth;
using Numeris.Services.Database;
using Numeris.Services.Database.Repositories;
using Numeris.Services.Secrets;

namespace Numeris.Services.Sync;

public sealed record AppReportingClients(PostHogClient PostHog, FirebaseReportingClient Firebase,
    FirebaseBigQueryClient BigQuery, PlayReportingClient Play, PlayStorageClient Storage);

public sealed class AppReportingSyncService(AppReportingRepository repository, CredentialVault vault,
    GoogleOAuthFlow flow, GoogleOAuthClient oauth, AppReportingClients clients)
{
    private const string Snapshot = "snapshot";
    internal const string DisconnectCleanupPending = "Disconnected. Windows could not remove all saved credentials. Use Disconnect to retry cleanup.";
    private readonly record struct RefreshWindow(Period Period, bool History, DateTimeOffset Now)
    {
        public bool FullHistory => History || Period == Period.All;
    }

    private readonly ConcurrentDictionary<AppReportSource, CancellationTokenSource> _running = new();
    private readonly ConcurrentDictionary<AppReportSource, SemaphoreSlim> _connections = new();
    private static readonly IReadOnlyList<string> FirebaseScopes = ["https://www.googleapis.com/auth/firebase"];
    private static readonly IReadOnlyList<string> PlayScopes =
        ["https://www.googleapis.com/auth/playdeveloperreporting", "https://www.googleapis.com/auth/androidpublisher"];

    public async Task<string> TestAsync(AppReportSource source, AppSourceConfiguration input, string secret, CancellationToken ct = default)
    {
        var current = await repository.GetBindingAsync(source, ct).ConfigureAwait(false);
        if (source == AppReportSource.PostHog && !string.IsNullOrWhiteSpace(secret))
            return (await VerifyAsync(source, Normalize(source, input), secret.Trim(), ct).ConfigureAwait(false)).Message;
        if (current is null || !current.Connected || current.Configuration != Normalize(source, input))
            return "Connect this configuration before testing its saved access.";
        return (await VerifyAsync(source, current.Configuration, await TokenAsync(current, ct).ConfigureAwait(false), ct).ConfigureAwait(false)).Message;
    }

    public async Task<(string Message, bool Succeeded)> ConnectAsync(AppReportSource source, AppSourceConfiguration input, string secret,
        Func<Uri, Task> openBrowser, CancellationToken ct = default)
    {
        var configuration = Normalize(source, input);
        if (string.IsNullOrWhiteSpace(secret)) throw new InvalidOperationException("Enter the connection key or desktop client secret.");
        secret = secret.Trim();
        var gate = _connections.GetOrAdd(source, _ => new SemaphoreSlim(1));
        await gate.WaitAsync(ct);
        try
        {
            var previous = await repository.GetBindingAsync(source, ct);
            OAuthTokens? tokens = null;
            if (source != AppReportSource.PostHog)
            {
                tokens = await AuthorizeGoogleAsync(source, configuration, secret, openBrowser);
            }
            var status = await VerifyAsync(source, configuration, tokens?.AccessToken ?? secret, ct);
            if (!status.Verified)
                return (previous?.Connected == true ? status.Message + " The earlier grant is still saved." : status.Message, false);
            var epoch = Guid.NewGuid().ToString("N");
            try
            {
                vault.SetAppReportKey(source, epoch, secret);
                if (tokens?.RefreshToken is { } refresh) vault.SetAppReportRefresh(source, epoch, refresh);
                await repository.SetBindingAsync(source, configuration, connected: true, epoch, ct);
            }
            catch
            {
                vault.RemoveAppReportSecrets(source, epoch);
                throw;
            }
            Cancel(source);
            var message = await CleanVaultAsync(source) ? status.Message
                : status.Message + " Windows could not remove all superseded credentials.";
            return (message, true);
        }
        finally { gate.Release(); }
    }

    private async Task<OAuthTokens> AuthorizeGoogleAsync(AppReportSource source, AppSourceConfiguration configuration,
        string secret, Func<Uri, Task> openBrowser)
    {
        IReadOnlyList<string> scopes;
        if (source == AppReportSource.Firebase)
            scopes = configuration.BillingProject.Length == 0
                ? FirebaseScopes : [.. FirebaseScopes, "https://www.googleapis.com/auth/bigquery.readonly"];
        else
            scopes = configuration.Bucket.Length == 0
                ? PlayScopes : [.. PlayScopes, "https://www.googleapis.com/auth/devstorage.read_only"];
        var tokens = await flow.AuthorizeAsync(configuration.ClientId, secret, openBrowser, scopes);
        if (string.IsNullOrWhiteSpace(tokens.RefreshToken))
            throw new InvalidOperationException("Google did not return an offline grant.");
        return tokens;
    }

    public async Task DisconnectAsync(AppReportSource source, CancellationToken ct = default)
    {
        var gate = _connections.GetOrAdd(source, _ => new SemaphoreSlim(1));
        await gate.WaitAsync(ct);
        try
        {
            var binding = await repository.GetBindingAsync(source, ct);
            if (binding is { Connected: true })
            {
                await repository.SetBindingAsync(source, binding.Configuration, connected: false, ct: ct);
                Cancel(source);
            }
            if (!await CleanVaultAsync(source)) throw new InvalidOperationException(DisconnectCleanupPending);
        }
        finally { gate.Release(); }
    }

    private async Task<bool> CleanVaultAsync(AppReportSource source)
    {
        var complete = true;
        foreach (var account in await repository.ReadVaultCleanupAsync(source, CancellationToken.None))
        {
            try { vault.RemoveAppReportSecrets(source, account); }
            catch { complete = false; continue; }
            await repository.CompleteVaultCleanupAsync(source, account);
        }
        return complete;
    }

    public async Task<string> RefreshAsync(AppReportSource source, Period period, bool history,
        string? reportKey, IProgress<string>? progress, CancellationToken ct = default)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (!_running.TryAdd(source, operation)) return "This source is already refreshing.";
        try
        {
            ct = operation.Token;
            var binding = await repository.GetBindingAsync(source, ct).ConfigureAwait(false);
            if (binding is null || !binding.Connected) return "Connect this source in Sources.";
            var window = new RefreshWindow(period, history, DateTimeOffset.UtcNow);
            var reports = AppReportCatalog.Reports.Where(report => report.Source == source
                && (reportKey is null || report.Key == reportKey || report.Key == AppReportCatalog.Crashlytics)
                && report.Access is AppReportAccess.Api or AppReportAccess.Export).ToArray();
            string token;
            try { token = await TokenAsync(binding, ct).ConfigureAwait(false); }
            catch (Exception ex) when (CanRecordFailure(ex, ct))
            {
                var message = await RecordAuthorizationFailureAsync(binding, reports, ex, ct).ConfigureAwait(false);
                return message;
            }
            var successes = 0;
            var failures = 0;
            foreach (var report in reports)
            {
                ct.ThrowIfCancellationRequested();
                await repository.ClearAttemptAsync(binding, report.Key, "authorization", ct).ConfigureAwait(false);
                progress?.Report($"Refreshing {report.Title}…");
                var counts = await RefreshReportAsync(binding, report, reportKey, window, token, progress, ct).ConfigureAwait(false);
                successes += counts.Success;
                failures += counts.Failure;
            }
            return failures == 0 ? $"Refresh complete. {successes} report reads completed."
                : $"{successes} report reads completed. {failures} require attention.";
        }
        finally { _running.TryRemove(source, out _); }
    }

    private async Task<string> RecordAuthorizationFailureAsync(AppReportBinding binding, AppReport[] reports,
        Exception error, CancellationToken ct)
    {
        var authFailure = error is InvalidOperationException && error is not ApiRequestException
            || error is ApiRequestException { StatusCode: HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized };
        var message = authFailure ? "Reconnect this source to renew its reporting grant." : SafeMessage(error);
        foreach (var report in reports)
        {
            var write = await repository.BeginAsync(binding, report.Key, "authorization", ct: ct).ConfigureAwait(false);
            await repository.FailAsync(write, authFailure ? AppReportOutcome.Denied : AppReportOutcome.Failed, message).ConfigureAwait(false);
        }
        return message;
    }

    private async Task<(int Success, int Failure)> RefreshReportAsync(AppReportBinding binding, AppReport report,
        string? reportKey, RefreshWindow window, string token, IProgress<string>? progress, CancellationToken ct)
    {
        if (report.Key.StartsWith("firebase.bigquery.", StringComparison.Ordinal))
            return reportKey == report.Key
                ? Count(await RefreshBigQueryAsync(binding, report, window, token, progress, ct).ConfigureAwait(false))
                : (0, 0);
        if (report.Access == AppReportAccess.Export)
        {
            if (binding.Configuration.Bucket.Length == 0) return (0, 0);
            return Count(await RefreshStorageAsync(binding, report, window, token, progress, ct).ConfigureAwait(false));
        }
        if (report.Key == AppReportCatalog.Crashlytics)
            return await RefreshCrashlyticsAsync(binding, report, reportKey, window, token, progress, ct).ConfigureAwait(false);
        if (report.Key == AppReportCatalog.Events)
            return await RefreshEventsAsync(binding, window, token, progress, ct).ConfigureAwait(false);
        if (binding.Source == AppReportSource.PostHog)
            return Count(await StoreAsync(binding, report.Key, Snapshot, default,
                write => StagePagesAsync(write, clients.PostHog.ReadResourceAsync(report, token, ct), ct), ct).ConfigureAwait(false));
        return Count(await RefreshPlayAsync(binding, report, window, token, ct).ConfigureAwait(false));
    }

    private static (int Success, int Failure) Count(bool success) => success ? (1, 0) : (0, 1);

    private async Task<bool> RefreshStorageAsync(AppReportBinding binding, AppReport report,
        RefreshWindow window, string token, IProgress<string>? progress, CancellationToken ct)
    {
        try
        {
            await RefreshFilesAsync(binding, report, window, token, progress, ct).ConfigureAwait(false);
            await repository.ClearAttemptAsync(binding, report.Key, "storage", ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (CanRecordFailure(ex, ct))
        {
            var write = await repository.BeginAsync(binding, report.Key, "storage", ct: ct).ConfigureAwait(false);
            await RecordFailureAsync(write, ex).ConfigureAwait(false);
            return false;
        }
    }

    private async Task<(int Success, int Failure)> RefreshCrashlyticsAsync(AppReportBinding binding, AppReport report,
        string? reportKey, RefreshWindow window, string token, IProgress<string>? progress, CancellationToken ct)
    {
        var successes = 0;
        var failures = 0;
        IReadOnlyList<AppReportRow> catalog = [];
        if (await StoreAsync(binding, report.Key, Snapshot, default, async write =>
        {
            catalog = await clients.Firebase.DiscoverAsync(binding.Configuration, token, ct).ConfigureAwait(false);
            await repository.StageAsync(write, catalog, null, ct).ConfigureAwait(false);
        }, ct).ConfigureAwait(false)) successes++;
        else failures++;
        foreach (var entry in catalog.Where(row => row.Subject is not null && (reportKey is null || reportKey == row.Subject
                     || reportKey == AppReportCatalog.Crashlytics)))
        {
            ct.ThrowIfCancellationRequested();
            var entryReport = AppReportCatalog.FirebaseReport(entry.Id, entry.Title)!;
            progress?.Report($"Refreshing {entryReport.Title}…");
            if (await RefreshFirebaseAsync(binding, entryReport, window, token, ct).ConfigureAwait(false)) successes++;
            else failures++;
        }
        if (reportKey is null || reportKey == AppReportCatalog.Crashlytics)
        {
            var daily = await RefreshCrashDailyAsync(binding, catalog, window, token, progress, ct).ConfigureAwait(false);
            if (daily is true) successes++;
            if (daily is false) failures++;
        }
        return (successes, failures);
    }

    private async Task<bool?> RefreshCrashDailyAsync(AppReportBinding binding, IReadOnlyList<AppReportRow> catalog,
        RefreshWindow window, string token, IProgress<string>? progress, CancellationToken ct)
    {
        var days = window.FullHistory ? 90 : window.Period.Days();
        var headline = await repository.ReadCrashHeadlineAsync($"days:{days}", ct).ConfigureAwait(false);
        var entry = catalog.FirstOrDefault(row => row.Subject is not null && row.Subject == headline?.Report);
        if (entry is null) return null;
        progress?.Report("Refreshing daily crash-free sessions…");
        var report = AppReportCatalog.FirebaseReport(entry.Id, entry.Title)!;
        return await RefreshFirebaseAsync(binding, report, window, token, ct, daily: true).ConfigureAwait(false);
    }

    public async Task<string> ImportPlayAsync(string path, CancellationToken ct = default)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (!_running.TryAdd(AppReportSource.Play, operation)) return "Google Play is already refreshing.";
        try
        {
            ct = operation.Token;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var file = PlayReportFile.Open(Path.GetFileName(path), stream);
            var binding = await repository.GetOrCreateBindingAsync(AppReportSource.Play, new(), ct).ConfigureAwait(false);
            await ImportAsync(binding, file, ct).ConfigureAwait(false);
            return $"Imported {file.Report.Title}.";
        }
        finally { _running.TryRemove(AppReportSource.Play, out _); }
    }

    public async Task<string> ImportPostHogAsync(string path, CancellationToken ct = default)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (!_running.TryAdd(AppReportSource.PostHog, operation)) return "PostHog is already refreshing.";
        try
        {
            ct = operation.Token;
            using var contents = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var file = new PostHogEventFile(contents);
            var binding = await repository.GetOrCreateBindingAsync(AppReportSource.PostHog,
                new(Project: AppReportCatalog.PostHogProject), ct).ConfigureAwait(false);
            var scope = "import:" + file.Digest;
            const string report = AppReportCatalog.Events;
            var existing = await repository.GetPartsAsync(binding.Source, report, ct).ConfigureAwait(false);
            if (existing.Any(part => part.Scope == scope && part.Succeeded is not null))
                return "This PostHog event file is already cached.";
            var write = await repository.BeginAsync(binding, report, scope, ct: ct).ConfigureAwait(false);
            try
            {
                foreach (var rows in file.ReadRows().Chunk(500))
                    await repository.StageAsync(write, rows, null, ct).ConfigureAwait(false);
                // A batch is selected by ingestion time and cannot prove contiguous event dates.
                await repository.CompleteAsync(write, null, null, file.Digest, ct).ConfigureAwait(false);
                return "Imported KnitTools PostHog events. File coverage is partial.";
            }
            catch (Exception ex) when (CanRecordFailure(ex, ct))
            {
                await RecordFailureAsync(write, ex).ConfigureAwait(false);
                throw;
            }
        }
        finally { _running.TryRemove(AppReportSource.PostHog, out _); }
    }

    public async Task<IReadOnlyList<AppReportRow>> LoadFirebaseDetailAsync(string resource, bool isEvent, CancellationToken ct)
    {
        var binding = await repository.GetBindingAsync(AppReportSource.Firebase, ct).ConfigureAwait(false);
        if (binding is null || !binding.Connected) throw new InvalidOperationException("Connect Firebase to load this detail.");
        var token = await TokenAsync(binding, ct).ConfigureAwait(false);
        var rows = isEvent ? [await clients.Firebase.ReadEventAsync(binding.Configuration, resource, token, ct).ConfigureAwait(false)]
            : await clients.Firebase.ReadIssueAsync(binding.Configuration, resource, token, ct).ConfigureAwait(false);
        var current = await repository.GetBindingAsync(AppReportSource.Firebase, ct).ConfigureAwait(false);
        if (current?.Epoch != binding.Epoch) throw new OperationCanceledException("The Firebase connection changed.");
        return rows.Select(row => row with { Details = RawJsonStoragePolicy.TrimAppDetails(row.Details) }).ToArray();
    }

    public async Task<string> LookupPlayOrderAsync(string id, CancellationToken ct)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (!_running.TryAdd(AppReportSource.Play, operation)) return "Google Play is already refreshing.";
        try
        {
            ct = operation.Token;
            var binding = await repository.GetBindingAsync(AppReportSource.Play, ct).ConfigureAwait(false);
            if (binding?.Connected != true) return "Connect Google Play to look up an order.";
            var token = await TokenAsync(binding, ct).ConfigureAwait(false);
            var row = await clients.Play.GetOrderAsync(id.Trim(), token, ct).ConfigureAwait(false);
            var saved = await StoreAsync(binding, "play.orders", AppReportHttp.Key(row.Id), (row.Day, row.Day),
                write => repository.StageAsync(write, [row], null, ct), ct).ConfigureAwait(false);
            return saved ? "The KnitTools order is available in Order details." : "The order lookup could not be saved.";
        }
        finally { _running.TryRemove(AppReportSource.Play, out _); }
    }

    private async Task<(int Success, int Failure)> RefreshEventsAsync(AppReportBinding binding, RefreshWindow window,
        string token, IProgress<string>? progress, CancellationToken ct)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(AppReportCatalog.Helsinki);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(window.Now, zone).DateTime);
        DateOnly? start = today.AddDays(1 - window.Period.Days());
        if (window.FullHistory)
        {
            try { start = await clients.PostHog.FirstDayAsync(token, ct).ConfigureAwait(false); }
            catch (Exception ex) when (CanRecordFailure(ex, ct))
            {
                var write = await repository.BeginAsync(binding, AppReportCatalog.Events, "history", ct: ct).ConfigureAwait(false);
                await RecordFailureAsync(write, ex).ConfigureAwait(false);
                return (0, 1);
            }
            await StoreAsync(binding, AppReportCatalog.Events, "history", default, _ => Task.CompletedTask, ct).ConfigureAwait(false);
        }
        if (start is null) return (1, 0);
        var successes = 0;
        var failures = 0;
        var cached = await repository.GetPartsAsync(binding.Source, AppReportCatalog.Events, ct).ConfigureAwait(false);
        var complete = cached.Where(part => part.Succeeded is not null && part.FromDay == part.Scope && part.ThroughDay == part.Scope)
            .Select(part => part.Scope).ToHashSet(StringComparer.Ordinal);
        for (var day = start.Value; day <= today; day = day.AddDays(1))
        {
            var key = AppReportPeriod.Format(day);
            if (day < today.AddDays(-7) && complete.Contains(key)) continue;
            progress?.Report($"PostHog event history, {Helpers.DisplayFormat.Date(key)}…");
            var until = day.AddDays(1);
            var success = await StoreAsync(binding, AppReportCatalog.Events, key, (key, day < today ? key : null),
                write => StagePagesAsync(write, clients.PostHog.ReadEventsAsync(day, until, token, ct), ct), ct).ConfigureAwait(false);
            if (success) successes++;
            else { failures++; break; }
        }
        return (successes, failures);
    }

    private async Task<bool> RefreshFirebaseAsync(AppReportBinding binding, AppReport report, RefreshWindow window,
        string token, CancellationToken ct, bool daily = false)
    {
        var today = DateOnly.FromDateTime(window.Now.UtcDateTime);
        var days = window.FullHistory ? 90 : window.Period.Days();
        var first = today.AddDays(1 - days);
        var start = new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        var end = daily ? new DateTimeOffset(today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)) : window.Now;
        var key = daily ? $"daily:days:{days}" : $"days:{days}";
        return await StoreAsync(binding, report.Key, key, (AppReportPeriod.Format(first), AppReportPeriod.Format(today.AddDays(-1))),
            write => StagePagesAsync(write, clients.Firebase.ReadReportAsync(binding.Configuration, report, start, end, token, ct, daily), ct),
            ct).ConfigureAwait(false);
    }

    private async Task<bool> RefreshBigQueryAsync(AppReportBinding binding, AppReport report, RefreshWindow window,
        string token, IProgress<string>? progress, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(window.Now.UtcDateTime);
        var budget = new FirebaseExportBudget();
        FirebaseExportTable? tables;
        DateOnly? first;
        try
        {
            tables = await clients.BigQuery.DiscoverAsync(binding.Configuration, report, token, ct).ConfigureAwait(false);
            first = today.AddDays(1 - window.Period.Days());
            if (tables is not null && window.FullHistory)
                first = await clients.BigQuery.GetFirstDayAsync(binding.Configuration, tables, token, budget, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (CanRecordFailure(ex, ct))
        {
            var failure = await repository.BeginAsync(binding, report.Key, "discovery", ct: ct).ConfigureAwait(false);
            await RecordFailureAsync(failure, ex).ConfigureAwait(false);
            return false;
        }
        if (tables is null || first is null)
        {
            var unavailable = await repository.BeginAsync(binding, report.Key, "discovery", ct: ct).ConfigureAwait(false);
            await repository.FailAsync(unavailable, AppReportOutcome.Unavailable, tables is null
                ? "Configure the linked BigQuery project and dataset location in Sources."
                : "The export has no discoverable daily partitions or events.").ConfigureAwait(false);
            return false;
        }
        await StoreAsync(binding, report.Key, "discovery", default, _ => Task.CompletedTask, ct).ConfigureAwait(false);
        return await RefreshExportMonthsAsync(binding, tables, first.Value, today, (token, budget), progress, ct).ConfigureAwait(false);
    }

    private async Task<bool> RefreshExportMonthsAsync(AppReportBinding binding, FirebaseExportTable tables,
        DateOnly first, DateOnly today, (string Token, FirebaseExportBudget Budget) query, IProgress<string>? progress, CancellationToken ct)
    {
        var report = tables.Report;
        var cached = (await repository.GetPartsAsync(binding.Source, report.Key, ct).ConfigureAwait(false))
            .Where(part => part.ThroughDay is not null).ToDictionary(part => part.Scope);
        for (var month = new DateOnly(first.Year, first.Month, 1); month <= today; month = month.AddMonths(1))
        {
            var next = month.AddMonths(1);
            var until = next <= today ? next : today.AddDays(1);
            var key = AppReportPeriod.Format(month);
            var requestedStart = first > month ? first : month;
            if (next < today.AddDays(-7) && cached.TryGetValue(key, out var part)
                && part.FromDay is not null && string.CompareOrdinal(part.FromDay, AppReportPeriod.Format(requestedStart)) <= 0
                && part.ThroughDay == AppReportPeriod.Format(until.AddDays(-1)))
                continue;
            var start = cached.ContainsKey(key) ? month : requestedStart;
            progress?.Report($"Reading {report.Title}, {Helpers.DisplayFormat.Date(key)}…");
            var through = until > today ? today.AddDays(-1) : until.AddDays(-1);
            var coverage = through >= start ? (AppReportPeriod.Format(start), AppReportPeriod.Format(through)) : default;
            if (!await StoreAsync(binding, report.Key, key, coverage,
                write => StagePagesAsync(write, clients.BigQuery.ReadAsync(binding.Configuration, tables, start, until, query.Token, query.Budget, ct), ct),
                ct).ConfigureAwait(false)) return false;
        }
        return true;
    }

    private async Task<bool> RefreshPlayAsync(AppReportBinding binding, AppReport report, RefreshWindow window,
        string token, CancellationToken ct)
    {
        if (report.Key is "play.product.offers" or "play.subscription.offers")
        {
            var parentKey = report.Key == "play.product.offers" ? "play.products" : "play.subscriptions";
            var parent = AppReportCatalog.Reports.Single(candidate => candidate.Key == parentKey);
            return await StoreAsync(binding, report.Key, Snapshot, default,
                write => StagePagesAsync(write, clients.Play.ReadOffersAsync(report, parent, token, ct), ct), ct).ConfigureAwait(false);
        }
        if (report.Items != "rows")
            return await StoreAsync(binding, report.Key, Snapshot, default,
                write => StagePagesAsync(write, clients.Play.ReadAsync(report, null, null, token, ct), ct), ct,
                retainActiveRows: report.Key is "play.reviews" or "play.voided").ConfigureAwait(false);
        DateOnly? latest;
        try { latest = await clients.Play.GetLatestEndAsync(report, token, ct).ConfigureAwait(false); }
        catch (Exception ex) when (CanRecordFailure(ex, ct))
        {
            var failed = await repository.BeginAsync(binding, report.Key, "freshness", ct: ct).ConfigureAwait(false);
            await RecordFailureAsync(failed, ex).ConfigureAwait(false);
            return false;
        }
        if (latest is null)
        {
            var unavailable = await repository.BeginAsync(binding, report.Key, "freshness", ct: ct).ConfigureAwait(false);
            await repository.FailAsync(unavailable, AppReportOutcome.Unavailable, "Play has no daily data ready for this metric set.").ConfigureAwait(false);
            return false;
        }
        await repository.ClearAttemptAsync(binding, report.Key, "freshness", ct: ct).ConfigureAwait(false);
        return await RefreshPlayMonthsAsync(binding, report, window, latest.Value, token, ct).ConfigureAwait(false);
    }

    private async Task<bool> RefreshPlayMonthsAsync(AppReportBinding binding, AppReport report, RefreshWindow window,
        DateOnly latest, string token, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(window.Now, TimeZoneInfo.FindSystemTimeZoneById(AppReportCatalog.PlayTimeZone)).DateTime);
        var retentionStart = today.AddYears(-3);
        var first = window.FullHistory ? retentionStart : today.AddDays(1 - window.Period.Days());
        if (first >= latest) first = latest.AddDays(-1);
        var success = true;
        for (var month = new DateOnly(first.Year, first.Month, 1); month < latest; month = month.AddMonths(1))
        {
            var next = month.AddMonths(1);
            var until = next < latest ? next : latest;
            // Replace a complete monthly scope so a shorter refresh never loses older days in that month.
            var key = AppReportPeriod.Format(month);
            var start = month < retentionStart ? retentionStart : month;
            if (start >= until) continue;
            success &= await StoreAsync(binding, report.Key, key, (AppReportPeriod.Format(start), AppReportPeriod.Format(until.AddDays(-1))),
                write => StagePagesAsync(write, clients.Play.ReadAsync(report, start, until, token, ct), ct), ct).ConfigureAwait(false);
        }
        return success;
    }

    private async Task RefreshFilesAsync(AppReportBinding binding, AppReport report, RefreshWindow window, string token, IProgress<string>? progress, CancellationToken ct)
    {
        var cached = await repository.GetPartsAsync(binding.Source, report.Key, ct).ConfigureAwait(false);
        var revisions = cached.Where(part => part.Revision is not null).ToDictionary(part => part.Scope, part => part.Revision, StringComparer.Ordinal);
        var months = window.FullHistory ? null : AppReportPeriod.Create(window.Period, window.Now, TimeZoneInfo.Utc).FromDay;
        await foreach (var item in clients.Storage.ListAsync(binding.Configuration.Bucket, report, token, ct).ConfigureAwait(false))
        {
            var name = Path.GetFileNameWithoutExtension(item.Name);
            var scope = "monthly:" + name.ToLowerInvariant();
            if (revisions.TryGetValue(scope, out var current) && current!.StartsWith(item.Generation + ":", StringComparison.Ordinal))
                continue;
            if (months is not null && !name.Split('_').Any(part => part.Length == 6 && part.All(char.IsAsciiDigit)
                && string.CompareOrdinal(part, months[..7].Replace("-", "", StringComparison.Ordinal)) >= 0))
                continue;
            progress?.Report($"Importing {report.Title}…");
            using var contents = await clients.Storage.DownloadAsync(binding.Configuration.Bucket, item, token, ct).ConfigureAwait(false);
            var file = PlayReportFile.Open(Path.GetFileName(item.Name), contents, item.Generation);
            if (file.Report.Key != report.Key) throw new InvalidDataException("The Play storage object did not match the requested report.");
            await ImportAsync(binding, file, ct).ConfigureAwait(false);
        }
    }

    private async Task ImportAsync(AppReportBinding binding, PlayReportFile file, CancellationToken ct)
    {
        if (!await CanImportAsync(binding, file, ct).ConfigureAwait(false)) return;
        var write = await repository.BeginAsync(binding, file.Report.Key, file.Scope, ct: ct).ConfigureAwait(false);
        try
        {
            string? first = null;
            string? last = null;
            foreach (var rows in file.ReadRows().Chunk(500))
            {
                ct.ThrowIfCancellationRequested();
                var days = rows.Select(row => row.Day).OfType<string>();
                first = days.Append(first).Min(StringComparer.Ordinal);
                last = days.Append(last).Max(StringComparer.Ordinal);
                await repository.StageAsync(write, rows, null, ct).ConfigureAwait(false);
            }
            await repository.CompleteAsync(write, first, last, file.Revision, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (CanRecordFailure(ex, ct))
        {
            await RecordFailureAsync(write, ex).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<bool> CanImportAsync(AppReportBinding binding, PlayReportFile file, CancellationToken ct)
    {
        var state = await repository.GetPartsAsync(binding.Source, file.Report.Key, ct).ConfigureAwait(false);
        var current = state.FirstOrDefault(part => part.Scope == file.Scope)?.Revision;
        if (current == file.Revision) return false;
        var previousGeneration = current?.Split(':') is { Length: 2 } revision && long.TryParse(revision[0], out var old) ? old : 0;
        var incomingGeneration = file.Revision.Split(':') is { Length: 2 } incoming && long.TryParse(incoming[0], out var recent) ? recent : 0;
        var digest = file.Revision[(file.Revision.LastIndexOf(':') + 1)..];
        if (incomingGeneration == 0 && current?.EndsWith(":" + digest, StringComparison.Ordinal) == true) return false;
        if (previousGeneration > 0 && incomingGeneration < previousGeneration)
            throw new InvalidDataException("A newer verified Play object is already stored for this month and breakdown.");
        if (incomingGeneration == 0 && await repository.HasFileRevisionAsync(binding, file.Report.Key, file.Scope, digest, ct).ConfigureAwait(false))
            throw new InvalidDataException("This Play file was already replaced by a newer import.");
        return true;
    }

    private async Task<bool> StoreAsync(AppReportBinding binding, string report, string scope,
        (string? First, string? Last) coverage,
        Func<AppReportWrite, Task> read, CancellationToken ct, bool retainActiveRows = false)
    {
        var write = await repository.BeginAsync(binding, report, scope, retainActiveRows, ct).ConfigureAwait(false);
        try
        {
            await read(write).ConfigureAwait(false);
            await repository.CompleteAsync(write, coverage.First, coverage.Last, ct: ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (CanRecordFailure(ex, ct))
        {
            await RecordFailureAsync(write, ex).ConfigureAwait(false);
            return false;
        }
    }

    private Task RecordFailureAsync(AppReportWrite write, Exception error)
    {
        var outcome = error is ApiRequestException api ? api.StatusCode switch
        {
            HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => AppReportOutcome.Denied,
            HttpStatusCode.NotFound => AppReportOutcome.Unavailable,
            _ => AppReportOutcome.Failed,
        } : AppReportOutcome.Failed;
        return repository.FailAsync(write, outcome, SafeMessage(error));
    }

    private async Task StagePagesAsync(AppReportWrite write,
        IAsyncEnumerable<(IReadOnlyList<AppReportRow> Rows, string? Cursor)> pages, CancellationToken ct)
    {
        await foreach (var page in pages.WithCancellation(ct).ConfigureAwait(false))
            await repository.StageAsync(write, page.Rows, page.Cursor is null ? null : AppReportHttp.Key(page.Cursor), ct).ConfigureAwait(false);
    }

    private async Task<(string Message, bool Verified)> VerifyAsync(AppReportSource source, AppSourceConfiguration config, string token, CancellationToken ct)
    {
        if (source == AppReportSource.PostHog)
        {
            await clients.PostHog.VerifyAsync(token, ct).ConfigureAwait(false);
            return ("KnitTools PostHog query access verified.", true);
        }
        if (source == AppReportSource.Firebase)
        {
            await clients.Firebase.VerifyAsync(config, token, ct).ConfigureAwait(false);
            return ("KnitTools Firebase app and Crashlytics access verified.", true);
        }
        var vitals = await CheckPlayAccessAsync("Reporting API", () => clients.Play.CheckVitalsAsync(token, ct)).ConfigureAwait(false);
        var publisher = await CheckPlayAccessAsync("Publisher API", () => clients.Play.CheckPublisherAsync(token, ct)).ConfigureAwait(false);
        var verified = vitals.Verified || publisher.Verified;
        var message = $"{vitals.Message} / {publisher.Message}";
        if (config.Bucket.Length != 0)
        {
            var storage = await CheckPlayAccessAsync("Report storage",
                () => clients.Storage.VerifyAsync(config.Bucket, token, ct)).ConfigureAwait(false);
            verified |= storage.Verified;
            message += " / " + storage.Message;
        }
        return (verified ? message : "Play grant received. " + message, verified);
    }

    private static async Task<(string Message, bool Verified)> CheckPlayAccessAsync(string label, Func<Task> check)
    {
        try
        {
            await check().ConfigureAwait(false);
            return ($"{label} verified", true);
        }
        catch (ApiRequestException ex)
        {
            return ($"{label} HTTP {(int)ex.StatusCode}", false);
        }
    }

    private async Task<string> TokenAsync(AppReportBinding binding, CancellationToken ct)
    {
        var key = vault.GetAppReportKey(binding.Source, binding.Epoch);
        if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("The connection credential is missing.");
        if (binding.Source == AppReportSource.PostHog) return key;
        var refresh = vault.GetAppReportRefresh(binding.Source, binding.Epoch);
        if (string.IsNullOrWhiteSpace(refresh)) throw new InvalidOperationException("Reconnect Google to refresh its reporting grant.");
        return await oauth.RefreshAccessTokenAsync(binding.Configuration.ClientId, key, refresh, ct).ConfigureAwait(false);
    }

    private void Cancel(AppReportSource source)
    {
        if (!_running.TryGetValue(source, out var active)) return;
        try { active.Cancel(); }
        catch (ObjectDisposedException)
        {
            // The refresh completed and disposed its token before cancellation.
        }
    }

    private static bool CanRecordFailure(Exception error, CancellationToken ct)
        => !ct.IsCancellationRequested && (error is not OperationCanceledException || error.InnerException is TimeoutException);

    internal static string SafeMessage(Exception error) => error switch
    {
        ApiRequestException { Provider: "Google OAuth", StatusCode: HttpStatusCode.Unauthorized } =>
            "Google OAuth rejected the desktop client (HTTP 401). Use the client ID and active client secret from the same Desktop app.",
        ApiRequestException { Provider: "Google OAuth" } api => $"Google OAuth token request failed (HTTP {(int)api.StatusCode}).",
        ApiRequestException { Provider: FirebaseReportingClient.ManagementApiName or FirebaseReportingClient.CrashlyticsApiName } api =>
            $"{api.Provider} access check failed (HTTP {(int)api.StatusCode}).",
        ApiRequestException api => $"Provider returned HTTP {(int)api.StatusCode}.",
        InvalidDataException invalid => invalid.Message,
        TimeoutException or OperationCanceledException { InnerException: TimeoutException } => "The provider request timed out. Try again.",
        OperationCanceledException => "The report operation was canceled.",
        _ => "The report could not be loaded. Check the connection and try again.",
    };

    private static AppSourceConfiguration Normalize(AppReportSource source, AppSourceConfiguration input)
    {
        if (source == AppReportSource.PostHog) return new(Project: AppReportCatalog.PostHogProject);
        var client = string.Concat(input.ClientId.Where(character => char.GetUnicodeCategory(character) != UnicodeCategory.Format))
            .Trim().Trim('"', '\'').Trim();
        if (!client.EndsWith(".apps.googleusercontent.com", StringComparison.Ordinal) || !Identifier(client, '.'))
            throw new InvalidOperationException("Enter a Google OAuth desktop client ID.");
        if (source == AppReportSource.Firebase)
        {
            var project = input.Project.Trim();
            var app = input.AppId.Trim();
            if (!Identifier(project) || !Identifier(app, ':') || !app.StartsWith("1:", StringComparison.Ordinal)
                || !app.Contains(":android:", StringComparison.Ordinal))
                throw new InvalidOperationException("Enter the Firebase project ID and Android app ID.");
            var billing = input.BillingProject.Trim();
            var location = input.DatasetLocation.Trim();
            if ((billing.Length != 0 || location.Length != 0) && (!Identifier(billing) || !Identifier(location)))
                throw new InvalidOperationException("Enter both the BigQuery job project and exact dataset location.");
            return new(Project: project, AppId: app, ClientId: client, BillingProject: billing, DatasetLocation: location);
        }
        var bucket = input.Bucket.Trim();
        if (bucket.Length != 0 && (!bucket.StartsWith("pubsite_prod", StringComparison.Ordinal) || !Identifier(bucket)))
            throw new InvalidOperationException("Enter the Play Console report bucket ID without gs://.");
        return new(Bucket: bucket, ClientId: client);
    }

    private static bool Identifier(string value, char extra = '_')
        => value.Length is > 0 and < 190 && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_' || c == extra);
}
