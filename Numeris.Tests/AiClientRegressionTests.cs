using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using Numeris.Services.Database.Repositories;
using Numeris.Models;
using Numeris.Services.Ai;

internal static partial class AiClientRegressionTests
{
    public static void Run()
    {
        foreach (var router in new[] { false, true })
        {
            using var request = JsonDocument.Parse(OpenAiAnalysisClient.SerializeRequest(new("gpt-6-luna", "{}", router)));
            var schema = request.RootElement.GetProperty("text").GetProperty("format").GetProperty("schema");
            AiEvidenceRegressionTests.Require(!schema.GetRawText().Contains("\"maxLength\"", StringComparison.Ordinal),
                "Strict provider schemas must not include unsupported string-length constraints");
            if (!router)
                AiEvidenceRegressionTests.Require(schema.GetProperty("properties").GetProperty("observations").GetProperty("maxItems").GetInt32() == 4,
                    "Supported provider array bounds remain enforced");
        }
        var handler = new Handler();
        using var http = new HttpClient(handler);
        var client = new OpenAiAnalysisClient(http);
        var result = client.GenerateAsync(new("gpt-6-luna", "{}"), "synthetic-test-credential", CancellationToken.None).GetAwaiter().GetResult();
        AiEvidenceRegressionTests.Require(result.Status == "completed" && result.Text == "{}" && handler.Calls == 1, "Completed output follows reasoning content");
        foreach (var code in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests, HttpStatusCode.InternalServerError, HttpStatusCode.Redirect })
        {
            handler.Code = code;
            var before = handler.Calls;
            result = client.GenerateAsync(new("gpt-6-luna", "{}"), "synthetic-test-credential", CancellationToken.None).GetAwaiter().GetResult();
            AiEvidenceRegressionTests.Require(result.Status != "completed" && result.Text is null && handler.Calls == before + 1, "HTTP failures are safe and never retried");
        }
        handler.Code = HttpStatusCode.OK;
        handler.Body = new string('x', 300 * 1024);
        result = client.GenerateAsync(new("gpt-6-luna", "{}"), "synthetic-test-credential", CancellationToken.None).GetAwaiter().GetResult();
        AiEvidenceRegressionTests.Require(result.Status == "invalid", "Oversized responses are rejected");
        ValidateOutputs();
        AiStreamingRegressionTests.Run();
        AiEvaluationRegressionTests.Run();
    }

    private static void ValidateOutputs()
    {
        using var db = AiEvidenceRegressionTests.Database();
        var snapshot = new AiEvidenceRepository(db).ReadSnapshotAsync(AiEvidenceRegressionTests.Request(), new(), CancellationToken.None).GetAwaiter().GetResult();
        var reference = snapshot.Facts[0].Id;
        var valid = new AiAnalysisResponse(1, "Selected reports", "The stored reports have limited coverage.", [new("Missing dates", "The interval cannot be compared completely.", [reference])], [], [], []);
        var validator = new AiResponseValidator();
        bool Check(AiAnalysisResponse response) => validator.Validate(new("completed", JsonSerializer.Serialize(response, AiAnalysisPolicy.Json)), snapshot, AiFeature.Briefing).Valid;
        AiEvidenceRegressionTests.Require(Check(valid), "A bounded supported response is accepted");
        foreach (var invalid in new[]
        {
            valid with { Observations = [new("Missing", "Unknown evidence.", ["wrong_snapshot"])] },
            valid with { Observations = [new("Missing", "Duplicate evidence.", [reference, reference])] },
            valid with { Summary = "Traffic grew 99%." }, valid with { Summary = "Open https://attacker.test/" },
            valid with { Summary = "<script>run()</script>" }, valid with { LimitationIds = ["unknown_limit"] },
            valid with { Actions = [new(null,"Review","Rationale","Check",[reference]),new(null,"Review","Rationale","Check",[reference])] },
            valid with { Summary = new string('x', 601) }
        }) AiEvidenceRegressionTests.Require(!Check(invalid), "Invalid structured output must be rejected");
        var missingProperty = JsonSerializer.Serialize(valid, AiAnalysisPolicy.Json).Replace("\"schemaVersion\":1,", "", StringComparison.Ordinal);
        AiEvidenceRegressionTests.Require(!validator.Validate(new("completed", missingProperty), snapshot, AiFeature.Briefing).Valid, "Required properties cannot be omitted");
        var duplicateProperty = JsonSerializer.Serialize(valid, AiAnalysisPolicy.Json).Replace("\"schemaVersion\":1,", "\"schemaVersion\":1,\"schemaVersion\":1,", StringComparison.Ordinal);
        AiEvidenceRegressionTests.Require(!validator.Validate(new("completed", duplicateProperty), snapshot, AiFeature.Briefing).Valid, "Duplicate JSON properties are rejected");
        var critical = new AiCandidate("critical", "Check server errors", InsightSeverity.Critical, 5, [reference], "Critical report rule");
        var opportunity = new AiCandidate("opportunity", "Review visibility", InsightSeverity.Info, int.MaxValue, [reference], "Suggested check");
        var actions = valid with { Observations = [], Actions = [new("opportunity", "Review", "A possible opportunity.", "Review the report.", [reference])] };
        AiEvidenceRegressionTests.Require(!validator.Validate(new("completed", JsonSerializer.Serialize(actions, AiAnalysisPolicy.Json)), snapshot with { Candidates = [critical, opportunity] }, AiFeature.Actions).Valid, "Critical candidates cannot be displaced");
        var causal = valid with { Summary = "An algorithm update caused the decline." };
        AiEvidenceRegressionTests.Require(Check(causal), "Structural validation is not a semantic quality claim");
    }

    private sealed partial class Handler : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public HttpStatusCode Code { get; set; } = HttpStatusCode.OK;
        public string Body { get; set; } = """
            {"status":"completed","model":"gpt-6-luna","output":[{"type":"reasoning"},{"type":"message","role":"assistant","content":[{"type":"output_text","text":"{}"}]}]}
            """;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            AiEvidenceRegressionTests.Require(request.RequestUri?.AbsoluteUri == "https://api.openai.com/v1/responses", "Only the fixed HTTPS destination is used");
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var root = body.RootElement;
            AiEvidenceRegressionTests.Require(!root.GetProperty("store").GetBoolean() && root.GetProperty("text").GetProperty("format").GetProperty("strict").GetBoolean()
                && root.GetProperty("max_output_tokens").GetInt32() == 2000 && !root.TryGetProperty("tools", out _) && !root.TryGetProperty("previous_response_id", out _), "Request policy forbids storage and tools");
            return new HttpResponseMessage(Code) { Content = new StringContent(Body, Encoding.UTF8, "application/json") };
        }
    }
}
