using TndFinder.App.ViewModels;
using TndFinder.Core.Startup;
using TndFinder.Core.Undo;
using TndFinder.Shell;

namespace TndFinder.App.Services;

/// <summary>
/// 「元に戻す」の履歴と Ctrl+Z の流れ (0.3.0。設計書 2026-11-18 の 5.5、9.3)。アプリに 1 つ (<see cref="AppServices.UndoService"/>)。UI スレッドだけが触る。
/// <para>
/// 記録を入れる形 (どの入口も同じ): 操作を始める時、その関数の最初の <c>await</c> の前に <see cref="Begin"/> で席を取り、終わったら
/// <see cref="End"/> で記録・印を入れるか、何も無ければ捨てる (<c>try</c> / <c>finally</c> で、どの出口でも 1 回だけ)。
/// 履歴の順は、利用者が操作を始めた順 (終わった順ではない)。埋まっていない席が在る間 (進行中) と、戻す操作が走っている間は、Ctrl+Z を受け付けない。
/// </para>
/// <para>
/// 戻す操作は、始める時に先頭の記録を指して覚え、終わった時にその記録だけを外す (先頭を外すのではない。走っている間に終わった別の操作の記録は残る)。
/// 1 回ごとの INFO のログは <see cref="ShellUndo"/> が書く (設計書 9.5)。ここでは書かない。
/// </para>
/// </summary>
public sealed class UndoService
{
    private const string Module = "Undo";

    /// <summary>戻す操作が想定外の例外で終わったときの知らせ (起きたかどうかは言わない。設計書 7.1)。</summary>
    internal const string FailedNotice = "元に戻せませんでした。詳細はログ (logs/app-YYYYMMDD.log) を確認してください";

    /// <summary>状態バーに知らせを出しておく秒数 (設計書 9.4)。</summary>
    private const double NoticeSeconds = 10;

    private readonly AppServices _services;
    private MainViewModel? _main;
    private bool _running;

    // 直前の UndoAsync が「確かめられない」(KeepUnverifiable) を返した記録 (2 回続けば外す。設計書 6.4)。ほかの記録を扱ったら消す
    private Guid? _unverifiable;

    public UndoService(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
    }

    /// <summary>履歴 (新しい順に 50 件まで)。</summary>
    public UndoHistory History { get; } = new();

    /// <summary>戻す操作が走っている (このサービスが待っている間、または転送用のスレッドに積まれているか走っている)。</summary>
    public bool Running => _running || _services.Undo?.Running == true;

    /// <summary>確認用ハーネスだけが設定する: <see cref="ShellUndo.ExecuteAsync"/> の代わりに呼ぶ (シェルに渡さない)。製品のコードは設定しない。</summary>
    internal Func<UndoRecord, bool, Task<UndoExecution>>? ExecuteOverride { get; set; }

    /// <summary>知らせ・読み直し・選択の先 (<see cref="MainViewModel.AttachServices"/> が呼ぶ)。</summary>
    internal void Attach(MainViewModel main) => _main = main ?? throw new ArgumentNullException(nameof(main));

    /// <summary>履歴の先頭に席を 1 つ取る (<see cref="UndoHistory.Reserve"/>)。操作を始める時、最初の <c>await</c> の前に呼ぶ。</summary>
    public UndoSlot Begin() => History.Reserve();

    /// <summary>席に記録か印を入れる。<paramref name="record"/> が null なら席を捨てる (入れる物が無い: 取りやめ・始まる前の失敗・例外)。</summary>
    public void End(UndoSlot slot, UndoRecord? record)
    {
        if (record is null)
        {
            History.Discard(slot);
        }
        else
        {
            History.Fill(slot, record);
        }
    }

    // ---- 印 (戻せない操作。設計書 5.4、Task 11) ----

    /// <summary>
    /// 席を取って、すぐ印を入れる (シェルへ渡す直前に、その場で始まって渡される操作: 右クリックのメニューの項目、ドロップ)。UI スレッドで呼ぶ。
    /// </summary>
    internal void Mark(MarkerReason reason) => End(Begin(), UndoRecord.MarkerOf(reason));

    /// <summary>
    /// シェルの右クリックのメニューの項目を、シェルに実行させる直前 (<see cref="ShellContextMenuHost.CommandInvoking"/>。UI スレッド)。
    /// ファイルを変えないと分かっている verb (<see cref="UndoMarkers.IsHarmlessVerb"/>) でなければ、印「右クリックのメニューの項目」を入れる。
    /// いつも true (シェルに実行させる。止めるのは Task 13)。
    /// </summary>
    internal bool ShellCommandInvoking(string? verb)
    {
        if (!UndoMarkers.IsHarmlessVerb(verb))
        {
            Mark(MarkerReason.ShellMenu);
        }
        return true;
    }

    /// <summary>
    /// TND Finder の中へのドロップを、シェルのドロップ先へ渡す直前 (<see cref="ShellDropTargetHost.Dropping"/>。UI スレッド)。印「ドロップ」を入れる。
    /// ただし、TND Finder の一覧から始めたドラッグが続いている間は何もしない (そのドラッグの席を使う。1 回のドラッグで席は 1 つ)。
    /// </summary>
    internal void ShellDropping(string folder)
    {
        if (_drag is not null)
        {
            return;
        }
        Mark(MarkerReason.Drop);
    }

    // 一覧から始めたドラッグの席 (ドラッグの間だけ。終わるまで埋めない。設計書 5.4)
    private UndoSlot? _drag;

    /// <summary>一覧から始めたドラッグが続いている (<see cref="BeginDrag"/> から <see cref="EndDrag"/> まで)。</summary>
    internal bool Dragging => _drag is not null;

    /// <summary>一覧からドラッグを始める時 (<see cref="ShellDragSource.DoDragDrop"/> を呼ぶ前。UI スレッド) に席を取る。</summary>
    internal void BeginDrag()
    {
        if (_drag is { } stale)
        {
            // 前のドラッグの終わりが来なかった (起きないはず): 落とされたか分からないので、印を入れる (迷う場合は入れる)
            End(stale, UndoRecord.MarkerOf(MarkerReason.Drag));
        }
        _drag = Begin();
    }

    /// <summary>
    /// ドラッグが戻った時に、席を埋めるか捨てる: 「落とされた」か「分からない」→ 印「ドラッグ」、取りやめた (始めなかったを含む) → 捨てる。
    /// </summary>
    internal void EndDrag(DragOutcome outcome)
    {
        if (_drag is not { } slot)
        {
            return;
        }
        _drag = null;
        End(slot, outcome.Dropped || outcome.Unknown ? UndoRecord.MarkerOf(MarkerReason.Drag) : null);
    }

    /// <summary>
    /// 履歴の先頭を戻す (Ctrl+Z。設計書 9.3)。<paramref name="expected"/> は、メニューの行が出した時に覚えた記録 (先頭がそれでなければ何もせずに知らせる)。
    /// 窓につなぐ前 (戻す操作の口が無い) は何もしない。例外は投げない (ログと知らせ)。
    /// 「元に戻せませんでした」(<see cref="FailedNotice"/>) と知らせるのは、実行そのもの (<see cref="ShellUndo.ExecuteAsync"/>) か、実行が始まる前の段が例外を出したときだけ。
    /// 実行のあとの段 (選択・読み直し・結果の知らせ) の例外は、ログだけ。
    /// </summary>
    public async Task UndoAsync(UndoRecord? expected = null)
    {
        if (_main is not { } main || (ExecuteOverride is null && _services.Undo is null))
        {
            return;
        }
        try
        {
            await UndoCoreAsync(main, expected).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // 実行が始まる前 (受け付けない・空・履歴が変わったの知らせ、表示の控え) の想定外の失敗。何も動かしていないので「元に戻せませんでした」は事実と合う。
            // メニューの行・コマンドは待たずに呼ぶので、黙って消えないように 1 回知らせる (直しの 1 回目 M1)。実行のあとの段の失敗は、ここへ来ない (After がログだけにする)
            _services.Log.Error(Module, "元に戻す操作を始める前に失敗しました", ex);
            After("知らせ", () => Show(main, new UndoNotice(FailedNotice, true)));
        }
    }

    /// <summary>
    /// 実行のあとの 1 つの段 (選択・読み直し・知らせ)。投げてもログに ERROR を書くだけで、ほかの段と、戻した結果の文は止めない (一緒に直す物 1)。
    /// </summary>
    private void After(string what, Action step)
    {
        try
        {
            step();
        }
        catch (Exception ex)
        {
            _services.Log.Error(Module, $"元に戻す操作のあとの{what}に失敗しました", ex);
        }
    }

    private async Task UndoCoreAsync(MainViewModel main, UndoRecord? expected)
    {
        // 1) 戻す操作が走っている・まだ埋まっていない席が在る: 古い操作を黙って戻さない
        if (Running || History.InProgress)
        {
            Show(main, new UndoNotice(UndoText.Busy, false));
            return;
        }
        // 2) 履歴が空
        if (History.Top is not { } top)
        {
            Show(main, new UndoNotice(UndoText.Empty, false));
            return;
        }
        // 3) メニューの行が覚えた記録と、今の先頭が違う (メニューを開いている間に別の操作が終わった)
        if (expected is not null && !ReferenceEquals(expected, top) && expected.Id != top.Id)
        {
            Show(main, new UndoNotice(UndoText.HistoryChanged, false));
            return;
        }
        // 4) 先頭が印: 戻さない。外して、知らせの窓で出す (次に押すと、それより古い操作が戻る。読んでから進むように)
        if (top.Kind == UndoKind.Marker)
        {
            _unverifiable = null;
            History.Remove(top.Id);
            // 印はもう外したので、知らせが投げても「元に戻せませんでした」とは言わない (ログだけ)
            After("知らせ", () => Show(main, new UndoNotice(UndoText.MarkerNotice(top), true)));
            return;
        }

        // 5) 先頭が記録: 指して覚え、実行する。選択のために、出した時の表示 (アクティブなタブの一覧と、その表示の世代) を控える
        var lastTime = _unverifiable == top.Id;
        _unverifiable = null;
        var list = main.ActivePane?.ActiveTab?.List;
        var generation = list?.ViewGeneration ?? -1;
        UndoExecution execution;
        _running = true;
        try
        {
            var run = ExecuteOverride ?? _services.Undo!.ExecuteAsync;
            // 帳簿に、待たせる側としてだけ載せる (R08。設計書 5.6): 記録の後のパスと、前のパス (できる物)。Ready は待たない。外すのは実行のタスクの終わり (UI スレッドへ戻らない)
            var touches = new List<FileOpTouch>(top.Items.Count * 2);
            foreach (var item in top.Items)
            {
                touches.Add(FileOpTouch.Of(item.After));
                if (item.Before is { } before)
                {
                    touches.Add(FileOpTouch.Of(before, created: true));
                }
            }
            var entry = _services.FileOpGate.Enter(FileOpKind.Undo, touches);
            Task<UndoExecution> running;
            try
            {
                running = run(top, lastTime);
            }
            catch
            {
                entry.Dispose();
                throw;
            }
            _ = running.ContinueWith(_ => entry.Dispose(), TaskScheduler.Default);
            execution = await running.ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // 終了で、転送用のスレッドが始まる前に取り消した (何も実行していない)。記録はそのまま
            _services.Log.Info(Module, "元に戻す操作を取りやめました (終了中)");
            return;
        }
        catch (Exception ex)
        {
            // 想定外の例外: 途中まで進んだかもしれない記録を、もう一度実行しない。途中まで進んだかもしれないので、画面を今の状態に合わせる (一緒に直す物 3)
            _services.Log.Error(Module, "元に戻す操作に失敗しました", ex);
            History.Remove(top.Id);
            After("読み直し", () => RefreshAfter(main, top));
            After("知らせ", () => Show(main, new UndoNotice(FailedNotice, true)));
            return;
        }
        finally
        {
            _running = false;
        }

        // ここから先は、実行のあとの段。どれが投げても、実行の結果 (外した記録、戻した結果の文) は変えない
        var decision = execution.Decision;
        switch (decision.Outcome)
        {
            case UndoOutcome.KeepUnverifiable:
                // 何も戻していない。記録は残し、つながってからもう一度押せるようにする
                _unverifiable = top.Id;
                After("知らせ", () => Show(main, UndoText.NotUndone(top, decision)));
                return;
            case UndoOutcome.Proceed:
                History.Remove(top.Id);
                if (execution.Report is { } report)
                {
                    After("選択", () => SelectUndone(main, list, generation, top, decision, report));
                    After("読み直し", () => RefreshAfter(main, top));
                    After("知らせ", () => Show(main, UndoText.Result(top, report)));
                }
                else
                {
                    // 実行したのに数えが無い (起きないはず): 確かめた範囲だけを言う。記録は外れたので窓 (P01)
                    After("読み直し", () => RefreshAfter(main, top));
                    After("知らせ", () => Show(main, new UndoNotice(UndoText.NotConfirmed, true)));
                }
                return;
            default:
                // 戻せる物が無かった・2 回続けて確かめられなかった: 外して、理由を知らせる
                History.Remove(top.Id);
                After("知らせ", () => Show(main, UndoText.NotUndone(top, decision)));
                return;
        }
    }

    /// <summary>
    /// 知らせの出し方を決める 1 か所 (設計書 9.3、9.4。Ctrl+Z からもメニューの行からも、ここを通る)。true = 知らせの窓、false = 状態バー (10 秒)。
    /// 窓の物 (印・別の物を動かしたかもしれない・想定外の失敗・1 つも戻せなかった・確かめられなかった・結果を確認できなかった。P01) はいつも窓。
    /// それ以外 (1 つでも戻した結果、Busy・Empty・HistoryChanged、自前の貼り付けの状態バーの 3 つの文 (設計書 8.2): 「別の名前で貼り付けました」
    /// 「同じ切り取りの貼り付けが、まだ終わっていません」「前の貼り付けと重なったため…」) は状態バーが出ていれば状態バー、隠していれば窓
    /// (結果を、利用者が知らないままにしない)。
    /// </summary>
    internal static bool InWindow(UndoNotice notice, bool statusBarShown) => notice.Window || !statusBarShown;

    /// <summary>窓につないだあと: 知らせを <see cref="Show"/> の決まりで出す (窓につなぐ前は何もしない)。</summary>
    internal void ShowNotice(UndoNotice notice)
    {
        if (_main is { } main)
        {
            Show(main, notice);
        }
    }

    /// <summary>知らせを、<see cref="InWindow"/> の決まりで、状態バーか知らせの窓に出す (自前の貼り付けの「別の名前で貼り付けました」も、ここを通る)。</summary>
    internal static void Show(MainViewModel main, UndoNotice notice)
    {
        if (InWindow(notice, main.Settings.Features.StatusBar))
        {
            Dialogs.Current.Notify(notice.Text);
        }
        else
        {
            main.StatusBar.ShowTransient(notice.Text, NoticeSeconds);
        }
    }

    /// <summary>
    /// 読み直し (設計書 7.1): 記録の全部の項目の、前のパスの親と後のパスの親。ごみ箱の中 (削除の後のパス) の親は入れない。
    /// </summary>
    private static void RefreshAfter(MainViewModel main, UndoRecord record)
    {
        var folders = new List<string>();
        foreach (var item in record.Items)
        {
            if (item.Before is { } before && ParentOf(before) is { } beforeParent)
            {
                folders.Add(beforeParent);
            }
            if (record.Kind != UndoKind.Recycle && ParentOf(item.After) is { } afterParent)
            {
                folders.Add(afterParent);
            }
        }
        if (folders.Count > 0)
        {
            main.RefreshFoldersAfterOperation(folders.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        }
    }

    /// <summary>
    /// 選択 (設計書 7.1): アクティブなタブが、戻した最初の項目の元の場所 (前のパスの親) を表示していて、戻す操作を出した時から表示が変わっていない
    /// (同じ一覧で、表示の世代が同じ) ときだけ、その項目を読み直しのあとに選ぶ。それ以外は選ばない。タブは切り替えない。新しいフォルダー (前のパスが無い) は選ばない。
    /// </summary>
    private static void SelectUndone(MainViewModel main, FileListViewModel? list, int generation, UndoRecord record, UndoDecision decision, UndoReport report)
    {
        if (list is null || report.Done + report.MovedUnverified == 0 || decision.Go.Count == 0
            || !ReferenceEquals(main.ActivePane?.ActiveTab?.List, list) || list.ViewGeneration != generation)
        {
            return;
        }
        var first = decision.Go[0];
        if (first < 0 || first >= record.Items.Count || record.Items[first].Before is not { } before || ParentOf(before) is not { } parent
            || list.FolderParsingName is not { } here || !string.Equals(Normalize(parent), Normalize(here), StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        // 1 つだけ戻して、元の場所に同じ名前の物ができていたので別の名前で戻った: その名前を選ぶ
        var target = decision.Go.Count == 1 && !string.IsNullOrEmpty(report.RenamedTo) ? Path.Combine(parent, report.RenamedTo) : before;
        list.SelectAfterOperation(target, generation);
    }

    private static string? ParentOf(string path)
    {
        try
        {
            return Path.GetDirectoryName(path.TrimEnd('\\'));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static string Normalize(string path) => path.TrimEnd('\\');

    // ---- 入口の結果から、席に入れる物を決める (task-9-notes の表) ----

    /// <summary>
    /// シェルへ渡したあとに、取り消し以外の想定外の例外で終わった操作 (名前の変更・新しいフォルダー・新しいファイル・削除): 何が起きたか分からないので、
    /// 印「確かめられない」を入れる (古い操作を黙って戻さない。迷う場合は入れる。設計書 5.4。最後の直しの X1)。<paramref name="count"/> は対象の数。
    /// シェルへ渡す前の例外では使わない (席を捨てる)。
    /// </summary>
    internal static UndoRecord ForUnexpected(string name, int count = 1) => UndoRecord.MarkerOf(MarkerReason.Unconfirmed, name, count);

    /// <summary>
    /// 名前の変更: 記録の値が在れば記録。無くて、できた (かもしれない) なら印。それ以外で、シェルの操作を始めたあとに失敗した
    /// (<see cref="ShellRenameResult.FaultedAfterStart"/>。名前が変わったかは分からない) なら印「確かめられない」(古い操作を黙って戻さない。Codex 5 Z5)。
    /// 中止・始める前の失敗は何も入れない。
    /// </summary>
    internal static UndoRecord? ForRename(ShellRenameResult result, string newName)
    {
        if (result.Undo is { } item)
        {
            return new UndoRecord(Guid.NewGuid(), UndoKind.Rename, new[] { item }, 0, NameOf(item.After), null);
        }
        var name = result.Path is { } path ? NameOf(path) : newName;
        return result.Outcome switch
        {
            ShellOpOutcome.Done => UndoRecord.MarkerOf(MarkerReason.NothingRecorded, name),
            ShellOpOutcome.Unconfirmed => UndoRecord.MarkerOf(MarkerReason.Unconfirmed, name),
            _ when result.FaultedAfterStart => UndoRecord.MarkerOf(MarkerReason.Unconfirmed, name),
            _ => null,
        };
    }

    /// <summary>
    /// 新しいフォルダー (一覧の Ctrl+Shift+N・「+」の小窓・ツリー) / 新しいファイル (「+」の小窓)。フォルダーは、記録の値が在れば記録、
    /// 無くて、できた (かもしれない) なら印。ファイルは、できた (かもしれない) か作れた通知の控えが在れば印「新しいファイル」(0.3.0 では戻せない)。
    /// どちらも、それに当たらず、シェルの操作を始めたあとに失敗した (<see cref="ShellOpResult.FaultedAfterStart"/>。できたかは分からない) なら印「確かめられない」(Codex 5 Z5)。
    /// それ以外の中止・失敗は何も入れない。
    /// </summary>
    internal static UndoRecord? ForCreate(ShellOpResult result, string name, bool folder)
    {
        var shown = result.Path is { } path ? NameOf(path) : result.Undo is { } made ? NameOf(made.After) : name;
        if (!folder)
        {
            // 全体が中止・失敗でも、作れた通知の控え (Undo) が在れば、ファイルはできている: 印を入れる (迷う場合は入れる。設計書 5.4)
            if (result.Outcome is ShellOpOutcome.Done or ShellOpOutcome.Unconfirmed || result.Undo is not null)
            {
                return UndoRecord.MarkerOf(MarkerReason.NewFile, shown);
            }
            return result.FaultedAfterStart ? UndoRecord.MarkerOf(MarkerReason.Unconfirmed, shown) : null;
        }
        if (result.Undo is { } item)
        {
            return new UndoRecord(Guid.NewGuid(), UndoKind.NewFolder, new[] { item }, 0, NameOf(item.After), null);
        }
        return result.Outcome switch
        {
            ShellOpOutcome.Done => UndoRecord.MarkerOf(MarkerReason.NothingRecorded, shown),
            ShellOpOutcome.Unconfirmed => UndoRecord.MarkerOf(MarkerReason.Unconfirmed, shown),
            _ when result.FaultedAfterStart => UndoRecord.MarkerOf(MarkerReason.Unconfirmed, shown),
            _ => null,
        };
    }

    /// <summary>
    /// 削除: ごみ箱へ送れた項目が在れば記録 (戻せない項目は数だけ)。送れた物が無く、完全に消えた物が在れば印「完全な削除」。
    /// どちらも 0 (取りやめ・見直しでやめた・シェルの前の失敗・シェルの窓で全部取りやめた) は何も入れない。
    /// </summary>
    internal static UndoRecord? ForDelete(ShellDeleteResult? result, string firstName)
    {
        if (result is null)
        {
            return null;
        }
        if (result.Recycled.Count > 0)
        {
            var first = result.Recycled[0].Before is { } before ? NameOf(before) : firstName;
            return new UndoRecord(Guid.NewGuid(), UndoKind.Recycle, result.Recycled, result.NotRecycled, first, null);
        }
        return result.NotRecycled > 0 ? UndoRecord.MarkerOf(MarkerReason.PermanentDelete, firstName, result.NotRecycled) : null;
    }

    /// <summary>
    /// 自前の貼り付け (移動。0.3.0 Task 13): 記録に入る項目が在れば記録「貼り付け (移動)」(入らなかったが起きた・起きたかもしれない項目は数だけ)。
    /// 項目が無く、起きた・起きたかもしれない項目が在れば印「記録なし」。どちらも 0 (何も起きていないと言える) は何も入れない。
    /// 結論が <see cref="TransferOutcome.Cancelled"/> でも同じ (済んだ項目は記録に入る。設計書 5.2)。名前は、記録なら操作のあとの名前、印なら <paramref name="firstName"/> (最初の元の項目の名前)。
    /// </summary>
    internal static UndoRecord? ForMove(TransferResult result, string firstName)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Items.Count > 0)
        {
            return new UndoRecord(Guid.NewGuid(), UndoKind.Move, result.Items, result.NotRecorded, NameOf(result.Items[0].After), null);
        }
        return result.NotRecorded > 0 ? UndoRecord.MarkerOf(MarkerReason.NothingRecorded, firstName, result.NotRecorded) : null;
    }

    /// <summary>パスの末尾の名前 (記録の名前はフルパスではない)。</summary>
    internal static string NameOf(string path)
    {
        var trimmed = path.TrimEnd('\\');
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? trimmed : name;
    }
}
