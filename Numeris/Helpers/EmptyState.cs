using Microsoft.UI.Xaml;

namespace Numeris.Helpers;

/// <summary>x:Bind-funktiot listojen tyhjän tilan näyttämiseen.</summary>
public static class EmptyState
{
    public static Visibility WhenEmpty(int count) => count == 0 ? Visibility.Visible : Visibility.Collapsed;
}
