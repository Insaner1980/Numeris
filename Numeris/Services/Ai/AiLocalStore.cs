using System;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Numeris.Helpers;
using Numeris.Models;

namespace Numeris.Services.Ai;

public sealed class AiLocalStore
{
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);
    public event EventHandler? SettingsChanged;
    public AiLocalStore() : this(Path.Combine(AppPaths.DataDir, "ai-analysis-state.json")) { }
    public AiLocalStore(string path) => _path = Path.GetFullPath(path);

    public async Task<AiLocalState> LoadAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var lease = await LockAsync(ct).ConfigureAwait(false);
            return Prune(await ReadAsync(ct).ConfigureAwait(false));
        }
        finally { _gate.Release(); }
    }

    public async Task UpdateAsync(Func<AiLocalState, AiLocalState> update, CancellationToken ct = default)
    {
        var changed = false;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        string? temporary = null;
        try
        {
            using var lease = await LockAsync(ct).ConfigureAwait(false);
            var before = await ReadAsync(ct).ConfigureAwait(false);
            var next = update(Prune(before));
            Validate(next);
            changed = next.Generation != before.Generation || next.Preferences != before.Preferences;
            if (changed) next = next with { Generation = before.Generation + 1, Results = [] };
            next = Prune(next);
            temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, next, AiAnalysisPolicy.Json, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
                stream.Flush(true);
            }
            ct.ThrowIfCancellationRequested();
            if (File.Exists(_path)) File.Replace(temporary, _path, null);
            else File.Move(temporary, _path);
            temporary = null;
        }
        finally
        {
            if (temporary is not null && File.Exists(temporary)) File.Delete(temporary);
            _gate.Release();
        }
        if (changed) SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task ClearResultsAsync(CancellationToken ct = default) => UpdateAsync(s => s with { Generation = s.Generation + 1, Results = [] }, ct);
    public Task SavePreferencesAsync(AiPreferences preferences, CancellationToken ct = default)
        => UpdateAsync(s => s with { Preferences = preferences }, ct);

    private async Task<FileStream> LockAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var attempt = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try { return new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
            catch (IOException) when (attempt < 80) { attempt++; await Task.Delay(25, ct).ConfigureAwait(false); }
        }
    }

    private async Task<AiLocalState> ReadAsync(CancellationToken ct)
    {
        if (!File.Exists(_path)) return AiLocalState.Empty;
        if (new FileInfo(_path).Length > 12 * 1024 * 1024) throw new InvalidDataException("The AI state cannot be read safely. Generation is disabled.");
        try
        {
            await using var stream = File.OpenRead(_path);
            var state = await JsonSerializer.DeserializeAsync<AiLocalState>(stream, AiAnalysisPolicy.Json, ct).ConfigureAwait(false);
            if (state is null) throw new InvalidDataException("The AI state is missing.");
            Validate(state);
            return state;
        }
        catch (JsonException) { throw new InvalidDataException("The AI state cannot be read safely. Generation is disabled."); }
    }

    private static void Validate(AiLocalState state)
    {
        if (state.Version != 1 || state.Generation < 0 || state.Preferences is null || state.Results is null || state.Usage is null || state.History is null
            || !AiAnalysisPolicy.Models.Contains(state.Preferences.Model) || state.Preferences.DailyLimit is < 1 or > 1000
            || state.Preferences.MonthlyUsdLimit is <= 0 or > 10000 || state.Preferences.Policy.Version != 1
            || state.Usage.Any(u => u is null || u.ReservedUsd <= 0 || u.EstimatedUsd < 0 || u.CreatedUtc == default
                || string.IsNullOrWhiteSpace(u.Id) || string.IsNullOrWhiteSpace(u.RateVersion) || string.IsNullOrWhiteSpace(u.TimeZone)
                || !AiAnalysisPolicy.Models.Contains(u.Model) || !DateOnly.TryParseExact(u.LocalDay, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                || u.LocalMonth != u.LocalDay[..7])
            || state.Usage.Select(u => u.Id).Distinct(StringComparer.Ordinal).Count() != state.Usage.Length
            || state.History.Any(h => h is null || h.Usd < 0 || h.Attempts < 0 || !DateOnly.TryParseExact(h.Month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            || state.Results.Any(r => r is null || string.IsNullOrWhiteSpace(r.Fingerprint) || string.IsNullOrWhiteSpace(r.ContextKey)
                || r.Response is null || r.Snapshot is null || r.Snapshot.Request?.Scope?.Domains is null
                || r.Snapshot.Facts is null || r.Snapshot.Candidates is null || r.Snapshot.Limitations is null
                || r.Snapshot.Facts.Any(f => f is null || f.Coverage is null || f.Target is null || f.Limitations is null || string.IsNullOrWhiteSpace(f.Id))
                || r.Snapshot.Candidates.Any(c => c is null || c.EvidenceIds is null)
                || r.Snapshot.Limitations.Any(l => l is null || string.IsNullOrWhiteSpace(l.Id))))
            throw new InvalidDataException("The AI state is invalid. Generation is disabled.");
    }

    private static AiLocalState Prune(AiLocalState state)
    {
        var now = DateTimeOffset.UtcNow;
        var expired = state.Usage.Where(u => u.CreatedUtc < now.AddDays(-90)).ToArray();
        var history = state.History.Concat(expired.GroupBy(u => u.LocalMonth).Select(g => new AiMonthUsage(g.Key, g.Sum(u => u.EstimatedUsd ?? u.ReservedUsd), g.Count(u => u.Sent))))
            .GroupBy(h => h.Month).Select(g => new AiMonthUsage(g.Key, g.Sum(h => h.Usd), g.Sum(h => h.Attempts))).ToArray();
        return state with
        {
            Results = !state.Preferences.KeepResults ? [] : state.Results.Where(r => r.CreatedUtc >= now.AddDays(-30) && JsonSerializer.SerializeToUtf8Bytes(r, AiAnalysisPolicy.Json).Length <= 64 * 1024)
                .OrderByDescending(r => r.CreatedUtc).Take(100).ToArray(),
            Usage = state.Usage.Except(expired).ToArray(),
            History = history
        };
    }
}
