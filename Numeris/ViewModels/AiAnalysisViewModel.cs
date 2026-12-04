using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Numeris.Models;
using Numeris.Services.Ai;

namespace Numeris.ViewModels;

public sealed partial class AiChatMessage(string role, string text) : ObservableObject
{
    public string Role { get; } = role;
    public bool Complete { get; set; }
    [ObservableProperty] public partial string Text { get; set; } = text;
}

public sealed partial class AiAnalysisViewModel : ObservableObject, IDisposable
{
    private readonly AiAnalysisService _service;
    private CancellationTokenSource? _requestCancellation;
    private string? _transcriptScope;
    private long _version;
    private bool _disposed;
    public ObservableCollection<AiChatMessage> Messages { get; } = [];
    [ObservableProperty] public partial bool IsOpen { get; set; }
    [ObservableProperty] public partial AiAnalysisState State { get; set; } = AiAnalysisState.Ready;
    [ObservableProperty] public partial string Status { get; set; } = "";
    [ObservableProperty] public partial string Draft { get; set; } = "";
    [ObservableProperty] public partial AiRequest? Request { get; set; }
    public bool Busy => State is AiAnalysisState.Preparing or AiAnalysisState.Generating;
    public bool CanSend => !Busy && Request is not null && State != AiAnalysisState.Disabled && !string.IsNullOrWhiteSpace(Draft);
    public event EventHandler? Invalidated;
    public AiAnalysisViewModel(AiAnalysisService service) { _service = service; _service.SettingsChanged += SettingsChanged; }
    partial void OnStateChanged(AiAnalysisState value) { OnPropertyChanged(nameof(Busy)); OnPropertyChanged(nameof(CanSend)); }
    partial void OnDraftChanged(string value) => OnPropertyChanged(nameof(CanSend));
    partial void OnRequestChanged(AiRequest? value) => OnPropertyChanged(nameof(CanSend));

    public async Task OpenAsync(AiRequest request, string? explanation = null)
    {
        if (_disposed) return;
        Cancel();
        var scope = AiAnalysisPolicy.Hash(request.Scope with { Domains = [.. request.Scope.Domains.Order(StringComparer.Ordinal)] });
        if (_transcriptScope != scope) { Messages.Clear(); Draft = ""; _transcriptScope = scope; }
        Request = null;
        var chatRequest = request with { Feature = AiFeature.Question, Question = null, TargetMetric = null, PreparedIntent = null, FindingId = null };
        IsOpen = true;
        var version = _version;
        _requestCancellation?.Dispose();
        _requestCancellation = new();
        State = AiAnalysisState.Preparing;
        Status = "";
        var prepared = await _service.PrepareAsync(chatRequest, _requestCancellation.Token, forChat: true);
        if (!Current(version)) return;
        Request = chatRequest;
        if (explanation is not null && string.IsNullOrWhiteSpace(Draft)) Draft = explanation;
        State = prepared.State;
        Status = prepared.State == AiAnalysisState.Ready ? "" : prepared.Message;
    }

    public async Task SendAsync()
    {
        if (!CanSend || Request is null || _disposed) return;
        var question = Draft.Trim();
        var conversation = Messages.Where(m => m.Complete).Select(m => new AiChatTurn(m.Role, m.Text)).Append(new("user", question)).ToArray();
        var user = new AiChatMessage("user", question);
        var assistant = new AiChatMessage("assistant", "");
        Messages.Add(user);
        Messages.Add(assistant);
        _requestCancellation?.Dispose();
        _requestCancellation = new();
        var version = Interlocked.Increment(ref _version);
        State = AiAnalysisState.Generating;
        Draft = "";
        Status = "Thinking…";
        var progress = new Progress<string>(delta =>
        {
            if (!Current(version) || _requestCancellation?.IsCancellationRequested != false) return;
            assistant.Text += delta;
            Status = "";
        });
        var result = await _service.ChatAsync(Request, conversation, progress, _requestCancellation.Token);
        if (!Current(version)) return;
        Interlocked.Increment(ref _version);
        if (result.State == AiAnalysisState.Succeeded && result.ChatText is { } text)
        {
            assistant.Text = text;
            user.Complete = assistant.Complete = true;
        }
        else
        {
            assistant.Text += (assistant.Text.Length == 0 ? "" : "\n\n") + result.Message;
            if (Draft.Length == 0) Draft = question;
        }
        State = result.State;
        Status = "";
    }

    public void Stop() => _requestCancellation?.Cancel();
    public void NewChat()
    {
        Cancel(); Messages.Clear(); Draft = "";
        if (State != AiAnalysisState.Disabled) { State = AiAnalysisState.Ready; Status = ""; }
    }
    public void MarkStale()
    {
        Cancel(); Request = null;
        if (IsOpen) { State = AiAnalysisState.Stale; Status = "The report selection changed. Reopen chat for the current reports."; }
    }
    public void Cancel()
    {
        Interlocked.Increment(ref _version);
        _requestCancellation?.Cancel();
        if (Busy)
        {
            var wasGenerating = State == AiAnalysisState.Generating;
            State = AiAnalysisState.Cancelled;
            Status = wasGenerating ? "Reply stopped." : "Chat preparation stopped.";
            if (wasGenerating && Messages.LastOrDefault() is { Role: "assistant", Complete: false } message)
                message.Text += (message.Text.Length == 0 ? "" : "\n\n") + "Reply stopped.";
        }
    }
    public void Close() { Cancel(); IsOpen = false; }
    private bool Current(long version) => !_disposed && IsOpen && version == _version;
    private void SettingsChanged(object? sender, EventArgs e)
    {
        Interlocked.Increment(ref _version);
        Invalidated?.Invoke(this, EventArgs.Empty);
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; Cancel(); _requestCancellation?.Dispose(); _service.SettingsChanged -= SettingsChanged;
    }
}
