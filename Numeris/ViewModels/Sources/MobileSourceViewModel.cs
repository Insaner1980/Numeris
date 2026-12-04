using System;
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
    public Task<string> ConnectAsync(AppReportSource source, AppSourceConfiguration configuration, string secret,
        Func<Uri, Task> openBrowser) => RunAsync(() => sync.ConnectAsync(source, configuration, secret, openBrowser));
    public Task<string> TestAsync(AppReportSource source, AppSourceConfiguration configuration, string secret)
        => RunAsync(() => sync.TestAsync(source, configuration, secret));
    public Task DisconnectAsync(AppReportSource source) => RunAsync(async () =>
    {
        await sync.DisconnectAsync(source);
        return "";
    });

    private async Task<string> RunAsync(Func<Task<string>> action)
    {
        if (!CanRun) return "A mobile connection action is already running.";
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
