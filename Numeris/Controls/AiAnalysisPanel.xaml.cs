using System;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Numeris.Helpers;
using Numeris.Models;
using Numeris.Themes;
using Numeris.ViewModels;
using Numeris.Views;
using Windows.System;

namespace Numeris.Controls;

public sealed partial class AiAnalysisPanel : UserControl
{
    public AiAnalysisViewModel? ViewModel { get; private set; }
    public event EventHandler? CloseRequested;
    public event EventHandler? BackRequested;
    public event EventHandler<AiEvidenceEventArgs>? EvidenceRequested;
    private bool _wiring;
    private AiSavedResult? _rendered;
    public AiAnalysisPanel() { InitializeComponent(); SizeChanged += (_, _) => ContentStack.Padding = new Thickness(ActualWidth <= 400 ? 16 : 24); }
    public void Attach(AiAnalysisViewModel viewModel)
    {
        if (ViewModel is not null) { ViewModel.PropertyChanged -= Changed; ViewModel.Invalidated -= Invalidated; }
        ViewModel = viewModel; viewModel.PropertyChanged += Changed; viewModel.Invalidated += Invalidated;
        Render();
    }
    public void Detach()
    {
        if (ViewModel is not null) { ViewModel.PropertyChanged -= Changed; ViewModel.Invalidated -= Invalidated; }
        ViewModel = null;
    }
    public void FocusPanel() => CloseButton.Focus(FocusState.Programmatic);
    private void Changed(object? sender, PropertyChangedEventArgs e) => Render();
    private void Invalidated(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(() => ViewModel?.MarkStale());
    private static TextBlock Text(string text, bool title = false) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Style = ThemeResources.Style(title ? "SectionTitleTextBlockStyle" : "BodyTextStyle"),
        IsTextSelectionEnabled = true
    };
    private void Render()
    {
        if (ViewModel is not { } vm) return;
        RenderControls(vm);
        RenderStatus(vm);
        RenderPreview(vm);
        RenderCoverage(vm);
        if (ReferenceEquals(_rendered, vm.Result)) return;
        _rendered = vm.Result; ResultContent.Children.Clear();
        if (vm.Result is not { } result) return;
        ResultContent.Children.Add(Text(result.Response.Title, true));
        ResultContent.Children.Add(Text(result.Response.Summary));
        RenderObservations(result);
        RenderHypotheses(result);
        RenderActions(result);
        ResultContent.Children.Add(new Expander
        {
            Header = Text("Analysis details"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = Text("Generated " + DisplayFormat.Timestamp(result.CreatedUtc) + ". Model: " + result.Model + ". AI interpretation; factual values are displayed from stored evidence.")
        });
    }
    private void RenderControls(AiAnalysisViewModel vm)
    {
        _wiring = true;
        if (vm.Request is { } request)
        {
            ModeCombo.SelectedIndex = (int)request.Feature;
            ScopeText.Text = string.Join(", ", request.Scope.Domains) + (request.Scope.PagePath is null ? "" : "\n" + request.Scope.PagePath);
            DatesText.Text = DisplayFormat.AiDates(request.Scope.Start, request.Scope.End);
            Questions.Visibility = request.Feature == AiFeature.Question ? Visibility.Visible : Visibility.Collapsed;
            RenderQuestion(request);
            MetricCombo.Visibility = request.Feature is AiFeature.Change or AiFeature.Question ? Visibility.Visible : Visibility.Collapsed;
            ((ComboBoxItem)MetricCombo.Items[4]).IsEnabled = request.Feature != AiFeature.Change;
            MetricCombo.SelectedIndex = request.TargetMetric switch { "visitors" => 1, "google_clicks" => 2, "bing_clicks" => 3, "page_views" => 4, _ => 0 };
            BackButton.Visibility = request.Scope.PagePath is not null ? Visibility.Visible : Visibility.Collapsed;
        }
        _wiring = false;
    }
    private void RenderQuestion(AiRequest request)
    {
        if (request.Feature == AiFeature.Question)
        {
            PreparedCombo.SelectedIndex = request.PreparedIntent switch { "growth_contributors" => 1, "visibility_without_clicks" => 2, "attention_first" => 3, "data_limits" => 4, _ => 0 };
            QuestionBox.IsReadOnly = request.PreparedIntent is not null;
            if (QuestionBox.Text != (request.Question ?? "")) QuestionBox.Text = request.Question ?? "";
        }
    }
    private void RenderStatus(AiAnalysisViewModel vm)
    {
        StatusText.Text = vm.Status;
        LoadingLogo.Visibility = vm.Busy ? Visibility.Visible : Visibility.Collapsed; LoadingLogo.IsAnimating = vm.Busy;
        CancelButton.Visibility = vm.Busy ? Visibility.Visible : Visibility.Collapsed;
        GenerateButton.IsEnabled = !vm.Busy && vm.Request is not null && vm.State != AiAnalysisState.Disabled;
        GenerateButton.Content = Text(vm.Result is null ? "Generate analysis" : "Update analysis");
        ModeCombo.IsEnabled = !vm.Busy;
    }
    private void RenderPreview(AiAnalysisViewModel vm)
    {
        PreviewText.Text = vm.Snapshot is null ? "Selected report facts use opaque site and page identifiers. No data is sent when opening this panel. Review optional query and audit text sharing in AI settings."
            : $"{DisplayFormat.Number(vm.Snapshot.Facts.Length)} bounded facts from {DisplayFormat.Number(vm.Snapshot.Facts.Where(f => f.Current.HasValue).Select(f => f.Source).Distinct().Count())} available datasets. "
                + "Site names, paths, credentials and raw provider responses stay local. Optional text is included only when enabled in AI settings.\n" + vm.Snapshot.Selection;
        if (vm.Snapshot is { } preview) PreviewText.Text += "\nQuery text: " + (preview.Facts.Any(f => f.Source == "google_queries" && f.Text is not null) ? "included." : "not included.")
            + " Audit descriptions: " + (preview.Facts.Any(f => f.Source == "pagespeed_audit" && f.Text is not null) ? "included." : "not included.");
    }
    private void RenderCoverage(AiAnalysisViewModel vm)
    {
        CoverageContent.Children.Clear();
        if (vm.Snapshot is { } snapshot)
        {
            CoverageContent.Children.Add(Text("Limits of this analysis", true));
            foreach (var limit in snapshot.Limitations) CoverageContent.Children.Add(Text(limit.Text));
            var coverage = new StackPanel { Spacing = 12 };
            foreach (var fact in snapshot.Facts) coverage.Children.Add(Fact(fact));
            CoverageContent.Children.Add(new Expander { Header = Text("Data coverage"), Content = coverage, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        }
    }
    private void RenderObservations(AiSavedResult result)
    {
        if (result.Response.Observations.Length > 0) ResultContent.Children.Add(Text(result.Snapshot.Request.Feature == AiFeature.Change ? "Observed" : "What the data shows", true));
        foreach (var observation in result.Response.Observations)
        {
            var section = new StackPanel { Spacing = 12 };
            section.Children.Add(Text(observation.Title, true)); section.Children.Add(Text(observation.Explanation)); section.Children.Add(Evidence(observation.EvidenceIds, result)); ResultContent.Children.Add(section);
        }
    }
    private void RenderHypotheses(AiSavedResult result)
    {
        if (result.Response.Hypotheses.Length > 0) ResultContent.Children.Add(Text("Possible explanations", true));
        foreach (var hypothesis in result.Response.Hypotheses)
        {
            var section = new StackPanel { Spacing = 12 };
            section.Children.Add(Text(hypothesis.Explanation)); section.Children.Add(Text("How to verify", true)); section.Children.Add(Text(hypothesis.VerificationStep));
            section.Children.Add(Evidence(hypothesis.EvidenceIds, result)); ResultContent.Children.Add(section);
        }
    }
    private void RenderActions(AiSavedResult result)
    {
        if (result.Response.Actions.Length > 0) ResultContent.Children.Add(Text("What to check next", true));
        var actionIndex = 0;
        foreach (var action in result.Response.Actions)
        {
            var section = new StackPanel { Spacing = 12 };
            actionIndex++;
            section.Children.Add(Text((result.Snapshot.Request.Feature == AiFeature.Actions ? DisplayFormat.Number(actionIndex) + ". " : "") + action.Title, true)); section.Children.Add(Text(action.Rationale)); section.Children.Add(Text(action.NextCheck));
            var candidate = result.Snapshot.Candidates.FirstOrDefault(c => c.Id == action.CandidateId);
            if (candidate is not null) section.Children.Add(Text("Priority basis: " + candidate.Basis));
            section.Children.Add(Evidence(action.EvidenceIds, result)); ResultContent.Children.Add(section);
        }
    }
    private Expander Evidence(string[] ids, AiSavedResult result)
    {
        var items = new StackPanel { Spacing = 16 };
        foreach (var id in ids) items.Children.Add(Fact(result.Snapshot.Facts.Single(f => f.Id == id)));
        return new Expander { Header = Text("Evidence"), Content = items, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    }
    private StackPanel Fact(AiFact fact)
    {
        var section = new StackPanel { Spacing = 8 };
        section.Children.Add(Text(DisplayFormat.AiMetric(fact.Metric), true));
        section.Children.Add(Text(fact.Target.Domain + (fact.Target.Path is null ? "" : fact.Target.Path)));
        section.Children.Add(Text(DisplayFormat.AiDates(fact.Start, fact.End)));
        if (fact.PreviousStart is { } previousStart && fact.PreviousEnd is { } previousEnd)
            section.Children.Add(Text("Previous interval: " + DisplayFormat.AiDates(previousStart, previousEnd)));
        section.Children.Add(Text("Current: " + DisplayFormat.AiFactValue(fact.Current, fact.Unit) + (fact.Previous is null ? "" : ", previous: " + DisplayFormat.AiFactValue(fact.Previous, fact.Unit))));
        if (fact.Coverage.ExpectedDays > 0) section.Children.Add(Text($"Stored days: {DisplayFormat.Number(fact.Coverage.CurrentDays)} of {DisplayFormat.Number(fact.Coverage.ExpectedDays)}, previous: {DisplayFormat.Number(fact.Coverage.PreviousDays)}. " + (fact.ComparisonState switch { AiComparison.NewActivity => "New activity, no percentage change.", AiComparison.Comparable => "Comparable intervals.", _ => "A complete comparison is unavailable." })));
        if (fact.ObservedAtUtc is not null) section.Children.Add(Text("Stored observation: " + DisplayFormat.Timestamp(fact.ObservedAtUtc)));
        if (fact.Text is not null) section.Children.Add(Text(fact.Text));
        var button = new Button
        {
            Content = Text("Open " + fact.Target.Label),
            Height = double.NaN,
            MinHeight = 40,
            Padding = new Thickness(16, 8, 16, 8),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left
        };
        AutomationProperties.SetName(button, "Open " + fact.Target.Label);
        button.Click += (_, _) => EvidenceRequested?.Invoke(this, new AiEvidenceEventArgs(fact)); section.Children.Add(button);
        return section;
    }
    private async void Mode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_wiring || ViewModel?.Request is not { } request || ModeCombo.SelectedIndex < 0) return;
        var feature = (AiFeature)ModeCombo.SelectedIndex;
        if (feature == request.Feature) return;
        if (feature == AiFeature.Page && request.Scope.PagePath is null) { ViewModel.Status = "Open a page from Top pages, then choose Analyze this page."; return; }
        await ViewModel.OpenAsync(request with { Feature = feature, PreparedIntent = null, Question = null });
    }
    private string? Metric => (MetricCombo.SelectedItem as ComboBoxItem)?.Tag as string;
    private void EditQuestion()
    {
        if (!_wiring && ViewModel?.Request?.Feature == AiFeature.Question)
            ViewModel.EditQuestion(QuestionBox.Text, (PreparedCombo.SelectedItem as ComboBoxItem)?.Tag as string, Metric);
    }
    private void Question_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_wiring || ViewModel?.Request?.Feature != AiFeature.Question) return;
        _wiring = true;
        QuestionBox.Text = PreparedCombo.SelectedIndex switch
        {
            1 => "Which sites or pages account for the change?",
            2 => "Where did impressions grow without more clicks?",
            3 => "What should I investigate first?",
            4 => "What can this report not tell me yet?",
            _ => ""
        };
        QuestionBox.IsReadOnly = PreparedCombo.SelectedIndex > 0;
        _wiring = false; EditQuestion();
    }
    private void QuestionText_Changed(object sender, TextChangedEventArgs e) => EditQuestion();
    private async void Metric_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_wiring || ViewModel?.Request is not { } request || request.TargetMetric == Metric) return;
        if (request.Feature == AiFeature.Question) EditQuestion();
        else await ViewModel.OpenAsync(request with { TargetMetric = Metric });
    }
    private async void Generate_Click(object sender, RoutedEventArgs e) { if (ViewModel is not null) await ViewModel.GenerateAsync(ViewModel.Result is null); }
    private void Cancel_Click(object sender, RoutedEventArgs e) => ViewModel?.Cancel();
    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
    private void Back_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);
    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        var request = ViewModel?.Request;
        var dialog = new AiSettingsDialog(App.Services.GetRequiredService<AiSettingsViewModel>()) { XamlRoot = XamlRoot };
        await dialog.ShowAsync();
        if (request is not null && ViewModel?.IsOpen == true) await ViewModel.OpenAsync(request);
    }
    private void Panel_KeyDown(object sender, KeyRoutedEventArgs e) { if (e.Key == VirtualKey.Escape) { e.Handled = true; CloseRequested?.Invoke(this, EventArgs.Empty); } }
    private async void Question_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))
        { e.Handled = true; if (ViewModel is not null) await ViewModel.GenerateAsync(); }
    }
}

public sealed class AiEvidenceEventArgs(AiFact fact) : EventArgs
{
    public AiFact Fact { get; } = fact;
}
