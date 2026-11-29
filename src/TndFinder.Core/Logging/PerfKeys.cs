using TndFinder.Core.Paths;

namespace TndFinder.Core.Logging;

/// <summary>
/// 計測ログ (<see cref="PerfLog"/>) の op の名前。受け入れチェックリスト (docs/acceptance/phase1-checklist.md) の §10 の表と同じ名前。
/// </summary>
public static class PerfOps
{
    /// <summary>プロセスの開始からメインウィンドウの最初の ContentRendered まで。key なし。</summary>
    public const string StartupWindow = "startup.window";

    /// <summary>プロセスの開始から、起動時に見えているタブのどれかが最初に Live / Stale を反映するまで。key = 起動時に見えているタブの数。</summary>
    public const string StartupFirstListing = "startup.firstListing";

    /// <summary>プロセスの開始から、起動時に見えているタブがすべて読み込み中を抜けるまで。key = タブの数。</summary>
    public const string StartupVisibleListings = "startup.visibleListings";

    /// <summary>タブの Activate (クリック) から、最初の一覧 (Updated) を反映するまで。key = タブ ID。</summary>
    public const string TabActivate = "tab.activate";

    /// <summary>タブの Activate から、行のある (または確定した) 最初の一覧を反映するまで。key = タブ ID:件数。</summary>
    public const string TabFirstItems = "tab.firstItems";

    /// <summary>tab.firstItems の差し替えの配置と描画が終わるまで (Loaded の優先度)。key = タブ ID:件数。</summary>
    public const string TabFirstPaint = "tab.firstPaint";

    /// <summary>フォルダーの列挙 (ワーカー)。key = <see cref="PerfKeys.ForPath"/> (K: / unc / other)。</summary>
    public const string Enumerate = "enumerate";

    /// <summary>ツリーの子フォルダーの列挙 (ワーカー)。key = <see cref="PerfKeys.ForPath"/>。</summary>
    public const string TreeEnumerate = "tree.enumerate";

    /// <summary>アクティブなグループが変わった Sync の始まりから、新しいグループの配置と描画が終わるまで。key = ペインの数:新しいグループのペインのタブの合計 (例 <c>4:200</c>)。</summary>
    public const string GroupSwitch = "group.switch";

    /// <summary>
    /// 切断していたドライブが Connected に戻った通知から、そのドライブで読み直したタブの最初の Live まで。
    /// key = <see cref="PerfKeys.ForPath"/> (K: / unc)。切断から戻るまでの時間はポーリング間隔で決まるので含めない。
    /// </summary>
    public const string DriveReconnect = "drive.reconnect";

    /// <summary>
    /// 各 <see cref="Enumerate"/> の開始 (ワーカーが列挙に入る直前) の 1 行。ms の欄は「プロセスの開始からの経過」で、所要時間ではない。
    /// key = <see cref="PerfKeys.ForPath"/>。列挙の待ちが OS の中か、その前かを時刻で見分けるために使う。
    /// </summary>
    public const string EnumerateStart = "enumerate.start";

    /// <summary>
    /// プロセスの開始から、起動時に見えていたタブがすべて「実体の一覧」(キャッシュではない Live / 空 / 失敗 / 切断) を一度受け取るまで。
    /// key = 起動時に見えていたタブの数。<see cref="StartupVisibleListings"/> はキャッシュ (Stale) でも済むので、本物の一覧の時刻はこちら。
    /// </summary>
    public const string StartupLiveListings = "startup.liveListings";

    /// <summary>
    /// UI スレッドの Dispatcher の処理 1 つが <see cref="UiStall.PerfThresholdMs"/> (200 ms) 以上かかった (feedback-3 H09)。
    /// key = <c>&lt;優先度&gt;:&lt;呼び先の型名.メソッド名&gt;</c> (分からなければ <c>?</c>)。ms = その処理の時間。
    /// </summary>
    public const string UiLongOp = "ui.longop";

    /// <summary>
    /// モーダルのダイアログ 1 回を開いていた時間 (feedback J12。<see cref="UiLongOp"/> の値からはこの時間を引いてある)。
    /// key = 種類 (<c>confirm</c> = 確認と知らせ、<c>restore-points</c> = 復元ポイントの窓、<c>import</c> = 取り込みの窓)。ms = 開いていた時間。
    /// 入れ子のダイアログは外側の 1 回だけ書く。起動時のメッセージ ボックスとファイル・フォルダーを選ぶ Windows のダイアログは対象外。
    /// </summary>
    public const string UiModal = "ui.modal";

    /// <summary>
    /// UI スレッドが止まっていた (見張りの往復が 200 ms 以上。feedback-3 H09)。key = <see cref="UiStall.PerfKey"/>
    /// (<c>scope=…|op=…|gc=…|g2=…|load=…|priv=…|heap=…</c>、まだ止まっている途中の行は末尾に <c>|still</c>)。ms = 止まっていた時間。
    /// </summary>
    public const string UiStall = "ui.stall";

    /// <summary><see cref="GroupSwitch"/> と同じ起点から、そのあと最初に待ち列が優先度 ApplicationIdle まで空くまで。key は group.switch と同じ。</summary>
    public const string GroupSwitchIdle = "group.switch.idle";

    /// <summary>1 回の切り替え (<see cref="GroupSwitch"/> を書いた Sync) で、Sync の繰り返しが回った回数。key は group.switch と同じ。ms の欄が回数。</summary>
    public const string SyncPasses = "sync.passes";

    /// <summary>
    /// ツリーの追従: TreeViewModel.FollowAsync に入った時から、選んだ項目を見える位置へ動かし終える (かやめる) まで。
    /// key = <see cref="PerfKeys.TreeFollow"/> (<c>&lt;スクロールの手数 (やめたら -1)&gt;:&lt;項目の深さ&gt;:&lt;読み込んだ段の数&gt;</c>)。
    /// </summary>
    public const string TreeFollow = "tree.follow";

    /// <summary><see cref="GroupSwitch"/> を書くたびに 1 行のメモリの様子。key = <see cref="MemorySample.PerfKey"/> (<c>priv=…|heap=…|g2=…|load=…</c>)。ms は 0。</summary>
    public const string Mem = "mem";
}

/// <summary>計測ログの key の決め方。パス・共有名・サーバー名をログに出さない。</summary>
public static class PerfKeys
{
    /// <summary>ドライブなら <c>K:</c> (大文字)、UNC なら <c>unc</c>、root を求められない (特別な場所・不正) なら <c>other</c>。</summary>
    public static string ForPath(string? path)
    {
        var root = PathNormalizer.RootOf(path ?? string.Empty);
        if (root is null)
        {
            return "other";
        }
        return root.StartsWith(@"\\", StringComparison.Ordinal) ? "unc" : root.TrimEnd('\\');
    }

    /// <summary><see cref="PerfOps.TreeFollow"/> の key: <c>手数:深さ:読み込んだ段の数</c>。手数が負 (やめた) なら -1。</summary>
    public static string TreeFollow(int steps, int depth, int loads) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{(steps < 0 ? -1 : steps)}:{depth}:{loads}");
}
