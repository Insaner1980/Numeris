using System.Linq;
using Microsoft.UI.Xaml.Controls;

namespace Numeris.Helpers;

public static class SelectorBarExtensions
{
    /// <summary>Valitsee tabin <c>Tag</c>-arvolla; tuntematon tai puuttuva tagi valitsee ensimmäisen tabin.</summary>
    public static void SelectTab(this SelectorBar bar, string? tag)
        => bar.SelectedItem = bar.Items.FirstOrDefault(item => item.Tag as string == tag) ?? bar.Items[0];
}
