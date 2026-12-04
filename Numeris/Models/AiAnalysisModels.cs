using System;
using System.Collections.Generic;

namespace Numeris.Models;

public enum AiFeature { Briefing, Page, Change, Actions, Question }
public enum AiAnalysisState { Disabled, Ready, Preparing, Generating, Validating, Succeeded, Stale, InsufficientData, Cancelled, Failed, BudgetBlocked }
public enum AiComparison { Comparable, Partial, MissingBaseline, NewActivity, NotApplicable }
public sealed record AiScope(string[] Domains, string? PagePath, DateOnly Start, DateOnly End, DateOnly PreviousStart, DateOnly PreviousEnd);
public sealed record AiRequest(AiFeature Feature, AiScope Scope, string? TargetMetric = null, string? FindingId = null,
    string? Question = null, string? PreparedIntent = null);
public sealed record AiPrivacyPolicy(int Version = 1, bool ShareAggregates = false, bool QueryText = false, bool AuditText = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    int ChatConsentVersion = 0)
{
    public const int CurrentChatConsentVersion = 1;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool AllowsChat => ShareAggregates && ChatConsentVersion == CurrentChatConsentVersion;
}
public sealed record AiPreferences(bool Enabled = false, string Model = "gpt-6-luna", AiPrivacyPolicy? Sharing = null,
    int DailyLimit = 20, decimal MonthlyUsdLimit = 5m, bool KeepResults = true)
{
    public AiPrivacyPolicy Policy => Sharing ?? new();
}
public sealed record AiCoverage(int CurrentDays, int PreviousDays, int ExpectedDays, string Availability, string[] MissingSites, bool OpenDay);
public sealed record AiTarget(string Domain, string? Path, string Page, string Tab, string Label);
public sealed record AiFact(string Id, string Source, string Metric, string SiteId, string? PageId, string Unit,
    double? Current, double? Previous, DateOnly Start, DateOnly End, DateOnly? PreviousStart, DateOnly? PreviousEnd,
    string? ObservedAtUtc, AiCoverage Coverage, AiComparison ComparisonState, double? Delta, string? DeltaUnit,
    AiTarget Target, string[] Limitations, string? Text = null, double? Difference = null);
public sealed record AiCandidate(string Id, string Title, InsightSeverity Severity, int Priority, string[] EvidenceIds, string Basis);
public sealed record AiLimitation(string Id, string Text);
public sealed record AiEvidenceSnapshot(AiRequest Request, AiFact[] Facts, AiCandidate[] Candidates, AiLimitation[] Limitations,
    string Selection, string Fingerprint = "")
{
    public bool HasData => Array.Exists(Facts, f => f.Current.HasValue && (Request.Feature != AiFeature.Page || f.Target.Path == Request.Scope.PagePath));
}
public sealed record AiObservation(string Title, string Explanation, string[] EvidenceIds);
public sealed record AiHypothesis(string Explanation, string[] EvidenceIds, string VerificationStep);
public sealed record AiAction(string? CandidateId, string Title, string Rationale, string NextCheck, string[] EvidenceIds);
public sealed record AiAnalysisResponse(int SchemaVersion, string Title, string Summary, AiObservation[] Observations,
    AiHypothesis[] Hypotheses, AiAction[] Actions, string[] LimitationIds);
public sealed record AiRoute(string Decision, string? Intent, string? Metric, string? ClarificationCode);
public sealed record AiChatTurn(string Role, string Text);
public sealed record AiModelRequest(string Model, string Input, bool Router = false, AiChatTurn[]? Conversation = null);
public sealed record AiTokenUsage(long Input, long Output, long CachedInput, long? CacheWrite = null, long Reasoning = 0);
public sealed record AiClientResult(string Status, string? Text = null, AiTokenUsage? Usage = null, string? Model = null,
    string? RequestId = null, int RetryAfterSeconds = 0);
public sealed record AiValidationResult(bool Valid, AiAnalysisResponse? Response = null);
public sealed record AiSavedResult(string Fingerprint, string ContextKey, DateTimeOffset CreatedUtc,
    string Model, AiAnalysisResponse Response, AiEvidenceSnapshot Snapshot);
public sealed record AiUsageRecord(string Id, string Model, string RateVersion, DateTimeOffset CreatedUtc, string LocalDay,
    string LocalMonth, string TimeZone, decimal ReservedUsd, decimal? EstimatedUsd = null, bool Sent = false,
    bool Uncertain = true, AiTokenUsage? Tokens = null);
public sealed record AiMonthUsage(string Month, decimal Usd, int Attempts);
public sealed record AiLocalState(int Version, long Generation, AiPreferences Preferences, AiSavedResult[] Results,
    AiUsageRecord[] Usage, AiMonthUsage[] History)
{
    public static AiLocalState Empty => new(1, 0, new(), [], [], []);
}
public sealed record AiRunResult(AiAnalysisState State, string Message, AiSavedResult? Result = null,
    AiEvidenceSnapshot? Snapshot = null, bool Saved = false, string? ChatText = null);
