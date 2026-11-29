namespace TndFinder.Core.Layout;

/// <summary>パンくずの兄弟フォルダーのメニュー (0.6.0): 項目が多いとき、今のフォルダーの前後だけを出す範囲の決まり。</summary>
public static class MenuWindow
{
    /// <summary>
    /// メニューに出す範囲。<paramref name="count"/> が <paramref name="limit"/> 以下なら全部。今のフォルダー (<paramref name="currentIndex"/>) が
    /// 範囲外なら先頭から <paramref name="limit"/> 個。それ以外は今のフォルダーが真ん中に来るように取り、端に寄ったら足りない分を反対側へ回す。
    /// </summary>
    public static (int Start, int Length) Range(int count, int currentIndex, int limit)
    {
        if (count <= 0 || limit <= 0)
        {
            return (0, 0);
        }
        if (count <= limit)
        {
            return (0, count);
        }
        if (currentIndex < 0 || currentIndex >= count)
        {
            return (0, limit);
        }
        return (Math.Clamp(currentIndex - limit / 2, 0, count - limit), limit);
    }
}
