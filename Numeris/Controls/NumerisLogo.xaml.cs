using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;

namespace Numeris.Controls;

/// <summary>
/// Numeriksen logo vektorina. <see cref="IsAnimating"/> sytyttää osat vuorotellen vasemmalta oikealle
/// latausilmaisimena; Windowsin animaatiot pois -asetuksella logo pysyy paikallaan.
/// </summary>
public sealed partial class NumerisLogo : UserControl
{
    private static readonly UISettings UiSettings = new();

    public NumerisLogo()
    {
        InitializeComponent();
        Loaded += (_, _) => UpdateAnimation();
        Unloaded += (_, _) => Signal.Stop();
    }

    public static readonly DependencyProperty IsAnimatingProperty =
        DependencyProperty.Register(nameof(IsAnimating), typeof(bool), typeof(NumerisLogo),
            new PropertyMetadata(false, (d, _) => ((NumerisLogo)d).UpdateAnimation()));

    public bool IsAnimating
    {
        get => (bool)GetValue(IsAnimatingProperty);
        set => SetValue(IsAnimatingProperty, value);
    }

    private Storyboard Signal => (Storyboard)Resources["SignalStoryboard"];

    private void UpdateAnimation()
    {
        if (IsAnimating && IsLoaded && UiSettings.AnimationsEnabled) Signal.Begin();
        else Signal.Stop();
    }
}
