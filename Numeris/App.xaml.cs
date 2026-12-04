using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Numeris.Services.Api;
using Numeris.Services.Ai;
using Numeris.Services.Auth;
using Numeris.Services.Database;
using Numeris.Services.Database.Repositories;
using Numeris.Services.Insights;
using Numeris.Services.Migration;
using Numeris.Services.Secrets;
using Numeris.Services.Settings;
using Numeris.Services.Sync;
using Numeris.ViewModels;
using Numeris.ViewModels.Sources;
using Numeris.Views;
using System;
using System.Threading.Tasks;

namespace Numeris;

public partial class App : Application
{
    public static IServiceProvider Services { get; private set; } = null!;

    private Window? _window;

    public App()
    {
        InitializeComponent();
        Services = ConfigureServices();
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        _ = Services.GetRequiredService<SqliteDatabase>();
        Services.GetRequiredService<CredentialVault>().RemoveRetiredCredentials();
        var migration = Services.GetRequiredService<LegacyDataMigrationService>();
        await LaunchMainWindow(() => migration.ImportAllAsync().GetAwaiter().GetResult());
    }

    /// <summary>
    /// Ikkuna avautuu heti käynnistysruudun kanssa; legacy-tuonti ajetaan taustalla ja ensimmäinen sivu
    /// ladataan vasta sen jälkeen, jotta raportit näkevät tuodun datan.
    /// </summary>
    internal async Task LaunchMainWindow(Action importLegacyData)
    {
        var window = Services.GetRequiredService<MainWindow>();
        _window = window;
        _window.Activate();

        string? importError = null;
        try
        {
            await Task.Run(importLegacyData);
        }
        catch (Exception ex)
        {
            importError = $"Legacy data import could not finish: {ApiErrorMessage.Sanitize(ex)}. You can continue using Numeris and configure connections in Sources. Import will be retried on the next launch.";
        }

        if (importError is not null)
        {
            Services.GetRequiredService<ShellViewModel>().LegacyImportErrorMessage = importError;
        }

        window.CompleteStartup();
    }

    private static ServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();

        services.AddSingleton<SqliteDatabase>();
        services.AddSingleton<AndroidReportExporter>();
        services.AddSingleton<LegacyDataMigrationService>();
        services.AddSingleton<SettingsStore>();

        services.AddSingleton<SummaryRepository>();
        services.AddSingleton<CloudflareRepository>();
        services.AddSingleton<SearchConsoleRepository>();
        services.AddSingleton<SitemapRepository>();
        services.AddSingleton<WebAnalyticsRepository>();
        services.AddSingleton<HealthRepository>();
        services.AddSingleton<ConnectionsRepository>();
        services.AddSingleton<PerformanceRepository>();
        services.AddSingleton<BingRepository>();
        services.AddSingleton<InsightMetricsRepository>();
        services.AddSingleton<PortfolioRepository>();
        services.AddSingleton<AppReportingRepository>();
        services.AddSingleton<AiEvidenceRepository>();
        services.AddSingleton<AiLocalStore>();
        services.AddSingleton<AiResponseValidator>();
        services.AddSingleton<IOpenAiAnalysisClient>(_ => new OpenAiAnalysisClient());
        services.AddSingleton<AiAnalysisService>();
        services.AddTransient<AiAnalysisViewModel>();
        services.AddTransient<AiSettingsViewModel>();

        services.AddSingleton<UptimeClient>();
        services.AddSingleton<SitemapClient>();
        services.AddSingleton<CloudflareGraphqlClient>();
        services.AddSingleton<CloudflareRumClient>();
        services.AddSingleton<SearchConsoleClient>();
        services.AddSingleton<CruxClient>();
        services.AddSingleton<PageSpeedClient>();
        services.AddSingleton<BingWebmasterClient>();
        services.AddSingleton<GoogleOAuthClient>();
        services.AddSingleton<AppReportHttp>();
        services.AddSingleton<PostHogClient>();
        services.AddSingleton<FirebaseReportingClient>();
        services.AddSingleton<FirebaseBigQueryClient>();
        services.AddSingleton<PlayReportingClient>();
        services.AddSingleton<PlayStorageClient>();
        services.AddSingleton<GoogleOAuthFlow>();
        services.AddSingleton<CredentialVault>();
        services.AddSingleton<CloudflareSyncService>();
        services.AddSingleton<WebAnalyticsSyncService>();
        services.AddSingleton<SearchConsoleSyncService>();
        services.AddSingleton<PerformanceSyncService>();
        services.AddSingleton<BingWebmasterSyncService>();
        services.AddSingleton<AppReportingClients>();
        services.AddSingleton<AppReportingSyncService>();

        services.AddSingleton<ShellViewModel>();
        services.AddTransient<DashboardViewModel>();
        services.AddTransient<AppsViewModel>();
        services.AddTransient<MobileSourceViewModel>();
        services.AddTransient<PageDetailViewModel>();
        services.AddTransient<CloudflareViewModel>();
        services.AddTransient<SearchConsoleViewModel>();
        services.AddTransient<BingViewModel>();
        services.AddTransient<PerformanceViewModel>();
        services.AddTransient<HealthViewModel>();
        services.AddTransient<CloudflareSourceViewModel>();
        services.AddTransient<WebAnalyticsSourceViewModel>();
        services.AddTransient<SearchConsoleSourceViewModel>();
        services.AddTransient<PerformanceSourceViewModel>();
        services.AddTransient<BingSourceViewModel>();
        services.AddTransient<SourcesViewModel>();

        services.AddSingleton<MainWindow>();

        services.AddTransient<DashboardPage>();
        services.AddTransient<AppsPage>();
        services.AddTransient<CloudflarePage>();
        services.AddTransient<SearchConsolePage>();
        services.AddTransient<BingPage>();
        services.AddTransient<PerformancePage>();
        services.AddTransient<HealthPage>();
        services.AddTransient<SourcesPage>();

        return services.BuildServiceProvider();
    }
}
