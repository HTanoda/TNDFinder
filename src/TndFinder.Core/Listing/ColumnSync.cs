using TndFinder.Core.Model;

namespace TndFinder.Core.Listing;

/// <summary>一覧の列を新しい一覧 (タブ) に合わせるときの手 (<see cref="ColumnSync.Plan"/>)。</summary>
public enum ColumnSyncAction
{
    /// <summary>列も幅も同じ。列はそのまま (並べ替えの印だけ合わせる)。</summary>
    Keep,

    /// <summary>キーと順は同じで、幅だけが違う。列はそのままで、違う幅だけを置き換える。</summary>
    Widths,

    /// <summary>キー・順・数のどれかが違う (または今の列が無い)。列を作り直す。</summary>
    Rebuild,
}

/// <summary>
/// 一覧の View が別の一覧 (タブ) の ViewModel に差し替わったとき、今の列 (<paramref name="current"/>) を
/// 新しい一覧の列 (<paramref name="wanted"/>) に合わせる手を決める (feedback-2 Task 2)。列の作り直しは
/// 実体化した行のセルも作り直すので、キーと順が同じなら列を使い回す。
/// </summary>
public static class ColumnSync
{
    public static ColumnSyncAction Plan(IReadOnlyList<ColumnSpec> current, IReadOnlyList<ColumnSpec> wanted)
    {
        if (current.Count == 0 || current.Count != wanted.Count)
        {
            return ColumnSyncAction.Rebuild;
        }
        var widthsDiffer = false;
        for (var i = 0; i < current.Count; i++)
        {
            if (!string.Equals(current[i].PropertyKey, wanted[i].PropertyKey, StringComparison.Ordinal))
            {
                return ColumnSyncAction.Rebuild;
            }
            widthsDiffer |= current[i].Width != wanted[i].Width;
        }
        return widthsDiffer ? ColumnSyncAction.Widths : ColumnSyncAction.Keep;
    }
}
