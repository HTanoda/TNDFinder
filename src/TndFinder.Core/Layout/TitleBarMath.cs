namespace TndFinder.Core.Layout;

/// <summary>画面のデバイス ピクセルの矩形 (右と下は含まない)。</summary>
public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;
}

/// <summary>辺ごとのデバイス ピクセルの太さ。</summary>
public readonly record struct PixelEdges(int Left, int Top, int Right, int Bottom);

/// <summary>タイトルバーの操作ボタン。</summary>
public enum CaptionButton
{
    /// <summary>どのボタンでもない (サイズ変更の帯も含む。判定は既定の処理に任せる)。</summary>
    None,
    Minimize,
    Maximize,
    Close,
}

/// <summary>
/// 自前のタイトルバー (ui-refresh Task 3) の、窓のメッセージに依らない計算。App の <c>MainWindow</c> が WM_NCHITTEST と
/// 最大化の補正で使う。座標はどれも画面のデバイス ピクセル。
/// </summary>
public static class TitleBarMath
{
    /// <summary>
    /// 最大化した窓の矩形が、そのモニターの作業領域からはみ出した分 (辺ごと、0 以上)。自前のタイトルバーの窓は枠を持たないので、
    /// Windows が最大化で外へ押し出す枠の分 (ふつう 8 px 前後) だけ中身が画面の外に出る。この分を中身の余白にすれば、中身は作業領域にちょうど収まる。
    /// </summary>
    public static PixelEdges MaximizedOverhang(PixelRect window, PixelRect workArea) => new(
        Math.Max(0, workArea.Left - window.Left),
        Math.Max(0, workArea.Top - window.Top),
        Math.Max(0, window.Right - workArea.Right),
        Math.Max(0, window.Bottom - workArea.Bottom));

    /// <summary>
    /// 画面の点 (<paramref name="x"/>, <paramref name="y"/>) が当たる操作ボタン。最大化していないときは、窓の縁からの
    /// サイズ変更の帯 (<paramref name="resizeBorder"/>) の中は <see cref="CaptionButton.None"/> (サイズ変更を既定の処理に任せる。
    /// 閉じるボタンの右上の角でも斜めに大きさを変えられるように)。
    /// </summary>
    public static CaptionButton HitCaptionButton(int x, int y, PixelRect window, bool maximized, PixelEdges resizeBorder,
        PixelRect minimize, PixelRect maximize, PixelRect close)
    {
        if (!maximized)
        {
            var inner = new PixelRect(window.Left + resizeBorder.Left, window.Top + resizeBorder.Top,
                window.Right - resizeBorder.Right, window.Bottom - resizeBorder.Bottom);
            if (!inner.Contains(x, y))
            {
                return CaptionButton.None;
            }
        }
        if (close.Contains(x, y))
        {
            return CaptionButton.Close;
        }
        if (maximize.Contains(x, y))
        {
            return CaptionButton.Maximize;
        }
        return minimize.Contains(x, y) ? CaptionButton.Minimize : CaptionButton.None;
    }
}
