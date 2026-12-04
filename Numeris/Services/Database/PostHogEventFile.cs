using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Numeris.Models.AppReporting;
using static Numeris.Services.Api.AppReportHttp;

namespace Numeris.Services.Database;

internal sealed class PostHogEventFile
{
    private const int MaximumBytes = 64 * 1024 * 1024;
    private const int MaximumRow = 256 * 1024;
    private static readonly TimeZoneInfo Helsinki = TimeZoneInfo.FindSystemTimeZoneById(AppReportCatalog.Helsinki);
    private readonly Stream _data;
    public string Digest { get; }

    public PostHogEventFile(Stream data)
    {
        if (!data.CanSeek || data.Length is <= 0 or > MaximumBytes)
            throw new InvalidDataException("Select an uncompressed PostHog JSON Lines file of at most 64 MiB.");
        Digest = Convert.ToHexString(SHA256.HashData(data));
        data.Position = 0;
        _data = data;
    }

    public IEnumerable<AppReportRow> ReadRows()
    {
        using var reader = new StreamReader(_data, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (line.Length > MaximumRow) throw new InvalidDataException("The PostHog export contains an oversized record.");
            yield return ReadRow(line);
        }
    }

    private static AppReportRow ReadRow(string line)
    {
        JsonDocument eventDocument;
        try { eventDocument = JsonDocument.Parse(line); }
        catch (JsonException) { throw new InvalidDataException("The PostHog export contains an invalid JSON record."); }
        using (eventDocument)
        {
            var item = eventDocument.RootElement;
            if (Text(item, "team_id") != AppReportCatalog.PostHogProject)
                throw new InvalidDataException("Each PostHog event must identify KnitTools project 274433 in team_id.");
            var eventName = Get(item, "event");
            var name = eventName.ValueKind == JsonValueKind.String ? eventName.GetString() : null;
            if (!Guid.TryParse(Text(item, "uuid"), out var uuid) || string.IsNullOrWhiteSpace(name)
                || !DateTimeOffset.TryParse(Text(item, "timestamp"), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var time))
                throw new InvalidDataException("The PostHog export contains an invalid event identifier, name or timestamp.");
            var properties = Get(item, "properties");
            if (properties.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Each PostHog JSON Lines event must contain a properties object.");
            var verification = Text(properties, "traffic") == "verification";
            var day = AppReportPeriod.Format(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time, Helsinki).DateTime));
            return new(uuid.ToString("D"), name, item.GetRawText(), day,
                time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture), verification ? "Verification" : "Product",
                Text(item, "distinct_id"), Text(properties, "$app_version"), Text(properties, "$app_build"), verification);
        }
    }
}
