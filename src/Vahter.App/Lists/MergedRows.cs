using System.Collections.ObjectModel;

namespace Vahter.App.Lists;

public interface IListRow<TKey, TData>
{
    TKey Key { get; }

    void Update(TData data);
}

/// <summary>
/// Список строк, который подгоняется под новый кадр на месте: строка живёт, пока жив её ключ.
/// Поэтому не теряются выделение и прокрутка.
/// </summary>
public sealed class MergedRows<TKey, TData, TRow>(Func<TData, TKey> keyOf, Func<TKey, TRow> create)
    where TKey : notnull
    where TRow : class, IListRow<TKey, TData>
{
    private readonly Dictionary<TKey, int> _target = [];
    private readonly Dictionary<TKey, TRow> _byKey = [];

    public ObservableCollection<TRow> Rows { get; } = [];

    public TRow? Find(TKey key) => _byKey.GetValueOrDefault(key);

    /// <summary>Только из потока интерфейса.</summary>
    public void Apply(IReadOnlyList<TData> target)
    {
        _target.Clear();
        for (var i = 0; i < target.Count; i++)
            _target[keyOf(target[i])] = i;

        for (var i = Rows.Count - 1; i >= 0; i--)
        {
            var key = Rows[i].Key;
            if (_target.ContainsKey(key))
                continue;
            _byKey.Remove(key);
            Rows.RemoveAt(i);
        }

        for (var i = 0; i < target.Count; i++)
        {
            var key = keyOf(target[i]);
            if (_byKey.TryGetValue(key, out var row))
            {
                row.Update(target[i]);
                if (!ReferenceEquals(Rows[i], row))
                    MoveInto(i, row);
                continue;
            }

            _byKey[key] = row = create(key);
            row.Update(target[i]);
            Rows.Insert(i, row);
        }
    }

    private void MoveInto(int position, TRow row)
    {
        // Соседняя строка ушла вниз: переносим её одну, а не сдвигаем все остальные
        if (ReferenceEquals(Rows[position + 1], row))
            Rows.Move(position, Math.Min(_target[Rows[position].Key], Rows.Count - 1));
        else
            Rows.Move(Rows.IndexOf(row), position);
    }
}
