using Microsoft.UI.Xaml;

namespace Numeris.Helpers;

/// <summary>x:Bind-funktiot raporttisivun latausilmaisimelle: sivu on kiireinen, kun refresh ei ole käytettävissä (lataus tai synkronointi).</summary>
public static class BusyState
{
    public static bool IsBusy(bool canRefresh) => !canRefresh;

    public static Visibility Visibility(bool canRefresh) => canRefresh ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;
}
