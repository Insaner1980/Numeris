using System;
using System.Collections.Generic;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Numeris.Themes;
using Numeris.ViewModels;
using Numeris.Views;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Numeris;

public sealed partial class MainWindow : Window
{
    private const string PrimaryTextColorResource = "NumerisTextPrimaryColor";

    private static readonly Color Transparent = Color.FromArgb(0, 0, 0, 0);

    private static readonly Dictionary<string, Type> Routes = new()
    {
        ["dashboard"] = typeof(DashboardPage),
        ["apps"] = typeof(AppsPage),
        ["cloudflare"] = typeof(CloudflarePage),
        ["search"] = typeof(SearchConsolePage),
        ["bing"] = typeof(BingPage),
        ["performance"] = typeof(PerformancePage),
        ["health"] = typeof(HealthPage),
        ["sources"] = typeof(SourcesPage),
    };

    private readonly ShellViewModel _shell;

    public MainWindow(ShellViewModel shell)
    {
        _shell = shell;
        InitializeComponent();
        ConfigureCustomTitleBar();
        // Unpackaged-ajossa ikkunalla ei ole omaa ikonia; Alt+Tab ja tehtäväpalkki käyttävät tätä.
        AppWindow.SetIcon(Numeris.Helpers.AppPaths.AppIconPath);
        _shell.NavigationRequested += OnNavigationRequested;
    }

    // Esim. Overview'n huomiolista pyytää siirtymää; valinta navigoi samaa polkua kuin vasen valikko.
    private void OnNavigationRequested(object? sender, string page)
    {
        if (!Routes.ContainsKey(page)) return;
        if (FindNavigationItem(page) is not { } item) return;
        if (ReferenceEquals(NavView.SelectedItem, item)) NavigateToItem(item);
        else NavView.SelectedItem = item;
    }

    private void ConfigureCustomTitleBar()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        ConfigureTitleBarColors();
    }

    private void ConfigureTitleBarColors()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported()) return;

        if (new AccessibilitySettings().HighContrast) return;

        var titleBar = AppWindow.TitleBar;
        titleBar.BackgroundColor = Transparent;
        titleBar.ForegroundColor = ReadColorResource(PrimaryTextColorResource);
        titleBar.InactiveBackgroundColor = Transparent;
        titleBar.InactiveForegroundColor = ReadColorResource("NumerisTextTertiaryColor");
        titleBar.ButtonBackgroundColor = Transparent;
        titleBar.ButtonForegroundColor = ReadColorResource(PrimaryTextColorResource);
        titleBar.ButtonHoverBackgroundColor = ReadColorResource("ControlSurfaceHoverColor");
        titleBar.ButtonHoverForegroundColor = ReadColorResource(PrimaryTextColorResource);
        titleBar.ButtonPressedBackgroundColor = ReadColorResource("ControlSurfacePressedColor");
        titleBar.ButtonPressedForegroundColor = ReadColorResource(PrimaryTextColorResource);
        titleBar.ButtonInactiveBackgroundColor = Transparent;
        titleBar.ButtonInactiveForegroundColor = ReadColorResource("NumerisTextTertiaryColor");
    }

    private static Color ReadColorResource(string key)
    {
        return Application.Current.Resources.TryGetValue(key, out var value) && value is Color color
            ? color
            : Transparent;
    }

    private bool _navigationReady;
    private bool _startupComplete;

    private void NavView_Loaded(object sender, RoutedEventArgs e)
    {
        _navigationReady = true;
        ShowShellWhenReady();
    }

    /// <summary>App kutsuu tätä, kun tietokanta ja legacy-tuonti ovat valmiit; ensimmäinen sivu ladataan vasta silloin.</summary>
    public void CompleteStartup()
    {
        _startupComplete = true;
        ShowShellWhenReady();
    }

    private void ShowShellWhenReady()
    {
        if (!_navigationReady || !_startupComplete) return;
        var item = FindNavigationItem(_shell.LastPage);
        if (item is not null)
        {
            NavView.SelectedItem = item;
        }
        HideSplash();
    }

    // Nopea käynnistys ei välähdä: logo tulee näkyviin vasta, jos käynnistys kestää yli SplashRevealDelay-ajan.
    private void StartupSplash_Loaded(object sender, RoutedEventArgs e)
    {
        if (_startupComplete) return;
        Fade(SplashContent, 1, TimeSpan.FromMilliseconds(ThemeResources.Double("SplashRevealDelayMilliseconds", 300)), null);
    }

    private void HideSplash()
    {
        if (StartupSplash.Visibility == Visibility.Collapsed) return;
        Fade(StartupSplash, 0, TimeSpan.Zero, () =>
        {
            StartupSplash.Visibility = Visibility.Collapsed;
            SplashLogo.IsAnimating = false;
        });
    }

    private static void Fade(UIElement target, double to, TimeSpan delay, Action? completed)
    {
        var animation = new DoubleAnimation
        {
            To = to,
            BeginTime = delay,
            Duration = TimeSpan.FromMilliseconds(ThemeResources.Double("SplashFadeMilliseconds", 220)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, "Opacity");
        var storyboard = new Storyboard { Children = { animation } };
        if (completed is not null) storyboard.Completed += (_, _) => completed();
        storyboard.Begin();
    }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem item) return;
        NavigateToItem(item);
    }

    private void NavigateToItem(NavigationViewItem item)
    {
        if (item.Tag is not string tag) return;
        if (!Routes.TryGetValue(tag, out var pageType)) return;
        _shell.LastPage = tag;
        ContentFrame.Navigate(pageType);
    }

    private NavigationViewItem? FindNavigationItem(string tag)
    {
        foreach (var item in NavView.MenuItems)
        {
            if (item is NavigationViewItem navItem && navItem.Tag as string == tag)
            {
                return navItem;
            }
        }
        foreach (var item in NavView.FooterMenuItems)
        {
            if (item is NavigationViewItem navItem && navItem.Tag as string == tag)
            {
                return navItem;
            }
        }
        return NavView.MenuItems.Count > 0 ? NavView.MenuItems[0] as NavigationViewItem : null;
    }
}
