using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Numeris.Helpers;
using Numeris.Themes;
using Numeris.ViewModels;
using Numeris.Views;
using Windows.System;

namespace Numeris.Controls;

public sealed partial class AiAnalysisPanel : UserControl
{
    private const double BottomTolerance = 80;
    private bool _followReply = true;
    public AiAnalysisViewModel? ViewModel { get; private set; }
    public event EventHandler? CloseRequested;
    public AiAnalysisPanel()
    {
        InitializeComponent();
        SizeChanged += (_, _) => ContentGrid.Padding = new Thickness(ActualWidth <= 400 ? 16 : 24);
        ResultsScroll.ViewChanging += (_, e) =>
            _followReply = ResultsScroll.ScrollableHeight - e.FinalView.VerticalOffset <= BottomTolerance;
    }
    public void Attach(AiAnalysisViewModel viewModel)
    {
        Detach();
        ViewModel = viewModel;
        viewModel.PropertyChanged += Changed;
        viewModel.Invalidated += Invalidated;
        viewModel.Messages.CollectionChanged += MessagesChanged;
        RebuildMessages(); Render();
    }
    public void Detach()
    {
        if (ViewModel is { } vm)
        {
            vm.PropertyChanged -= Changed;
            vm.Invalidated -= Invalidated;
            vm.Messages.CollectionChanged -= MessagesChanged;
        }
        ViewModel = null;
        _followReply = true;
        MessagesPanel.Children.Clear();
    }
    public void FocusPanel() => QuestionBox.Focus(FocusState.Programmatic);
    private void Changed(object? sender, PropertyChangedEventArgs e) => Render();
    private void Invalidated(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(() => ViewModel?.MarkStale());
    private void MessagesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems is not null)
            foreach (AiChatMessage message in e.NewItems) AddMessage(message);
        else RebuildMessages();
        WelcomeText.Visibility = ViewModel?.Messages.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        _followReply = true;
        ScrollToReply();
    }
    private void RebuildMessages()
    {
        MessagesPanel.Children.Clear();
        if (ViewModel is { } vm) foreach (var message in vm.Messages) AddMessage(message);
        WelcomeText.Visibility = ViewModel?.Messages.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    }
    private void AddMessage(AiChatMessage message)
    {
        var section = new StackPanel { Spacing = 6 };
        section.Children.Add(new TextBlock { Text = message.Role == "user" ? "You" : "Numeris", Style = ThemeResources.Style("MetaTextStyle") });
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Style = ThemeResources.Style("BodyTextStyle") };
        text.SetBinding(TextBlock.TextProperty, new Binding { Source = message, Path = new PropertyPath(nameof(AiChatMessage.Text)), Mode = BindingMode.OneWay });
        text.SizeChanged += (_, _) => { if (_followReply) ScrollToReply(); };
        section.Children.Add(text);
        MessagesPanel.Children.Add(section);
    }
    private void ScrollToReply() => DispatcherQueue.TryEnqueue(() =>
    {
        if (_followReply) ResultsScroll.ChangeView(null, ResultsScroll.ScrollableHeight, null, true);
    });
    private void Render()
    {
        if (ViewModel is not { } vm) return;
        if (vm.Request is { } request)
            ScopeText.Text = string.Join(", ", request.Scope.Domains) + (request.Scope.PagePath ?? "") + "\n" + DisplayFormat.AiDates(request.Scope.Start, request.Scope.End);
        // Keep the editor enabled and in place while a reply streams.
        if (QuestionBox.Text != vm.Draft) QuestionBox.Text = vm.Draft;
        GenerateButton.IsEnabled = vm.CanSend;
        GenerateButton.Visibility = vm.Busy ? Visibility.Collapsed : Visibility.Visible;
        CancelButton.Visibility = vm.Busy ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Text = vm.Status;
        StatusText.Visibility = vm.Status.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
    private void QuestionText_Changed(object sender, TextChangedEventArgs e)
    {
        if (ViewModel is { } vm && vm.Draft != QuestionBox.Text) vm.Draft = QuestionBox.Text;
    }
    private async Task SendAsync()
    {
        if (ViewModel is not { } vm) return;
        vm.Draft = QuestionBox.Text;
        await vm.SendAsync();
        if (vm.IsOpen) FocusPanel();
    }
    private async void Generate_Click(object sender, RoutedEventArgs e) => await SendAsync();
    private void Cancel_Click(object sender, RoutedEventArgs e) => ViewModel?.Stop();
    private void NewChat_Click(object sender, RoutedEventArgs e) { ViewModel?.NewChat(); FocusPanel(); }
    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        var request = ViewModel?.Request;
        var dialog = new AiSettingsDialog(App.Services.GetRequiredService<AiSettingsViewModel>()) { XamlRoot = XamlRoot };
        await dialog.ShowAsync();
        if (request is not null && ViewModel?.IsOpen == true) await ViewModel.OpenAsync(request);
        FocusPanel();
    }
    private void Panel_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape) return;
        e.Handled = true;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }
    private async void Question_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (shift) return;
        e.Handled = true;
        await SendAsync();
    }
}
