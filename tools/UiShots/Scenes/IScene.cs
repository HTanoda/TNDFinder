namespace UiShots.Scenes;

/// <summary>
/// 場面 1 つ (1 ファイル 1 場面)。<see cref="Run"/> は窓を場面の状態にして <see cref="SceneContext.Shoot"/> で画像を書く。
/// 場面は合成入力 (SendInput、カーソルの移動)・クリップボード・本物のダイアログを使わない。状態は ViewModel や要素のプロパティで作る。
/// </summary>
internal interface IScene
{
    /// <summary>コマンドラインの <c>--scene</c> の名前で、画像のファイル名の頭 (<c>&lt;Name&gt;-light.png</c>)。</summary>
    string Name { get; }

    void Run(SceneContext context);
}

/// <summary>場面の一覧。新しい場面はここに足す (並びが既定の実行順)。</summary>
internal static class SceneCatalog
{
    public static IReadOnlyList<IScene> All { get; } = new IScene[]
    {
        new MainWindowScene(),
        new ColorTokensScene(),
        new TitleBarScene(),
        new TitleBarManyScene(),
        new TitleBarClassicScene(),
        new ToolbarScene(),
        new FocusGuard.Guarded(new HelpMenuScene()),
        new StatusBarScene(),
        new StatusBarNoDriveBarScene(),
        new Panes2x2Scene(),
        new PaneTabsStatesScene(),
        new PaneTabs6RowsScene(),
        new PaneTabsSeparatorsScene(),
        new PaneTabsSeparatorsKeptScene(),
        new PaneTabsDropRowEndScene(),
        new PaneTabsGapHitScene(),
        new PaneTabsScrolledPaddingScene(),
        new PaneTabsHoverAfterCloseScene(),
        new PaneTabsMoreNextRowScene(),
        new TabsOverflow3RowsScene(),
        new TabsOverflowActiveHiddenScene(),
        new TabsOverflowUnlimitedScene(),
        // 0.4.2: 職場 PC の「予期しない例外」(「他 N ▾」のボタンを、作り直したパネルへ渡すとき)
        new TabsMoreReparentScene(),
        new TabsOverflowListScene(),
        new OverlayTabsListScene(),
        // 0.4.0 Task 6: 検索の窓 (タブを探す)。自分の窓を開き、キーは HandleKey と欄のキーの処理を直接呼ぶ
        new FocusGuard.Guarded(new PaletteScene()),
        new OverlayTabsListEdgeScene(),
        new OverlayTabsListFitScene(),
        new TabRowDigitsScene(),
        new AddressRowScene(),
        new AddressRowNarrowScene(),
        new AddressRowFilteredScene(),
        new AddressRowNoFilterScene(),
        // R09 Task 2: 窓の上のアドレスの行 (アクティブなペインのアクティブなタブに付いて行く)。自分の窓を開く
        new FocusGuard.Guarded(new TopAddressRowScene()),
        // R09 Task 3: 上の行での操作のあとのフォーカス (一覧への戻し・遅れた戻しの相手・上の行の欄を奪わない・ペインを替えたら一覧へ)。自分の窓を開く
        new FocusGuard.Guarded(new TopAddressFocusScene()),
        // R09 Task 4: 2 つの行が同じタブを出すとき・結び付けが替わるとき (取りやめ、メニュー、編集と「+」は行ごと、「履歴から選ぶ」は上の行)。自分の窓を開く
        new FocusGuard.Guarded(new AddressTwoRowsScene()),
        // R09 Task 5: 設定「ペインごとのアドレス欄も出す」での、ペインの行の出し入れ (自分の窓。設定は設定画面の項目に書いて切り替える)
        new FocusGuard.Guarded(new PaneAddressSettingScene()),
        // R09 Task 6: 絞り込みが効いているタブの印 (漏斗)。自分の窓を開く (設定オン・オフの 2 つ)。ツールチップは値を読むだけ
        new FocusGuard.Guarded(new TabFilterMarkScene()),
        new OverlayNewItemScene(),
        new ListRowsScene(),
        new ListColumnsScene(),
        new ListColumnsSwapScene(),
        new ListRowsInactivePaneScene(),
        new ListCompactScene(),
        new ListRenameScene(),
        // 0.2.5 の試用 (2026-11-20): 名前の変更の欄で使えない文字を止める警告。名前の変更はシェルに渡さない (差し替えが控えるだけ)
        new FocusGuard.Guarded(new ListRenameWarningScene()),
        new ListIconsScene(),
        new MarqueeScene(),
        // 0.2.4 Task 2: 既定 (false) は隠し項目を一覧から外す。切り替えの入口 3 つ。設定は finally で「表示する」に戻す
        new FocusGuard.Guarded(new ListHiddenScene()),
        // 0.2.4 Task 5: 見出しの入った並び (Rows)、タブごとのグループ化、メニューとコマンド。画面はまだ Items に結んだまま
        new FocusGuard.Guarded(new ListGroupsScene()),
        new TrimTipScene(),
        new SidebarTreeScene(),
        new SidebarTreeFollowDeepScene(),
        new SidebarTreeFollowLongScene(),
        new SidebarTreeBigScene(),
        new SidebarTreeKeysScene(),
        new SidebarTreeFocusScene(),
        new SidebarTreeRaceScene(),
        new SidebarTreePathsScene(),
        // 0.2.4 Task 8: 非表示のとき隠しフォルダーの行を出さない (読み直さない)。タブの道筋の隠しフォルダーは出す。設定は finally で「表示する」に戻す
        new SidebarTreeHiddenScene(),
        // 0.2.4 Task 9: 親を読んだあとに作られたフォルダーへの追従 (突き合わせの読み直し)。無いフォルダーは 30 秒に 1 回まで。設定は finally で「表示する」に戻す
        new SidebarTreeFollowNewScene(),
        // 0.2.4 Task 10: ツリーの右クリックの「新しいフォルダー…」(重ね層の名前の欄。作成は場面の枝にだけ、シェルに渡さずに作る)
        new SidebarTreeNewFolderScene(),
        // 0.2.5 Task 6: タブでの変化をツリーへ (一覧の中身とツリーの行の子が食い違ったら、その行だけ突き合わせ)。作成・削除・名前の変更は場面の枝にだけ、シェルに渡さずに行う
        new FocusGuard.Guarded(new TreeSyncScene()),
        new SidebarFavoritesScene(),
        new ConfirmDeleteRecycle1Scene(),
        new ConfirmDeletePermanent1Scene(),
        new ConfirmDeletePermanent5Scene(),
        new ConfirmPinnedTabScene(),
        new ConfirmDeletePathScene(),
        // Task 5 で足した場面: 始めと終わりで本物のフォーカスが動いていないことも主張する (修正 T2)
        new FocusGuard.Guarded(new DeleteRecheckScene()),
        new FocusGuard.Guarded(new DeleteSwitchScene()),
        new FocusGuard.Guarded(new CreateSelectSwitchScene()),
        // W01: 上へ・戻るで祖先へ移ったら、来たフォルダーを選ぶ
        new FocusGuard.Guarded(new NavUpSelectScene()),
        // 0.6.0 Task 2: 日付付きの新しいフォルダー (Ctrl+Shift+D)。作成はシェルに渡さず、ハーネスの作業フォルダーの中にだけ作る
        new FocusGuard.Guarded(new DatedFolderScene()),
        // 0.6.0 Task 3: パンくずの兄弟フォルダーのメニュー。本物のメニューは開かず、開く所は差し替え口で控える
        new FocusGuard.Guarded(new SiblingMenuScene()),
        new FocusGuard.Guarded(new RenameRefreshScene()),
        new FocusGuard.Guarded(new FileOpFailureScene()),
        new FocusGuard.Guarded(new PasteRefreshScene()),
        new FocusGuard.Guarded(new MenuHiddenGroupScene()),
        new FocusGuard.Guarded(new RefreshFocusScene()),
        new FocusGuard.Guarded(new DeleteBusyScene()),
        // R08 (2026-12-03): 大きい削除の途中でも、関わりの無い新規作成・名前の変更は待たずに走る。関わりの在る物は知らせて待つ
        new FocusGuard.Guarded(new ParallelOpsScene()),
        // R08 (2026-12-03): 多くの項目を選んだままの読み直しで、選び直しを 1 回にまとめて ViewModel へ渡す
        new FocusGuard.Guarded(new ListReselectBatchScene()),
        // 0.3.0 Task 9: 「元に戻す」の履歴と Ctrl+Z (自分の窓。名前の変更・新規作成・削除はシェルに渡さず、戻す操作も差し替え)
        new FocusGuard.Guarded(new UndoScene()),
        // 0.3.0 Task 13b: 切り取りの貼り付けの道 (自前の移動・シェルの verb・何もしない) と切り取りの覚え (道を決める口・転送・空にする口・verb は差し替え)
        new FocusGuard.Guarded(new UndoPasteScene()),
        // N01 Task 2: 切り取った項目を薄く描く (開かずに読む値と Ctrl+X / Ctrl+C の verb は差し替え。最初にハーネスのプロセスの隔離を主張する)
        new FocusGuard.Guarded(new CutDimScene()),
        new GroupViewsKeepScene(),
        new GroupViewsLimitScene(),
        new GroupViewsReleaseScene(),
        new GroupViewsPanesScene(),
        new GroupViewsOneScene(),
        new GroupViewsCleanupScene(),
        new GroupViewsPeersScene(),
        new FocusGuard.Guarded(new GroupViewsFaultScene()),
        new FocusGuard.Guarded(new FavoritesFromTabScene()),
        new FocusGuard.Guarded(new KnownFolderIconsScene()),
        new FocusGuard.Guarded(new HiddenPanesScene()),
        // 0.5.0 Task 2: スポットライト (アクティブなペインだけを全面に。自分の窓。キーは HandleKey を直接呼ぶ)
        new FocusGuard.Guarded(new SpotlightScene()),
        new FocusGuard.Guarded(new HiddenPanesMenuScene()),
        // R06: ペインの入れ替え (Ctrl+F6 / Ctrl+Shift+F6)。自分の窓。キーは HandleKey を直接呼ぶ
        new FocusGuard.Guarded(new PaneSwapScene()),
        new FocusGuard.Guarded(new PaneSwapDragScene()),
        // R07: 左ペインの表示を親タブごとに (設定でオンにしたときだけ)。自分の窓 2 つ。切り替えは Ctrl+B と同じ道
        new FocusGuard.Guarded(new SidePerGroupScene()),
        // 0.2.3 Task 11: タブのドラッグを直接呼ぶ。マウスの取り込みは記録だけ (Session が窓を作る前に主張する)
        new FocusGuard.Guarded(new TabDragLiftScene()),
        // 0.2.3 Task 12: 落ちる先の決まり (別ペインの一覧の上・取りやめ)
        new FocusGuard.Guarded(new TabDropZonesScene()),
        // 0.2.3 Task 13: 親タブのドラッグでの並べ替え
        new FocusGuard.Guarded(new GroupDragScene()),
        new OverlayGroupSwitchScene(),
        new OverlayCommandsScene(),
        // Task U-C (背景の色): どれも終わる前に既定の色へ戻す
        new BackgroundThemesScene(),
        new BackgroundKeptViewScene(),
        new SettingsBackgroundScene(),
        // 0.2.5 Task 1: 設定画面の「Ver.」の行と、画面の外からの変更への追従 (終わる前に設定を元へ戻す)
        new SettingsLiveScene(),
        // ヘルプ メニュー 0.3.4 Task 2: 「使い方」の窓の中身 (窓は出さず、根を描く)
        new FocusGuard.Guarded(new HelpWindowScene()),
        // ヘルプ メニュー 0.3.4 Task 3b: 画面の文字を「親タブ」にそろえた面 (窓・メニュー・確認は開かない)
        new FocusGuard.Guarded(new ParentTabWordingScene()),
        new PopupSurfacesScene(),
    };

    /// <summary>
    /// 名前を指したとき (<c>--scene &lt;名前&gt;</c>) だけ走る場面 (計測。<c>--scene</c> なしの全場面の走りには入らない)。
    /// measure-firstpaint: 最初の描画の計測 (0.2.4 Task 7、0.2.5 Task 9。回数は環境変数 TND_MEASURE_REPEAT)。
    /// help-shots: 「使い方」の絵を作る (ヘルプ メニュー 0.3.4 Task 4。ライトの回だけ)。
    /// readme-shots: README.html の絵 (docs/readme/) を作る (help-shots と同じ準備。ライトの回だけ)。
    /// </summary>
    public static IReadOnlyList<IScene> OnDemand { get; } = new IScene[]
    {
        new MeasureFirstPaintScene(),
        new MeasureDeleteStormScene(),
        new FocusGuard.Guarded(new HelpShotsScene()),
        new FocusGuard.Guarded(new HelpShotsScene(readme: true)),
    };
}
