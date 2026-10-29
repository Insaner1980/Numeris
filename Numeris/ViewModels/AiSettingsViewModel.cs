using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Numeris.Models;
using Numeris.Services.Ai;
using Numeris.Services.Secrets;

namespace Numeris.ViewModels;

public sealed class AiSettingsViewModel(AiLocalStore store, CredentialVault vault, AiAnalysisService service)
{
    public Task<AiLocalState> LoadAsync() => store.LoadAsync();
    public Task SaveAsync(AiPreferences preferences) => store.SavePreferencesAsync(preferences);
    public async Task SaveKeyAsync(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("Enter an API key.");
        await store.ClearResultsAsync();
        vault.SetOpenAiApiKey(key);
    }
    public async Task RemoveKeyAsync()
    {
        await store.UpdateAsync(s => s with { Generation = s.Generation + 1, Preferences = s.Preferences with { Enabled = false }, Results = [] });
        vault.DeleteOpenAiApiKey();
    }
    public Task ClearAsync() => store.ClearResultsAsync();
    public Task<AiRunResult> TestAsync(CancellationToken ct) => service.TestConnectionAsync(ct);
    public static string UsageText(AiLocalState state)
    {
        var month = DateTime.Now.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var records = state.Usage.Where(u => u.LocalMonth == month).ToArray();
        var total = records.Sum(u => u.EstimatedUsd ?? u.ReservedUsd) + state.History.Where(h => h.Month == month).Sum(h => h.Usd);
        return $"Estimated spend in Numeris: {Numeris.Helpers.DisplayFormat.Usd(total)} this month. {records.Count(u => u.Sent)} paid attempts. "
            + (records.Any(u => u.Uncertain) ? "Includes uncertain usage reservations. " : "") + "Other apps and devices are not included. This is not your OpenAI account balance.";
    }
}
