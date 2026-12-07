using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TndFinder.App.Controls;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Layout;
using TndFinder.Core.Listing;
using TndFinder.Core.Model;
using TndFinder.Core.Settings;
using static UiShots.Scenes.GroupViewsChecks;

namespace UiShots.Scenes;

/// <summary>
/// pane-swap (R06、設計書 2026-12-02-pane-swap-side-per-group-design.md の 6 章、計画の Task 2): Ctrl+F6 / Ctrl+Shift+F6 で、アクティブなペインを次・前の位置と入れ替える。
/// 作業場 (フォルダーは group-views と同じ。名前は架空): 親タブ「確認の作業_1」= 2 × 2 (比率は既定から崩す)、「確認の作業_2」= 2 × 2、「資料」= 1 ペイン。
/// キーは製品と同じ <see cref="KeyBindingService.HandleKey"/> を直接呼ぶ (合成入力・本物のフォーカスは使わない)。フォーカスの在りかは「渡すだけ」。
/// コマンドの登録は製品と同じ <see cref="TndFinder.App.App.RegisterPaneSwapCommands"/> を呼ぶ (写さない)。
/// 一覧を読み直していないことは、タブごとの <see cref="FolderListingService.Current"/> の写しが同じインスタンスのままであること (状態が変わるたびに新しいインスタンス) で見る。
/// 主張の番号は計画の Task 2 の Step 3 の番号。11 (検索の窓の行) は、行を作る元 (説明と既定のキー) を読む (窓は開かない)。
/// </summary>
internal sealed class PaneSwapScene : IScene
{
    public string Name => "pane-swap";

    private const string Single = "資料";

    public void Run(SceneContext context)
    {
        MainFlow(context);
        GesturesAndMenu(context);
        KeptGroups(context, 1);
        KeptGroups(context, 3);
        PaletteRows();
    }

    // ---- 道具 ----

    private static Session? Open(SceneContext context, int kept) =>
        Session.Open(context.Fixture, context.Log, context.Theme, workspace: now => Workspace(context, now),
            configure: s => s.Tabs.KeptGroups = kept);

    private static Workspace Workspace(SceneContext context, DateTimeOffset now)
    {
        var ws = GroupViewsChecks.Workspace(context, now, 2);
        // 既定 (0.5 / 0.5) でない比率 (区画が位置に付くことを見分けられるように)
        ws.Groups[0].Layout = new PaneLayout { Kind = SplitKind.Grid2x2, Ratios = new[] { 0.42, 0.58 } };
        var path = ws.Groups[1].Panes[0].Tabs[0].IntendedPath;
        ws.Groups.Add(new GroupModel
        {
            Id = Guid.NewGuid(),
            Name = Single,
            Layout = PaneLayout.Default(SplitKind.Single),
            Panes = new List<PaneModel>
            {
                new() { Id = Guid.NewGuid(), Tabs = new List<TabModel> { new() { Id = Guid.NewGuid(), IntendedPath = path, History = new List<string> { path }, HistoryIndex = 0, LastActivated = now } } },
            },
        });
        return ws;
    }

    private static CommandRegistry Registry()
    {
        var registry = new CommandRegistry();
        TndFinder.App.App.RegisterTabCommands(registry);
        TndFinder.App.App.RegisterListCommands(registry);
        TndFinder.App.App.RegisterViewCommands(registry);
        registry.Register(CommandIds.PaneCycle, c => c.Main.CyclePane());
        TndFinder.App.App.RegisterPaneSwapCommands(registry);
        return registry;
    }

    private static void Settle(Session session)
    {
        Ui.WaitUntil(() => Session.VisibleTabsSettled(session.Main), 10_000);
        Ui.WaitFor(300);
    }

    private static SplitGrid Grid(Window window) => (SplitGrid)window.FindName("PaneGrid")!;

    private static Rect FrameOf(SplitGrid grid, PaneView view)
    {
        var presenter = (FrameworkElement)System.Windows.Media.VisualTreeHelper.GetParent(view);
        return presenter.TransformToAncestor(grid).TransformBounds(new Rect(presenter.RenderSize));
    }

    private static bool Near(Rect a, Rect b) =>
        Math.Abs(a.X - b.X) < 0.5 && Math.Abs(a.Y - b.Y) < 0.5 && Math.Abs(a.Width - b.Width) < 0.5 && Math.Abs(a.Height - b.Height) < 0.5;

    private static string Order(GroupViewModel g, IReadOnlyList<PaneViewModel> reference) =>
        string.Join(",", g.Panes.Select(p => reference.ToList().IndexOf(p)));

    private static bool SameOrder(GroupViewModel g, params PaneViewModel[] expected) => g.Panes.SequenceEqual(expected);

    /// <summary>キーを押す (フォーカスの在りかは <paramref name="focused"/>)。押したあと、ディスパッチャーが暇になる前の状態は呼び出し側が読むので、ここでは待たない。</summary>
    private static bool Press(KeyBindingService keys, Key key, ModifierKeys modifiers, IInputElement? focused, bool isRepeat = false) =>
        keys.HandleKey(key, modifiers, focused, isRepeat);

    private sealed class Rig : IDisposable
    {
        private readonly Action<FileListView, string, UIElement>? _previous = FileListView.HarnessFocusFallback;

        public Rig(Session session, SceneContext context)
        {
            Session = session;
            FileListView.HarnessFocusFallback = (_, _, _) => { };
            Keys = new KeyBindingService(Keymap.Default, Registry());
            Keys.Attach(session.Window, session.Main);
            Settle(session);
        }

        public Session Session { get; }
        public KeyBindingService Keys { get; }
        public Window Window => Session.Window;
        public MainViewModel Main => Session.Main;

        public FileListView ActiveList => ListOf(ViewOf(Window, Main.ActivePane!)!);

        public void Dispose() => FileListView.HarnessFocusFallback = _previous;
    }

    // ---- 主の流れ ----

    private static void MainFlow(SceneContext context)
    {
        using var session = Open(context, 3);
        if (session is null)
        {
            return;
        }
        using var rig = new Rig(session, context);
        var main = rig.Main;
        var g = main.Groups[0];
        var panes = g.Panes.ToList();
        if (!Isolation.Check(panes.Count == 4 && ReferenceEquals(main.ActiveGroup, g), $"始め: 「{g.Name}」がアクティブで 4 ペイン ({panes.Count})"))
        {
            return;
        }
        main.ActivatePaneNumber(1);
        Settle(session);
        SwapAdjacent(rig, g, panes);
        Wrap(rig, g, panes);
        SinglePane(rig, session);
        RepeatAndFocus(rig, g);
        Spotlight(rig, g);
        SpotlightMenu(rig, g);
    }

    /// <summary>主張 9 の続き: スポットライトの間に、タブのメニューの行で入れ替える (ヘルプの「キーとメニューでは入れ替えられ」)。</summary>
    private static void SpotlightMenu(Rig rig, GroupViewModel g)
    {
        var window = rig.Window;
        var main = rig.Main;
        main.ActivatePaneNumber(1);
        Settle(rig.Session);
        main.ToggleSpotlight();
        Settle(rig.Session);
        var active = main.ActivePane!;
        var before = g.Panes.ToList();
        var row = SwapRow(TabStrip.BuildTabMenu(active, active.ActiveTab!))?.Items.OfType<MenuItem>().FirstOrDefault();
        if (!Isolation.Check(row is not null, "(9) スポットライトの間: タブのメニューに入れ替えの行が在る"))
        {
            main.ToggleSpotlight();
            Settle(rig.Session);
            return;
        }
        Click(row!);
        Settle(rig.Session);
        var expected = before.ToList();
        (expected[0], expected[1]) = (expected[1], expected[0]);
        var shown = PaneViews(window).Where(v => v.IsVisible).ToList();
        var parts = window.FindName("PaneStrip") is FrameworkElement strip
            ? Probe.Descendants<Button>(strip).Where(b => b.Name == "Part").ToList()
            : new List<Button>();
        Isolation.Check(shown.Count == 1 && ReferenceEquals(shown[0].DataContext, active) && ReferenceEquals(main.ActivePane, active) && SameOrder(g, expected.ToArray())
                && parts.Count == 4 && parts.Zip(expected).All(x => ReferenceEquals(x.First.DataContext, x.Second)),
            $"(9) スポットライトの間のメニューの「{row!.Header}」: 帯の区画の順が替わり ({parts.Count} 区画)、全面に出ているのは同じペイン ({shown.Count} 個)、並びが入れ替わる");
        main.ToggleSpotlight();
        Settle(rig.Session);
    }

    /// <summary>主張 1・2・4・5: アクティブ (位置 1) で Ctrl+F6 → [p1, p0, p2, p3]。表示・一覧の読み・スクロール・選択・区画の四角・アクティブの枠・番号。</summary>
    private static void SwapAdjacent(Rig rig, GroupViewModel g, List<PaneViewModel> panes)
    {
        var window = rig.Window;
        var main = rig.Main;
        var grid = Grid(window);
        var views = panes.Select(p => ViewOf(window, p)!).ToList();
        var lists = views.Select(ListOf).ToList();
        // p0・p1 の一覧に、1 行の選択を入れておく (戻らず、動かないことを見る)
        foreach (var i in new[] { 0, 1 })
        {
            var lv = lists[i].ListControl;
            lv.SelectedItems.Clear();
            lv.SelectedItems.Add(lv.Items[1]);
        }
        Ui.WaitFor(300);
        var cells = panes.Select((_, i) => FrameOf(grid, views[i])).ToList();
        var listings = panes.Select(p => main.Services!.Listing.Current(p.ActiveTab!.Model.Id)).ToList();
        var offsets = lists.Select(l => ScrollerOf(l)?.VerticalOffset ?? -1).ToList();
        var selected = new[] { 0, 1 }.Select(i => lists[i].ListControl.SelectedItems.Cast<object>().ToList()).ToList();
        var countBefore = Count(window);
        var active = main.ActivePane;

        var handled = Press(rig.Keys, Key.F6, ModifierKeys.Control, rig.ActiveList.ListControl);
        Settle(rig.Session);

        // (1) 位置と表示
        Isolation.Check(handled && SameOrder(g, panes[1], panes[0], panes[2], panes[3]),
            $"(1) Ctrl+F6: 並びが [p1, p0, p2, p3] (処理 {handled}、今の並び [{Order(g, panes)}])");
        var after = panes.Select(p => ViewOf(window, p)).ToList();
        Isolation.Check(SameObjects(after, views), $"(1) 4 つの PaneView は入れ替えの前と同じ物 (同じ物 {after.Zip(views).Count(x => ReferenceEquals(x.First, x.Second))} / 4)");
        Isolation.Check(Count(window) == countBefore, $"(1) PaneView の総数が前と同じ (前 {countBefore}、今 {Count(window)})");
        var listingsAfter = panes.Select(p => main.Services!.Listing.Current(p.ActiveTab!.Model.Id)).ToList();
        Isolation.Check(SameObjects(listingsAfter, listings), $"(1) 各ペインの一覧の写しが前と同じインスタンス = 読み直していない (同じ物 {listingsAfter.Zip(listings).Count(x => ReferenceEquals(x.First, x.Second))} / 4)");
        var offsetsAfter = lists.Select(l => ScrollerOf(l)?.VerticalOffset ?? -1).ToList();
        var selectedAfter = new[] { 0, 1 }.Select(i => lists[i].ListControl.SelectedItems.Cast<object>().ToList()).ToList();
        Isolation.Check(offsetsAfter.SequenceEqual(offsets) && SameObjects(selectedAfter[0], selected[0]) && SameObjects(selectedAfter[1], selected[1]) && selected[0].Count == 1 && selected[1].Count == 1,
            $"(1) p0・p1 のスクロールの位置と選択が前と同じ (位置 [{string.Join(", ", offsetsAfter.Select(o => o.ToString("0.#")))}]、選択 {selectedAfter[0].Count}・{selectedAfter[1].Count})");

        // (2) アクティブなペイン
        Isolation.Check(ReferenceEquals(main.ActivePane, active), "(2) アクティブなペインは同じ PaneViewModel");
        var lit = panes.Select(p => PaneChecks.Is(((Border)PaneChecks.Card(ViewOf(window, p)!)).BorderBrush, "Tnd.Accent")).ToList();
        Isolation.Check(lit.Count(x => x) == 1 && lit[panes.IndexOf(active!)], $"(2) アクティブの枠が、その表示だけに出ている ([{string.Join(", ", lit)}])");

        // (4) 区画の四角は位置に付く
        var frames = g.Panes.Select(p => FrameOf(grid, ViewOf(window, p)!)).ToList();
        Isolation.Check(frames.Zip(cells).All(x => Near(x.First, x.Second)),
            $"(4) 位置ごとの区画の四角が、入れ替えの前後で同じ (比率 0.42 / 0.58)");

        // (5) 番号
        Isolation.Check(g.Panes.Select((p, i) => p.Number == i + 1).All(x => x), $"(5) 各ペインの Number が今の位置の番号 ([{string.Join(", ", g.Panes.Select(p => p.Number))}])");
        main.ActivatePaneNumber(1);
        Settle(rig.Session);
        Isolation.Check(ReferenceEquals(main.ActivePane, panes[1]), "(5) Ctrl+1 の行き先が、今 位置 1 に在るペイン (p1)");
        var menuPane = panes[2];
        var move = TabStrip.BuildTabMenu(menuPane, menuPane.ActiveTab!).Items.OfType<MenuItem>().First(m => m.Header as string == "別のペインへ移動(_M)");
        var headers = move.Items.OfType<MenuItem>().Select(m => m.Header as string ?? "").ToList();
        var expected = g.Panes.Select((p, i) => (p, i)).Where(x => !ReferenceEquals(x.p, menuPane)).Select(x => $"ペイン {x.i + 1}").ToList();
        Isolation.Check(headers.SequenceEqual(expected), $"(5) 「別のペインへ移動」の行が今の位置の番号 ([{string.Join(" | ", headers)}] / 期待 [{string.Join(" | ", expected)}])");
    }

    /// <summary>主張 3: 回り込み。最後で Ctrl+F6 → 先頭と、先頭で Ctrl+Shift+F6 → 最後と。</summary>
    private static void Wrap(Rig rig, GroupViewModel g, List<PaneViewModel> panes)
    {
        var main = rig.Main;
        var now = g.Panes.ToList();
        main.ActivatePaneNumber(4);
        Settle(rig.Session);
        Press(rig.Keys, Key.F6, ModifierKeys.Control, rig.ActiveList.ListControl);
        Settle(rig.Session);
        var expectLast = new[] { now[3], now[1], now[2], now[0] };
        Isolation.Check(SameOrder(g, expectLast), $"(3) 最後の位置で Ctrl+F6: 先頭と入れ替わる ([{Order(g, panes)}])");
        var mid = g.Panes.ToList();
        main.ActivatePaneNumber(1);
        Settle(rig.Session);
        Press(rig.Keys, Key.F6, ModifierKeys.Control | ModifierKeys.Shift, rig.ActiveList.ListControl);
        Settle(rig.Session);
        Isolation.Check(SameOrder(g, new[] { mid[3], mid[1], mid[2], mid[0] }), $"(3) 先頭で Ctrl+Shift+F6: 最後と入れ替わる ([{Order(g, panes)}])");

        // ペイン 2 つの親タブ: 4 つの親タブのペインを 2 つへ減らす (分割を左右 2 分割へ)
        g.ChangeLayout(SplitKind.Cols2);
        Settle(rig.Session);
        var two = g.Panes.ToList();
        if (!Isolation.Check(two.Count == 2, $"(3) 左右 2 分割で見えているペイン 2 つ ({two.Count})"))
        {
            return;
        }
        main.ActivatePaneNumber(1);
        Settle(rig.Session);
        Press(rig.Keys, Key.F6, ModifierKeys.Control, rig.ActiveList.ListControl);
        Settle(rig.Session);
        var viaNext = g.Panes.ToList();
        Press(rig.Keys, Key.F6, ModifierKeys.Control | ModifierKeys.Shift, rig.ActiveList.ListControl);
        Settle(rig.Session);
        Isolation.Check(viaNext.SequenceEqual(new[] { two[1], two[0] }) && SameOrder(g, two.ToArray()),
            "(3) ペイン 2 つ: Ctrl+F6 と Ctrl+Shift+F6 は、どちらも同じ並びになる (次で入れ替わり、前で元に戻る)");
        g.ChangeLayout(SplitKind.Grid2x2);
        Settle(rig.Session);
    }

    /// <summary>主張 6: ペインが 1 つの親タブ。</summary>
    private static void SinglePane(Rig rig, Session session)
    {
        var main = rig.Main;
        var single = main.Groups.Single(x => x.Name == Single);
        Switch(session, single);
        var registry = Registry();
        var changes = 0;
        void OnChanged() => changes++;
        main.Service.Changed += OnChanged;
        bool handled;
        try
        {
            handled = Press(rig.Keys, Key.F6, ModifierKeys.Control, rig.ActiveList.ListControl);
            Settle(session);
        }
        finally
        {
            main.Service.Changed -= OnChanged;
        }
        var ctx = main.ContextForActive();
        Isolation.Check(handled && single.Panes.Count == 1 && changes == 0,
            $"(6) ペインが 1 つ: 処理 true ({handled})、並びは変わらず、知らせは 0 回 ({changes})");
        Isolation.Check(registry.IsRegistered(CommandIds.PaneSwapNext) && registry.IsRegistered(CommandIds.PaneSwapPrev)
                && !registry.CanRun(CommandIds.PaneSwapNext, ctx) && !registry.CanRun(CommandIds.PaneSwapPrev, ctx),
            "(6) 2 つのコマンドは登録されていて、ペインが 1 つのときは CanRun が false");
        Switch(session, main.Groups[0]);
    }

    /// <summary>主張 7・8: キーの繰り返しと、フォーカスの頼み。</summary>
    private static void RepeatAndFocus(Rig rig, GroupViewModel g)
    {
        var main = rig.Main;
        main.ActivatePaneNumber(2);
        Settle(rig.Session);

        // (7) キーの繰り返し
        var before = g.Panes.ToList();
        var repeated = Press(rig.Keys, Key.F6, ModifierKeys.Control, rig.ActiveList.ListControl, isRepeat: true);
        Settle(rig.Session);
        Isolation.Check(repeated && SameOrder(g, before.ToArray()), $"(7) isRepeat のとき、処理 true で並びは変わらない (処理 {repeated})");

        // (8) フォーカスの在りか (渡すだけ。本物のフォーカスは動かさない): アドレスの入力欄とツリー
        // 入力欄は、窓の上の行の絞り込みの欄を名指しで使う (R09。最初に見つかった欄を黙って使わない)
        TextBox? textBox = AddressRows.TopFilter(rig.Window).Box;
        var tree = Probe.Descendants<FolderTree>(rig.Window).FirstOrDefault();
        if (!Isolation.Check(textBox is not null && tree is not null, $"(8) 入力欄とツリーが見つかる (入力欄 {textBox is not null}、ツリー {tree is not null})"))
        {
            return;
        }
        Settle(rig.Session);
        var order = g.Panes.ToList();
        var handled = Press(rig.Keys, Key.F6, ModifierKeys.Control, textBox);
        var pendingText = rig.Keys.HasPendingFocusRequest;
        Settle(rig.Session);
        Isolation.Check(handled && !SameOrder(g, order.ToArray()) && !pendingText,
            $"(8) 入力欄にフォーカスがあるとき、Ctrl+F6 で入れ替わり (処理 {handled})、一覧へのフォーカスの頼みが積まれていない ({pendingText})");

        order = g.Panes.ToList();
        var handledTree = Press(rig.Keys, Key.F6, ModifierKeys.Control, tree);
        var pendingTree = rig.Keys.HasPendingFocusRequest;
        Settle(rig.Session);
        Isolation.Check(handledTree && !SameOrder(g, order.ToArray()) && !pendingTree,
            $"(8) ツリーにフォーカスがあるとき、Ctrl+F6 で入れ替わり (処理 {handledTree})、頼みが積まれていない ({pendingTree})");

        // 比べる物 (見張り): 同じ渡し方で F6 (pane.cycle) を押すと、頼みが積まれる
        var cycled = Press(rig.Keys, Key.F6, ModifierKeys.None, tree);
        var pendingCycle = rig.Keys.HasPendingFocusRequest;
        Settle(rig.Session);
        Isolation.Check(cycled && pendingCycle, $"(8) 見張り: ツリーで F6 (pane.cycle) を押すと、頼みが積まれる (処理 {cycled}、頼み {pendingCycle})");
    }

    /// <summary>主張 9: スポットライトの間の入れ替え。</summary>
    private static void Spotlight(Rig rig, GroupViewModel g)
    {
        var window = rig.Window;
        var main = rig.Main;
        var grid = Grid(window);
        main.ActivatePaneNumber(1);
        Settle(rig.Session);
        var cells = g.Panes.Select(p => FrameOf(grid, ViewOf(window, p)!)).ToList();
        main.ToggleSpotlight();
        Settle(rig.Session);
        var active = main.ActivePane!;
        List<PaneView> Shown() => PaneViews(window).Where(v => v.IsVisible).ToList();
        List<Button> Parts() => window.FindName("PaneStrip") is FrameworkElement strip
            ? Probe.Descendants<Button>(strip).Where(b => b.Name == "Part").ToList()
            : new List<Button>();
        // 期待する並び: アクティブ (位置 0) と位置 1 の入れ替え
        var expected = g.Panes.ToList();
        (expected[0], expected[1]) = (expected[1], expected[0]);
        Press(rig.Keys, Key.F6, ModifierKeys.Control, rig.ActiveList.ListControl);
        Settle(rig.Session);
        var shown = Shown();
        var parts = Parts();
        Isolation.Check(shown.Count == 1 && ReferenceEquals(shown[0].DataContext, active) && ReferenceEquals(main.ActivePane, active) && SameOrder(g, expected.ToArray()),
            $"(9) スポットライトで Ctrl+F6: 全面に出ているのは同じペインで、並びが入れ替わる (見えている {shown.Count} 個)");
        Isolation.Check(parts.Count == 4 && parts.Zip(expected).All(x => ReferenceEquals(x.First.DataContext, x.Second)),
            $"(9) ペインの帯の区画の順が入れ替わっている (区画 {parts.Count} 個)");
        main.ToggleSpotlight();
        Settle(rig.Session);
        var frames = expected.Select(p => FrameOf(grid, ViewOf(window, p)!)).ToList();
        Isolation.Check(Shown().Count == 4 && SameOrder(g, expected.ToArray()) && frames.Zip(cells).All(x => Near(x.First, x.Second)),
            $"(9) スポットライトを戻すと、入れ替えた並びで 4 つ出る (見えている {Shown().Count} 個)");
    }

    // ---- 主張 12〜18: 途中の操作では断る・タブのメニュー (Task 3) ----

    private const string SwapHeader = "このペインを入れ替える(_W)";

    private static void GesturesAndMenu(SceneContext context)
    {
        using var session = Open(context, 3);
        if (session is null)
        {
            return;
        }
        using var rig = new Rig(session, context);
        var g = rig.Main.Groups[0];
        if (!Isolation.Check(g.Panes.Count == 4 && ReferenceEquals(rig.Main.ActiveGroup, g), $"始め (Task 3): 「{g.Name}」がアクティブで 4 ペイン ({g.Panes.Count})"))
        {
            return;
        }
        rig.Main.ActivatePaneNumber(1);
        Settle(session);
        CheckRefusedWhileDragging(rig, g);
        CheckRefusedWhileMarquee(rig, g);
        CheckRefusedWhileRenaming(rig, g);
        CheckMenuRows(rig, session, g);
        CheckMenuSwapsThisPane(rig, g);
        CheckMenuTargetGone(rig, g);
        CheckMenuRefusedWhileDragging(rig, g);
    }

    /// <summary><paramref name="act"/> を行い、並びが同じままか・知らせ (Changed) が何回来たかを返す。</summary>
    private static (bool Same, int Changes) Counting(Rig rig, GroupViewModel g, Action act)
    {
        var before = g.Panes.ToArray();
        var changes = 0;
        void OnChanged() => changes++;
        rig.Main.Service.Changed += OnChanged;
        try
        {
            act();
            Settle(rig.Session);
        }
        finally
        {
            rig.Main.Service.Changed -= OnChanged;
        }
        return (SameOrder(g, before), changes);
    }

    /// <summary>アクティブなペインのアクティブなタブを押してつかむ (押下 → StartDrag。マウスの取り込みはハーネスの記録だけ)。</summary>
    private static TabStrip BeginDrag(Rig rig)
    {
        var pane = rig.Main.ActivePane!;
        var strip = PaneChecks.StripOf(ViewOf(rig.Window, pane)!);
        var root = PaneChecks.RootOf(strip, pane.ActiveTab!);
        var title = PaneChecks.Part<TextBlock>(root, "TitleText");
        var surface = (FrameworkElement)strip.FindName("Surface")!;
        var grab = new Point(root.ActualWidth / 2, root.ActualHeight / 2);
        strip.LeftDownCore(title, root.TranslatePoint(grab, surface), root.TranslatePoint(grab, strip));
        strip.StartDrag();
        return strip;
    }

    private static void CheckRefusedWhileDragging(Rig rig, GroupViewModel g)
    {
        var motion = DragLiftLayer.MotionEnabled;
        DragLiftLayer.MotionEnabled = () => false;
        TabStrip? strip = null;
        try
        {
            strip = BeginDrag(rig);
            if (!Isolation.Check(strip.IsDragging, "(12) タブのドラッグが始まった"))
            {
                return;
            }
            var handled = false;
            var r = Counting(rig, g, () => handled = Press(rig.Keys, Key.F6, ModifierKeys.Control, rig.ActiveList.ListControl));
            Isolation.Check(handled && r.Same && r.Changes == 0 && strip.IsDragging,
                $"(12) タブのドラッグの途中の Ctrl+F6: 処理 true ({handled})、並びは変わらず、知らせ 0 回 ({r.Changes})、ドラッグは続く ({strip.IsDragging})");
            strip.CancelDrag();
            Ui.Pump();
            var before = g.Panes.ToList();
            Press(rig.Keys, Key.F6, ModifierKeys.Control, rig.ActiveList.ListControl);
            Settle(rig.Session);
            var i = before.IndexOf(rig.Main.ActivePane!);
            Isolation.Check(!strip.IsDragging && !SameOrder(g, before.ToArray()) && SameOrder(g, SwappedWithNext(before, i)),
                $"(12) ドラッグを終えてから押すと入れ替わる (今の並び [{Order(g, before)}])");
        }
        finally
        {
            strip?.CancelDrag();
            DragLiftLayer.MotionEnabled = motion;
        }
    }

    /// <summary>位置 i と次の位置 (最後なら先頭) を入れ替えた並び。</summary>
    private static PaneViewModel[] SwappedWithNext(List<PaneViewModel> order, int i)
    {
        var copy = order.ToArray();
        var j = (i + 1) % copy.Length;
        (copy[i], copy[j]) = (copy[j], copy[i]);
        return copy;
    }

    private static void CheckRefusedWhileMarquee(Rig rig, GroupViewModel g)
    {
        var list = rig.ActiveList;
        list.MarqueeCaptureOverride = _ => true;
        try
        {
            if (!Isolation.Check(list.BeginMarqueeAt(new Point(5, 5), ModifierKeys.None), "(13) 矩形選択が始まった"))
            {
                return;
            }
            var handled = false;
            var r = Counting(rig, g, () => handled = Press(rig.Keys, Key.F6, ModifierKeys.Control, list.ListControl));
            Isolation.Check(handled && r.Same && r.Changes == 0 && list.IsMarqueeActive,
                $"(13) 矩形選択の途中の Ctrl+F6: 処理 true ({handled})、並びは変わらず、知らせ 0 回 ({r.Changes})、矩形選択は続く ({list.IsMarqueeActive})");
        }
        finally
        {
            list.EndMarquee(commit: false);
            list.MarqueeCaptureOverride = null;
        }
    }

    private static void CheckRefusedWhileRenaming(Rig rig, GroupViewModel g)
    {
        var list = rig.ActiveList;
        var vm = list.ViewModel!;
        var item = vm.Items.FirstOrDefault(i => i.IsFileSystem);
        if (!Isolation.Check(item is not null && vm.CanModify, "(14) 名前を変えられる項目が在る"))
        {
            return;
        }
        list.FocusRenameBoxOverride = _ => { };
        try
        {
            vm.BeginRename(item);
            Ui.Pump();
            Ui.WaitFor(300);
            var box = Probe.Descendants<TextBox>(list.ListControl).FirstOrDefault(t => t.Name == "RenameBox" && t.IsVisible);
            if (!Isolation.Check(item!.IsEditing && box is not null, $"(14) 名前の変更の欄が出た (編集中 {item.IsEditing}、欄 {box is not null})"))
            {
                return;
            }
            var text = box!.Text;
            var handled = false;
            var r = Counting(rig, g, () => handled = Press(rig.Keys, Key.F6, ModifierKeys.Control, box));
            Isolation.Check(handled && r.Same && r.Changes == 0 && item.IsEditing && box.IsVisible && box.Text == text,
                $"(14) 名前の変更の途中の Ctrl+F6: 処理 true ({handled})、並びは変わらず、知らせ 0 回 ({r.Changes})、欄は出たまま ({item.IsEditing}・{box.IsVisible})、文字は前と同じ ({box.Text == text})");
        }
        finally
        {
            if (item is { IsEditing: true })
            {
                vm.CancelRename(item);
            }
            list.FocusRenameBoxOverride = null;
        }
    }

    private static MenuItem? SwapRow(ContextMenu menu) => menu.Items.OfType<MenuItem>().FirstOrDefault(m => m.Header as string == SwapHeader);

    private static List<string> Headers(MenuItem? parent) => parent?.Items.OfType<MenuItem>().Select(m => m.Header as string ?? "").ToList() ?? new List<string>();

    /// <summary>ペイン <paramref name="pane"/> のタブのメニューの、「このペインを入れ替える」の中の行 <paramref name="header"/> (無ければ null)。メニューは今作る。</summary>
    private static MenuItem? RowOf(PaneViewModel pane, string header) =>
        SwapRow(TabStrip.BuildTabMenu(pane, pane.ActiveTab!))?.Items.OfType<MenuItem>().FirstOrDefault(m => m.Header as string == header);

    private static void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    private static void CheckMenuRows(Rig rig, Session session, GroupViewModel g)
    {
        var pane = g.Panes[1];
        var menu = TabStrip.BuildTabMenu(pane, pane.ActiveTab!);
        var headers = menu.Items.OfType<MenuItem>().Select(m => m.Header as string).ToList();
        var move = headers.IndexOf("別のペインへ移動(_M)");
        var swapAt = headers.IndexOf(SwapHeader);
        var group = headers.IndexOf("別の親タブへ移動(_G)");
        var swap = SwapRow(menu);
        var rows = Headers(swap);
        Isolation.Check(move >= 0 && swapAt == move + 1 && group == swapAt + 1 && swap is { IsEnabled: true }
                && rows.SequenceEqual(new[] { "ペイン 1 と入れ替える", "ペイン 3 と入れ替える", "ペイン 4 と入れ替える" }),
            $"(15) 4 ペインの位置 2: 「{SwapHeader}」が「別のペインへ移動」の次・「別の親タブへ移動」の前に在り、中は [{string.Join(" | ", rows)}] (位置 {move}・{swapAt}・{group})");

        var single = rig.Main.Groups.Single(x => x.Name == Single);
        Switch(session, single);
        var only = single.Panes[0];
        var singleSwap = SwapRow(TabStrip.BuildTabMenu(only, only.ActiveTab!));
        Isolation.Check(singleSwap is { Items.Count: 0, IsEnabled: false }, $"(15) 1 ペインの親タブ: 「{SwapHeader}」の行が 0 で押せない (メニューの行 {(singleSwap is null ? "なし" : $"{singleSwap.Items.Count} 個、押せる {singleSwap.IsEnabled}")})");
        Switch(session, g);
        rig.Main.ActivatePaneNumber(1);
        Settle(session);
    }

    private static void CheckMenuSwapsThisPane(Rig rig, GroupViewModel g)
    {
        rig.Main.ActivatePaneNumber(4);
        Settle(rig.Session);
        var active = rig.Main.ActivePane;
        var before = g.Panes.ToArray();
        var pane = before[1];
        var row = RowOf(pane, "ペイン 1 と入れ替える");
        if (!Isolation.Check(row is not null, "(16) 行「ペイン 1 と入れ替える」が在る"))
        {
            return;
        }
        Click(row!);
        Settle(rig.Session);
        Isolation.Check(SameOrder(g, before[1], before[0], before[2], before[3]) && ReferenceEquals(rig.Main.ActivePane, active),
            $"(16) アクティブでないペイン (位置 2) のメニューの「ペイン 1 と入れ替える」: そのペインと位置 1 が入れ替わり、アクティブは同じペインのまま (並び [{Order(g, before.ToList())}])");
    }

    private static void CheckMenuTargetGone(Rig rig, GroupViewModel g)
    {
        var main = rig.Main;
        var a = g.Panes[0];
        var b = g.Panes[2];
        var gone = RowOf(a, "ペイン 3 と入れ替える");
        if (!Isolation.Check(gone is not null, "(17) 行「ペイン 3 と入れ替える」が在る"))
        {
            return;
        }
        g.ChangeLayout(SplitKind.Cols2);
        Settle(rig.Session);
        var hidden = !g.Panes.Contains(b);
        var r = Counting(rig, g, () => Click(gone!));
        Isolation.Check(hidden && r.Same && r.Changes == 0, $"(17) 相手が非表示になったあとの行: 何も起きない (相手が非表示 {hidden}、並びは同じ {r.Same}、知らせ {r.Changes} 回)");
        g.ChangeLayout(SplitKind.Grid2x2);
        Settle(rig.Session);

        // メニューを作ったあとに、キーで並びが変わった: その時の位置で、同じ 2 つのペインが入れ替わる
        main.ActivatePaneNumber(1);
        Settle(rig.Session);
        var pa = g.Panes[1];
        var pb = g.Panes[2];
        var row = RowOf(pa, "ペイン 3 と入れ替える");
        if (!Isolation.Check(row is not null, "(17) 行「ペイン 3 と入れ替える」が在る (2 回目)"))
        {
            return;
        }
        Press(rig.Keys, Key.F6, ModifierKeys.Control, rig.ActiveList.ListControl);
        Settle(rig.Session);
        var now = g.Panes.ToArray();
        var ia = Array.IndexOf(now, pa);
        var ib = Array.IndexOf(now, pb);
        var expected = (PaneViewModel[])now.Clone();
        (expected[ia], expected[ib]) = (expected[ib], expected[ia]);
        Click(row!);
        Settle(rig.Session);
        Isolation.Check(ia >= 0 && ib >= 0 && SameOrder(g, expected),
            $"(17) メニューを作ったあとに並びが変わっても、その時の位置で同じ 2 つが入れ替わる (今の並び [{Order(g, now.ToList())}])");
    }

    private static void CheckMenuRefusedWhileDragging(Rig rig, GroupViewModel g)
    {
        rig.Main.ActivatePaneNumber(1);
        Settle(rig.Session);
        var row = RowOf(g.Panes[1], "ペイン 1 と入れ替える");
        if (!Isolation.Check(row is not null, "(18) 行「ペイン 1 と入れ替える」が在る"))
        {
            return;
        }
        var motion = DragLiftLayer.MotionEnabled;
        DragLiftLayer.MotionEnabled = () => false;
        TabStrip? strip = null;
        try
        {
            strip = BeginDrag(rig);
            if (!Isolation.Check(strip.IsDragging, "(18) タブのドラッグが始まった"))
            {
                return;
            }
            var r = Counting(rig, g, () => Click(row!));
            Isolation.Check(r.Same && r.Changes == 0 && strip.IsDragging,
                $"(18) タブのドラッグの途中にメニューの行を実行: 何も起きない (並びは同じ {r.Same}、知らせ {r.Changes} 回、ドラッグは続く {strip.IsDragging})");
        }
        finally
        {
            strip?.CancelDrag();
            DragLiftLayer.MotionEnabled = motion;
        }
    }

    // ---- 主張 10: 表示を残す親タブの数 ----

    private static void KeptGroups(SceneContext context, int kept)
    {
        using var session = Open(context, kept);
        if (session is null)
        {
            return;
        }
        using var rig = new Rig(session, context);
        var main = rig.Main;
        var window = rig.Window;
        var g1 = main.Groups[0];
        var g2 = main.Groups[1];
        var grid = Grid(window);
        var panes = g1.Panes.ToList();
        // 背後の親タブを 1 回表示しておく
        Switch(session, g2);
        var back = ViewsOf(window, g2);
        Switch(session, g1);
        var views = panes.Select(p => ViewOf(window, p)).ToList();
        var cells = panes.Select((_, i) => FrameOf(grid, views[i]!)).ToList();
        main.ActivatePaneNumber(1);
        Settle(session);
        Press(rig.Keys, Key.F6, ModifierKeys.Control, rig.ActiveList.ListControl);
        Settle(session);
        Switch(session, g2);
        Switch(session, g1);
        var frames = g1.Panes.Select(p => FrameOf(grid, ViewOf(window, p)!)).ToList();
        Isolation.Check(SameOrder(g1, panes[1], panes[0], panes[2], panes[3]) && frames.Zip(cells).All(x => Near(x.First, x.Second)),
            $"(10) 残す親タブ {kept}: 切り替えて戻ったあと、入れ替えた並びで、区画の四角は位置どおり (並び [{Order(g1, panes)}])");
        if (kept >= 3)
        {
            var backAfter = ViewsOf(window, g2);
            Isolation.Check(back.All(v => v is not null) && SameObjects(back, backAfter),
                $"(10) 残す親タブ {kept}: 背後の親タブの表示のインスタンスが、入れ替えの前後で同じ (同じ物 {back.Zip(backAfter).Count(x => ReferenceEquals(x.First, x.Second))} / 4)");
            var viewsAfter = panes.Select(p => ViewOf(window, p)).ToList();
            Isolation.Check(SameObjects(viewsAfter, views), $"(10) 残す親タブ {kept}: 入れ替えた親タブの 4 つの表示も同じインスタンス");
        }
    }

    // ---- 主張 11: 検索の窓の行 ----

    private static void PaletteRows()
    {
        var keymap = Keymap.Default;
        var ids = CommandIds.All.Where(id => id is not CommandIds.PaletteTabs and not CommandIds.PaletteCommands).ToList();
        string Gesture(string id) => keymap.FirstGesture(id) is { } g ? CommandDescriptions.GestureText(g) : "";
        Isolation.Check(ids.Contains(CommandIds.PaneSwapNext) && ids.Contains(CommandIds.PaneSwapPrev)
                && CommandDescriptions.For(CommandIds.PaneSwapNext) == "ペインを次の位置と入れ替える"
                && CommandDescriptions.For(CommandIds.PaneSwapPrev) == "ペインを前の位置と入れ替える"
                && Gesture(CommandIds.PaneSwapNext) == "Ctrl+F6" && Gesture(CommandIds.PaneSwapPrev) == "Ctrl+Shift+F6",
            $"(11) 検索の窓のコマンドの行の元に 2 つが在り、キーの文字が「{Gesture(CommandIds.PaneSwapNext)}」「{Gesture(CommandIds.PaneSwapPrev)}」");
    }
}
