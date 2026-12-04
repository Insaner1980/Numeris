using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Numeris.Services.Api;

public sealed class AppReportHttp
{
    private static readonly HttpClient Shared = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(60),
        MaxResponseContentBufferSize = 32 * 1024 * 1024,
    };
    private readonly HttpClient _http;

    public AppReportHttp() : this(Shared) { }
    public AppReportHttp(HttpClient http) => _http = http;

    public async Task<JsonElement> ReadAsync(Uri uri, string token, object? query, CancellationToken ct,
        string provider = "App reporting")
    {
        using var response = await SendAsync(uri, token, query, HttpCompletionOption.ResponseContentRead, ct, provider).ConfigureAwait(false);
        using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        return json.RootElement.Clone();
    }

    internal async Task<HttpResponseMessage> SendAsync(Uri uri, string token, object? query, HttpCompletionOption completion,
        CancellationToken ct, string provider = "App reporting")
    {
        var attempt = 0;
        while (true)
        {
            using var request = new HttpRequestMessage(query is null ? HttpMethod.Get : HttpMethod.Post, uri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (query is not null) request.Content = JsonContent.Create(query);
            var response = await _http.SendAsync(request, completion, ct).ConfigureAwait(false);
            if (response.IsSuccessStatusCode) return response;
            var status = response.StatusCode;
            var retry = response.Headers.RetryAfter;
            var delay = retry?.Delta ?? (retry?.Date - DateTimeOffset.UtcNow) ?? TimeSpan.FromSeconds(2);
            response.Dispose();
            if (++attempt < 3 && status is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable
                && delay <= TimeSpan.FromSeconds(60))
            {
                await Task.Delay(delay < TimeSpan.Zero ? TimeSpan.Zero : delay, ct).ConfigureAwait(false);
                continue;
            }
            throw new ApiRequestException(provider, "read", status);
        }
    }

    internal static Uri Url(string root, string path, params (string Key, string? Value)[] parameters)
        => new(root + path + (parameters.Any(p => p.Value is not null)
            ? "?" + string.Join("&", parameters.Where(p => p.Value is not null)
                .Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value!)}")) : ""));

    internal static JsonElement Get(JsonElement value, string key)
        => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var result) ? result : default;

    internal static string? Text(JsonElement value, string key) => Text(Get(value, key));
    internal static string? Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        _ => null,
    };

    internal static IEnumerable<JsonElement> Items(JsonElement value) => value.ValueKind == JsonValueKind.Array
        ? value.EnumerateArray() : Array.Empty<JsonElement>();

    internal static IEnumerable<JsonElement> PageItems(JsonElement value, string key)
    {
        if (value.ValueKind != JsonValueKind.Object || Get(value, "error").ValueKind != JsonValueKind.Undefined)
            throw new InvalidOperationException("Unexpected app report response.");
        var items = Get(value, key);
        if (items.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Array))
            throw new InvalidOperationException("Unexpected app report row format.");
        return Items(items);
    }

    internal static string Key(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
