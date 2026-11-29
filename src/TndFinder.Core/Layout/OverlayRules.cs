namespace TndFinder.Core.Layout;

/// <summary>窓の中の重ね層 (feedback-3 H10) が中身を閉じた理由。どの経路も重ね層の 1 つの閉じる処理を通る。</summary>
public enum OverlayCloseReason
{
    /// <summary>中身の外 (層いっぱいの当たり判定の面) を押した。その押下は下の要素へ渡さない。</summary>
    OutsidePress,

    /// <summary>中身が処理しなかった Esc が窓まで来た。</summary>
    Escape,

    /// <summary>窓の非クライアント領域 (タイトルバー・縁・操作ボタン) を押した。</summary>
    NonClientPress,

    /// <summary>窓が非アクティブになった (ほかのアプリへ移った)。</summary>
    WindowDeactivated,

    /// <summary>窓の大きさが変わった。</summary>
    WindowResized,

    /// <summary>基準の要素が見えなくなった・視覚ツリーから外れた (親タブの切り替えで表示が隠れた場合を含む)。</summary>
    AnchorGone,

    /// <summary>別の中身が出された (同時に出せるのは 1 つ)。</summary>
    Replaced,

    /// <summary>持ち主 (TabStrip / BreadcrumbBar) が閉じた (選んだ・確定・取り消し・ViewModel が閉じた・付け替え)。</summary>
    Owner,

    /// <summary>窓を閉じる (層が外れた)。</summary>
    WindowClosing,

    /// <summary>キー・マウスの割当の命令 (戻る・上へ・ペインの切り替えなど) を実行する前に閉じた (KeyBindingService)。フォーカスは命令の側が決める。</summary>
    Command,
}

/// <summary>閉じたあと、持ち主がキーボードを一覧へ戻す形 (<see cref="OverlayRules.ReturnMode"/>)。</summary>
public enum OverlayFocusMode
{
    /// <summary>戻さない。</summary>
    None,

    /// <summary>本物のキーボード フォーカスを一覧へ (確かめを通してから)。</summary>
    Real,

    /// <summary>窓の論理フォーカスだけを一覧へ (窓が非アクティブ: ほかのアプリの入力を奪わず、戻ってきたときにキーが一覧に効く)。</summary>
    LogicalOnly,
}

/// <summary>フォーカスを入れる・戻す直前の、キーボードのフォーカスの持ち主の分類。</summary>
public enum OverlayFocusOwner
{
    /// <summary>どこにも無い (窓そのもの・null)、または開いたときから動いていない。</summary>
    Nowhere,

    /// <summary>重ね層の中身の中 (閉じたあとは外れた中身の中を含む)。</summary>
    Content,

    /// <summary>生きているほかの要素 (利用者か別の処理が移した)。</summary>
    Elsewhere,
}

/// <summary>フォーカスを入れる・戻す処理をどうするか (<see cref="OverlayRules.FocusStep"/>)。</summary>
public enum OverlayFocusStep
{
    /// <summary>今すぐ行う。</summary>
    Now,

    /// <summary>マウスのボタンが押されている: 次に離したときに 1 回だけやり直す。</summary>
    AfterRelease,

    /// <summary>行わない。</summary>
    Skip,
}

/// <summary>重ね層の閉じる条件とフォーカスの規則 (WPF の要素に依存しない)。</summary>
public static class OverlayRules
{
    /// <summary>
    /// 窓のメッセージが非クライアント領域の押下か: WM_NCLBUTTONDOWN / DBLCLK (0xA1 / 0xA3)、WM_NCRBUTTONDOWN / DBLCLK (0xA4 / 0xA6)、
    /// WM_NCMBUTTONDOWN / DBLCLK (0xA7 / 0xA9)、WM_NCXBUTTONDOWN / DBLCLK (0xAB / 0xAD)。重ね層が開いていれば、これで閉じて既定の処理に渡さない
    /// (今の Popup の StaysOpen=False と同じく、最初の押下は閉じるだけ: タイトルバーのドラッグ・縁のサイズ変更・操作ボタンを始めない)。
    /// </summary>
    public static bool IsNonClientPress(int message) => message is 0xA1 or 0xA3 or 0xA4 or 0xA6 or 0xA7 or 0xA9 or 0xAB or 0xAD;

    /// <summary>
    /// 利用者が窓の中で閉じたか (外側の押下・Esc・タイトルバーの押下・窓の大きさの変更)。そうなら持ち主はキーボードをペインの一覧へ戻す
    /// (<see cref="FocusStep"/> を通して)。非アクティブ化 (ほかのアプリへ移った: 窓の外の入力を奪わない)・基準が消えた・差し替え・持ち主が閉じた・
    /// 窓を閉じる、では戻さない (持ち主が閉じたときは、持ち主が自分の経路で決める)。
    /// </summary>
    public static bool IsUserDismiss(OverlayCloseReason reason) =>
        reason is OverlayCloseReason.OutsidePress or OverlayCloseReason.Escape or OverlayCloseReason.NonClientPress or OverlayCloseReason.WindowResized;

    /// <summary>
    /// フォーカスを入れる・戻す直前の判断 (FolderTree のフォーカスの戻しと同じ 3 つの確かめ)。宛先が見えていない・生きているほかの要素が
    /// フォーカスを持っている (<see cref="OverlayFocusOwner.Elsewhere"/>) なら行わない。マウスのボタンが押されていれば、次に離したときに
    /// 1 回だけやり直す (<paramref name="retried"/> が true のやり直しでもまだ押されていれば行わない)。
    /// </summary>
    /// <summary>
    /// 閉じたあと、持ち主がキーボードを一覧へ戻す形。<paramref name="reason"/> が null = 持ち主の経路 (中身の Esc・キャンセル・確定・作成の知らせ)。
    /// 持ち主の経路と利用者の閉じ (<see cref="IsUserDismiss"/>) は、窓がアクティブなら本物、非アクティブなら論理フォーカスだけ。
    /// 非アクティブ化は論理フォーカスだけ (戻ってきたときにキーが一覧に効く。ほかのアプリの入力は奪わない)。ほかの理由では戻さない
    /// (命令はフォーカスを自分で決める。基準が消えた・差し替え・持ち主・窓を閉じる、は利用者の閉じではない)。
    /// </summary>
    public static OverlayFocusMode ReturnMode(OverlayCloseReason? reason, bool windowActive)
    {
        if (reason is null || IsUserDismiss(reason.Value))
        {
            return windowActive ? OverlayFocusMode.Real : OverlayFocusMode.LogicalOnly;
        }
        return reason == OverlayCloseReason.WindowDeactivated ? OverlayFocusMode.LogicalOnly : OverlayFocusMode.None;
    }

    /// <summary>
    /// 戻すときに、マウスのボタンが押されていたら離しを待つか。非クライアントの押下 (タイトルバー) だけは待たない: その離しは WM_NC*BUTTONUP で、
    /// 窓の PreviewMouseUp に来ないので、待つと次にクライアント領域で離すまで行き先が無くなる。押下は外側の面と同じく閉じるだけに使われている。
    /// </summary>
    public static bool WaitsForRelease(OverlayCloseReason? reason) => reason != OverlayCloseReason.NonClientPress;

    public static OverlayFocusStep FocusStep(bool targetVisible, bool mousePressed, OverlayFocusOwner owner, bool retried)
    {
        if (!targetVisible || owner == OverlayFocusOwner.Elsewhere)
        {
            return OverlayFocusStep.Skip;
        }
        if (mousePressed)
        {
            return retried ? OverlayFocusStep.Skip : OverlayFocusStep.AfterRelease;
        }
        return OverlayFocusStep.Now;
    }
}
