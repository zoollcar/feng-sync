using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace FengSync.Services;

/// <summary>
/// An <see cref="ObservableCollection{T}"/> that can be refilled in one notification. A bound list that is
/// cleared and re-filled item by item raises one <c>CollectionChanged</c> per row, and each of those is
/// re-evaluated against the live control; for a directory listing or a large plan that is quadratic work
/// for what is really a single replacement.
/// </summary>
public sealed class RangeObservableCollection<T> : ObservableCollection<T>
{
    public void ReplaceAll(IEnumerable<T> items)
    {
        var replacement = items as IList<T> ?? items.ToList();
        Items.Clear();
        foreach (var item in replacement) Items.Add(item);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}