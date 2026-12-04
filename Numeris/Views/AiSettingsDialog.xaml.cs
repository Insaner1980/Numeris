using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Numeris.Models;
using Numeris.ViewModels;

namespace Numeris.Views;

public sealed partial class AiSettingsDialog : ContentDialog
{
    private readonly AiSettingsViewModel _viewModel;
    private readonly CancellationTokenSource _cancellation = new();
    private bool _loading = true;
    private bool _busy;
    public AiSettingsDialog(AiSettingsViewModel viewModel)
    {
        _viewModel = viewModel; InitializeComponent();
        Opened += async (_, _) => await RunAsync(async () =>
        {
            var state = await _viewModel.LoadAsync(); var p = state.Preferences;
            EnableToggle.IsOn = p.Enabled; ModelCombo.SelectedIndex = p.Model == "gpt-6-luna" ? 0 : 1;
            QueryToggle.IsOn = p.Policy.QueryText; AuditToggle.IsOn = p.Policy.AuditText; ConsentBox.IsChecked = p.Policy.ShareAggregates;
            ChatConsentBox.IsChecked = p.Policy.AllowsChat;
            DailyBox.Value = p.DailyLimit; MonthlyBox.Value = (double)p.MonthlyUsdLimit; KeepToggle.IsOn = p.KeepResults;
            UsageText.Text = AiSettingsViewModel.UsageText(state); _loading = false;
        });
        Closed += (_, _) => { _cancellation.Cancel(); _cancellation.Dispose(); KeyBox.Password = ""; };
    }
    private AiPreferences Preferences()
    {
        if (!double.IsFinite(DailyBox.Value) || !double.IsFinite(MonthlyBox.Value) || !double.IsInteger(DailyBox.Value))
            throw new ArgumentException("Limits must be finite and the daily limit must be a whole number.");
        if (EnableToggle.IsOn && ConsentBox.IsChecked != true)
            throw new ArgumentException("Enabling AI analysis requires an informed sharing choice.");
        return new(EnableToggle.IsOn, ModelCombo.SelectedIndex == 1 ? "gpt-6.1-terra" : "gpt-6-luna",
            new(1, ConsentBox.IsChecked == true, QueryToggle.IsOn, AuditToggle.IsOn,
                ChatConsentBox.IsChecked == true && ConsentBox.IsChecked == true ? AiPrivacyPolicy.CurrentChatConsentVersion : 0),
            (int)DailyBox.Value, (decimal)MonthlyBox.Value, KeepToggle.IsOn);
    }
    private async Task<bool> RunAsync(Func<Task> action)
    {
        if (_busy) return false;
        _busy = true; Fields.IsEnabled = false; IsPrimaryButtonEnabled = false;
        try { await action(); return true; }
        catch (Exception) { StatusText.Text = "The change could not be saved safely. Check the values and sharing choice, then try again."; return false; }
        finally { _busy = false; Fields.IsEnabled = true; IsPrimaryButtonEnabled = !_loading; }
    }
    private async void SaveSettings_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        args.Cancel = !await RunAsync(() => _viewModel.SaveAsync(Preferences())); deferral.Complete();
    }
    private async void SaveKey_Click(object sender, RoutedEventArgs e) => await RunAsync(async () => { await _viewModel.SaveKeyAsync(KeyBox.Password); KeyBox.Password = ""; StatusText.Text = "Key saved."; });
    private async void RemoveKey_Click(object sender, RoutedEventArgs e) => await RunAsync(async () => { await _viewModel.RemoveKeyAsync(); EnableToggle.IsOn = false; KeyBox.Password = ""; StatusText.Text = "OpenAI key removed. AI is disabled."; });
    private async void Clear_Click(object sender, RoutedEventArgs e) => await RunAsync(async () => { await _viewModel.ClearAsync(); StatusText.Text = "Saved analyses cleared. Usage accounting is preserved."; });
    private async void Test_Click(object sender, RoutedEventArgs e) => await RunAsync(async () => { await _viewModel.SaveAsync(Preferences()); StatusText.Text = (await _viewModel.TestAsync(_cancellation.Token)).Message; UsageText.Text = AiSettingsViewModel.UsageText(await _viewModel.LoadAsync()); });
    private void Category_Changed(object sender, RoutedEventArgs e) { if (!_loading && ((ReferenceEquals(sender, QueryToggle) && QueryToggle.IsOn) || (ReferenceEquals(sender, AuditToggle) && AuditToggle.IsOn))) ConsentBox.IsChecked = false; }
    private void Dialog_Closing(ContentDialog sender, ContentDialogClosingEventArgs args) { _cancellation.Cancel(); }
}
