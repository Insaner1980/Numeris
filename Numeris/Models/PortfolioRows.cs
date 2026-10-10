using System;
using System.Collections.Generic;
using Numeris.Helpers;

namespace Numeris.Models;

/// <summary>Overview'n Sites-taulukon rivi: yhden sivuston tärkeimmät luvut valitulta jaksolta.</summary>
public sealed class SiteSummaryRow
{
    public string Domain { get; init; } = "";
    public string Initial => string.IsNullOrEmpty(Domain) ? "" : Domain[..1].ToUpperInvariant();
    public long Visitors { get; init; }
    public bool HasVisitors { get; init; }
    public string VisitorsText => HasVisitors ? DisplayFormat.Number(Visitors) : DisplayFormat.Missing;
    public IReadOnlyList<double> Trend { get; init; } = Array.Empty<double>();
    public double? ChangePct { get; init; }
    public double ChangeValue => ChangePct ?? 0;
    public bool HasChange => ChangePct.HasValue;
    public bool HasNoChange => !ChangePct.HasValue;
    public string GoogleClicksText { get; init; } = DisplayFormat.Missing;
    public string BingClicksText { get; init; } = DisplayFormat.Missing;
    public string VitalsStatus { get; init; } = "";
    public string PageSpeedText { get; init; } = DisplayFormat.Missing;
    public string UptimeText { get; init; } = DisplayFormat.Missing;
    public bool IsSelected { get; init; }
}

/// <summary>Sivu kaikkien lähteiden yli: Web Analyticsin katselut sekä Googlen ja Bingin klikkaukset samalle polulle.</summary>
public sealed class PortfolioPageRow
{
    public string Domain { get; init; } = "";
    public string Path { get; init; } = "/";
    public long PageViews { get; init; }
    public long GoogleClicks { get; init; }
    public long BingClicks { get; init; }
    public string IndexStatus { get; set; } = "";
    public string PageViewsText => DisplayFormat.Number(PageViews);
    public string GoogleClicksText => DisplayFormat.Number(GoogleClicks);
    public string BingClicksText => DisplayFormat.Number(BingClicks);
}

public sealed class DatedValue
{
    public string Date { get; set; } = "";
    public long Value { get; set; }
}

/// <summary>Yhden sivun päiväsarjat sivupaneelia varten, nykyinen ja edellinen jakso samassa haussa.</summary>
public sealed class PageTrafficData
{
    public List<DatedValue> PageViews { get; init; } = new();
    public List<DatedValue> GoogleClicks { get; init; } = new();
    public List<DatedValue> BingClicks { get; init; } = new();
    public long GoogleImpressions { get; init; }
    public double? GooglePosition { get; init; }
    /// <summary>Sivuston (ei sivun) datapäivät, joilla jakson täydellisyys arvioidaan.</summary>
    public int WebAnalyticsCurrentDays { get; init; }
    public int WebAnalyticsPreviousDays { get; init; }
    public int SearchCurrentDays { get; init; }
    public int SearchPreviousDays { get; init; }
}

public sealed class PageQueriesData
{
    public string PeriodStart { get; init; } = "";
    public string PeriodEnd { get; init; } = "";
    public List<PageQueryRow> Rows { get; init; } = new();
}

/// <summary>Sivupaneelin terveysrivi: indeksointi tai PageSpeed-tulos ja sen tila.</summary>
public sealed class PageHealthRow
{
    public string Label { get; init; } = "";
    public string Detail { get; init; } = "";
    public string Value { get; init; } = "";
    public string Status { get; init; } = "";
}
