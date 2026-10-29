using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Numeris.Controls;
using Numeris.Models;
using Numeris.Services.Ai;
using Numeris.Services.Database;
using Numeris.ViewModels;
using Numeris.Views;

internal static class AiUiRegressionTests
{
    private static void Require(bool condition, string message) => AiEvidenceRegressionTests.Require(condition, message);
    public static async Task RunAsync(Window window, ServiceProvider services, SqliteDatabase database, string? directory)
    {
        var store = services.GetRequiredService<AiLocalStore>();
        await store.SavePreferencesAsync(new(true, Sharing: new(ShareAggregates: true)));
        await database.WriteAsync(c => c.Execute("INSERT INTO cloudflare_traffic(domain,date,unique_visitors,fetched_at) VALUES('example.test','2026-10-03',20,'2026-10-05')"));
        var dashboard = new DashboardPage(); window.Content = dashboard;
        await Task.Delay(350);
        var action = (AppBarButton)dashboard.FindName("AiBriefingButton");
        typeof(DashboardPage).GetMethod("AiBriefing_Click", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dashboard, [action, new RoutedEventArgs()]);
        await Task.Delay(250);
        Require(dashboard.Analysis.IsOpen && !dashboard.PageDetail.IsOpen, "PageAndAiPanelsDoNotOverlap");
        Require(((AiAnalysisRegressionTests.FakeClient)services.GetRequiredService<IOpenAiAnalysisClient>()).Calls == 0, "OpenDoesNotGenerate");
        foreach (var size in new[] { (1440, 900), (1024, 768), (900, 560) })
        {
            window.AppWindow.Resize(new(size.Item1, size.Item2)); await Task.Delay(150);
            await NativeUiRegressionTests.CaptureAsync(dashboard, directory, $"overview-ready-{size.Item1}x{size.Item2}");
        }
        typeof(DashboardPage).GetMethod("Analysis_Close", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dashboard, [null, EventArgs.Empty]);
        Require(!dashboard.Analysis.IsOpen && action.FocusState != FocusState.Unfocused, "CloseRestoresFocus");
        await dashboard.PageDetail.OpenAsync("example.test", "/guide/");
        typeof(DashboardPage).GetMethod("AnalyzePage_Click", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dashboard, [action, new RoutedEventArgs()]);
        await Task.Delay(200);
        Require(dashboard.Analysis.Request?.Scope.PagePath == "/guide/" && !dashboard.PageDetail.IsOpen, "Page analysis captures the original page and hides its panel");
        typeof(DashboardPage).GetMethod("Analysis_Back", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dashboard, [null, EventArgs.Empty]);
        await Task.Delay(150);
        Require(dashboard.PageDetail.IsOpen && !dashboard.Analysis.IsOpen, "Back restores page details without another visible overlay");
        var captured = await services.GetRequiredService<Numeris.Services.Database.Repositories.AiEvidenceRepository>().ReadSnapshotAsync(AiEvidenceRegressionTests.Request(), new(), default);
        typeof(DashboardPage).GetMethod("Analysis_Evidence", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dashboard, [null, new AiEvidenceEventArgs(captured.Facts.First(f => f.Metric == "visitors"))]);
        Require(services.GetRequiredService<ShellViewModel>().SelectedDomain == "example.test", "Evidence opens its captured domain");
        window.Content = null;

        using var vm = services.GetRequiredService<AiAnalysisViewModel>();
        var panel = new AiAnalysisPanel(); panel.Attach(vm);
        var host = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        host.Children.Add(panel); window.Content = host;
        window.AppWindow.Resize(new(900, 900));
        await vm.OpenAsync(AiEvidenceRegressionTests.Request()); await Task.Delay(200);
        var snapshot = vm.Snapshot!;
        var observation = new AiObservation("Recorded activity has limited comparison coverage", "The stored source describes activity in the selected interval. The previous interval is incomplete, so this evidence does not establish a complete period change. Review the source report before deciding what to investigate next.", [snapshot.Facts.First(f => f.Current.HasValue).Id]);
        var response = new AiAnalysisResponse(1, "A focused view of the selected reports", "The available report describes recorded activity. Missing dates and provider coverage limit the interpretation; no cause is established.", [observation], [], [], []);
        var saved = new AiSavedResult("fixture", "fixture", DateTimeOffset.UtcNow, "gpt-6-luna", response, snapshot);
        foreach (var feature in new[] { AiFeature.Page, AiFeature.Change, AiFeature.Actions, AiFeature.Question })
        {
            var request = snapshot.Request with
            {
                Feature = feature,
                TargetMetric = feature == AiFeature.Change ? "visitors" : null,
                Scope = snapshot.Request.Scope with { PagePath = feature == AiFeature.Page ? "/guide/" : null },
                PreparedIntent = feature == AiFeature.Question ? "data_limits" : null,
                Question = feature == AiFeature.Question ? "What can this report not tell me yet?" : null
            };
            vm.Request = request; vm.Snapshot = snapshot with { Request = request };
            vm.Result = saved with
            {
                Snapshot = vm.Snapshot,
                Response = feature switch
                {
                    AiFeature.Change => response with { Hypotheses = [new("Missing coverage may affect interpretation. The stored reports do not establish the cause.", observation.EvidenceIds, "Review the source report and its collection dates.")] },
                    AiFeature.Actions => response with { Observations = [], Actions = [new(null, "Check source coverage", "Paired coverage is incomplete.", "Review the source dates before interpreting a change.", observation.EvidenceIds)] },
                    _ => response
                }
            };
            vm.State = AiAnalysisState.Succeeded; vm.Status = "Synthetic result fixture"; panel.Width = 560;
            await Task.Delay(100);
            await NativeUiRegressionTests.CaptureAsync(panel, directory, $"feature-{feature}");
        }
        var prepared = (ComboBox)panel.FindName("PreparedCombo");
        prepared.SelectedIndex = 1;
        Require(vm.Request!.PreparedIntent == "growth_contributors" && ((TextBox)panel.FindName("QuestionBox")).Text == "Which sites or pages account for the change?", "Prepared question stays visible and captures its local intent");
        vm.Request = snapshot.Request; vm.Snapshot = snapshot;
        await Task.Delay(100);
        Require(vm.Request.Feature == AiFeature.Briefing && ((StackPanel)panel.FindName("Questions")).Visibility == Visibility.Collapsed,
            "Deferred question field events cannot restore the old mode after switching features");
        foreach (var width in new[] { 560, 320 })
        {
            panel.Width = width;
            foreach (var state in new[] { AiAnalysisState.Ready, AiAnalysisState.Generating, AiAnalysisState.Succeeded, AiAnalysisState.Failed, AiAnalysisState.BudgetBlocked })
            {
                vm.Result = state == AiAnalysisState.Ready ? null : saved; vm.State = state;
                vm.Status = state switch { AiAnalysisState.Generating => "Analyzing selected reports", AiAnalysisState.Succeeded => "Saved result", AiAnalysisState.Failed => "The response could not be verified. Your reports have not changed.", AiAnalysisState.BudgetBlocked => "The local request or spending limit has been reached.", _ => "Ready to analyze selected reports." };
                await Task.Delay(100);
                Require(panel.ActualWidth <= width + 1, "Panel width is bounded");
                var scroll = NativeUiRegressionTests.Descendants(panel).OfType<ScrollViewer>().First();
                Require(scroll.ScrollableWidth < 1, "The analysis panel must not scroll horizontally");
                await NativeUiRegressionTests.CaptureAsync(panel, directory, $"panel-{width}-{state}");
            }
            foreach (var expander in NativeUiRegressionTests.Descendants(panel).OfType<Expander>().ToArray()) expander.IsExpanded = true;
            await Task.Delay(100);
            await NativeUiRegressionTests.CaptureAsync(panel, directory, $"panel-{width}-evidence");
        }
        // This is a controlled component text-size fixture, not a change to the user's Windows settings.
        foreach (var text in NativeUiRegressionTests.Descendants(panel).OfType<TextBlock>()) text.FontSize *= 2;
        await Task.Delay(150);
        Require(NativeUiRegressionTests.Descendants(panel).OfType<ScrollViewer>().First().ScrollableWidth < 1, "Compact double-text fixture has no horizontal scroll");
        Require(NativeUiRegressionTests.Descendants(panel).OfType<Button>().Where(b => b.Content is TextBlock text && text.Text == "Open Web Analytics page views")
            .All(b => b.ActualHeight > 40), "Long evidence actions expand vertically in the compact double-text fixture");
        await NativeUiRegressionTests.CaptureAsync(panel, directory, "panel-320-double-text");
        var generate = (Button)panel.FindName("GenerateButton");
        generate.Focus(FocusState.Keyboard); generate.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        await Task.Delay(150);
        var position = generate.TransformToVisual(panel).TransformPoint(new(0, 0));
        Require(position.Y >= 0 && position.Y + generate.ActualHeight <= panel.ActualHeight + 1, "Compact double-text actions remain reachable by scrolling");
        await NativeUiRegressionTests.CaptureAsync(panel, directory, "panel-320-double-text-actions");
        var dialog = new AiSettingsDialog(services.GetRequiredService<AiSettingsViewModel>()) { XamlRoot = panel.XamlRoot };
        var shown = dialog.ShowAsync();
        var loading = typeof(AiSettingsDialog).GetField("_loading", BindingFlags.Instance | BindingFlags.NonPublic)!;
        for (var attempt = 0; attempt < 100 && (bool)loading.GetValue(dialog)!; attempt++) await Task.Delay(50);
        Require(!(bool)loading.GetValue(dialog)!, "Settings finish loading before controls are exercised");
        Require(((PasswordBox)dialog.FindName("KeyBox")).Password.Length == 0, "The settings dialog never reloads a saved key into the field");
        ((CheckBox)dialog.FindName("ConsentBox")).IsChecked = true;
        ((ToggleSwitch)dialog.FindName("QueryToggle")).IsOn = true;
        Require(((CheckBox)dialog.FindName("ConsentBox")).IsChecked == false, "Expanding optional sharing requires a new informed choice");
        CheckSettingsLimits(dialog);
        await NativeUiRegressionTests.CaptureAsync(dialog, directory, "ai-settings");
        dialog.Hide(); await shown;
        panel.Detach(); window.Content = null;
        Console.WriteLine("PASS AI native ready/result/loading/error/budget states, focus restoration and bounded panel fixtures");
    }

    private static void CheckSettingsLimits(AiSettingsDialog dialog)
    {
        var daily = (NumberBox)dialog.FindName("DailyBox");
        var monthly = (NumberBox)dialog.FindName("MonthlyBox");
        var consent = (CheckBox)dialog.FindName("ConsentBox");
        var preferences = typeof(AiSettingsDialog).GetMethod("Preferences", BindingFlags.Instance | BindingFlags.NonPublic)!;
        consent.IsChecked = true;
        monthly.Value = 5;
        daily.Value = 20;
        Require(((AiPreferences)preferences.Invoke(dialog, null)!).DailyLimit == 20, "Whole daily limits are accepted");
        foreach (var value in new[] { 20.5, double.NaN })
        {
            daily.Value = value;
            try { preferences.Invoke(dialog, null); throw new InvalidOperationException("Invalid daily limit accepted: " + value + " became " + daily.Value); }
            catch (TargetInvocationException ex) when (ex.InnerException is ArgumentException) { }
        }
        daily.Value = double.PositiveInfinity;
        Require(((AiPreferences)preferences.Invoke(dialog, null)!).DailyLimit == 1000,
            "The number control clamps positive infinity to its configured maximum");
        daily.Value = 20;
        monthly.Value = double.NaN;
        try { preferences.Invoke(dialog, null); throw new InvalidOperationException("Invalid monthly limit accepted"); }
        catch (TargetInvocationException ex) when (ex.InnerException is ArgumentException) { }
        monthly.Value = 5;
        consent.IsChecked = false;
        try { preferences.Invoke(dialog, null); throw new InvalidOperationException("Missing consent accepted"); }
        catch (TargetInvocationException ex) when (ex.InnerException is ArgumentException) { }
    }
}
