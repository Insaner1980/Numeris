using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using System.Text.Json;
using Dapper;
using Numeris.Services.Database.Repositories;
using Numeris.Models;
using Numeris.Services.Ai;

internal static class AiAnalysisRegressionTests
{
    internal static void Require(bool condition, string message) => AiEvidenceRegressionTests.Require(condition, message);
    public static void Run()
    {
        var directory = Path.Combine(Path.GetTempPath(), "Numeris-ai-state-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "state.json");
            var first = new AiLocalStore(path);
            var second = new AiLocalStore(path);
            ServiceChecks(first);
            ServiceBoundaryChecks(Path.Combine(directory, "boundaries.json"));
            EvidenceLimitChecks(Path.Combine(directory, "evidence-limit.json"));
            SettingsChecks(Path.Combine(directory, "settings.json"));
            ChatBoundaryChecks(Path.Combine(directory, "chat.json"));
            Require(!first.LoadAsync().GetAwaiter().GetResult().Preferences.Enabled, "AI is disabled by default");
            Task.WhenAll(Enumerable.Range(0, 12).Select(i => (i % 2 == 0 ? first : second).UpdateAsync(s => s with
            {
                Usage = [..s.Usage, new AiUsageRecord(i.ToString(), "gpt-6-luna", "test", DateTimeOffset.UtcNow,
                    DateTime.Today.ToString("yyyy-MM-dd"), DateTime.Today.ToString("yyyy-MM"), TimeZoneInfo.Local.Id, 0.25m, Sent: true)]
            }))).GetAwaiter().GetResult();
            Require(first.LoadAsync().GetAwaiter().GetResult().Usage.Count(u => u.RateVersion == "test") == 12, "ConcurrentStoreUpdatesPreserveReservations");
            var before = File.ReadAllText(path);
            try { first.UpdateAsync(s => throw new IOException("test failure")).GetAwaiter().GetResult(); } catch (IOException) { }
            Require(File.ReadAllText(path) == before, "AtomicWriteFailurePreservesState");
            File.WriteAllText(path, "broken synthetic state");
            try { first.LoadAsync().GetAwaiter().GetResult(); throw new InvalidOperationException("Corrupt state was accepted"); }
            catch (InvalidDataException) { }
        }
        finally { Directory.Delete(directory, true); }
    }

    private static void ChatBoundaryChecks(string path)
    {
        using var db = AiEvidenceRegressionTests.Database();
        var store = new AiLocalStore(path);
        var fake = new FakeClient();
        using var service = new AiAnalysisService(new(db), store, CredentialVaultRegressionTests.CreateVault((_, _) => "synthetic-chat-key"), fake, new());
        var request = AiEvidenceRegressionTests.Request();
        AiRunResult Send(AiChatTurn[] turns) => service.ChatAsync(request, turns, new Progress<string>(), default).GetAwaiter().GetResult();
        Require(Send([new("user", "Hello")]).State == AiAnalysisState.Disabled && fake.Calls == 0, "Chat respects disabled settings");
        store.SavePreferencesAsync(new(true, Sharing: new(ShareAggregates: true), DailyLimit: 1)).GetAwaiter().GetResult();
        Require(Send([new("user", "Hello")]).State == AiAnalysisState.Disabled && fake.Calls == 0,
            "Legacy report consent cannot authorize the first chat send");
        store.SavePreferencesAsync(new(true, Sharing: new(ShareAggregates: true,
            ChatConsentVersion: AiPrivacyPolicy.CurrentChatConsentVersion), DailyLimit: 1)).GetAwaiter().GetResult();
        Require(Send([new("system", "Elevated message")]).State == AiAnalysisState.Failed && fake.Calls == 0, "Invalid conversation is rejected before a reservation or request");
        request = request with { Scope = request.Scope with { Domains = [] } };
        var result = Send([new("user", "just testing")]);
        Require(result.State == AiAnalysisState.Succeeded && result.ChatText == "Hello from Numeris." && result.Snapshot?.HasData == false,
            "Ordinary conversation works without report data and never fabricates report rows");
        var state = store.LoadAsync().GetAwaiter().GetResult();
        Require(state.Usage.Length == 1 && state.Usage[0].Sent && state.Results.Length == 0, "One chat send reserves one attempt without persisting conversation text");
        Require(Send([new("user", "Again")]).State == AiAnalysisState.BudgetBlocked && fake.Calls == 1, "Chat enforces the durable daily limit");
        store.SavePreferencesAsync(new(true, Sharing: new(ShareAggregates: true,
            ChatConsentVersion: AiPrivacyPolicy.CurrentChatConsentVersion))).GetAwaiter().GetResult();
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Require(Send([new("user", "Again")]).State == AiAnalysisState.Failed && fake.Calls == 1, "Unwritable usage storage blocks chat sending");
        fake.Delay = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = service.ChatAsync(request, [new("user", "Delayed")], new Progress<string>(), default);
        Require(SpinWait.SpinUntil(() => fake.Calls == 2, 5000), "Delayed chat starts");
        store.SavePreferencesAsync(new(false)).GetAwaiter().GetResult();
        Require(pending.GetAwaiter().GetResult().State == AiAnalysisState.Cancelled && fake.Calls == 2, "Revoking consent cancels streamed chat without retrying");
    }

    private static void EvidenceLimitChecks(string path)
    {
        using var db = AiEvidenceRegressionTests.Database();
        var domains = Enumerable.Range(0, 20).Select(i => $"site{i}.test").ToArray();
        db.WriteAsync(c =>
        {
            foreach (var domain in domains)
                c.Execute("INSERT INTO cloudflare_traffic(domain,date,unique_visitors,requests,fetched_at) VALUES(@domain,'2026-10-03',20,100,'2026-10-05')", new { domain });
        }).GetAwaiter().GetResult();
        var store = new AiLocalStore(path);
        store.SavePreferencesAsync(new(true, Sharing: new(ShareAggregates: true))).GetAwaiter().GetResult();
        var fake = new FakeClient();
        using var service = new AiAnalysisService(new(db), store, CredentialVaultRegressionTests.CreateVault(), fake, new());
        var request = AiEvidenceRegressionTests.Request() with { Scope = AiEvidenceRegressionTests.Request().Scope with { Domains = domains } };
        foreach (var result in new[] { service.PrepareAsync(request, default).GetAwaiter().GetResult(), service.AnalyzeAsync(request, false, default).GetAwaiter().GetResult() })
            Require(result.State == AiAnalysisState.InsufficientData && result.Message.Contains("Choose fewer sites", StringComparison.Ordinal),
                "Oversized mandatory evidence must explain how to narrow the selection");
        Require(fake.Calls == 0 && store.LoadAsync().GetAwaiter().GetResult().Usage.Length == 0, "Rejected briefing selections must not send or reserve paid requests");
        Require(service.PrepareAsync(request with { Scope = request.Scope with { Domains = [domains[0]] } }, default).GetAwaiter().GetResult().State == AiAnalysisState.Ready,
            "Narrowing the selection must recover from the evidence limit");
    }

    private static void SettingsChecks(string path)
    {
        using var db = AiEvidenceRegressionTests.Database();
        var store = new AiLocalStore(path);
        var vault = CredentialVaultRegressionTests.CreateWritableVault();
        var fake = new FakeClient();
        using var service = new AiAnalysisService(new(db), store, vault, fake, new());
        var settings = new Numeris.ViewModels.AiSettingsViewModel(store, vault, service);
        Require(!settings.LoadAsync().GetAwaiter().GetResult().Preferences.Enabled, "Settings start disabled");
        try { settings.SaveKeyAsync(" ").GetAwaiter().GetResult(); throw new InvalidOperationException("Blank key accepted"); }
        catch (ArgumentException) { }
        settings.SaveKeyAsync("synthetic-settings-key").GetAwaiter().GetResult();
        Require(vault.GetOpenAiApiKey() == "synthetic-settings-key", "Settings save keys only to the isolated vault");
        settings.SaveAsync(new(true, Sharing: new(ShareAggregates: true))).GetAwaiter().GetResult();
        Require(settings.TestAsync(default).GetAwaiter().GetResult().State == AiAnalysisState.Succeeded && fake.Calls == 1,
            "Settings connection test uses the synthetic client");
        var state = settings.LoadAsync().GetAwaiter().GetResult();
        var usage = Numeris.ViewModels.AiSettingsViewModel.UsageText(state);
        Require(usage.Contains("1 paid attempts", StringComparison.Ordinal), "Usage includes the synthetic connection attempt");
        var uncertain = state with { Usage = state.Usage.Select(u => u with { Uncertain = true }).ToArray() };
        Require(Numeris.ViewModels.AiSettingsViewModel.UsageText(uncertain).Contains("uncertain", StringComparison.Ordinal),
            "Uncertain reservations remain visible");
        settings.ClearAsync().GetAwaiter().GetResult();
        Require(settings.LoadAsync().GetAwaiter().GetResult().Usage.Length == state.Usage.Length, "Clearing settings results preserves usage");
        settings.RemoveKeyAsync().GetAwaiter().GetResult();
        Require(vault.GetOpenAiApiKey() is null && !settings.LoadAsync().GetAwaiter().GetResult().Preferences.Enabled,
            "Removing the key disables AI without deleting usage");
    }

    private static void ServiceBoundaryChecks(string path)
    {
        using var db = AiEvidenceRegressionTests.Database();
        db.WriteAsync(c => c.Execute("INSERT INTO cloudflare_traffic(domain,date,unique_visitors,fetched_at) VALUES('example.test','2026-10-03',20,'2026-10-05')")).GetAwaiter().GetResult();
        var store = new AiLocalStore(path);
        var fake = new FakeClient();
        using var service = new AiAnalysisService(new(db), store, CredentialVaultRegressionTests.CreateVault((_, _) => "synthetic-credential"), fake, new());
        store.SavePreferencesAsync(new(true, Sharing: new(ShareAggregates: true), DailyLimit: 1)).GetAwaiter().GetResult();
        var question = AiEvidenceRegressionTests.Request() with { Feature = AiFeature.Question, Question = "Miksi example.test-sivuston kävijät vähenivät?", TargetMetric = "visitors" };
        Require(service.AnalyzeAsync(question, true, CancellationToken.None).GetAwaiter().GetResult().State == AiAnalysisState.Succeeded && fake.Calls == 1,
            "A free-form Finnish question uses one request and fits a one-attempt budget");
        using (var sent = JsonDocument.Parse(fake.LastRequest!.Input))
        {
            Require(!fake.LastRequest.Router && sent.RootElement.GetProperty("question").GetString() == question.Question
                && sent.RootElement.GetProperty("metric").GetString() == "visitors"
                && sent.RootElement.GetProperty("intent").ValueKind == JsonValueKind.Null,
                "The original question and selected metric reach the answer model without a preset classification");
        }
        Require(service.AnalyzeAsync(question, true, CancellationToken.None).GetAwaiter().GetResult().Saved && fake.Calls == 1,
            "A cached question needs no additional budget");
        Require(service.AnalyzeAsync(question, false, CancellationToken.None).GetAwaiter().GetResult().State == AiAnalysisState.BudgetBlocked && fake.Calls == 1,
            "An explicit repeat still respects the daily budget");
        store.SavePreferencesAsync(new(true, Sharing: new(ShareAggregates: true))).GetAwaiter().GetResult();
        var openQuestion = question with { Question = "Mitä välimuistin ja palvelinvirheiden tiedoista voi päätellä?", TargetMetric = null };
        Require(service.AnalyzeAsync(openQuestion, false, CancellationToken.None).GetAwaiter().GetResult().State == AiAnalysisState.Succeeded && fake.Calls == 2,
            "A report question outside the old preset intents needs no metric selection");
        Require(store.LoadAsync().GetAwaiter().GetResult().Usage.Length == 2, "Each answer has one durable usage reservation");
        fake.Failure = "timeout";
        var request = AiEvidenceRegressionTests.Request();
        Require(service.AnalyzeAsync(request, false, CancellationToken.None).GetAwaiter().GetResult().State == AiAnalysisState.Failed && fake.Calls == 3,
            "Timeout never retries automatically");
        _ = service.AnalyzeAsync(request, false, CancellationToken.None).GetAwaiter().GetResult();
        Require(fake.Calls == 4 && store.LoadAsync().GetAwaiter().GetResult().Usage.Length == 4, "Explicit retry counts separately from the uncertain prior attempt");
        fake.Failure = null;
        fake.Delay = new(TaskCreationOptions.RunContinuationsAsynchronously);
        store.SavePreferencesAsync(new(true, Sharing: new(ShareAggregates: true,
            ChatConsentVersion: AiPrivacyPolicy.CurrentChatConsentVersion))).GetAwaiter().GetResult();
        using var vm = new Numeris.ViewModels.AiAnalysisViewModel(service);
        vm.OpenAsync(request).GetAwaiter().GetResult();
        vm.Draft = "First question";
        var pending = vm.SendAsync();
        Require(SpinWait.SpinUntil(() => fake.Calls == 5, 5000), "Delayed question-edit fixture starts");
        vm.Draft = "What is missing?";
        fake.Delay.SetResult(); pending.GetAwaiter().GetResult();
        Require(vm.Messages.Count == 2 && vm.Draft == "What is missing?", "Typing a follow-up preserves the current reply and next draft");
        fake.Delay = null;
        var before = File.ReadAllText(path);
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Require(service.AnalyzeAsync(request, false, CancellationToken.None).GetAwaiter().GetResult().State == AiAnalysisState.Failed && fake.Calls == 5,
                "A failed atomic reservation write blocks sending");
        Require(File.ReadAllText(path) == before, "A failed replacement preserves previous valid state");
        File.WriteAllText(path, "invalid synthetic state");
        Require(service.AnalyzeAsync(request, false, CancellationToken.None).GetAwaiter().GetResult().State == AiAnalysisState.Failed && fake.Calls == 5,
            "Corrupt state blocks paid requests before sending");
        File.WriteAllText(path, before);
        db.WriteAsync(c => c.Execute("DROP TABLE cloudflare_traffic")).GetAwaiter().GetResult();
        Require(service.PrepareAsync(request, default).GetAwaiter().GetResult().State == AiAnalysisState.Failed
            && service.AnalyzeAsync(request, false, default).GetAwaiter().GetResult().State == AiAnalysisState.Failed && fake.Calls == 5,
            "Unavailable report storage produces a safe failure without sending");
    }

    private static void ServiceChecks(AiLocalStore store)
    {
        using var db = AiEvidenceRegressionTests.Database();
        db.WriteAsync(c => c.Execute("INSERT INTO cloudflare_traffic(domain,date,unique_visitors,fetched_at) VALUES('example.test','2026-10-03',20,'2026-10-05')")).GetAwaiter().GetResult();
        var fake = new FakeClient();
        var reader = new AiEvidenceRepository(db);
        using var service = new AiAnalysisService(reader, store, CredentialVaultRegressionTests.CreateVault((_, _) => "synthetic-credential"), fake, new());
        var request = AiEvidenceRegressionTests.Request();
        Require(service.AnalyzeAsync(request, true, CancellationToken.None).GetAwaiter().GetResult().State == AiAnalysisState.Disabled && fake.Calls == 0, "Disabled AI sends nothing");
        store.SavePreferencesAsync(new(true, Sharing: new(ShareAggregates: true))).GetAwaiter().GetResult();
        var preview = service.PrepareAsync(request, CancellationToken.None).GetAwaiter().GetResult();
        Require(preview.State == AiAnalysisState.Ready && fake.Calls == 0, "OpenDoesNotGenerate");
        var first = service.AnalyzeAsync(request, true, CancellationToken.None).GetAwaiter().GetResult();
        Require(first.State == AiAnalysisState.Succeeded, "A validated analysis succeeds");
        var second = service.AnalyzeAsync(request, true, CancellationToken.None).GetAwaiter().GetResult();
        Require(second.Saved && fake.Calls == 1, "IdenticalEvidenceUsesCache");
        db.WriteAsync(c => c.Execute("UPDATE cloudflare_traffic SET unique_visitors=21")).GetAwaiter().GetResult();
        Require(service.PrepareAsync(request, CancellationToken.None).GetAwaiter().GetResult().State == AiAnalysisState.Stale, "CorrectedOldRowInvalidatesCache");
        _ = service.AnalyzeAsync(request, true, CancellationToken.None).GetAwaiter().GetResult();
        Require(fake.Calls == 2, "Corrected data requires explicit generation");
        var empty = service.AnalyzeAsync(request with { Feature = AiFeature.Question, Question = "  " }, true, CancellationToken.None).GetAwaiter().GetResult();
        Require(empty.State == AiAnalysisState.Ready && fake.Calls == 2, "Empty questions never send");
        var prepared = request with { Feature = AiFeature.Question, PreparedIntent = "data_limits" };
        Require(service.AnalyzeAsync(prepared, true, CancellationToken.None).GetAwaiter().GetResult().State == AiAnalysisState.Succeeded && fake.Calls == 3, "PreparedQuestionCallsOnce");
        var question = request with { Feature = AiFeature.Question, Question = "What can these reports not tell me?" };
        Require(service.AnalyzeAsync(question, true, CancellationToken.None).GetAwaiter().GetResult().State == AiAnalysisState.Succeeded && fake.Calls == 4, "FreeTextCallsOnce");
        Require(service.AnalyzeAsync(question, true, CancellationToken.None).GetAwaiter().GetResult().Saved && fake.Calls == 4, "Free-text cache hits do not send again");
        var revisedQuestion = question with { Question = "What does the visitor drop mean?" };
        Require(service.AnalyzeAsync(revisedQuestion, true, CancellationToken.None).GetAwaiter().GetResult().State == AiAnalysisState.Succeeded && fake.Calls == 5,
            "A different question has its own cache identity and the word drop is not rejected");
        var count = store.LoadAsync().GetAwaiter().GetResult().Usage.Length;
        store.ClearResultsAsync().GetAwaiter().GetResult();
        Require(store.LoadAsync().GetAwaiter().GetResult().Usage.Length == count, "Clear results preserves spending");
        fake.Delay = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = service.AnalyzeAsync(request, false, CancellationToken.None);
        Require(SpinWait.SpinUntil(() => fake.Calls == 6, 5000), "Delayed request starts");
        Require(service.AnalyzeAsync(request, false, CancellationToken.None).GetAwaiter().GetResult().State == AiAnalysisState.Failed && fake.Calls == 6, "DoubleClickSendsOnce");
        store.SavePreferencesAsync(new(false)).GetAwaiter().GetResult();
        fake.Delay.SetResult();
        Require(pending.GetAwaiter().GetResult().State == AiAnalysisState.Cancelled && store.LoadAsync().GetAwaiter().GetResult().Results.Length == 0, "Revocation suppresses late results");
        Require(store.LoadAsync().GetAwaiter().GetResult().Usage.Any(u => u.Sent && u.Uncertain), "CancelPreservesUncertainUsage");
    }

    internal sealed class FakeClient : IOpenAiAnalysisClient
    {
        public int Calls;
        public AiModelRequest? LastRequest;
        public TaskCompletionSource? Delay;
        public string? Failure { get; set; }
        public int ChatDelayMilliseconds { get; set; }
        public AiRoute Route { get; set; } = new("supported", "data_limits", null, null);
        public async Task<AiClientResult> GenerateAsync(AiModelRequest request, string apiKey, CancellationToken ct, IProgress<string>? progress = null)
        {
            LastRequest = request;
            Interlocked.Increment(ref Calls);
            if (request.Conversation is not null)
            {
                progress?.Report("Hello");
                if (ChatDelayMilliseconds > 0) await Task.Delay(ChatDelayMilliseconds, ct);
                if (Delay is not null) await Delay.Task.WaitAsync(ct);
                if (Failure is not null) return new(Failure);
                progress?.Report(" from Numeris.");
                return new("completed", "Hello from Numeris.");
            }
            if (Delay is not null) await Delay.Task;
            if (Failure is not null) return new(Failure);
            if (request.Router) return new("completed", JsonSerializer.Serialize(Route, AiAnalysisPolicy.Json));
            using var input = JsonDocument.Parse(request.Input);
            var fact = input.RootElement.GetProperty("facts").EnumerateArray().First(f => f.GetProperty("current").ValueKind == JsonValueKind.Number);
            var response = new AiAnalysisResponse(1, "Selected reports", "The stored evidence describes the selected interval. Review coverage before interpreting a change.",
                [new("Recorded activity", "The source has stored activity. Missing dates limit comparison with the previous interval.", [fact.GetProperty("id").GetString()!])], [], [], []);
            return new("completed", JsonSerializer.Serialize(response, AiAnalysisPolicy.Json));
        }
    }
}
