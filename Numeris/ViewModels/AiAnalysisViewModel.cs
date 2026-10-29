using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Numeris.Models;
using Numeris.Services.Ai;

namespace Numeris.ViewModels;

public sealed partial class AiAnalysisViewModel : ObservableObject, IDisposable
{
    private readonly AiAnalysisService _service;
    private CancellationTokenSource? _requestCancellation;
    private long _version;
    private bool _disposed;
    [ObservableProperty] public partial bool IsOpen { get; set; }
    [ObservableProperty] public partial AiAnalysisState State { get; set; } = AiAnalysisState.Ready;
    [ObservableProperty] public partial string Status { get; set; } = "";
    [ObservableProperty] public partial AiSavedResult? Result { get; set; }
    [ObservableProperty] public partial AiEvidenceSnapshot? Snapshot { get; set; }
    [ObservableProperty] public partial AiRequest? Request { get; set; }
    public bool Busy => State is AiAnalysisState.Preparing or AiAnalysisState.Generating or AiAnalysisState.Validating;
    public event EventHandler? Invalidated;
    public AiAnalysisViewModel(AiAnalysisService service) { _service = service; _service.SettingsChanged += SettingsChanged; }
    partial void OnStateChanged(AiAnalysisState value) => OnPropertyChanged(nameof(Busy));

    public async Task OpenAsync(AiRequest request)
    {
        Cancel();
        if (_disposed) return;
        Request = request; Result = null; Snapshot = null; IsOpen = true;
        var version = _version;
        _requestCancellation = new();
        State = AiAnalysisState.Preparing; Status = "Preparing report data";
        var prepared = await _service.PrepareAsync(request, _requestCancellation.Token);
        if (Current(version)) Apply(prepared);
    }
    public async Task GenerateAsync(bool useCache = true)
    {
        if (Busy || Request is null || _disposed) return;
        Cancel();
        var version = _version;
        _requestCancellation = new();
        State = AiAnalysisState.Preparing; Status = Result is null ? "Preparing report data" : "Updating";
        var progress = new Progress<AiAnalysisState>(state =>
        {
            if (!Current(version)) return;
            State = state;
            Status = state switch { AiAnalysisState.Generating => "Analyzing selected reports", AiAnalysisState.Validating => "Checking the analysis", _ => "Preparing report data" };
        });
        var result = await _service.AnalyzeAsync(Request, useCache, _requestCancellation.Token, progress);
        if (Current(version))
        {
            Interlocked.Increment(ref _version);
            Apply(result);
        }
    }
    public void EditQuestion(string question, string? intent, string? metric)
    {
        Cancel(); Result = null; Snapshot = null;
        if (Request is not null) Request = Request with { Feature = AiFeature.Question, Question = question, PreparedIntent = intent, TargetMetric = metric };
        State = AiAnalysisState.Ready; Status = "Ready to send a question about the selected reports.";
    }
    public void MarkStale()
    {
        Cancel();
        if (!IsOpen) return;
        State = AiAnalysisState.Stale; Status = "The report selection or data changed. Reopen analysis for the current selection.";
        Request = null; Snapshot = null; Result = null;
    }
    public void Cancel()
    {
        Interlocked.Increment(ref _version);
        _requestCancellation?.Cancel(); _requestCancellation?.Dispose(); _requestCancellation = null;
        if (Busy) { State = AiAnalysisState.Cancelled; Status = "Analysis cancelled. Requests already sent may still incur a charge."; }
    }
    public void Close() { Cancel(); IsOpen = false; Result = null; Snapshot = null; }
    private bool Current(long version) => !_disposed && IsOpen && version == _version;
    private void Apply(AiRunResult run)
    {
        State = run.State; Status = run.Message; Snapshot = run.Snapshot ?? Snapshot;
        if (run.Result is not null) Result = run.Result;
        else if (Result is not null && run.State is AiAnalysisState.Failed or AiAnalysisState.Cancelled or AiAnalysisState.BudgetBlocked)
        { Status += " The previous analysis remains below."; Snapshot = Result.Snapshot; }
    }
    private void SettingsChanged(object? sender, EventArgs e)
    {
        // Store notifications can originate on a worker; the host marshals presentation changes.
        Interlocked.Increment(ref _version);
        Invalidated?.Invoke(this, EventArgs.Empty);
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; Cancel(); _service.SettingsChanged -= SettingsChanged;
    }
}
