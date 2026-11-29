using TndFinder.App.Services;

namespace UiShots;

/// <summary>
/// ハーネスの確認と知らせの差し替え (<see cref="Dialogs.Current"/>)。確認は「いいえ」(場面 confirm-delete-path が頼んだ 1 回だけ「はい」)、知らせは出さない。どちらも数えるだけで、
/// 窓を作らない・出さない (本物の <see cref="WindowDialogs"/> は ShowDialog でモーダルのループに入り、窓をアクティブにする)。
/// 窓を作る前に入れ、窓を作ったあと・表示したあとも差し替えのままであることを隔離の主張 (d) で確かめる。
/// </summary>
internal sealed class HarnessDialogs : Dialogs
{
    public static HarnessDialogs Instance { get; } = new();

    private HarnessDialogs()
    {
    }

    public int ConfirmCalls { get; private set; }

    public int NotifyCalls { get; private set; }

    /// <summary>最後に受けた確認 (確認用)。</summary>
    public ConfirmRequest? LastRequest { get; private set; }

    /// <summary>
    /// 次の 1 回だけ「はい」と答える (削除の経路の「はい」の確認だけが使う。対象はハーネスが一時フォルダーに作ったファイル)。
    /// 1 回答えたら「いいえ」に戻る。
    /// </summary>
    public bool AnswerYesOnce { get; set; }

    /// <summary>
    /// 次の 1 回の確認の最中に呼ぶ (確認ダイアログを開いている間に、ほかの人が対象を入れ替えた、を作る。Task 5 F1)。呼んだら外れる。
    /// 中で触ってよいのは、ハーネスが今回の作業フォルダーに作ったものだけ。
    /// </summary>
    public Action<ConfirmRequest>? DuringNextConfirm { get; set; }

    /// <summary>受けた知らせの文 (確認用。古い順)。</summary>
    public List<string> Notices { get; } = new();

    public override bool Confirm(ConfirmRequest request)
    {
        ConfirmCalls++;
        LastRequest = request;
        var during = DuringNextConfirm;
        DuringNextConfirm = null;
        during?.Invoke(request);
        var yes = AnswerYesOnce;
        AnswerYesOnce = false;
        return yes;
    }

    /// <summary>次の 1 回の知らせの最中に呼ぶ (知らせを出した時点の状態を控えるため。最終レビュー B の FB4)。呼んだら外れる。控えるだけにする (主張は外で)。</summary>
    public Action<string>? DuringNextNotify { get; set; }

    public override void Notify(string message)
    {
        NotifyCalls++;
        Notices.Add(message);
        var during = DuringNextNotify;
        DuringNextNotify = null;
        during?.Invoke(message);
    }

    /// <summary>今の口がハーネスの差し替えか (本物の <see cref="WindowDialogs"/> でも、既定の口でもない)。</summary>
    public static bool IsInstalled => ReferenceEquals(Dialogs.Current, Instance);
}
