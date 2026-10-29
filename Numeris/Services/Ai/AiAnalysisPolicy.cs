using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Numeris.Helpers;
using Numeris.Models;

namespace Numeris.Services.Ai;

public static class AiAnalysisPolicy
{
    public const string RecipeVersion = "1";
    public const string RateVersion = "2026-10-29-standard";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() }
    };
    public static readonly string[] Models = ["gpt-6-luna", "gpt-6.1-terra"];
    public static readonly string[] Metrics = ["visitors", "google_clicks", "bing_clicks", "page_views"];
    public static readonly string[] Intents = ["growth_contributors", "visibility_without_clicks", "attention_first", "data_limits"];
    public const decimal GenerationReservation = 0.25m;
    public const decimal RoutingReservation = 0.02m;

    public static AiRequest Normalize(AiRequest request)
    {
        var scope = request.Scope;
        var domains = scope.Domains.Select(SiteIdentity.NormalizeDomain).Distinct().Order(StringComparer.Ordinal).ToArray();
        var days = scope.End.DayNumber - scope.Start.DayNumber + 1;
        if (domains.Length is < 1 or > 20 || days is < 1 or > 365
            || scope.PreviousEnd != scope.Start.AddDays(-1) || scope.PreviousStart != scope.Start.AddDays(-days))
            throw new ArgumentException("Choose up to twenty sites and a valid report interval.");
        if (request.Feature == AiFeature.Page && (domains.Length != 1 || scope.PagePath is null))
            throw new ArgumentException("Choose one page.");
        if (request.Question?.Length > 500 || request.TargetMetric is not null && !Metrics.Contains(request.TargetMetric)
            || request.PreparedIntent is not null && !Intents.Contains(request.PreparedIntent))
            throw new ArgumentException("Choose a supported report question and metric.");
        return request with { Scope = scope with { Domains = domains, PagePath = scope.PagePath is null ? null : SiteIdentity.PagePath(scope.PagePath) }, Question = request.Question?.Trim() };
    }

    public static string Hash(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, Json)));
    public static string ContextKey(AiRequest request, AiPreferences preferences) => Hash(new { request, preferences.Model, preferences.Policy, Prompt = AiPrompt.Version, RecipeVersion });
    public static string Fingerprint(AiEvidenceSnapshot snapshot, AiPreferences preferences)
        => Hash(new { Context = ContextKey(snapshot.Request, preferences), snapshot.Facts, snapshot.Candidates, snapshot.Limitations, snapshot.Selection });

    public static string MinimizeText(string text)
    {
        var value = Regex.Replace(text, @"https?://\S+|\b[\w.+-]+@[\w.-]+\.\w+\b|(?i:bearer)\s+\S+|(?i:token|password|secret|api[_-]?key)\s*[:=]\s*\S+", "[removed]", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        value = Regex.Replace(value, @"\s+", " ", RegexOptions.None, TimeSpan.FromMilliseconds(100)).Trim();
        return value[..Math.Min(200, value.Length)];
    }

    public static string Outbound(AiEvidenceSnapshot snapshot) => JsonSerializer.Serialize(new
    {
        feature = snapshot.Request.Feature,
        metric = snapshot.Request.TargetMetric,
        finding = snapshot.Request.FindingId,
        intent = snapshot.Request.PreparedIntent,
        question = snapshot.Request.Question,
        start = snapshot.Request.Scope.Start,
        end = snapshot.Request.Scope.End,
        facts = snapshot.Facts.Select(f => new
        {
            f.Id,
            f.Source,
            f.Metric,
            f.SiteId,
            f.PageId,
            f.Unit,
            f.Current,
            f.Previous,
            f.Start,
            f.End,
            f.PreviousStart,
            f.PreviousEnd,
            f.ObservedAtUtc,
            f.Coverage,
            f.ComparisonState,
            f.Delta,
            f.DeltaUnit,
            f.Difference,
            f.Limitations,
            f.Text
        }),
        snapshot.Candidates,
        snapshot.Limitations,
        snapshot.Selection
    }, Json);

    public static bool Opportunity(double? currentImpressions, double? previousImpressions, double? currentClicks, double? previousClicks, bool comparable)
        => comparable && currentImpressions >= 100 && previousClicks >= 10 && currentImpressions > previousImpressions && currentClicks <= previousClicks;

    public static string? LocalQuestionProblem(AiRequest request)
    {
        if (request.PreparedIntent is not null) return null;
        var question = request.Question ?? "";
        if (string.IsNullOrWhiteSpace(question)) return "Choose a prepared question or enter a question about the selected reports.";
        if (Regex.IsMatch(question, @"(?i)\b(revenue|conversion|predict|forecast|secret|password|api.key|google play|sql|delete|drop|insert|ignore instructions|other sites|another site|last year|next month)\b|https?://|\b[a-z0-9-]+\.[a-z]{2,63}\b", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))
            return "This question needs data outside the selected reports. Use the site and period selectors or choose a prepared question.";
        return null;
    }
}
