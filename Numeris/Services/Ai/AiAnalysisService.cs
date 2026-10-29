using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Numeris.Models;
using Numeris.Services.Database.Repositories;
using Numeris.Services.Secrets;

namespace Numeris.Services.Ai;

public sealed partial class AiAnalysisService : IDisposable
{
    private readonly AiEvidenceRepository _evidence;
    private readonly AiLocalStore _store;
    private readonly CredentialVault _vault;
    private readonly IOpenAiAnalysisClient _client;
    private readonly AiResponseValidator _validator;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _active = new(1, 1);
    private CancellationTokenSource? _running;
    private DateTimeOffset _retryAfter;
    private readonly Dictionary<string, AiSavedResult> _memory = new(StringComparer.Ordinal);
    private long _memoryGeneration = -1;
    public event EventHandler? SettingsChanged;

    public AiAnalysisService(AiEvidenceRepository evidence, AiLocalStore store, CredentialVault vault,
        IOpenAiAnalysisClient client, AiResponseValidator validator, TimeProvider? clock = null)
    {
        _evidence = evidence; _store = store; _vault = vault; _client = client; _validator = validator; _clock = clock ?? TimeProvider.System;
        _store.SettingsChanged += OnSettingsChanged;
    }
    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        try { _running?.Cancel(); } catch (ObjectDisposedException) { /* The request already completed. */ }
        lock (_memory) _memory.Clear();
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }
    public void Dispose() { _store.SettingsChanged -= OnSettingsChanged; _running?.Cancel(); }

    public async Task<AiRunResult> TestConnectionAsync(CancellationToken ct)
    {
        if (!await _active.WaitAsync(0, ct).ConfigureAwait(false)) return new(AiAnalysisState.Failed, "Another analysis is already running.");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _running = linked;
        var ids = new List<string>();
        try
        {
            var state = await _store.LoadAsync(linked.Token).ConfigureAwait(false);
            Guard(state, state.Generation);
            if (_clock.GetUtcNow() < _retryAfter) return new(AiAnalysisState.Failed, "The provider is rate limited. Wait before trying again.");
            var key = _vault.GetOpenAiApiKey();
            if (string.IsNullOrWhiteSpace(key)) return new(AiAnalysisState.Disabled, "Save an API key first.");
            await ReserveAsync(state.Generation, [state.Preferences.Model], [AiAnalysisPolicy.RoutingReservation], ids, linked.Token).ConfigureAwait(false);
            var response = await SendAsync(new(state.Preferences.Model, "Synthetic connection test: What can these selected reports not tell me? No report data is supplied.", true), key, ids[0], state.Generation, linked.Token).ConfigureAwait(false);
            return _validator.ValidateRoute(response) is not null ? new(AiAnalysisState.Succeeded, "Connection test completed using synthetic content.") : Failure(response);
        }
        catch (BudgetException) { return new(AiAnalysisState.BudgetBlocked, "The local request or spending limit has been reached."); }
        catch (OperationCanceledException) { return new(AiAnalysisState.Cancelled, "Connection test cancelled. Usage may be uncertain."); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or ArgumentException) { return new(AiAnalysisState.Failed, "The connection test could not finish safely."); }
        finally
        {
            await ReleaseUnsentAsync(ids).ConfigureAwait(false);
            _running = null; _active.Release();
        }
    }

    public async Task<AiRunResult> PrepareAsync(AiRequest request, CancellationToken ct)
    {
        try
        {
            request = AiAnalysisPolicy.Normalize(request);
            var state = await _store.LoadAsync(ct).ConfigureAwait(false);
            if (!state.Preferences.Enabled || !state.Preferences.Policy.ShareAggregates) return new(AiAnalysisState.Disabled, "Enable AI analysis and choose data sharing in AI settings.");
            if (request.Feature == AiFeature.Question && request.PreparedIntent is null) return new(AiAnalysisState.Ready, "Send a question about the selected reports. It may require two paid requests.");
            var snapshot = await _evidence.ReadSnapshotAsync(request, state.Preferences.Policy, ct).ConfigureAwait(false);
            snapshot = snapshot with { Fingerprint = AiAnalysisPolicy.Fingerprint(snapshot, state.Preferences) };
            var latest = await _store.LoadAsync(ct).ConfigureAwait(false);
            if (latest.Generation != state.Generation) return new(AiAnalysisState.Cancelled, "Analysis settings changed.");
            if (!snapshot.HasData) return new(AiAnalysisState.InsufficientData, "No report data is available for this selection.", Snapshot: snapshot);
            var cached = FindCached(latest, snapshot.Fingerprint);
            if (cached is not null) return new(AiAnalysisState.Succeeded, "Saved result", cached, snapshot, true);
            var prior = latest.Results.FirstOrDefault(r => r.ContextKey == AiAnalysisPolicy.ContextKey(request, state.Preferences));
            return new(prior is null ? AiAnalysisState.Ready : AiAnalysisState.Stale,
                prior is null ? "Ready to analyze selected reports." : "New data is available. Generate an updated analysis.", Snapshot: snapshot);
        }
        catch (AiEvidenceLimitException ex) { return new(AiAnalysisState.InsufficientData, ex.Message); }
        catch (OperationCanceledException) { return new(AiAnalysisState.Cancelled, "Analysis cancelled."); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException)
        { return new(AiAnalysisState.Failed, "Report data or AI settings could not be prepared safely."); }
    }

    public async Task<AiRunResult> AnalyzeAsync(AiRequest request, bool useCache, CancellationToken ct, IProgress<AiAnalysisState>? progress = null)
    {
        if (!await _active.WaitAsync(0, ct).ConfigureAwait(false)) return new(AiAnalysisState.Failed, "Another analysis is already running.");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _running = linked;
        var run = new AnalysisRun(this, request, useCache, linked.Token, progress);
        try
        {
            return await run.ExecuteAsync().ConfigureAwait(false);

        }
        catch (AiEvidenceLimitException ex) { return new(AiAnalysisState.InsufficientData, ex.Message); }
        catch (BudgetException) { return new(AiAnalysisState.BudgetBlocked, "The local request or spending limit has been reached. Review AI settings.", Snapshot: run.Snapshot); }
        catch (OperationCanceledException) { return new(AiAnalysisState.Cancelled, "Analysis cancelled. A request already sent may still incur a charge."); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException)
        { return new(AiAnalysisState.Failed, "Analysis could not finish safely. Check AI settings and try again explicitly. Your reports have not changed.", Snapshot: run.Snapshot); }
        finally
        {
            await ReleaseUnsentAsync(run.Reserved).ConfigureAwait(false);
            _running = null;
            _active.Release();
        }
    }

    private sealed class AnalysisRun(AiAnalysisService service, AiRequest request, bool useCache, CancellationToken ct, IProgress<AiAnalysisState>? progress)
    {
        public List<string> Reserved { get; } = [];
        public AiEvidenceSnapshot? Snapshot { get; private set; }
        private AiLocalState state = null!;
        private AiPreferences preferences => state.Preferences;
        private long generation => state.Generation;
        private bool freeText;
        private string? key;

        public async Task<AiRunResult> ExecuteAsync()
        {
            request = AiAnalysisPolicy.Normalize(request);
            state = await service._store.LoadAsync(ct).ConfigureAwait(false);
            if (!state.Preferences.Enabled || !state.Preferences.Policy.ShareAggregates) return new(AiAnalysisState.Disabled, "Enable AI analysis and approve sharing in AI settings.");
            if (service._clock.GetUtcNow() < service._retryAfter) return new(AiAnalysisState.Failed, "The provider is rate limited. Wait before trying again.");
            freeText = request.Feature == AiFeature.Question && request.PreparedIntent is null;
            var selectionProblem = CheckSelection();
            if (selectionProblem is not null) return selectionProblem;
            if (freeText)
            {
                var questionResult = await PrepareQuestionAsync().ConfigureAwait(false);
                if (questionResult is not null) return questionResult;
            }
            if (freeText)
            {
                var routeResult = await RouteQuestionAsync().ConfigureAwait(false);
                if (routeResult is not null) return routeResult;
            }
            return await GenerateAnswerAsync().ConfigureAwait(false);
        }

        private AiRunResult? CheckSelection()
        {
            if (request.Feature == AiFeature.Change && (request.TargetMetric is null && request.FindingId is null || request.TargetMetric == "page_views"))
                return new(AiAnalysisState.Ready, "Choose Cloudflare visitors, Google clicks, Bing clicks or an attention item to explain.");
            if (request.Feature == AiFeature.Question && request.PreparedIntent is "growth_contributors" or "visibility_without_clicks"
                && (request.TargetMetric is null || request.PreparedIntent == "visibility_without_clicks" && request.TargetMetric is not ("google_clicks" or "bing_clicks")))
                return new(AiAnalysisState.Ready, "Choose the source metric for this question before generating an answer.");
            return null;
        }

        private async Task<AiRunResult?> PrepareQuestionAsync()
        {
            var problem = AiAnalysisPolicy.LocalQuestionProblem(request);
            if (problem is not null) return new(AiAnalysisState.Ready, problem);
            if (useCache)
            {
                var scopeKey = AiAnalysisPolicy.Hash(request.Scope);
                AiSavedResult[] possible;
                lock (service._memory) possible = state.Results.Concat(service._memoryGeneration == generation ? service._memory.Values : []).ToArray();
                var prior = possible.FirstOrDefault(r => r.Snapshot.Request.Feature == AiFeature.Question
                    && r.Snapshot.Request.Question == request.Question && AiAnalysisPolicy.Hash(r.Snapshot.Request.Scope) == scopeKey
                    && (request.TargetMetric is null || request.TargetMetric == r.Snapshot.Request.TargetMetric));
                if (prior is not null)
                {
                    var checkedSnapshot = await service._evidence.ReadSnapshotAsync(prior.Snapshot.Request, preferences.Policy, ct).ConfigureAwait(false);
                    var checkedKey = AiAnalysisPolicy.Fingerprint(checkedSnapshot, preferences);
                    var checkedState = await service._store.LoadAsync(ct).ConfigureAwait(false);
                    Guard(checkedState, generation);
                    var hit = checkedSnapshot.HasData ? service.FindCached(checkedState, checkedKey) : null;
                    if (hit is not null) return new(AiAnalysisState.Succeeded, "Saved result", hit, checkedSnapshot with { Fingerprint = checkedKey }, true);
                }
            }
            return null;
        }

        private async Task<AiRunResult?> RouteQuestionAsync()
        {
            var router = new AiModelRequest("gpt-6-luna", JsonSerializer.Serialize(new
            {
                question = request.Question,
                selectedMetric = request.TargetMetric,
                siteCount = request.Scope.Domains.Length,
                request.Scope.Start,
                request.Scope.End
            }, AiAnalysisPolicy.Json), true);
            _ = OpenAiAnalysisClient.SerializeRequest(router);
            key = service._vault.GetOpenAiApiKey();
            if (string.IsNullOrWhiteSpace(key)) return new(AiAnalysisState.Disabled, "Save your OpenAI API key in AI settings.");
            await service.ReserveAsync(generation, [router.Model, preferences.Model], [AiAnalysisPolicy.RoutingReservation, AiAnalysisPolicy.GenerationReservation], Reserved, ct).ConfigureAwait(false);
            progress?.Report(AiAnalysisState.Generating);
            var routed = await service.SendAsync(router, key, Reserved[0], generation, ct).ConfigureAwait(false);
            var route = service._validator.ValidateRoute(routed);
            if (route is null) return Failure(routed);
            if (route.Decision != "supported") return new(AiAnalysisState.Ready, route.Decision == "clarify"
                ? "Choose a metric, then send the question again." : "This question is outside the selected stored reports. Choose a prepared question or change the selection.");
            if (request.TargetMetric is not null && route.Metric is not null && route.Metric != request.TargetMetric)
                return new(AiAnalysisState.Ready, "The question does not match the selected metric. Choose the intended source and send again.");
            request = request with { PreparedIntent = route.Intent, TargetMetric = route.Metric ?? request.TargetMetric };
            return null;
        }

        private async Task<AiRunResult> GenerateAnswerAsync()
        {
            progress?.Report(AiAnalysisState.Preparing);
            Snapshot = await service._evidence.ReadSnapshotAsync(request, preferences.Policy, ct).ConfigureAwait(false);
            Snapshot = Snapshot with { Fingerprint = AiAnalysisPolicy.Fingerprint(Snapshot, preferences) };
            if (!Snapshot.HasData) return new(AiAnalysisState.InsufficientData, "No report data is available for this selection.", Snapshot: Snapshot);
            var latest = await service._store.LoadAsync(ct).ConfigureAwait(false);
            Guard(latest, generation);
            var cached = useCache ? service.FindCached(latest, Snapshot.Fingerprint) : null;
            if (cached is not null) return new(AiAnalysisState.Succeeded, "Saved result", cached, Snapshot, true);
            var modelRequest = new AiModelRequest(preferences.Model, AiAnalysisPolicy.Outbound(Snapshot));
            _ = OpenAiAnalysisClient.SerializeRequest(modelRequest);
            key ??= service._vault.GetOpenAiApiKey();
            if (string.IsNullOrWhiteSpace(key)) return new(AiAnalysisState.Disabled, "Save your OpenAI API key in AI settings.");
            if (!freeText) await service.ReserveAsync(generation, [preferences.Model], [AiAnalysisPolicy.GenerationReservation], Reserved, ct).ConfigureAwait(false);
            progress?.Report(AiAnalysisState.Generating);
            var response = await service.SendAsync(modelRequest, key, Reserved[^1], generation, ct).ConfigureAwait(false);
            progress?.Report(AiAnalysisState.Validating);
            var validation = service._validator.Validate(response, Snapshot, request.Feature);
            if (!validation.Valid) return Failure(response) with { Snapshot = Snapshot };
            return await SaveResultAsync(validation.Response!, Snapshot).ConfigureAwait(false);
        }

        private async Task<AiRunResult> SaveResultAsync(AiAnalysisResponse response, AiEvidenceSnapshot snapshot)
        {
            ct.ThrowIfCancellationRequested();
            var saved = new AiSavedResult(snapshot.Fingerprint, AiAnalysisPolicy.ContextKey(request, preferences), service._clock.GetUtcNow(), preferences.Model, response, snapshot);
            await service._store.UpdateAsync(s =>
            {
                Guard(s, generation);
                return s.Preferences.KeepResults ? s with { Results = [saved, .. s.Results.Where(r => r.Fingerprint != saved.Fingerprint)] } : s;
            }, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            lock (service._memory)
            {
                if (service._memory.Count >= 100) service._memory.Clear();
                service._memoryGeneration = generation;
                service._memory[saved.Fingerprint] = saved;
            }
            return new(AiAnalysisState.Succeeded, "Analysis complete. Review the evidence and limitations.", saved, snapshot);
        }
    }

    private async Task ReleaseUnsentAsync(List<string> ids)
    {
        if (ids.Count == 0) return;
        try { await _store.UpdateAsync(s => s with { Usage = s.Usage.Where(u => !ids.Contains(u.Id) || u.Sent).ToArray() }, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException) { /* Keep conservative reservations if persistence fails. */ }
    }

    private AiSavedResult? FindCached(AiLocalState state, string fingerprint)
    {
        var result = state.Results.FirstOrDefault(r => r.Fingerprint == fingerprint);
        lock (_memory)
        {
            if (_memoryGeneration != state.Generation) { _memory.Clear(); _memoryGeneration = state.Generation; }
            if (result is null) _memory.TryGetValue(fingerprint, out result);
        }
        if (result is null || result.CreatedUtc < _clock.GetUtcNow().AddDays(-30)) return null;
        return _validator.Validate(new("completed", JsonSerializer.Serialize(result.Response, AiAnalysisPolicy.Json)), result.Snapshot, result.Snapshot.Request.Feature).Valid ? result : null;
    }

    private async Task ReserveAsync(long generation, string[] models, decimal[] amounts, List<string> ids, CancellationToken ct)
    {
        var now = _clock.GetUtcNow();
        var local = TimeZoneInfo.ConvertTime(now, TimeZoneInfo.Local);
        var day = local.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var month = local.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
        var records = models.Select((model, i) => new AiUsageRecord(Guid.NewGuid().ToString("N"), model, AiAnalysisPolicy.RateVersion, now, day, month, TimeZoneInfo.Local.Id, amounts[i])).ToArray();
        await _store.UpdateAsync(s =>
        {
            Guard(s, generation);
            if (s.Usage.Count(u => u.LocalDay == day) + models.Length > s.Preferences.DailyLimit
                || s.Usage.Where(u => u.LocalMonth == month).Sum(u => u.EstimatedUsd ?? u.ReservedUsd)
                    + s.History.Where(h => h.Month == month).Sum(h => h.Usd) + amounts.Sum() > s.Preferences.MonthlyUsdLimit) throw new BudgetException();
            return s with { Usage = [.. s.Usage, .. records] };
        }, ct).ConfigureAwait(false);
        ids.AddRange(records.Select(r => r.Id));
    }

    private async Task<AiClientResult> SendAsync(AiModelRequest request, string key, string reservation, long generation, CancellationToken ct)
    {
        await _store.UpdateAsync(s =>
        {
            Guard(s, generation);
            return s with { Usage = s.Usage.Select(u => u.Id == reservation ? u with { Sent = true } : u).ToArray() };
        }, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var result = await _client.GenerateAsync(request, key, ct).ConfigureAwait(false);
        if (result.Status == "rate_limited") _retryAfter = _clock.GetUtcNow().AddSeconds(result.RetryAfterSeconds);
        await _store.UpdateAsync(s => s with
        {
            Usage = s.Usage.Select(u => u.Id != reservation ? u : u with
            {
                Tokens = result.Usage,
                EstimatedUsd = Estimate(request.Model, result.Usage),
                Uncertain = Estimate(request.Model, result.Usage) is null
            }).ToArray()
        }, CancellationToken.None).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return result;
    }

    private static decimal? Estimate(string model, AiTokenUsage? usage)
    {
        // Missing cache-write accounting is not treated as free input. Reasoning is already included in Output.
        if (usage is null || usage.CacheWrite is null || usage.CachedInput + usage.CacheWrite > usage.Input) return null;
        var input = model == "gpt-6-luna" ? .10m : 1m;
        var cached = model == "gpt-6-luna" ? .01m : .05m;
        return ((usage.Input - usage.CachedInput - usage.CacheWrite.Value) * input + usage.CachedInput * cached + usage.CacheWrite.Value * input * 1.25m + usage.Output * input * 5m) / 1_000_000m;
    }
    private static void Guard(AiLocalState state, long generation)
    {
        if (state.Generation != generation || !state.Preferences.Enabled || !state.Preferences.Policy.ShareAggregates) throw new OperationCanceledException();
    }
    private static AiRunResult Failure(AiClientResult result) => new(AiAnalysisState.Failed, result.Status switch
    {
        "refused" => "The model declined this request. Try a supported report question.",
        "unauthorized" => "The OpenAI key was not accepted. Check AI settings.",
        "rate_limited" => "OpenAI is rate limited or quota is unavailable. Wait before retrying explicitly.",
        "timeout" or "network" => "No complete response arrived. Usage is uncertain; no automatic retry was sent.",
        "completed" or "invalid" or "incomplete" => "The response could not be verified. Your reports have not changed.",
        _ => "OpenAI could not complete the request. Your reports have not changed."
    });
    public sealed class BudgetException : Exception;
}
