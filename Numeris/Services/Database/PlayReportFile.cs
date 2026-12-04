using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;
using Numeris.Models.AppReporting;
using Numeris.Services.Api;

namespace Numeris.Services.Database;

public sealed partial class PlayReportFile
{
    internal const int MaximumBytes = 64 * 1024 * 1024;
    private const int RowLimit = 128 * 1024;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly string[] DateFormats = ["yyyy-MM-dd", "MMM d, yyyy", "M/d/yyyy"];

    public static PlayReportFile Open(string fileName, Stream content, string? providerGeneration = null)
    {
        if (!content.CanSeek || content.Length is <= 0 or > MaximumBytes)
            throw new InvalidDataException("The Play report file exceeds the permitted size or is empty.");
        var name = Path.GetFileName(fileName);
        var match = ReportName().Match(name);
        if (!match.Success) throw new InvalidDataException("Use the original name of a supported Google Play monthly export.");
        var prefix = match.Groups["report"].Value.ToLowerInvariant();
        var key = prefix switch
        {
            "store_performance" => AppReportCatalog.StorePerformance,
            "installs" => "play.installs",
            "ratings" => "play.ratings",
            "reviews" => "play.reviews.history",
            "crashes" => "play.crashes",
            "subscriptions" => "play.subscription.stats",
            "salesreport" => "play.sales",
            "earnings" => "play.earnings",
            _ => throw new InvalidDataException("Unsupported Play report type."),
        };
        var report = AppReportCatalog.Reports.Single(item => item.Key == key);
        if (!DateOnly.TryParseExact(match.Groups["month"].Value + "01", "yyyyMMdd", Invariant, DateTimeStyles.None, out var month))
            throw new InvalidDataException("The Play report month is invalid.");
        var digest = Convert.ToHexString(SHA256.HashData(content));
        content.Position = 0;
        var breakdown = match.Groups["dimension"].Value;
        var revision = string.IsNullOrWhiteSpace(providerGeneration) ? digest : $"{providerGeneration}:{digest}";
        return new(report, month, name, breakdown, revision, content);
    }

    private readonly Stream _content;

    private PlayReportFile(AppReport report, DateOnly month, string name, string breakdown, string revision, Stream content)
    {
        Report = report;
        Month = month;
        Name = name;
        Breakdown = breakdown;
        Revision = revision;
        _content = content;
    }

    public AppReport Report { get; }
    public DateOnly Month { get; }
    public string Name { get; }
    public string Breakdown { get; }
    public string Revision { get; }
    public string Scope => "monthly:" + Name[..Name.LastIndexOf('.')].ToLowerInvariant();

    public IEnumerable<AppReportRow> ReadRows()
    {
        var sawRow = false;
        var sawApp = false;
        void ObservePackage(bool matches)
        {
            sawRow = true;
            sawApp |= matches;
        }
        if (Path.GetExtension(Name).Equals(".csv", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var row in ReadCsv(_content, ObservePackage)) yield return row;
        }
        else
        {
            using var zip = new ZipArchive(_content, ZipArchiveMode.Read, leaveOpen: true);
            var entries = zip.Entries.Where(entry => entry.Name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (entries.Length is 0 or > 32 || entries.Any(entry => entry.Length > MaximumBytes)
                || entries.Sum(entry => entry.Length) > MaximumBytes)
                throw new InvalidDataException("The Play archive has an unsupported CSV layout or size.");
            foreach (var entry in entries)
            {
                using var stream = entry.Open();
                foreach (var row in ReadCsv(stream, ObservePackage)) yield return row;
            }
        }
        if (sawRow && !sawApp) throw new InvalidDataException("The Play report does not contain any KnitTools rows.");
    }

    private IEnumerable<AppReportRow> ReadCsv(Stream stream, Action<bool> observePackage)
    {
        // Play files use UTF-8 or BOM-marked UTF-16. Read the header once to select the delimiter.
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var (fields, delimiter, package) = ReadHeader(reader);
        using var parser = new TextFieldParser(reader) { HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = false };
        parser.SetDelimiters(delimiter);

        while (!parser.EndOfData)
        {
            string[]? values;
            try { values = parser.ReadFields(); }
            catch (MalformedLineException) { throw new InvalidDataException("A Play report row has invalid CSV quoting."); }
            if (values is null) break;
            if (values.Length != fields.Length || values.Sum(value => value.Length) > RowLimit)
                throw new InvalidDataException("A Play report row has an invalid size or column count.");
            var matches = string.Equals(values[package], AppReportCatalog.Package, StringComparison.Ordinal);
            observePackage(matches);
            if (!matches) continue;

            foreach (var row in MapRow(fields, values)) yield return row;
        }
    }

    private (string[] Fields, string Delimiter, int Package) ReadHeader(StreamReader reader)
    {
        var header = reader.ReadLine();
        if (string.IsNullOrWhiteSpace(header) || header.Length > RowLimit)
            throw new InvalidDataException("The Play report header is invalid.");
        var delimiter = header.Contains('\t') ? "\t" : ",";
        using var headerParser = new TextFieldParser(new StringReader(header)) { HasFieldsEnclosedInQuotes = true };
        headerParser.SetDelimiters(delimiter);
        var fields = headerParser.ReadFields()!;
        if (fields.Length is < 3 or > 256 || fields.Distinct(StringComparer.OrdinalIgnoreCase).Count() != fields.Length)
            throw new InvalidDataException("The Play report columns are invalid.");
        var package = IndexOf(fields, "Package Name", "Package ID");
        if (package < 0)
            throw new InvalidDataException("This report does not contain a package column that proves row ownership.");
        var required = Report.Key switch
        {
            AppReportCatalog.StorePerformance => "Store listing visitors",
            "play.installs" => "Daily Device Installs",
            "play.ratings" => "Daily Average Rating",
            "play.reviews.history" => "Star Rating",
            "play.crashes" => "Daily Crashes",
            "play.subscription.stats" => "New Subscriptions",
            "play.sales" => "Order Number",
            "play.earnings" => "Transaction Type",
            _ => throw new InvalidDataException("Unsupported Play report schema."),
        };
        if (IndexOf(fields, required) < 0)
            throw new InvalidDataException("The Play report columns do not match the monthly report type.");
        return (fields, delimiter, package);
    }

    private IEnumerable<AppReportRow> MapRow(string[] fields, string[] values)
    {
        var data = fields.Zip(values).ToDictionary(pair => pair.First, pair => pair.Second, StringComparer.OrdinalIgnoreCase);
        var date = LocalValue(data, "Date", "Review Submit Date and Time", "Order Charged Date", "Transaction Date");
        var day = ReadReportDay(date);
        var json = JsonSerializer.Serialize(data);
        var importDate = day is { } found ? AppReportPeriod.Format(found) : null;
        var category = LocalValue(data, "Country", "Country/region", "Traffic source", "Device", "App Version Code",
            "Language", "Android OS Version", "Carrier", "Transaction Type", "Product ID");
        var dimension = category;
        if (!string.IsNullOrEmpty(Breakdown))
            dimension = category is null ? Breakdown : $"{Breakdown} / {category}";
        if (Report.Grain == AppReportGrain.Event)
        {
            // A review link is not treated as a Publisher review ID.
            var id = LocalValue(data, "Review Link");
            yield return new(AppReportHttp.Key(id ?? json), "Historical written review", json, importDate, date, dimension,
                Metric: "rating", Amount: ReadAmount(LocalValue(data, "Star Rating")), Unit: "stars");
            yield break;
        }
        if (Report.Grain == AppReportGrain.Transaction)
        {
            var (amount, currency) = ReadTransaction(data);
            yield return new(AppReportHttp.Key(json), LocalValue(data, "Financial Status", "Transaction Type") ?? Report.Title,
                json, importDate, date, dimension, Metric: "amount", Amount: currency is null ? null : amount, Unit: currency);
            yield break;
        }
        var dimensions = fields.Where(field => !IsMetric(field)).Select(field => data[field]);
        var tuple = JsonSerializer.Serialize(dimensions);
        foreach (var field in fields.Where(IsMetric))
        {
            var unit = field.Contains("conversion rate", StringComparison.OrdinalIgnoreCase) ? "ratio" : null;
            yield return new(AppReportHttp.Key(tuple + field), field, json, importDate, Dimension: dimension,
                Metric: field, Amount: ReadAmount(data[field]), Unit: unit);
        }
    }

    private DateOnly? ReadReportDay(string? date)
    {
        var day = ReadDay(date);
        if (day is null && Report.Grain != AppReportGrain.Transaction)
            throw new InvalidDataException("A KnitTools Play row has an invalid date.");
        if (day is { } actual && Report.Grain is AppReportGrain.Daily or AppReportGrain.Event
            && (actual.Year != Month.Year || actual.Month != Month.Month))
            throw new InvalidDataException("A KnitTools Play row lies outside its monthly report.");
        return day;
    }

    private (decimal? Amount, string? Currency) ReadTransaction(Dictionary<string, string> data)
    {
        if (Report.Key == "play.sales")
            return (ReadAmount(LocalValue(data, "Charged Amount")), LocalValue(data, "Currency of Sale"));
        var merchant = ReadAmount(LocalValue(data, "Amount (Merchant Currency)"));
        var merchantCurrency = LocalValue(data, "Merchant Currency");
        return merchant is not null && merchantCurrency is not null ? (merchant, merchantCurrency)
            : (ReadAmount(LocalValue(data, "Amount (Buyer Currency)")), LocalValue(data, "Buyer Currency"));
    }

    private static int IndexOf(string[] fields, params string[] names)
        => Array.FindIndex(fields, field => names.Contains(field.Trim(), StringComparer.OrdinalIgnoreCase));

    private static string? LocalValue(Dictionary<string, string> values, params string[] names)
        => names.Select(name => values.GetValueOrDefault(name)).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

    private static DateOnly? ReadDay(string? text)
    {
        if (DateOnly.TryParseExact(text, DateFormats, Invariant, DateTimeStyles.None, out var day)) return day;
        if (DateTimeOffset.TryParse(text, Invariant, DateTimeStyles.AssumeUniversal, out var date)) return DateOnly.FromDateTime(date.Date);
        return null;
    }

    private static decimal? ReadAmount(string? value)
        => decimal.TryParse(value, NumberStyles.Number, Invariant, out var amount) ? amount : null;

    private static bool IsMetric(string field)
        => field.StartsWith("Daily ", StringComparison.OrdinalIgnoreCase)
            || field.StartsWith("Total ", StringComparison.OrdinalIgnoreCase)
            || field.StartsWith("Current ", StringComparison.OrdinalIgnoreCase)
            || field.StartsWith("Store listing ", StringComparison.OrdinalIgnoreCase)
            || field.EndsWith(" subscriptions", StringComparison.OrdinalIgnoreCase)
            || field.Equals("Installs on active devices", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^(?<report>store_performance|installs|ratings|reviews|crashes|subscriptions)_com\.finnvek\.knittools_(?:[^/\\]+_)?(?<month>\d{6})(?:_(?<dimension>[a-z_]+))?\.csv$|^(?<report>salesreport|earnings)_(?<month>\d{6})(?:_\d+)?\.(?:csv|zip)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReportName();
}
