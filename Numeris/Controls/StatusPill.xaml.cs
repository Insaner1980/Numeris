using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Numeris.Helpers;
using Numeris.Themes;

namespace Numeris.Controls;

public enum StatusTone
{
    Neutral,
    Success,
    Warning,
    Danger,
    Info,
}

/// <summary>Värikoodattu tilapilleri. Sävy päätellään tilatekstistä, ellei sitä aseteta erikseen.</summary>
public sealed partial class StatusPill : UserControl
{
    public StatusPill()
    {
        InitializeComponent();
        Render();
    }

    public static readonly DependencyProperty StatusProperty =
        DependencyProperty.Register(nameof(Status), typeof(string), typeof(StatusPill),
            new PropertyMetadata("", OnPillChanged));

    public static readonly DependencyProperty ToneOverrideProperty =
        DependencyProperty.Register(nameof(ToneOverride), typeof(StatusTone?), typeof(StatusPill),
            new PropertyMetadata(null, OnPillChanged));

    public string Status
    {
        get => (string)GetValue(StatusProperty);
        set => SetValue(StatusProperty, value);
    }

    public StatusTone? ToneOverride
    {
        get => (StatusTone?)GetValue(ToneOverrideProperty);
        set => SetValue(ToneOverrideProperty, value);
    }

    public static StatusTone ToneFor(string? status)
    {
        var normalized = (status ?? "").Trim().Replace('_', ' ').ToLowerInvariant();
        return normalized switch
        {
            "" or "no data" or "unknown" or "not inspected" or "none" => StatusTone.Neutral,
            "indexed" or "pass" or "passed" or "up" or "connected" or "ok" or "good" or "success" or "healthy" => StatusTone.Success,
            "warn" or "warning" or "needs improvement" or "needs work" or "pending" or "stale" or "partial" or "submitted" => StatusTone.Warning,
            "not indexed" or "fail" or "failed" or "down" or "error" or "poor" or "critical" or "excluded" => StatusTone.Danger,
            "info" => StatusTone.Info,
            _ when normalized.StartsWith("submitted and indexed", StringComparison.Ordinal) => StatusTone.Success,
            _ when normalized.Contains("not indexed", StringComparison.Ordinal) || normalized.Contains("error", StringComparison.Ordinal) => StatusTone.Danger,
            _ => StatusTone.Neutral,
        };
    }

    private static void OnPillChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is StatusPill pill)
        {
            pill.Render();
        }
    }

    private void Render()
    {
        // Puuttuva tila näytetään pelkkänä viivana ilman pilleripintaa, jotta tyhjät rivit eivät näytä tilalta.
        var missing = string.IsNullOrWhiteSpace(Status) || Status == DisplayFormat.Missing;
        var text = missing ? DisplayFormat.Missing : DisplayFormat.Humanize(Status);
        var tone = ToneOverride ?? ToneFor(Status);
        PillText.Text = text;
        if (missing && ToneOverride is null)
        {
            PillText.Foreground = ThemeResources.Brush("NumerisTextTertiaryBrush");
            PillSurface.Background = ThemeResources.Brush("TransparentLayerBrush");
            AutomationProperties.SetName(this, "No status");
            return;
        }

        PillText.Foreground = ThemeResources.Brush(tone switch
        {
            StatusTone.Success => "SuccessBrush",
            StatusTone.Warning => "WarningBrush",
            StatusTone.Danger => "DangerBrush",
            StatusTone.Info => "InfoBrush",
            _ => "NumerisTextSecondaryBrush",
        });
        PillSurface.Background = ThemeResources.Brush(tone switch
        {
            StatusTone.Success => "SuccessSubtleBrush",
            StatusTone.Warning => "WarningSubtleBrush",
            StatusTone.Danger => "DangerSubtleBrush",
            StatusTone.Info => "InfoSubtleBrush",
            _ => "NeutralSubtleBrush",
        });
        AutomationProperties.SetName(this, text);
    }
}
