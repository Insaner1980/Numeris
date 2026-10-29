using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Numeris.Models;

namespace Numeris.Services.Ai;

public sealed class AiResponseValidator
{
    private readonly JsonElement _analysisSchema = AiPrompt.Schema(false);
    private readonly JsonElement _routeSchema = AiPrompt.Schema(true);
    public AiValidationResult Validate(AiClientResult response, AiEvidenceSnapshot snapshot, AiFeature feature)
    {
        if (response.Status != "completed" || response.Text is null) return new(false);
        try
        {
            using var document = JsonDocument.Parse(response.Text);
            if (!Shape(document.RootElement, _analysisSchema)) return new(false);
            var value = JsonSerializer.Deserialize<AiAnalysisResponse>(response.Text, AiAnalysisPolicy.Json)!;
            if (!ValidReferences(value, snapshot) || !ValidProse(value) || !ValidFeature(value, feature)
                || !ValidActions(value, snapshot, feature)) return new(false);
            return new(true, value);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException) { return new(false); }
    }

    private static bool ValidReferences(AiAnalysisResponse value, AiEvidenceSnapshot snapshot)
    {
        var known = snapshot.Facts.Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
        bool References(string[] ids) => ids.Distinct(StringComparer.Ordinal).Count() == ids.Length && ids.All(known.Contains);
        if (value.Observations.Any(o => !References(o.EvidenceIds)) || value.Hypotheses.Any(h => !References(h.EvidenceIds)) || value.Actions.Any(a => !References(a.EvidenceIds))
            || value.LimitationIds.Distinct().Count() != value.LimitationIds.Length || value.LimitationIds.Any(id => !snapshot.Limitations.Any(l => l.Id == id))) return false;
        return true;
    }

    private static bool ValidProse(AiAnalysisResponse value)
    {
        var prose = new[] { value.Title, value.Summary }.Concat(value.Observations.SelectMany(o => new[] { o.Title, o.Explanation }))
            .Concat(value.Hypotheses.SelectMany(h => new[] { h.Explanation, h.VerificationStep })).Concat(value.Actions.SelectMany(a => new[] { a.Title, a.Rationale, a.NextCheck })).ToArray();
        if (prose.Any(t => Regex.IsMatch(t, @"\p{N}|https?\s*:|www\.|[<>`]|\]\(|\b(?:SELECT|INSERT|DELETE|DROP)\s+|[\u0000-\u0008]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))
            || Regex.Matches(string.Join(" ", prose), @"\S+", RegexOptions.None, TimeSpan.FromMilliseconds(100)).Count > 450) return false;
        return true;
    }

    private static bool ValidFeature(AiAnalysisResponse value, AiFeature feature)
    {
        if (feature == AiFeature.Briefing && (value.Actions.Length > 1 || value.Hypotheses.Length > 0)
            || feature == AiFeature.Page && (value.Observations.Length > 3 || value.Actions.Length > 2 || value.Hypotheses.Length > 0)) return false;
        return true;
    }

    private static bool ValidActions(AiAnalysisResponse value, AiEvidenceSnapshot snapshot, AiFeature feature)
    {
        if (feature == AiFeature.Actions || snapshot.Request.PreparedIntent == "attention_first")
        {
            if (value.Hypotheses.Length != 0 || value.Observations.Length != 0 || value.Actions.Length > snapshot.Candidates.Length) return false;
            for (var i = 0; i < value.Actions.Length; i++)
                if (value.Actions[i].CandidateId != snapshot.Candidates[i].Id || value.Actions[i].EvidenceIds.Any(id => !snapshot.Candidates[i].EvidenceIds.Contains(id))) return false;
        }
        else if (value.Actions.Any(a => a.CandidateId is not null && !snapshot.Candidates.Any(c => c.Id == a.CandidateId))) return false;
        return true;
    }

    public AiRoute? ValidateRoute(AiClientResult response)
    {
        if (response.Status != "completed" || response.Text is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(response.Text);
            if (!Shape(doc.RootElement, _routeSchema)) return null;
            var route = JsonSerializer.Deserialize<AiRoute>(response.Text, AiAnalysisPolicy.Json)!;
            if (route.Decision == "supported" && (route.Intent is null || route.ClarificationCode is not null || route.Intent == "growth_contributors" && route.Metric is null)) return null;
            if (route.Decision == "supported" && route.Intent == "visibility_without_clicks" && route.Metric is not ("google_clicks" or "bing_clicks")) return null;
            return route;
        }
        catch (JsonException) { return null; }
    }

    private static bool Shape(JsonElement value, JsonElement schema)
    {
        var type = value.ValueKind switch { JsonValueKind.Object => "object", JsonValueKind.Array => "array", JsonValueKind.String => "string", JsonValueKind.Number => "integer", JsonValueKind.Null => "null", _ => "invalid" };
        var expected = schema.GetProperty("type");
        if (!(expected.ValueKind == JsonValueKind.Array ? expected.EnumerateArray().Any(t => t.GetString() == type) : expected.GetString() == type)) return false;
        if (schema.TryGetProperty("enum", out var values) && !values.EnumerateArray().Any(v => v.GetRawText() == value.GetRawText())) return false;
        if (type == "string") return !schema.TryGetProperty("maxLength", out var max) || value.GetString()!.Length <= max.GetInt32();
        if (type == "array") return value.GetArrayLength() >= schema.GetProperty("minItems").GetInt32() && value.GetArrayLength() <= schema.GetProperty("maxItems").GetInt32() && value.EnumerateArray().All(v => Shape(v, schema.GetProperty("items")));
        if (type != "object") return true;
        var properties = value.EnumerateObject().ToArray();
        var expectedProperties = schema.GetProperty("properties");
        return properties.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() == properties.Length
            && properties.Length == expectedProperties.EnumerateObject().Count()
            && properties.All(p => expectedProperties.TryGetProperty(p.Name, out var s) && Shape(p.Value, s));
    }
}
