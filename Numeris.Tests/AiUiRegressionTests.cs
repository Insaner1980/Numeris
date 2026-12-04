using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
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
        await store.SavePreferencesAsync(new(true, Sharing: new(ShareAggregates: true,
            ChatConsentVersion: AiPrivacyPolicy.CurrentChatConsentVersion)));
        await database.WriteAsync(c => c.Execute("INSERT OR REPLACE INTO cloudflare_traffic(domain,date,unique_visitors,fetched_at) VALUES('example.test','2026-10-03',20,'2026-10-05')"));
        var dashboard = new DashboardPage(); window.Content = dashboard;
        await Task.Delay(350);
        var action = (Button)dashboard.FindName("AskAiButton");
        typeof(DashboardPage).GetMethod("AskAi_Click", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dashboard, [action, new RoutedEventArgs()]);
        await Until(() => dashboard.Analysis.IsOpen && !dashboard.Analysis.Busy, "Dashboard opens the shared chat panel");
        var dashboardPanel = (AiAnalysisPanel)dashboard.FindName("AnalysisPanel");
        Require(!dashboard.PageDetail.IsOpen && ((TextBox)dashboardPanel.FindName("QuestionBox")).FocusState != FocusState.Unfocused, "Chat opens with focus and without overlapping page details");
        dashboardPanel.UpdateLayout();
        CheckComposerVisible(dashboardPanel);
        typeof(DashboardPage).GetMethod("Analysis_Close", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dashboard, [null, EventArgs.Empty]);
        Require(!dashboard.Analysis.IsOpen && action.FocusState != FocusState.Unfocused, "Closing integrated chat restores focus");
        window.Content = null;
        var fake = new AiAnalysisRegressionTests.FakeClient();
        using var service = new AiAnalysisService(new(database), store,
            CredentialVaultRegressionTests.CreateVault((_, _) => "synthetic-ui-credential"), fake, new());
        using var vm = new AiAnalysisViewModel(service);
        var panel = new AiAnalysisPanel { Width = 560 }; panel.Attach(vm);
        var host = new Grid(); host.Children.Add(panel); window.Content = host;
        window.Title = "Numeris chat test (synthetic)";
        window.AppWindow.Resize(new(900, 780));
        var closed = false;
        panel.CloseRequested += (_, _) => { closed = true; vm.Close(); };
        await vm.OpenAsync(AiEvidenceRegressionTests.Request());
        await Task.Delay(200);
        panel.FocusPanel();
        var editor = (TextBox)panel.FindName("QuestionBox");
        var send = (Button)panel.FindName("GenerateButton");
        Require(fake.Calls == 0 && editor.FocusState != FocusState.Unfocused, "Opening chat focuses the editor without a request");
        if (Environment.GetEnvironmentVariable("NUMERIS_CHAT_UI_HOLD") == "1")
        {
            fake.ChatDelayMilliseconds = 5000;
            Console.WriteLine("CHAT_READY: isolated native chat with synthetic streaming replies; close the panel to finish.");
            for (var i = 0; i < 2400 && !closed; i++) await Task.Delay(250);
            Require(closed && fake.Calls >= 3 && vm.Messages.Count >= 6, "Interactive chat exercised at least three sends and closed explicitly");
            Require(fake.LastRequest!.Conversation!.Length >= 5, "Interactive follow-up retained conversation history");
            await NativeUiRegressionTests.CaptureAsync(panel, directory, "interactive-chat");
            Console.WriteLine($"PASS interactive native chat, requests={fake.Calls}, messages={vm.Messages.Count}, retained history={fake.LastRequest.Conversation.Length}");
            panel.Detach(); window.Content = null;
            return;
        }
        editor.Text = "just testing";
        await Until(() => vm.Draft == "just testing", "Editor changes update the draft");
        fake.Delay = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = vm.SendAsync();
        await Until(() => vm.Messages.LastOrDefault()?.Text == "Hello", "Reply streams before completion");
        Require(vm.Busy && fake.Calls == 1 && editor.IsEnabled && !closed, "Streaming keeps chat open and the editor enabled");
        Require(NativeUiRegressionTests.Descendants(panel).OfType<TextBlock>().Any(t => t.Text == "Hello"), "The first delta is rendered while the response is pending");
        await NativeUiRegressionTests.CaptureAsync(panel, directory, "chat-streaming");
        await vm.SendAsync(); Require(fake.Calls == 1, "Duplicate send while busy does not call the provider");
        editor.Text = "Follow-up\rSecond line";
        await Until(() => vm.Draft.Contains("Second line", StringComparison.Ordinal), "Typing a follow-up preserves the current reply");
        fake.Delay.SetResult(); await pending;
        Require(vm.Messages.Last().Text == "Hello from Numeris." && vm.Draft.Contains("Second line", StringComparison.Ordinal), "Final reply preserves the next draft");
        fake.Delay = null;
        await vm.SendAsync();
        Require(fake.LastRequest!.Conversation is { Length: 3 } history && history[0].Text == "just testing" && history[1].Text == "Hello from Numeris." && history[2].Text.Contains("Second line", StringComparison.Ordinal), "Follow-up includes previous user and assistant messages");
        await NativeUiRegressionTests.CaptureAsync(panel, directory, "chat-conversation");
        fake.Delay = new(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.Draft = "Stop this reply"; pending = vm.SendAsync();
        await Until(() => fake.Calls == 3 && vm.Messages.Last().Text == "Hello", "Cancellation fixture streams");
        vm.Draft = "Keep this draft"; vm.Stop(); await pending;
        Require(vm.State == AiAnalysisState.Cancelled && vm.Draft == "Keep this draft" && !vm.Messages.Last().Complete, "Stop preserves the draft and marks output incomplete");
        fake.Delay = null; fake.Failure = "unauthorized";
        await vm.SendAsync();
        Require(vm.Messages.Last().Text.Contains("key was not accepted", StringComparison.Ordinal) && vm.Draft == "Keep this draft", "Errors are visible and preserve the unsent draft");
        Require(fake.LastRequest!.Conversation!.Length == 5, "Failed and cancelled turns are excluded from context");
        fake.Failure = null;
        vm.MarkStale();
        vm.Close(); await vm.OpenAsync(AiEvidenceRegressionTests.Request(), "Suggested explanation");
        Require(vm.Messages.Count == 8 && vm.Draft == "Keep this draft" && fake.Calls == 4,
            "Refreshing and explaining the same scope preserves the chat and unsent draft");
        var oldReply = vm.Messages.Last();
        var oldText = oldReply.Text;
        vm.State = AiAnalysisState.Preparing;
        vm.Cancel();
        Require(oldReply.Text == oldText, "Canceling preparation must leave an older incomplete reply untouched");

        var transcript = (ScrollViewer)panel.FindName("ResultsScroll");
        oldReply.Text = string.Join('\n', Enumerable.Repeat("A long synthetic reply", 150));
        await Until(() => transcript.ScrollableHeight > 800 && transcript.ScrollableHeight - transcript.VerticalOffset < 80,
            "The live reply follows the transcript bottom");
        transcript.ChangeView(null, transcript.ScrollableHeight - 500, null, true);
        await Until(() => transcript.ScrollableHeight - transcript.VerticalOffset >= 499, "Scroll back into the reply");
        var readOffset = transcript.VerticalOffset;
        var previousHeight = transcript.ScrollableHeight;
        oldReply.Text += "\n" + string.Join('\n', Enumerable.Repeat("More streamed text", 10));
        await Until(() => transcript.ScrollableHeight > previousHeight, "The reply grows while scrolled up");
        await Task.Delay(100);
        Require(Math.Abs(transcript.VerticalOffset - readOffset) < 1, "Streaming must preserve a reader's scroll position");
        vm.NewChat();
        Require(vm.Messages.Count == 0 && vm.Draft == "" && fake.Calls == 4, "New chat clears only local conversation");
        vm.Draft = " "; Require(!send.IsEnabled, "Whitespace cannot be sent");
        foreach (var width in new[] { 560, 320 })
        {
            panel.Width = width; await Task.Delay(100);
            Require(((ScrollViewer)panel.FindName("ResultsScroll")).ScrollableWidth < 1, "Chat never scrolls horizontally");
            Require(!NativeUiRegressionTests.Descendants(panel).OfType<ComboBox>().Any() && !NativeUiRegressionTests.Descendants(panel).OfType<Expander>().Any(), "Chat has no mode or metric menus");
            CheckComposerVisible(panel);
            await NativeUiRegressionTests.CaptureAsync(panel, directory, $"chat-empty-{width}");
        }
        var dialog = new AiSettingsDialog(services.GetRequiredService<AiSettingsViewModel>()) { XamlRoot = panel.XamlRoot };
        var shown = dialog.ShowAsync();
        var loading = typeof(AiSettingsDialog).GetField("_loading", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await Until(() => !(bool)loading.GetValue(dialog)!, "Settings load");
        Require(((PasswordBox)dialog.FindName("KeyBox")).Password.Length == 0, "Saved keys never reload into the field");
        ((CheckBox)dialog.FindName("ConsentBox")).IsChecked = true;
        ((ToggleSwitch)dialog.FindName("QueryToggle")).IsOn = true;
        Require(((CheckBox)dialog.FindName("ConsentBox")).IsChecked == false, "Additional sharing requires consent");
        CheckSettingsLimits(dialog);
        dialog.Hide(); await shown;
        panel.Detach(); window.Content = null;
        Console.WriteLine("PASS Native chat layout, streamed text, history, Stop, errors, drafts and settings boundaries (programmatic component fixture)");
    }
    private static async Task Until(Func<bool> predicate, string message)
    {
        for (var attempt = 0; attempt < 200; attempt++) { if (predicate()) return; await Task.Delay(25); }
        throw new InvalidOperationException(message);
    }
    private static void CheckComposerVisible(AiAnalysisPanel panel)
    {
        foreach (var name in new[] { "QuestionBox", "GenerateButton" })
        {
            var control = (FrameworkElement)panel.FindName(name);
            var position = control.TransformToVisual(panel).TransformPoint(new(0, 0));
            Require(control.ActualHeight > 0 && position.Y >= 0 && position.Y + control.ActualHeight <= panel.ActualHeight + 1, name + " remains visible without scrolling");
        }
    }
    private static void CheckSettingsLimits(AiSettingsDialog dialog)
    {
        var daily = (NumberBox)dialog.FindName("DailyBox");
        var monthly = (NumberBox)dialog.FindName("MonthlyBox");
        var consent = (CheckBox)dialog.FindName("ConsentBox");
        var preferences = typeof(AiSettingsDialog).GetMethod("Preferences", BindingFlags.Instance | BindingFlags.NonPublic)!;
        consent.IsChecked = true; monthly.Value = 5; daily.Value = 20;
        Require(((AiPreferences)preferences.Invoke(dialog, null)!).DailyLimit == 20, "Whole daily limits are accepted");
        foreach (var value in new[] { 20.5, double.NaN })
        {
            daily.Value = value;
            try { preferences.Invoke(dialog, null); throw new InvalidOperationException("Invalid daily limit accepted"); }
            catch (TargetInvocationException ex) when (ex.InnerException is ArgumentException) { }
        }
        daily.Value = double.PositiveInfinity;
        Require(((AiPreferences)preferences.Invoke(dialog, null)!).DailyLimit == 1000, "Number control clamps infinity");
        daily.Value = 20; monthly.Value = double.NaN;
        try { preferences.Invoke(dialog, null); throw new InvalidOperationException("Invalid monthly limit accepted"); }
        catch (TargetInvocationException ex) when (ex.InnerException is ArgumentException) { }
        monthly.Value = 5; consent.IsChecked = false;
        try { preferences.Invoke(dialog, null); throw new InvalidOperationException("Missing consent accepted"); }
        catch (TargetInvocationException ex) when (ex.InnerException is ArgumentException) { }
    }
}
