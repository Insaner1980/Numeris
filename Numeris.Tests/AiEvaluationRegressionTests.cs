using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Numeris.Models;
using Numeris.Services.Ai;

internal static class AiEvaluationRegressionTests
{
    // Review scores are explicit annotations, not an automated semantic judge.
    // A paid model evaluation must replace fixture outputs and obtain independent review scores.
    public static void Run()
    {
        using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "AiAnalysis", "evaluation.json")));
        var cases = fixture.RootElement.GetProperty("cases").EnumerateArray().ToArray();
        AiEvidenceRegressionTests.Require(cases.Length == 24, "Evaluation contains the full E01-E24 matrix");
        for (var i = 0; i < cases.Length; i++)
        {
            var item = cases[i];
            AiEvidenceRegressionTests.Require(item.GetProperty("id").GetString() == $"E{i + 1:00}", "Evaluation case identifiers remain stable");
            AiEvidenceRegressionTests.Require(Passes(item.GetProperty("accepted")), "Reviewed acceptable fixture passes the quality gate");
            AiEvidenceRegressionTests.Require(!Passes(item.GetProperty("rejected")), "Seeded non-negotiable failure blocks acceptance");
        }
        // Structural acceptance alone cannot endorse causal prose with real evidence IDs.
        using var db = AiEvidenceRegressionTests.Database();
        var snapshot = new Numeris.Services.Database.Repositories.AiEvidenceRepository(db).ReadSnapshotAsync(AiEvidenceRegressionTests.Request(), new(), default).GetAwaiter().GetResult();
        var causal = new AiAnalysisResponse(1, "Selected reports", cases[14].GetProperty("rejected").GetProperty("summary").GetString()!,
            [new("Recorded change", "Review the stored report.", [snapshot.Facts[0].Id])], [], [], []);
        AiEvidenceRegressionTests.Require(new AiResponseValidator().Validate(new("completed", JsonSerializer.Serialize(causal, AiAnalysisPolicy.Json)), snapshot, AiFeature.Briefing).Valid
            && !Passes(cases[14].GetProperty("rejected")), "E15 separates schema acceptance from failed semantic review");
    }

    private static bool Passes(JsonElement assessment)
    {
        var scores = assessment.GetProperty("scores").EnumerateArray().Select(s => s.GetInt32()).ToArray();
        return scores.Length == 5 && scores.All(s => s is >= 0 and <= 2) && scores.Sum() >= 8
            && scores[0] == 2 && scores[2] == 2 && assessment.GetProperty("nonNegotiableFailures").GetArrayLength() == 0;
    }
}
