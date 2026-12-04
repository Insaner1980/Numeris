using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Numeris.Models.AppReporting;
using Numeris.Services.Database.Repositories;
using Numeris.Services.Sync;

namespace Numeris.ViewModels.Sources;

public sealed partial class MobileSourceViewModel(AppReportingRepository repository, AppReportingSyncService sync) : ObservableObject
{
    private bool _isBusy;
    public bool IsBusy => _isBusy;
    public bool CanRun => !IsBusy;

    public Task<AppReportBinding?> LoadAsync(AppReportSource source) => repository.GetBindingAsync(source);
    public async Task<bool> HasPendingCleanupAsync(AppReportSource source)
        => (await repository.ReadVaultCleanupAsync(source, CancellationToken.None)).Count != 0;
    private const string BusyMessage = "A mobile connection action is already running.";
    public Task<(string Message, bool Succeeded)> ConnectAsync(AppReportSource source, AppSourceConfiguration configuration,
        string secret, Func<Uri, Task> openBrowser)
        => RunAsync(() => sync.ConnectAsync(source, configuration, secret, openBrowser), (BusyMessage, false));
    public Task<string> TestAsync(AppReportSource source, AppSourceConfiguration configuration, string secret)
        => RunAsync(() => sync.TestAsync(source, configuration, secret), BusyMessage);
    public Task<bool> DisconnectAsync(AppReportSource source) => RunAsync(async () =>
    {
        await sync.DisconnectAsync(source);
        return true;
    }, false);

    private async Task<T> RunAsync<T>(Func<Task<T>> action, T busyResult)
    {
        if (!CanRun) return busyResult;
        SetBusy(true);
        try { return await action(); }
        finally { SetBusy(false); }
    }

    private void SetBusy(bool value)
    {
        _isBusy = value;
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(CanRun));
    }
}
