namespace TndFinder.Core.Listing;

/// <summary>
/// 一覧が空のときに真ん中へ出す文 (0.2.4 設計 4.2。純粋関数)。出さないときは null。
/// </summary>
public static class ListPlaceholder
{
    /// <param name="status">一覧の状態 (null は未取得)。</param>
    /// <param name="shownCount">画面に出ている項目の数。0 より大きければ文は出さない。</param>
    /// <param name="listingCount">フォルダーの中身の全部の数 (隠し項目を含む)。</param>
    /// <param name="hiddenCount">隠して出していない項目の数。</param>
    /// <param name="hasFilter">絞り込みの語が入っているか。</param>
    public static string? Text(ListingStatus? status, int shownCount, int listingCount, int hiddenCount, bool hasFilter)
    {
        if (shownCount > 0)
        {
            return null;
        }
        switch (status)
        {
            case null:
            case ListingStatus.Empty:
            case ListingStatus.Loading:
                return "読み込み中…";
            case ListingStatus.Live:
            case ListingStatus.Stale:
                if (hasFilter && listingCount > 0)
                {
                    return "一致する項目はありません";
                }
                return hiddenCount > 0
                    ? $"このフォルダーは空です (隠し項目 {hiddenCount} 個)"
                    : "このフォルダーは空です";
            default:
                return null;
        }
    }
}
