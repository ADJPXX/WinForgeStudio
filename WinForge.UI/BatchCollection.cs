using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace WinForge.UI;

// WPF não aceita Add de vários itens em todas as CollectionViews.
// Para um lote, publicar um único Reset depois de completar a alteração.
internal sealed class BatchCollection<T> : ObservableCollection<T>
{
    internal void ReplaceAll(T[] values) => Update(Count, values);

    internal void AppendLast(T[] values, int capacity)
    {
        if (values.Length > capacity) throw new ArgumentOutOfRangeException(nameof(values));
        // Uma linha isolada não precisa invalidar as outras 599 linhas visíveis.
        if (values.Length == 1 && Count == capacity)
        {
            RemoveAt(0);
            Add(values[0]);
            return;
        }
        Update(Math.Max(0, Count + values.Length - capacity), values);
    }

    private void Update(int remove, T[] values)
    {
        if (remove == 0 && values.Length == 0) return;
        if (remove == 0 && values.Length == 1) { Add(values[0]); return; }
        CheckReentrancy();
        if (remove == Count) Items.Clear();
        else if (Items is List<T> list) list.RemoveRange(0, remove);
        else for (int i = 0; i < remove; i++) Items.RemoveAt(0);
        foreach (var item in values) Items.Add(item);
        if (remove != values.Length) OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
