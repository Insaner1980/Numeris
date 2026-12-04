using System;
using System.Collections.Generic;
using System.Linq;

namespace Numeris.Models.AppReporting;

public static class AppReportCatalog
{
    public const string Package = "com.finnvek.knittools";
    public const string PostHogProject = "274433";
    public const string Helsinki = "Europe/Helsinki";
    public const string PlayTimeZone = "America/Los_Angeles";
    public const string Events = "posthog.events";
    public const string PublisherAnalytics = "posthog.publisher";
    public const string StorePerformance = "play.store.performance";
    public const string Crashlytics = "firebase.crashlytics.catalog";
    internal const string FirebaseDocs = "https://firebase.google.com/docs/reference/crashlytics/rest";
    private const string Exports = "https://support.google.com/googleplay/android-developer/answer/6135870?hl=en";
    private const string VitalsDocs = "https://developers.google.com/play/developer/reporting/reference/rest";
    private const string PublisherDocs = "https://developers.google.com/android-publisher/api-ref/rest";
    private const string PostHogDocs = "https://posthog.com/docs/api";
    private const string Usage = "Usage";
    private const string PeopleAndSessions = "People and sessions";
    private const string OptionalProducts = "Optional products";
    private const string Monetization = "Monetization";

    public static IReadOnlyList<AppReport> Reports { get; } =
    [
        new(Events, AppReportSource.PostHog, Usage, "Event history", AppReportGrain.Event, AppReportAccess.Api,
            "query", "results", "uuid", "query:read", "https://posthog.com/docs/sql",
            "Observed consenting installations. Import also accepts UTF-8 JSON Lines events with the KnitTools project ID.", Helsinki),
        new(PublisherAnalytics, AppReportSource.PostHog, Usage, "KnitTools publisher analytics", AppReportGrain.Interval, AppReportAccess.Local,
            "Cached events", "", "", "PostHog event history", "https://posthog.com/docs/sql",
            "Computed for the selected release build. Consent, complete follow-up and observed history limit the cohort.", Helsinki),
        Hog("event-definitions", Usage, "Event definitions", "event_definitions", "event_definition"),
        Hog("property-definitions", Usage, "Property definitions", "property_definitions", "property_definition"),
        Hog("actions", Usage, "Actions", "actions", "action"),
        Hog("insights", "Saved analytics", "Saved insights", "insights", "insight", limitation: "Saved definitions and results returned by the list endpoint."),
        Hog("dashboards", "Saved analytics", "Dashboards", "dashboards", "dashboard"),
        Hog("annotations", "Saved analytics", "Annotations", "annotations", "annotation"),
        Hog("persons", PeopleAndSessions, "People", "persons", "person"),
        Hog("groups", PeopleAndSessions, "Group types", "groups_types", "group") with { KeyField = "group_type_index" },
        Hog("cohorts", PeopleAndSessions, "Cohorts", "cohorts", "cohort"),
        Hog("flags", OptionalProducts, "Feature flags", "feature_flags", "feature_flag"),
        Hog("experiments", OptionalProducts, "Experiments", "experiments", "experiment"),
        Hog("surveys", OptionalProducts, "Surveys", "surveys", "survey"),
        Hog("recordings", OptionalProducts, "Session recording metadata", "session_recordings", "session_recording",
            AppReportGrain.Event, "Metadata is available here. Recording playback stays in PostHog."),
        Hog("alerts", OptionalProducts, "Alerts", "alerts", "alert"),
        Hog("exports", "Historical data", "Configured batch exports", "batch_exports", "batch_export",
            limitation: "An export definition describes an existing destination. It does not grant access to the exported objects."),
        Planned("posthog.sessions", AppReportSource.PostHog, PeopleAndSessions, "Session summaries and memberships", "Query API",
            PostHogDocs),
        Planned("posthog.warehouse", AppReportSource.PostHog, OptionalProducts, "Warehouse and additional analytics products", "Project schema and Query API", PostHogDocs),

        new(Crashlytics, AppReportSource.Firebase, "Crashlytics", "Available Crashlytics reports", AppReportGrain.Snapshot, AppReportAccess.Api,
            "reports", "reports", "name", "Firebase Crashlytics viewer", FirebaseDocs,
            "Crashlytics v1alpha discovers available reports for the verified Android app."),
        BigQuery("crashlytics", "Crashlytics batch and streaming"),
        BigQuery("sessions", "Firebase Sessions"),
        FirebaseExport("performance", "Performance Monitoring"),
        BigQuery("messaging", "Cloud Messaging delivery export"),
        FirebaseExport("experiments", "A/B Testing and personalization"),
        FirebaseExport("analytics", "Linked app Analytics export"),

        File(StorePerformance, "Acquisition", "Store listing performance", "stats/store_performance", AppReportGrain.Daily),
        File("play.installs", "Acquisition", "Installs and uninstalls", "stats/installs", AppReportGrain.Daily),
        File("play.ratings", "Feedback", "Ratings", "stats/ratings", AppReportGrain.Daily),
        File("play.reviews.history", "Feedback", "Historical review files", "reviews", AppReportGrain.Event),
        Publisher("play.reviews", "Feedback", "Recent written reviews", "reviews", "reviews", "reviewId", AppReportGrain.Event)
            with { Limitation = "Recent new or modified written reviews. Older reviews are available in monthly exports." },
        File("play.crashes", "Quality", "Crash and ANR statistics files", "stats/crashes", AppReportGrain.Daily),
        Vitals("crashRateMetricSet", "Crash rates", "crashRate,userPerceivedCrashRate,distinctUsers"),
        Vitals("anrRateMetricSet", "ANR rates", "anrRate,userPerceivedAnrRate,distinctUsers"),
        Vitals("slowStartRateMetricSet", "Slow startup", "slowStartRate,distinctUsers"),
        Vitals("slowRenderingRateMetricSet", "Slow rendering", "slowRenderingRate20Fps,slowRenderingRate30Fps,distinctUsers"),
        Vitals("excessiveWakeupRateMetricSet", "Excessive wakeups", "excessiveWakeupRate,distinctUsers"),
        Vitals("stuckBackgroundWakelockRateMetricSet", "Background wake locks", "stuckBgWakelockRate,distinctUsers"),
        Vitals("lmkRateMetricSet", "Low-memory kills", "userPerceivedLmkRate,distinctUsers"),
        Vitals("anomalies", "Anomalies", "", "anomalies"),
        Vitals("errorIssues:search", "Error issues", "", "errorIssues"),
        Vitals("errorReports:search", "Error reports", "", "errorReports"),
        Vitals("errorCountMetricSet", "Error counts", "errorReportCount,distinctUsers"),
        Vitals("bitmapMemoryUsageMetricSet", "Bitmap memory usage", "bitmapMemoryUsageP50,bitmapMemoryUsageP75,bitmapMemoryUsageP90,bitmapMemoryUsageP95,bitmapMemoryUsageP99,distinctUsers"),
        Vitals("anonRssAndSwapMemoryUsageMetricSet", "App memory and swap", "anonRssAndSwapMemoryUsageP50,anonRssAndSwapMemoryUsageP75,anonRssAndSwapMemoryUsageP90,anonRssAndSwapMemoryUsageP95,anonRssAndSwapMemoryUsageP99,distinctUsers"),
        Publisher("play.releases", "Releases", "Release summaries", "tracks/production/releases", "releases", "releaseName"),
        Publisher("play.recovery", "Releases", "App recovery", "appRecoveries", "recoveryActions", "appRecoveryId"),
        Publisher("play.products", Monetization, "One-time products", "oneTimeProducts", "oneTimeProducts", "productId"),
        Publisher("play.product.offers", Monetization, "One-time product offers", "oneTimeProducts", "oneTimeProductOffers", "offerId"),
        Publisher("play.subscriptions", Monetization, "Subscription products and base plans", "subscriptions", "subscriptions", "productId"),
        Publisher("play.subscription.offers", Monetization, "Subscription offers", "subscriptions", "subscriptionOffers", "offerId"),
        Publisher("play.voided", Monetization, "Voided purchases", "purchases/voidedpurchases", "voidedPurchases", "orderId",
            AppReportGrain.Transaction) with { Limitation = "Provider-retained voided purchases. Purchase tokens are removed." },
        File("play.subscription.stats", Monetization, "Subscription statistics", "financial-stats/subscriptions", AppReportGrain.Daily),
        File("play.sales", "Finance", "Estimated sales", "sales", AppReportGrain.Transaction),
        File("play.earnings", "Finance", "Settled earnings", "earnings", AppReportGrain.Transaction),
        new("play.orders", AppReportSource.Play, "Finance", "Order details", AppReportGrain.Transaction, AppReportAccess.Lookup,
            "orders/{orderId}", "", "orderId", "View financial data", PublisherDocs,
            "The Publisher API needs an existing order ID. Monthly exports provide discoverable history."),
        Planned("play.listings", AppReportSource.Play, "Releases", "Published listings and availability", "Publisher listing reads require an edit ID", PublisherDocs),
        Planned("play.prelaunch", AppReportSource.Play, "Quality", "Pre-launch and policy reports", "Provider coverage audit", VitalsDocs),
    ];

    public static AppReport? FirebaseReport(string resource, string title)
    {
        var name = resource[(resource.LastIndexOf('/') + 1)..];
        if (name.Length is < 1 or > 100 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
            return null;
        return new($"firebase.crashlytics.report.{name}", AppReportSource.Firebase, "Crashlytics", title,
            AppReportGrain.Interval, AppReportAccess.Api, $"reports/{name}", "groups", "name",
            "Firebase Crashlytics viewer", FirebaseDocs, "The direct API supports at most 90 calendar days per report.");
    }

    private static AppReport Hog(string key, string group, string title, string endpoint, string scope,
        AppReportGrain grain = AppReportGrain.Snapshot, string limitation = "Project-scoped records returned by the provider.")
        => new($"posthog.{key}", AppReportSource.PostHog, group, title, grain, AppReportAccess.Api, endpoint, "results",
            "id", $"{scope}:read", PostHogDocs, limitation, Helsinki);

    private static AppReport FirebaseExport(string key, string title)
        => Planned($"firebase.bigquery.{key}", AppReportSource.Firebase, "Exports", title, "BigQuery export",
            "https://firebase.google.com/docs/projects/bigquery-export");

    private static AppReport BigQuery(string key, string title)
        => new($"firebase.bigquery.{key}", AppReportSource.Firebase, "Exports", title, AppReportGrain.Event,
            AppReportAccess.Api, $"firebase_{key}", "rows", key switch { "sessions" => "session_id", "messaging" => "message_id", _ => "event_id" },
            "BigQuery Data Viewer and Job User", key == "messaging"
                ? "https://firebase.google.com/docs/cloud-messaging/understand-delivery"
                : "https://firebase.google.com/docs/crashlytics/bigquery-dataset-schema",
            "Requires an existing linked export. Explicit load runs dry runs and has a 128 MiB query budget.");

    private static AppReport Planned(string key, AppReportSource source, string group, string title, string method, string docs)
        => new(key, source, group, title, AppReportGrain.Event, AppReportAccess.Pending, method, "", "", "", docs,
            "The native retrieval route is not implemented.");

    private static AppReport File(string key, string group, string title, string path, AppReportGrain grain)
        => new(key, AppReportSource.Play, group, title, grain, AppReportAccess.Export, path, "", "package and report grain",
            "Play report storage or exported CSV/ZIP", Exports, "Each monthly report and breakdown is kept separately.");

    private static AppReport Publisher(string key, string group, string title, string path, string items, string identity,
        AppReportGrain grain = AppReportGrain.Snapshot)
        => new(key, AppReportSource.Play, group, title, grain, AppReportAccess.Api, path, items, identity,
            "Android Publisher access for KnitTools", PublisherDocs, "Current state from the Android Publisher API.");

    private static AppReport Vitals(string path, string title, string metrics, string items = "rows")
        => new($"play.vitals.{path.Replace(":search", "", StringComparison.Ordinal)}", AppReportSource.Play,
            "Quality", title, items == "rows" ? AppReportGrain.Daily : AppReportGrain.Event, AppReportAccess.Api,
            path, items, metrics, "Play Developer Reporting access for KnitTools", VitalsDocs,
            "Observed Play data may be delayed or suppressed. Android vitals retains up to three years.", PlayTimeZone);
}
