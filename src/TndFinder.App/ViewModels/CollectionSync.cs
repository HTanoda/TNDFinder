using System.Collections.ObjectModel;

namespace TndFinder.App.ViewModels;

/// <summary>
/// ObservableCollection を目標の並びへ差分で寄せる (Clear して入れ直さない)。
/// 消えた要素は RemoveAt、並びが違う要素は Move、新しい要素は Insert。要素は参照で比べる。
/// </summary>
internal static class CollectionSync
{
    public static void Apply<T>(ObservableCollection<T> target, IReadOnlyList<T> desired)
        where T : class
    {
        var keep = new HashSet<T>(desired, ReferenceEqualityComparer.Instance);
        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(target[i]))
            {
                target.RemoveAt(i);
            }
        }

        for (var i = 0; i < desired.Count; i++)
        {
            var item = desired[i];
            if (i < target.Count && ReferenceEquals(target[i], item))
            {
                continue;
            }
            var at = -1;
            for (var j = i + 1; j < target.Count; j++)
            {
                if (ReferenceEquals(target[j], item))
                {
                    at = j;
                    break;
                }
            }
            if (at >= 0)
            {
                target.Move(at, i);
            }
            else
            {
                target.Insert(i, item);
            }
        }
    }
}
