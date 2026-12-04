using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Numeris.Models;

namespace Numeris.Services.Ai;

public interface IOpenAiAnalysisClient
{
    Task<AiClientResult> GenerateAsync(AiModelRequest request, string apiKey, CancellationToken ct, IProgress<string>? progress = null);
}
public sealed partial class OpenAiAnalysisClient : IOpenAiAnalysisClient, IDisposable
{
    private const string InvalidResponse = "invalid";
    private static readonly Uri ResponsesEndpoint = new("https://api.openai.com/v1/responses");
    private readonly HttpClient _http;
    private readonly bool _ownsClient;
    public OpenAiAnalysisClient() : this(new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan }) => _ownsClient = true;
    public OpenAiAnalysisClient(HttpClient http) => _http = http;
    public void Dispose() { if (_ownsClient) _http.Dispose(); }

    public static byte[] SerializeRequest(AiModelRequest request)
    {
        if (!AiAnalysisPolicy.Models.Contains(request.Model)) throw new ArgumentException("Unsupported analysis model.");
        if (request.Conversation is not null) return SerializeChatRequest(request);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            model = request.Model,
            instructions = request.Router ? AiPrompt.RouterInstructions : AiPrompt.Instructions,
            input = request.Input,
            store = false,
            stream = false,
            service_tier = "default",
            reasoning = new { effort = "none" },
            max_output_tokens = request.Router ? 250 : 2000,
            text = new { format = new { type = "json_schema", name = request.Router ? "report_route" : "report_analysis", strict = true, schema = AiPrompt.Schema(request.Router, forProvider: true) } }
        });
        if (bytes.Length > (request.Router ? 4096 : 48 * 1024)) throw new ArgumentException("Choose a narrower report selection.");
        return bytes;
    }

    public async Task<AiClientResult> GenerateAsync(AiModelRequest request, string apiKey, CancellationToken ct, IProgress<string>? progress = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(request.Router ? 15 : 60));
        using var message = new HttpRequestMessage(HttpMethod.Post, ResponsesEndpoint);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        message.Content = new ByteArrayContent(SerializeRequest(request));
        message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        try
        {
            using var response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                var retry = response.Headers.RetryAfter?.Delta?.TotalSeconds
                    ?? (response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow)?.TotalSeconds ?? 30;
                return new(status switch { 401 => "unauthorized", 429 => "rate_limited", _ => "http_error" }, RetryAfterSeconds: (int)Math.Clamp(retry, 1, 3600));
            }
            if (request.Conversation is not null)
                return await ReadChatStreamAsync(response.Content, progress, timeout.Token).ConfigureAwait(false);
            if (response.Content.Headers.ContentLength > 256 * 1024) return new(InvalidResponse);
            await using var source = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var block = new byte[8192];
            int count;
            while ((count = await source.ReadAsync(block, timeout.Token).ConfigureAwait(false)) != 0)
            {
                if (buffer.Length + count > 256 * 1024) return new(InvalidResponse);
                await buffer.WriteAsync(block.AsMemory(0, count), timeout.Token).ConfigureAwait(false);
            }
            using var document = JsonDocument.Parse(buffer.ToArray(), new JsonDocumentOptions { MaxDepth = 32 });
            return ReadResponse(document.RootElement);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new("timeout"); }
        catch (HttpRequestException) { return new("network"); }
        catch (IOException) { return new("network"); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { return new(InvalidResponse); }
    }

    private static AiClientResult ReadResponse(JsonElement root)
    {
        var usage = ReadUsage(root);
        var model = root.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
        if (!root.TryGetProperty("status", out var state) || state.GetString() != "completed") return new("incomplete", Usage: usage, Model: model);
        if (!root.TryGetProperty("output", out var output) || output.ValueKind != JsonValueKind.Array) return new(InvalidResponse, Usage: usage);
        return ReadOutput(output, usage, model);
    }

    private static AiClientResult ReadOutput(JsonElement output, AiTokenUsage? usage, string? model)
    {
        string? text = null;
        foreach (var item in output.EnumerateArray())
        {
            var type = item.GetProperty("type").GetString();
            if (type == "reasoning") continue;
            if (!IsAssistantMessage(item, type)) return new(InvalidResponse, Usage: usage);
            foreach (var content in item.GetProperty("content").EnumerateArray())
            {
                var kind = content.GetProperty("type").GetString();
                if (kind == "refusal") return new("refused", Usage: usage, Model: model);
                if (kind != "output_text" || text is not null) return new(InvalidResponse, Usage: usage);
                text = content.GetProperty("text").GetString();
            }
        }
        return text is null ? new(InvalidResponse, Usage: usage) : new("completed", text, usage, model);
    }

    private static bool IsAssistantMessage(JsonElement item, string? type)
        => type == "message" && item.GetProperty("role").GetString() == "assistant";

    private static AiTokenUsage? ReadUsage(JsonElement root)
    {
        if (!root.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object) return null;
        if (!usage.TryGetProperty("input_tokens", out var input) || !usage.TryGetProperty("output_tokens", out var output)) return null;
        var cached = 0L;
        long? writes = null;
        if (usage.TryGetProperty("input_tokens_details", out var details) && details.ValueKind == JsonValueKind.Object)
        {
            if (details.TryGetProperty("cached_tokens", out var c)) cached = c.GetInt64();
            if (details.TryGetProperty("cache_write_tokens", out var w)) writes = w.GetInt64();
        }
        var reasoning = usage.TryGetProperty("output_tokens_details", out var o) && o.ValueKind == JsonValueKind.Object && o.TryGetProperty("reasoning_tokens", out var r) ? r.GetInt64() : 0;
        var result = new AiTokenUsage(input.GetInt64(), output.GetInt64(), cached, writes, reasoning);
        return result.Input >= 0 && result.Output >= 0 && result.CachedInput >= 0 && result.CachedInput <= result.Input && result.CacheWrite is not < 0 && result.Reasoning >= 0 && result.Reasoning <= result.Output ? result : null;
    }
}
