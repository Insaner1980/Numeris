using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Numeris.Models.AppReporting;
using Numeris.Services.Database;
using static Numeris.Services.Api.AppReportHttp;

namespace Numeris.Services.Api;

public sealed class PlayStorageClient(AppReportHttp http)
{
    private const string Root = "https://storage.googleapis.com";
    private static string Bucket(string value) => "/storage/v1/b/" + Uri.EscapeDataString(value) + "/o";

    internal async Task VerifyAsync(string bucket, string token, CancellationToken ct)
        => await http.ReadAsync(Url(Root, Bucket(bucket), ("prefix", "reviews/reviews_" + AppReportCatalog.Package + "_"),
            ("maxResults", "1"), ("fields", "items(name),nextPageToken")), token, null, ct).ConfigureAwait(false);

    internal async IAsyncEnumerable<PlayStorageObject> ListAsync(string bucket, AppReport report, string token,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var prefix = report.Key switch
        {
            "play.sales" => "sales/salesreport_",
            "play.earnings" => "earnings/earnings_",
            _ => $"{report.Operation}/{report.Operation[(report.Operation.LastIndexOf('/') + 1)..]}_{AppReportCatalog.Package}_",
        };
        var visited = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        do
        {
            var response = await http.ReadAsync(Url(Root, Bucket(bucket), ("prefix", prefix),
                ("fields", "items(name,generation,size),nextPageToken"), ("pageToken", cursor)), token, null, ct).ConfigureAwait(false);
            foreach (var item in PageItems(response, "items"))
            {
                var name = Text(item, "name");
                if (name is null || !name.StartsWith(prefix, StringComparison.Ordinal)
                    || !long.TryParse(Text(item, "size"), out var size) || size is <= 0 or > PlayReportFile.MaximumBytes
                    || Text(item, "generation") is not { } generation)
                    continue;
                yield return new(name, generation);
            }
            cursor = Text(response, "nextPageToken");
            if (cursor is not null && !visited.Add(cursor)) throw new InvalidOperationException("Play storage returned a repeated page.");
        } while (cursor is not null);
    }

    internal async Task<MemoryStream> DownloadAsync(string bucket, PlayStorageObject item, string token, CancellationToken ct)
    {
        using var response = await http.SendAsync(Url(Root, $"{Bucket(bucket)}/{Uri.EscapeDataString(item.Name)}",
            ("alt", "media"), ("generation", item.Generation)), token, null,
            System.Net.Http.HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        var result = new MemoryStream();
        try
        {
            var buffer = new byte[64 * 1024];
            int length;
            while ((length = await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) != 0)
            {
                if (result.Length + length > PlayReportFile.MaximumBytes)
                    throw new InvalidDataException("The Play report exceeds the permitted file size.");
                await result.WriteAsync(buffer.AsMemory(0, length), timeout.Token).ConfigureAwait(false);
            }
            result.Position = 0;
            return result;
        }
        catch
        {
            await result.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}

internal sealed record PlayStorageObject(string Name, string Generation);
