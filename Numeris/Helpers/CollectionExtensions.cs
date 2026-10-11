using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Numeris.Helpers;

public static class CollectionExtensions
{
    public static void ReplaceWith<T>(this ObservableCollection<T> target, IEnumerable<T> source)
    {
        target.Clear();
        foreach (var item in source) target.Add(item);
    }
}
