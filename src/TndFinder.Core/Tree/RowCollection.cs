using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace TndFinder.Core.Tree;

/// <summary>
/// 見えている行の列 (フォルダー ツリーの一覧が表示する。feedback-3 H09)。<see cref="Splice"/> で直す:
/// 出し入れが <see cref="FlatTree.ResetThreshold"/> 行以下なら 1 行ずつの知らせ、超えるなら作り直しの知らせ (Reset) 1 回
/// (WPF の一覧はまとめての追加・削除の知らせを例外にする)。直す前と後に <see cref="Splicing"/> / <see cref="Spliced"/> を出す
/// (表示側が、見えていた行の位置を合わせるため)。
/// </summary>
public sealed class RowCollection<T> : ObservableCollection<T>
{
    public RowCollection()
    {
    }

    public RowCollection(IEnumerable<T> items) : base(items)
    {
    }

    /// <summary>直す前 (列はまだ前のまま)。何も変わらない直しでは出さない。</summary>
    public event EventHandler<RowSplice<T>>? Splicing;

    /// <summary>直したあと (知らせはすべて出し終えている)。</summary>
    public event EventHandler<RowSplice<T>>? Spliced;

    /// <summary><paramref name="splice"/> のとおりに直す。</summary>
    public void Splice(RowSplice<T> splice)
    {
        if (splice.Size == 0)
        {
            return;
        }
        // 前後の知らせは必ず対で出す (知らせの受け手が例外を出しても。Task 4 の 2 回目のレビュー L1)
        try
        {
            Splicing?.Invoke(this, splice);
            if (splice.Size <= FlatTree.ResetThreshold)
            {
                for (var i = 0; i < splice.RemoveCount; i++)
                {
                    RemoveAt(splice.Index);
                }
                for (var i = 0; i < splice.Insert.Count; i++)
                {
                    Insert(splice.Index + i, splice.Insert[i]);
                }
            }
            else
            {
                CheckReentrancy();
                var list = Store();
                list.RemoveRange(splice.Index, splice.RemoveCount);
                list.InsertRange(splice.Index, splice.Insert);
                NotifyReset();
            }
        }
        finally
        {
            // 残した制約 (Task 4 の 3 回目のレビュー): Splicing の受け手 (か直しの途中) が例外を出し、ここで Spliced の受け手も例外を出すと、
            // 後の例外が元の例外を置き換える。今の受け手 (FolderTree の位置合わせ・選択・フォーカスの予約) は例外を出さないので起きない。
            // 例外を出しうる受け手を足すなら、元の例外を預けてから呼ぶ形に直すこと
            Spliced?.Invoke(this, splice);
        }
    }

    /// <summary>
    /// 中身を全部入れ替える (作り直しの知らせ 1 回)。前後に <see cref="Splicing"/> / <see cref="Spliced"/> を出す (全部を抜いて入れ直す直しとして。
    /// 表示側の位置合わせを、食い違いからの作り直しにも効かせる。Task 4 のレビュー C6)。
    /// </summary>
    public void ResetTo(IEnumerable<T> items)
    {
        CheckReentrancy();
        var splice = new RowSplice<T>(0, Count, items.ToList());
        try
        {
            Splicing?.Invoke(this, splice);
            var list = Store();
            list.Clear();
            list.AddRange(splice.Insert);
            NotifyReset();
        }
        finally
        {
            // 残した制約: 上の Splice と同じ (Spliced の受け手の例外が元の例外を置き換える)
            Spliced?.Invoke(this, splice);
        }
    }

    /// <summary>中身の実体 (ObservableCollection の既定の中身は List)。</summary>
    private List<T> Store() => Items as List<T> ?? throw new InvalidOperationException("RowCollection needs a List store");

    private void NotifyReset()
    {
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
