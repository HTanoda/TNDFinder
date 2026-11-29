using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using TndFinder.Core.Dialogs;
using TndFinder.Core.Logging;

namespace TndFinder.App.Services;

/// <summary>1 個の削除の確認に出す項目の見た目 (一覧が持っている値をそのまま渡す。新しく共有を読みに行かない)。</summary>
public sealed record ConfirmItemDetail(ImageSource? Icon, string Name, string TypeText, string SizeText, string ModifiedText);

/// <summary>
/// テーマに合った確認 (<see cref="Views.ConfirmDialog"/>) に出すもの。<see cref="CancelLabel"/> が null なら知らせ (ボタンは 1 つ)。
/// 削除の確認は <see cref="ForDelete"/> で作る (文言は <see cref="DeletePrompt"/>)。
/// </summary>
public sealed record ConfirmRequest(string Message)
{
    public const string AppTitle = "TND Finder";

    public string Title { get; init; } = AppTitle;

    public string ActionLabel { get; init; } = "OK";

    public string? CancelLabel { get; init; } = "キャンセル";

    /// <summary>元に戻せない操作 (完全に削除)。警告の印を付ける。</summary>
    public bool IsWarning { get; init; }

    /// <summary>複数の項目のとき、先頭から並べる名前 (1 個のときは <see cref="Item"/>)。</summary>
    public IReadOnlyList<string> Names { get; init; } = Array.Empty<string>();

    /// <summary><see cref="Names"/> の残りの数 (「ほか N 個」)。</summary>
    public int MoreCount { get; init; }

    /// <summary>注意の 1 行 (読み取り専用・システムの項目)。</summary>
    public string? Note { get; init; }

    /// <summary>1 個のときの項目 (アイコン・名前・種類・サイズ・更新日時)。</summary>
    public ConfirmItemDetail? Item { get; init; }

    /// <summary>
    /// 対象の入っているフォルダー (削除の確認だけ。表示用のパス。Task 5 F2: 確認が別のタブ・別のフォルダーの上に出ても取り違えないように 1 行出す)。
    /// null なら出さない。
    /// </summary>
    public string? Folder { get; init; }

    /// <summary>持ち主の窓 (null なら、アプリのアクティブな窓かメインの窓)。</summary>
    public Window? Owner { get; init; }

    /// <summary>削除の確認。<paramref name="item"/> は 1 個のときだけ渡す。</summary>
    public static ConfirmRequest ForDelete(DeletePrompt prompt, ConfirmItemDetail? item)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        return new ConfirmRequest(prompt.Message)
        {
            Title = prompt.Title,
            ActionLabel = prompt.ActionLabel,
            IsWarning = prompt.IsPermanent,
            Names = item is null ? prompt.Names : Array.Empty<string>(),
            MoreCount = item is null ? prompt.MoreCount : 0,
            Note = prompt.ProtectedNote,
            Item = item,
        };
    }
}

/// <summary>
/// 確認と知らせの口 (設計 5.12)。差し替えの口は静的に 1 つ (<see cref="Current"/>): 本物は <c>App.OnStartup</c> が入れ、確認用ハーネスは
/// 窓を作る前に自分のものを入れる。窓のコンストラクターはこれに触らない (作ったあとでも差し替えが消えない)。
/// 入れる前の既定は「確認はいいえ・知らせは出さない」(何も出さずに消すことはしない = 安全な側)。
/// </summary>
public class Dialogs
{
    /// <summary>今の口。UI スレッドで使う。</summary>
    public static Dialogs Current { get; set; } = new Dialogs();

    /// <summary>
    /// メインの窓 (メインの窓の ViewModel が出す確認の持ち主。<see cref="ConfirmRequest.Owner"/> に入れる)。
    /// アクティブな窓に任せると、モードレスの設定の窓がアクティブなときにその上に出てしまう。
    /// </summary>
    public static Window? MainOwner => Application.Current?.MainWindow;

    /// <summary>はいなら true。</summary>
    public virtual bool Confirm(ConfirmRequest request) => false;

    public virtual void Notify(string message)
    {
    }
}

/// <summary>本物: <see cref="Views.ConfirmDialog"/> を持ち主の窓の中央にモーダルで出す (ShowDialog はアプリの中でここだけ)。</summary>
public sealed class WindowDialogs : Dialogs
{
    private readonly ModalClock _modal;
    private readonly PerfLog? _perf;

    /// <param name="modal">モーダルを開いていた時間の時計 (J12。<see cref="AppServices.Modal"/> と同じ物)。</param>
    /// <param name="perf">op <c>ui.modal</c> の書き先 (null か Enabled=false なら書かない)。</param>
    public WindowDialogs(ModalClock modal, PerfLog? perf)
    {
        _modal = modal;
        _perf = perf;
    }

    public override bool Confirm(ConfirmRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Show(request);
    }

    public override void Notify(string message) =>
        Show(new ConfirmRequest(message) { CancelLabel = null });

    private bool Show(ConfirmRequest request)
    {
        var dialog = new Views.ConfirmDialog(request);
        var owner = request.Owner ?? OwnerOf(Application.Current);
        if (owner is not null && owner.IsVisible)
        {
            dialog.Owner = owner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        // ダイアログを開いていた間は、いまの Dispatcher の処理の長さ (ui.longop) から引く (J12)
        return _modal.Run(ModalClock.KindConfirm, () => dialog.ShowDialog() == true, Stopwatch.GetTimestamp,
            (kind, ms) => _perf?.Record(PerfOps.UiModal, kind, ms));
    }

    private static Window? OwnerOf(Application? app)
    {
        if (app is null)
        {
            return null;
        }
        foreach (Window w in app.Windows)
        {
            if (w.IsActive)
            {
                return w;
            }
        }
        return app.MainWindow;
    }
}
