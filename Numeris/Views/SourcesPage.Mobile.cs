using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Numeris.Models.AppReporting;
using Numeris.Services.Api;
using Numeris.Services.Sync;
using Numeris.ViewModels;
using Numeris.ViewModels.Sources;

namespace Numeris.Views;

public sealed partial class SourcesPage
{
    private const string SignInBrowserUnavailable = "Could not open the browser for Google sign-in. Check your default browser and try again.";
    private static readonly AppSourceConfiguration DefaultFirebaseConfiguration = new(
        Project: "knittools-43974", AppId: "1:906825433664:android:26da1e83e51496fa5155a5");

    private readonly MobileSourceViewModel _mobile = App.Services.GetRequiredService<MobileSourceViewModel>();

    private async Task LoadMobileAsync()
    {
        try
        {
            PostHogState.Status = await StatusAsync(AppReportSource.PostHog);
            FirebaseState.Status = await StatusAsync(AppReportSource.Firebase);
            PlayState.Status = await StatusAsync(AppReportSource.Play);
            var pending = App.Services.GetRequiredService<ShellViewModel>().TakePendingTab("sources");
            if (!Enum.TryParse<AppReportSource>(pending, out var source) || !IsLoaded) return;
            MobileApps.IsExpanded = true;
            var button = source switch
            {
                AppReportSource.Firebase => FirebaseSetup,
                AppReportSource.Play => PlaySetup,
                _ => PostHogSetup,
            };
            button.StartBringIntoView();
            button.Focus(FocusState.Programmatic);
        }
        catch { SetMobileStatus("Mobile connection settings could not be loaded."); }
    }

    private async Task<string> StatusAsync(AppReportSource source)
        => (await _mobile.LoadAsync(source))?.Connected == true ? "Connected" : "Not connected";

    private async void MobileSetup_Click(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: string tag } || !Enum.TryParse<AppReportSource>(tag, out var source)) return;
        PostHogSetup.IsEnabled = FirebaseSetup.IsEnabled = PlaySetup.IsEnabled = false;
        try
        {
            await ShowMobileSetupAsync(source, tag);
        }
        catch (Exception ex) { SetMobileStatus(MobileMessage(ex)); }
        finally { PostHogSetup.IsEnabled = FirebaseSetup.IsEnabled = PlaySetup.IsEnabled = true; }
    }

    private async Task ShowMobileSetupAsync(AppReportSource source, string tag)
    {
        var binding = await _mobile.LoadAsync(source);
        var canDisconnect = binding?.Connected == true || await _mobile.HasPendingCleanupAsync(source);
        var isPostHog = source == AppReportSource.PostHog;
        var isFirebase = source == AppReportSource.Firebase;
        var configuration = binding?.Configuration ?? (isFirebase ? DefaultFirebaseConfiguration : new());
        var title = source == AppReportSource.Play ? "Google Play" : tag;
        var message = source switch
        {
            AppReportSource.PostHog => "EU PostHog project 274433. Enter a personal API key with read scopes for the reports you want to load.",
            AppReportSource.Firebase => "Sign in with a Google OAuth desktop client and an account that can read KnitTools in Firebase and Crashlytics. BigQuery is optional.",
            _ => "Use an OAuth desktop client with the Google account that can read KnitTools in Google Play. Reporting API, Publisher API and optional report storage access are checked separately.",
        };
        var project = new TextBox { Header = "Firebase project ID", Text = configuration.Project };
        var app = new TextBox { Header = "Firebase Android app ID", Text = configuration.AppId };
        var client = new TextBox { Header = "Google OAuth desktop client ID", Text = configuration.ClientId };
        var billing = new TextBox { Header = "BigQuery job project (optional)", Text = configuration.BillingProject };
        var location = new TextBox { Header = "BigQuery dataset location (optional)", Text = configuration.DatasetLocation };
        var bucket = new TextBox { Header = "Play report bucket ID (optional)", Text = configuration.Bucket };
        var secret = new PasswordBox { Header = isPostHog ? "PostHog personal API key" : "Google OAuth client secret" };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var test = new Button { Content = "Test access" };
        var disconnect = new Button { Content = "Disconnect", IsEnabled = canDisconnect };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { test, disconnect } };
        var content = new StackPanel
        {
            Spacing = 8,
            Children = { new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap } },
        };
        UIElement[] fields = source switch
        {
            AppReportSource.Firebase => [project, app, billing, location, client],
            AppReportSource.Play => [client, bucket],
            _ => [],
        };
        foreach (var field in fields) content.Children.Add(field);
        content.Children.Add(secret);
        content.Children.Add(actions);
        content.Children.Add(status);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"{title} settings",
            Content = new ScrollViewer { Content = content },
            PrimaryButtonText = "Connect",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Primary,
        };
        AppSourceConfiguration ReadInput() => new(project.Text, app.Text, bucket.Text, client.Text, billing.Text, location.Text);
        test.Click += async (_, _) =>
        {
            SetBusy(true);
            try { status.Text = await _mobile.TestAsync(source, ReadInput(), secret.Password); }
            catch (Exception ex) { status.Text = MobileMessage(ex); }
            finally { SetBusy(false); }
        };
        disconnect.Click += async (_, _) =>
        {
            SetBusy(true);
            try
            {
                if (!await _mobile.DisconnectAsync(source))
                {
                    status.Text = "Another connection action is still running.";
                    return;
                }
                status.Text = "Disconnected. Previously cached reports are available.";
                canDisconnect = false;
                await LoadMobileAsync();
            }
            catch (Exception ex) { status.Text = MobileMessage(ex); await LoadMobileAsync(); }
            finally { SetBusy(false); }
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            args.Cancel = true;
            SetBusy(true);
            try
            {
                status.Text = isPostHog ? "Checking PostHog access…" : "Waiting for Google sign-in in your browser…";
                status.StartBringIntoView();
                var result = await _mobile.ConnectAsync(source, ReadInput(), secret.Password, LaunchMobileSignInAsync);
                if (!result.Succeeded)
                {
                    status.Text = result.Message;
                    status.StartBringIntoView();
                    return;
                }
                SetMobileStatus(result.Message);
                args.Cancel = false;
            }
            catch (Exception ex)
            {
                status.Text = MobileMessage(ex);
                status.StartBringIntoView();
            }
            finally
            {
                SetBusy(false);
                deferral.Complete();
            }
        };
        MobileStatus.IsOpen = false;
        try { await dialog.ShowAsync(); }
        finally { secret.Password = ""; }
        await LoadMobileAsync();

        void SetBusy(bool busy)
        {
            test.IsEnabled = dialog.IsPrimaryButtonEnabled = !busy;
            disconnect.IsEnabled = !busy && canDisconnect;
        }
    }

    private static async Task LaunchMobileSignInAsync(Uri uri)
    {
        if (!await Windows.System.Launcher.LaunchUriAsync(uri))
            throw new InvalidOperationException(SignInBrowserUnavailable);
    }

    private static string MobileMessage(Exception error) => error switch
    {
        TimeoutException => "Google sign-in timed out. Press Connect to try again.",
        InvalidOperationException and not ApiRequestException when error.Message == SignInBrowserUnavailable
            || error.Message == AppReportingSyncService.DisconnectCleanupPending
            || error.Message.StartsWith("Enter ", StringComparison.Ordinal) => error.Message,
        _ => AppReportingSyncService.SafeMessage(error),
    };

    private void SetMobileStatus(string message)
    {
        MobileStatus.Message = message;
        MobileStatus.IsOpen = true;
    }
}
