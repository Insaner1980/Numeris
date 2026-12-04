using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Numeris.Models;
using Numeris.Services.Database.Repositories;

namespace Numeris.Services.Ai;

public sealed partial class AiAnalysisService
{
    public async Task<AiRunResult> ChatAsync(AiRequest request, AiChatTurn[] conversation, IProgress<string> progress, CancellationToken ct)
    {
        if (!await _active.WaitAsync(0, ct).ConfigureAwait(false)) return new(AiAnalysisState.Failed, "Another reply is already in progress.");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _running = linked;
        var reserved = new List<string>();
        try
        {
            var state = await _store.LoadAsync(linked.Token).ConfigureAwait(false);
            if (!state.Preferences.Enabled || !state.Preferences.Policy.AllowsChat)
                return new(AiAnalysisState.Disabled, "Enable AI and approve report and conversation sharing in AI settings.");
            if (_clock.GetUtcNow() < _retryAfter) return new(AiAnalysisState.Failed, "OpenAI is rate limited. Wait before sending again.");
            var key = _vault.GetOpenAiApiKey();
            if (string.IsNullOrWhiteSpace(key)) return new(AiAnalysisState.Disabled, "Add your OpenAI API key in AI settings.");
            // The current question belongs to the conversation, not to the evidence recipe.
            request = request with { Feature = AiFeature.Question, Question = null, PreparedIntent = null, TargetMetric = null, FindingId = null };
            AiEvidenceSnapshot snapshot;
            if (request.Scope.Domains.Length == 0)
                snapshot = new(request, [], [], [new("no_reports", "No sites or report data are selected.")], "No reports available.");
            else
            {
                request = AiAnalysisPolicy.Normalize(request);
                snapshot = await _evidence.ReadSnapshotAsync(request, state.Preferences.Policy, linked.Token).ConfigureAwait(false);
            }
            var modelRequest = new AiModelRequest(state.Preferences.Model, AiAnalysisPolicy.Outbound(snapshot), Conversation: conversation);
            _ = OpenAiAnalysisClient.SerializeRequest(modelRequest);
            await ReserveAsync(state.Generation, [state.Preferences.Model], [AiAnalysisPolicy.GenerationReservation], reserved, linked.Token).ConfigureAwait(false);
            var result = await SendAsync(modelRequest, key, reserved[0], state.Generation, linked.Token, progress).ConfigureAwait(false);
            Guard(await _store.LoadAsync(linked.Token).ConfigureAwait(false), state.Generation);
            return result.Status == "completed" && !string.IsNullOrWhiteSpace(result.Text)
                ? new(AiAnalysisState.Succeeded, "", Snapshot: snapshot, ChatText: result.Text)
                : Failure(result) with { Snapshot = snapshot };
        }
        catch (AiEvidenceLimitException ex) { return new(AiAnalysisState.InsufficientData, ex.Message); }
        catch (BudgetException) { return new(AiAnalysisState.BudgetBlocked, "The local request or spending limit has been reached. Review AI settings."); }
        catch (OperationCanceledException) { return new(AiAnalysisState.Cancelled, "Reply stopped. The partial response may be incomplete."); }
        catch (ArgumentException) { return new(AiAnalysisState.Failed, "This chat or report selection is too large. Start a new chat or select fewer reports."); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        { return new(AiAnalysisState.Failed, "The reply could not finish. Check AI settings and send again when ready."); }
        finally
        {
            await ReleaseUnsentAsync(reserved).ConfigureAwait(false);
            _running = null;
            _active.Release();
        }
    }
}
