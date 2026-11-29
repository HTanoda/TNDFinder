namespace TndFinder.Core.Logging;

/// <summary>
/// UI スレッドが今どの処理の中にいるかの印 (feedback-3 H09)。UI スレッドの見張り (App の <c>UiThreadWatchdog</c>) が別スレッドから
/// <see cref="Current"/> を読み、止まっていた間の印をログに書く。
/// <code>
/// using (UiScope.Enter(UiScopes.MainSync)) { ... }
/// </code>
/// <para>
/// 決まり: 名前は <see cref="UiScopes"/> のものだけ。<see cref="Enter"/> は <see cref="UiScopeId"/> しか受けず、<see cref="UiScopeId"/> は
/// このアセンブリの中 (<see cref="UiScopes"/>) でしか作れないので、パス・フォルダー名・タブ名はコンパイルの段で渡せない。
/// 入れ子にでき、<see cref="Token.Dispose"/> で 1 つ前の名前に戻す。印は構造体で、自前の割り当ては無い。書くのは UI スレッドだけ (ワーカーからは入らない)。
/// await をまたいで張らない (await の間は UI スレッドを放しているので、印が嘘になる)。
/// </para>
/// </summary>
public static class UiScope
{
    private static string? s_current;

    /// <summary>今の印の名前 (どの処理の中でもなければ null)。どのスレッドから読んでもよい。</summary>
    public static string? Current => Volatile.Read(ref s_current);

    /// <summary>印を <paramref name="id"/> にする。返した印を Dispose すると 1 つ前の印に戻る。</summary>
    public static Token Enter(UiScopeId id)
    {
        var previous = s_current;
        Volatile.Write(ref s_current, id.Name);
        return new Token(previous);
    }

    /// <summary><see cref="Enter"/> の戻り値。Dispose で入る前の印に戻す。</summary>
    public readonly struct Token : IDisposable
    {
        private readonly string? _previous;

        internal Token(string? previous)
        {
            _previous = previous;
        }

        public void Dispose() => Volatile.Write(ref s_current, _previous);
    }
}

/// <summary>
/// <see cref="UiScope"/> の印の名前。作れるのはこのアセンブリの中 (<see cref="UiScopes"/>) だけ (コンストラクターが internal)。
/// 既定値 (<c>default</c>) の名前は null (= どの印でもない)。
/// </summary>
public readonly struct UiScopeId
{
    internal UiScopeId(string name)
    {
        Name = name;
    }

    /// <summary>ログの <c>scope=</c> に出る名前 (小文字と点だけの固定の文字列)。</summary>
    public string? Name { get; }

    public override string ToString() => Name ?? "-";
}

/// <summary>
/// <see cref="UiScope"/> の名前 (ここ 1 か所)。ログの <c>scope=</c> に出る。受け入れチェックリスト §2 の <c>ui.stall</c> の行と対応。
/// </summary>
public static class UiScopes
{
    /// <summary>MainViewModel.Sync (モデルを ViewModel に寄せる。親タブの切り替えもここ)。</summary>
    public static readonly UiScopeId MainSync = new("main.sync");

    /// <summary>MainViewModel.ReconcileActivations (見えているタブの Activate / Deactivate)。</summary>
    public static readonly UiScopeId MainReconcile = new("main.reconcile");

    /// <summary>MainViewModel.SyncBars (お気に入り・ツリーのお気に入り・ステータスバー・ドライブのバー・ツールバー)。</summary>
    public static readonly UiScopeId MainBars = new("main.bars");

    /// <summary>フォルダーの変更の見張りの付け外し (MainViewModel.UpdateWatches → FolderChangeWatcher.SetVisible)。</summary>
    public static readonly UiScopeId Watches = new("main.watches");

    /// <summary>SplitGrid の組の当てはめ (SyncItems: 外す・つなぎ替える・作る・見せる)。</summary>
    public static readonly UiScopeId SplitApply = new("split.apply");

    /// <summary>FileListViewModel.Activate (タブを表示する: キャッシュの反映と列挙の依頼)。</summary>
    public static readonly UiScopeId ListActivate = new("list.activate");

    /// <summary>FileListViewModel.Apply (一覧の反映)。</summary>
    public static readonly UiScopeId ListApply = new("list.apply");

    /// <summary>一覧の選択とスクロールの位置の戻し (FileListView)。</summary>
    public static readonly UiScopeId ListRestore = new("list.restore");

    /// <summary>見えている行のアイコンの優先づけ (FileListView.PrioritizeVisibleIcons)。</summary>
    public static readonly UiScopeId ListIcons = new("list.icons");

    /// <summary>TreeViewModel.FollowAsync の同期の部分 (await の間は含めない)。</summary>
    public static readonly UiScopeId TreeFollow = new("tree.follow");

    /// <summary>TreeViewModel.Select (追従の選択と NodeSynced)。</summary>
    public static readonly UiScopeId TreeSelect = new("tree.select");

    /// <summary>FolderTree.ScrollToNode (追従で選んだ行を見える位置へ。縦を 1 回で決める。feedback-3 H09 の前は 1 段ずつの ScrollStep)。</summary>
    public static readonly UiScopeId TreeScroll = new("tree.scroll");

    /// <summary>TreeViewModel の見えている行の列の直し (開閉・読み込み・追加・削除のたび。feedback-3 H09)。</summary>
    public static readonly UiScopeId TreeRows = new("tree.rows");

    /// <summary>FolderTree.AdjustHorizontal (追従の横の位置合わせ)。</summary>
    public static readonly UiScopeId TreeHorizontal = new("tree.hscroll");

    /// <summary>TabRowPanel の測定 (MeasureOverride)。</summary>
    public static readonly UiScopeId TabsMeasure = new("tabs.measure");

    /// <summary>TabRowPanel の配置 (ArrangeOverride)。</summary>
    public static readonly UiScopeId TabsArrange = new("tabs.arrange");

    /// <summary>「他 N ▾」の一覧を開く (TabOverflowListViewModel の行づくりと TabStrip の Popup を開く処理)。</summary>
    public static readonly UiScopeId TabsOverflow = new("tabs.overflow");

    /// <summary>検索の窓 (PaletteViewModel) の絞り込みと行の置き直し (設計書 2026-11-23 の 5.7)。</summary>
    public static readonly UiScopeId Palette = new("palette");

    /// <summary>窓の中の重ね層 (OverlayHost) に中身を出す・閉じる (「＋」と「他 N ▾」の一覧。feedback-3 H10)。</summary>
    public static readonly UiScopeId Overlay = new("overlay");

    /// <summary>重ね層の中身の位置の計算と配置 (OverlayHost の測定と配置)。</summary>
    public static readonly UiScopeId OverlayPlace = new("overlay.place");

    /// <summary>ステータスバーの更新 (StatusBarViewModel)。</summary>
    public static readonly UiScopeId StatusBar = new("status.sync");

    /// <summary>ドライブのバーの同期 (DriveBarViewModel.Sync)。</summary>
    public static readonly UiScopeId DriveBar = new("drives.sync");

    /// <summary>自動保存の UI スレッドの部分 (AutosaveService: 作業場の写しを取る・保存の依頼)。</summary>
    public static readonly UiScopeId Autosave = new("autosave");

    /// <summary>設定の反映 (SettingsApplier.Apply)。</summary>
    public static readonly UiScopeId SettingsApply = new("settings.apply");

    /// <summary>省略された文字のツールチップ (TrimTip の測定)。</summary>
    public static readonly UiScopeId TrimTip = new("trimtip");
}
