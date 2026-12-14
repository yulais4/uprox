using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace UProx.Helpers;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    protected void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public static class CollectionSync
{
    /// <summary>
    /// Makes <paramref name="target"/> equal to <paramref name="source"/> (by key and order) while
    /// reusing existing items, so lists and trees keep selection, scroll position and expansion.
    /// </summary>
    public static void Sync<T, TKey>(
        ObservableCollection<T> target,
        IReadOnlyList<T> source,
        Func<T, TKey> key,
        Action<T, T>? update = null)
        where TKey : notnull
    {
        var wanted = new HashSet<TKey>(source.Select(key));
        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(key(target[i]))) target.RemoveAt(i);
        }

        for (var i = 0; i < source.Count; i++)
        {
            var k = key(source[i]);
            var existingIndex = -1;
            for (var j = i; j < target.Count; j++)
            {
                if (EqualityComparer<TKey>.Default.Equals(key(target[j]), k))
                {
                    existingIndex = j;
                    break;
                }
            }

            if (existingIndex < 0)
            {
                target.Insert(i, source[i]);
            }
            else
            {
                if (existingIndex != i)
                {
                    // Remove + Insert instead of Move: TreeView does not handle Move notifications reliably.
                    var item = target[existingIndex];
                    target.RemoveAt(existingIndex);
                    target.Insert(i, item);
                }
                update?.Invoke(target[i], source[i]);
            }
        }
    }
}
