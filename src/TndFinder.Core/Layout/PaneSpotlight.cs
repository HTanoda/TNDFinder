namespace TndFinder.Core.Layout;

/// <summary>
/// スポットライト (0.5.0): 分割を変えずに、アクティブなペイン 1 つだけを全面に出す表示。どのペインを見せるかの決まり。
/// </summary>
public static class PaneSpotlight
{
    /// <summary>
    /// 見せるペインの番号 (0 始まり、昇順)。スポットライトが切れていれば全部、入っていればアクティブな 1 つ
    /// (範囲外の番号は端に寄せる)。ペインが 0 個なら空。
    /// </summary>
    public static IReadOnlyList<int> VisibleIndexes(int paneCount, int activeIndex, bool spotlight)
    {
        if (paneCount <= 0)
        {
            return Array.Empty<int>();
        }
        return spotlight
            ? new[] { Math.Clamp(activeIndex, 0, paneCount - 1) }
            : Enumerable.Range(0, paneCount).ToArray();
    }

    /// <summary>スポットライトの帯 (隠れたペインの一覧) を出すか。入っていて、ペインが 2 つ以上のとき。</summary>
    public static bool ShowsStrip(int paneCount, bool spotlight) => spotlight && paneCount >= 2;
}
