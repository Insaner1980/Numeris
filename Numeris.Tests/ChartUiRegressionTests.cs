using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Dapper;
using LiveChartsCore;
using LiveChartsCore.Measure;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.WinUI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Numeris.Controls;
using Numeris.Helpers;
using Numeris.Models;
using Numeris.Services.Database;
using Numeris.Themes;
using Numeris.ViewModels;
using Numeris.Views;

internal static class ChartUiRegressionTests
{
    public static async Task RunAsync(Window window, ServiceProvider services, SqliteDatabase database, string? captures)
    {
        var shell = services.GetRequiredService<ShellViewModel>();
        shell.SelectedDomain = "all";
        shell.SelectedPeriod = Period.Last30Days;
        var page = new DashboardPage();
        window.Content = page;
        await Task.Delay(250);
        await page.ViewModel.LoadAsync();
        Require(page.ViewModel.SearchSeries.All(series => series.Values!.Cast<object?>().All(value => value is null)), "Empty search must not fabricate data");

        var sparseDay = DateTime.Today.AddDays(-3).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        await database.WriteAsync(connection => connection.Execute("""
            INSERT INTO search_console(site_url,date,kind,query,page,clicks,impressions,fetched_at)
            VALUES('sparse.example',@sparseDay,'daily','','',0,50,@sparseDay);
            """, new { sparseDay }));
        shell.SelectedDomain = "sparse.example";
        foreach (var period in new[] { Period.Last7Days, Period.Last30Days, Period.Last90Days })
        {
            shell.SelectedPeriod = period;
            await page.ViewModel.LoadAsync();
            var range = period.ToDateRange();
            var values = ((LineSeries<long?>)page.ViewModel.SearchSeries[0]).Values!.ToArray();
            var labels = page.ViewModel.SearchXAxes[0].Labels!;
            Require(values.Length == range.Days && values[^4] == 0 && values.Count(value => value.HasValue) == 1,
                "A single observed day must retain the selected range, its measured zero and all missing days");
            Require(labels[0] == DisplayFormat.ShortDate(range.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                && labels[^1] == DisplayFormat.ShortDate(range.End.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                "Search chart endpoints must match the selected period");
            Require(page.ViewModel.SearchSeries[1].Values!.Cast<object?>().All(value => value is null), "An absent provider remains entirely unmeasured");
        }
        await database.WriteAsync(connection => connection.Execute("DELETE FROM search_console WHERE site_url='sparse.example'"));
        shell.SelectedDomain = "all";
        shell.SelectedPeriod = Period.Last30Days;

        await database.WriteAsync(connection =>
        {
            for (var offset = 0; offset < 90; offset++)
            {
                var day = DateTime.Today.AddDays(-offset).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                connection.Execute("""
                    INSERT INTO cloudflare_traffic(domain,date,unique_visitors,pageviews,requests,fetched_at)
                    VALUES('charts.example',@day,@visitors,@views,@views,@day);
                    INSERT INTO search_console(site_url,date,kind,query,page,clicks,impressions,ctr,position,country,fetched_at)
                    VALUES('charts.example',@day,'daily','','',@clicks,@impressions,0.1,3,'',@day);
                    """, new { day, visitors = 1800 - offset * 8 + offset % 5 * 60, views = 2500 - offset * 9, clicks = 280 - offset * 2, impressions = 3000 });
                // Missing Bing day must be a gap; a measured zero must remain a zero.
                if (offset != 3)
                    connection.Execute("""
                        INSERT INTO bing_rank_traffic(site_url,date,clicks,impressions,raw_json,fetched_at)
                        VALUES('https://charts.example/',@day,@clicks,500,'{}',@day);
                        """, new { day, clicks = offset == 2 ? 0 : 70 - offset / 2 });
            }
        });
        await shell.RefreshAvailableDomainsAsync();
        await page.ViewModel.LoadAsync();
        var selector = (PeriodSelector)page.FindName("PeriodSelector");
        foreach (var (name, label, period, length) in new[]
        {
            ("Last7Button", "7 days", Period.Last7Days, 7),
            ("Last30Button", "30 days", Period.Last30Days, 30),
            ("Last90Button", "90 days", Period.Last90Days, 90),
            ("AllButton", "All", Period.All, 90),
        })
        {
            var button = (Button)selector.FindName(name);
            Require(Equals(button.Content, label), "Every period must have a visible label, including All");
            ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
            await Task.Delay(150);
            await page.ViewModel.LoadAsync();
            Require(shell.SelectedPeriod == period, "Period buttons must update the report scope");
            var google = (LineSeries<long?>)page.ViewModel.SearchSeries[0];
            var bing = (LineSeries<long?>)page.ViewModel.SearchSeries[1];
            var values = bing.Values!.ToArray();
            Require(values.Length == length && values[^4] is null && values[^3] == 0,
                "Search series must preserve the selected range, missing days and real zeros");
            Require(google.ScalesYAt == 0 && bing.ScalesYAt == 0 && google.Fill is null && bing.Fill is null,
                "Google and Bing must share one scale and have no area fill");
            Require(google.LineSmoothness == 0 && bing.LineSmoothness == 0, "Trend lines must not invent smooth peaks");
        }
        shell.SelectedDomain = "absent.example";
        await page.ViewModel.LoadAsync();
        Require(page.ViewModel.SearchSeries.All(series => series.Values!.Cast<object?>().All(value => value is null)), "Site selection must filter both providers");
        shell.SelectedDomain = "all";
        shell.SelectedPeriod = Period.Last30Days;
        await page.ViewModel.LoadAsync();
        await Task.Delay(600);
        var visitors = (Border)page.FindName("TrafficHeroCard");
        var search = (Border)page.FindName("SearchChartCard");
        foreach (var width in new[] { 1440, 900 })
        {
            window.AppWindow.Resize(new(width, 1000));
            await Task.Delay(200);
            await CaptureCardAsync(visitors, captures, $"visitors-{width}");
            await CaptureCardAsync(search, captures, $"search-{width}");
        }
        var searchChart = Chart((Border)page.FindName("SearchChartHost"));
        Require(searchChart.Legend is ChartLegend && searchChart.Tooltip is ChartTooltip && searchChart.FindingStrategy == FindingStrategy.CompareOnlyXTakeClosest,
            "All series at a date must use the shared tooltip");
        var hovered = searchChart.Series.SelectMany(series => series.Fetch(searchChart.CoreChart)).Where(point => point.Index == 20).ToArray();
        searchChart.Tooltip!.Show(hovered, searchChart.CoreChart);
        await Task.Delay(250);
        await NativeUiRegressionTests.CaptureAsync(search, captures, "search-tooltip");
        searchChart.Tooltip.Hide(searchChart.CoreChart);

        shell.SelectedPeriod = Period.Last7Days;
        var trafficPage = new CloudflarePage();
        window.Content = trafficPage;
        await Task.Delay(200);
        await trafficPage.ViewModel.LoadAsync();
        await Task.Delay(600);
        var traffic = Chart((Border)trafficPage.FindName("TrafficChartHost"));
        Require(traffic.Series.First() is ColumnSeries<long?> bars && bars.MaxBarWidth == 72,
            "Short traffic periods must retain roomy matte columns");
        await NativeUiRegressionTests.CaptureAsync(trafficPage, captures, "daily-traffic");
        var trafficHost = (FrameworkElement)trafficPage.FindName("TrafficChartHost");
        await CaptureCardAsync((Border)((FrameworkElement)trafficHost.Parent).Parent, captures, "daily-traffic-card");
        shell.SelectedPeriod = Period.Last30Days;
        await trafficPage.ViewModel.LoadAsync();
        Require(traffic.Series.First() is LineSeries<long?>, "Long traffic periods must use a line instead of hairline columns");
        var host = new Border { Width = 800, Height = 300 };
        window.Content = host;
        var empty = ChartTheme.AttachChart(host, bars: false);
        ChartTheme.ApplyData(empty, [ChartTheme.CreateLineSeries<long?>("Missing", [null, null], ChartPalette.Accent, false)], [], []);
        Require(empty.Visibility == Visibility.Collapsed, "All-null series must show the empty state, not axes");
        ChartTheme.ApplyData(empty, [ChartTheme.CreateLineSeries<long?>("Zero", [0], ChartPalette.Accent, false)], [], []);
        Require(empty.Visibility == Visibility.Visible, "A measured zero must remain a visible chart");
        window.Content = null;
        Console.WriteLine("PASS charts: four period buttons, provider alignment, gaps, zero, scope, native layout and tooltip");
    }

    private static CartesianChart Chart(Border host) => ((Grid)host.Child).Children.OfType<CartesianChart>().Single();

    private static async Task CaptureCardAsync(FrameworkElement card, string? directory, string name)
    {
        card.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        await Task.Delay(200);
        Require(card.ActualWidth > 0, "Chart card must have a native layout");
        await NativeUiRegressionTests.CaptureAsync(card, directory, name);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
