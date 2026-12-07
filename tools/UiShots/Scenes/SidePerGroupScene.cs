using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using TndFinder.App;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.Core.Layout;
using TndFinder.Core.Model;
using TndFinder.Core.Settings;

namespace UiShots.Scenes;

/// <summary>
/// side-per-group (R07、設計書 2026-12-02-pane-swap-side-per-group-design.md の 5 章、計画の Task 5): 左ペインの表示・非表示を、親タブごとに覚える (設定でオンにしたときだけ)。
/// 作業場: 親タブ 3 つ (G1・G2・G3。どれも 1 ペイン 1 タブ)。アクティブなタブは、ハーネスの一時フォルダーの下の別々の架空のフォルダー
/// (同じパスだと、ツリーの追従が「前と同じ」で始まらず、当てる順の主張 7 が直す前でも通ってしまう)。
/// 切り替えは Ctrl+B と同じ道 (<see cref="TreeViewModel.RequestToggle"/>)。設定画面は ViewModel だけ (窓は作らない)。
/// 主張の番号は計画の Task 5 の Step 2 の番号。聞く口 (PropertyChanged など) の中では値を控えるだけにして、主張は口の外で行う。
/// </summary>
internal sealed class SidePerGroupScene : IScene
{
    public string Name => "side-per-group";

    private const string VisibleLabel = "ツリーを表示する";
    private const string PerGroupLabel = "左ペインの表示 / 非表示を、親タブごとに覚える";
    private const string FeatureLabel = "フォルダーツリー";
    private static readonly string[] Kinds = { "見積", "報告書", "会議資料" };

    public void Run(SceneContext context)
    {
        using (var session = Open(context, startup: false))
        {
            if (session is not null)
            {
                MainFlow(context, session);
            }
        }
        using (var session = Open(context, startup: true))
        {
            if (session is not null)
            {
                CheckStartup(session);
            }
        }
    }

    // ---- 道具 ----

    private static string Folder(SceneContext context, int n) =>
        Path.Combine(Path.GetDirectoryName(context.Fixture.Root)!, "side-per-group", $"親タブ{n}_{Kinds[n - 1]}");

    /// <summary>親タブ 3 つ。<paramref name="g1Hidden"/> なら G1 が「隠す」を覚えている。今の親タブは G1。</summary>
    private static Workspace Workspace(SceneContext context, DateTimeOffset now, bool g1Hidden)
    {
        var groups = new List<GroupModel>();
        for (var n = 1; n <= 3; n++)
        {
            var folder = Folder(context, n);
            if (!Directory.Exists(folder))
            {
                Directory.CreateDirectory(folder);
                for (var f = 1; f <= 2; f++)
                {
                    File.WriteAllBytes(Path.Combine(folder, $"{Kinds[n - 1]}_{f:00}.txt"), new byte[64]);
                }
            }
            var tab = new TabModel { Id = Guid.NewGuid(), IntendedPath = folder, History = new List<string> { folder }, HistoryIndex = 0, LastActivated = now };
            groups.Add(new GroupModel
            {
                Id = Guid.NewGuid(),
                Name = $"確認の親タブ_{n}",
                Layout = PaneLayout.Default(SplitKind.Single),
                Panes = new List<PaneModel> { new() { Id = Guid.NewGuid(), Tabs = new List<TabModel> { tab } } },
                SideVisible = g1Hidden && n == 1 ? false : null,
            });
        }
        return new Workspace { Groups = groups, Favorites = new List<Favorite>() };
    }

    /// <summary>
    /// <paramref name="startup"/>: 主張 9 の窓 (親タブごとがオン、G1 が「隠す」を覚えている、中身はツリー)。それ以外は、親タブごとがオフ・中身はお気に入りで始める。
    /// </summary>
    private static Session? Open(SceneContext context, bool startup) =>
        Session.Open(context.Fixture, context.Log, context.Theme, workspace: now => Workspace(context, now, g1Hidden: startup),
            configure: s =>
            {
                s.Features.Tree = true;
                s.Tree.Visible = true;
                s.Tree.Width = 260;
                s.Tree.FollowActiveTab = true;
                s.Tree.PerGroupVisible = startup;
                s.Tree.SideMode = startup ? TreeSettings.SideModeTree : TreeSettings.SideModeFavorites;
            });

    private static FrameworkElement SidePane(Window w) => (FrameworkElement)w.FindName("SidePane")!;

    private static ColumnDefinition TreeColumn(Window w) => (ColumnDefinition)w.FindName("TreeColumn")!;

    private static bool Shown(Window w) => SidePane(w).Visibility == Visibility.Visible;

    private static bool Mark(MainViewModel main) => main.Toolbar.Items.Single(i => i.Key == CommandIds.ViewToggleTree).IsChecked == true;

    private static GroupViewModel G(MainViewModel main, int n) => main.Groups[n - 1];

    private static bool Switch(Session session, GroupViewModel group) => GroupViewsChecks.Switch(session, group);

    private static void Toggle(MainViewModel main)
    {
        main.Tree.RequestToggle();
        Ui.WaitFor(100);
    }

    private static string Remembered(MainViewModel main) =>
        string.Join(" / ", main.Groups.Select((g, i) => $"G{i + 1}={g.Model.SideVisible?.ToString() ?? "null"}"));

    private static ToggleItem Row(SettingsViewModel vm, string category, string label) =>
        vm.Category(category).Items.OfType<ToggleItem>().Single(t => t.Label == label);

    /// <summary>設定画面の項目に書く (SettingsApplier の道で当てる。設定画面の窓は作らない)。</summary>
    private static void Set(ToggleItem item, bool value)
    {
        item.Value = value;
        Ui.WaitFor(150);
    }

    private static string State(Session s) =>
        $"見た目 {(Shown(s.Window) ? "出す" : "隠す")}、印 {Mark(s.Main)}、tree.visible {s.Main.Settings.Tree.Visible}、{Remembered(s.Main)}";

    // ---- 主の流れ (1 つの窓で 1〜8・10〜12) ----

    private static void MainFlow(SceneContext context, Session session)
    {
        var main = session.Main;
        Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
        if (!Isolation.Check(main.Groups.Count == 3 && ReferenceEquals(main.ActiveGroup, G(main, 1)) && Shown(session.Window),
                $"始め: 親タブ 3 つ、今の親タブは G1、左ペインは出ている ({main.Groups.Count}、{State(session)})"))
        {
            return;
        }
        var vm = new SettingsViewModel(main.Settings, new SettingsApplier(main.Settings, main, session.Window, context.ThemeService, null), session.Saver, main,
            () => Keymap.Default, null, new SettingsActions());
        try
        {
            CheckOff(session);
            CheckPerGroup(session, vm);
            CheckGlobalRow(session, vm);
            CheckSettingOffOn(session, vm);
            CheckFeatureOff(session, vm);
            CheckWidth(session);
            CheckOrder(session);
            CheckFavorites(session);
            CheckReplace(context, session);
            CheckNewGroup(session);
        }
        finally
        {
            vm.Detach();
        }
    }

    /// <summary>主張 1 (見張り): 親タブごとがオフのときは今までどおり (全体の値を反転し、どの親タブも覚えない)。</summary>
    private static void CheckOff(Session s)
    {
        var main = s.Main;
        Toggle(main);
        var hidden = !Shown(s.Window) && !main.Settings.Tree.Visible;
        Switch(s, G(main, 2));
        Isolation.Check(hidden && !Shown(s.Window) && main.Groups.All(g => g.Model.SideVisible is null),
            $"1 オフ: G1 で切り替え → 隠れて tree.visible は false、G2 でも隠れたまま、どの親タブも覚えない ({hidden}、{State(s)})");
        Toggle(main);
        Switch(s, G(main, 1));
        Isolation.Check(Shown(s.Window) && main.Settings.Tree.Visible, $"1 オフ: もう一度切り替えて出す ({State(s)})");
    }

    /// <summary>主張 2・3 と、5 の「初めてオンにした直後は見た目が変わらない」。</summary>
    private static void CheckPerGroup(Session s, SettingsViewModel vm)
    {
        var main = s.Main;
        var row = Row(vm, "ツリー", VisibleLabel);
        var before = Shown(s.Window);
        Set(Row(vm, "ツリー", PerGroupLabel), true);
        Isolation.Check(main.Settings.Tree.PerGroupVisible && Shown(s.Window) == before && main.Groups.All(g => g.Model.SideVisible is null),
            $"5 初めてオンにした直後: 見た目は変わらない ({before} → {State(s)})");

        Toggle(main);
        Isolation.Check(!Shown(s.Window) && G(main, 1).Model.SideVisible == false && main.Settings.Tree.Visible,
            $"2 オン: G1 で切り替え → 隠れて G1 が「隠す」を覚え、tree.visible は true のまま ({State(s)})");
        Isolation.Check(!Shown(s.Window) && !Mark(main) && row.Value,
            $"3 G1: 見た目 = 隠す、印 = false、設定画面の行 = オン ({State(s)}、行 {row.Value})");
        Switch(s, G(main, 2));
        Isolation.Check(Shown(s.Window), $"2 G2 (覚えていない) へ → 出る (全体の値) ({State(s)})");
        Isolation.Check(Shown(s.Window) && Mark(main) && row.Value,
            $"3 G2: 見た目 = 出す、印 = true、設定画面の行 = オン ({State(s)}、行 {row.Value})");
        Switch(s, G(main, 1));
        Isolation.Check(!Shown(s.Window) && !Mark(main), $"2 G1 へ戻る → 隠れる ({State(s)})");
    }

    /// <summary>主張 4: 設定画面の「ツリーを表示する」は、覚えていない親タブにだけ効く。</summary>
    private static void CheckGlobalRow(Session s, SettingsViewModel vm)
    {
        var main = s.Main;
        Set(Row(vm, "ツリー", VisibleLabel), false);
        Switch(s, G(main, 2));
        Isolation.Check(!main.Settings.Tree.Visible && !Shown(s.Window), $"4 行をオフ → G2 (覚えていない) は隠れる ({State(s)})");
        Switch(s, G(main, 3));
        var g3Before = Shown(s.Window);
        Toggle(main);
        Isolation.Check(!g3Before && Shown(s.Window) && G(main, 3).Model.SideVisible == true,
            $"4 G3 で切り替え → G3 が「出す」を覚えて出る ({g3Before} → {State(s)})");
        Switch(s, G(main, 1));
        var g1 = Shown(s.Window);
        Switch(s, G(main, 3));
        Isolation.Check(!g1 && Shown(s.Window), $"4 G1 は隠れたまま ({g1})、G3 だけ出る ({State(s)})");
    }

    /// <summary>主張 5: 設定をオフに戻すと全体の値、もう一度オンにすると覚えた値が戻る (覚えた値は書き換わらない)。</summary>
    private static void CheckSettingOffOn(Session s, SettingsViewModel vm)
    {
        var main = s.Main;
        var perGroup = Row(vm, "ツリー", PerGroupLabel);
        var remembered = Remembered(main);
        Set(perGroup, false);
        var g3Off = Shown(s.Window);
        Switch(s, G(main, 1));
        var g1Off = Shown(s.Window);
        Isolation.Check(!g3Off && !g1Off && Remembered(main) == remembered,
            $"5 オフ: どの親タブも全体の値 (隠す) (G3 {g3Off}、G1 {g1Off})、覚えた値は書き換わらない ({remembered} → {Remembered(main)})");
        Set(perGroup, true);
        var g1On = Shown(s.Window);
        Switch(s, G(main, 3));
        Isolation.Check(!g1On && Shown(s.Window) && Remembered(main) == remembered,
            $"5 もう一度オン: G1 は隠す ({g1On})、G3 は出す ({State(s)})");
        // 6 からは全体の値を「出す」にして始める (覚えた値が効いていることを、全体の値と見分けるため)
        Set(Row(vm, "ツリー", VisibleLabel), true);
        Switch(s, G(main, 1));
    }

    /// <summary>主張 6 (Review Focus 5): 機能「フォルダーツリー」のオフの間は、切り替えが何も書かない。オンに戻しても G1 は隠れたまま。</summary>
    private static void CheckFeatureOff(Session s, SettingsViewModel vm)
    {
        var main = s.Main;
        var feature = Row(vm, "機能", FeatureLabel);
        var startHidden = !Shown(s.Window);
        Set(feature, false);
        var hiddenOff = !Shown(s.Window);
        Toggle(main);
        Isolation.Check(startHidden && hiddenOff && G(main, 1).Model.SideVisible == false && main.Settings.Tree.Visible,
            $"6 機能オフ: 隠れて (始め {startHidden}、オフ {hiddenOff})、切り替えは G1 の値も tree.visible も変えない ({State(s)})");
        Set(feature, true);
        Isolation.Check(!Shown(s.Window) && G(main, 1).Model.SideVisible == false && main.Settings.Tree.Visible,
            $"6 機能オン: G1 は隠れたまま、G1 は「隠す」を覚えたまま ({State(s)})");
    }

    /// <summary>主張 8: 出している → 隠す の境で、待っている幅の保存を頼む。出す → 出す では幅に触らない。</summary>
    private static void CheckWidth(Session s)
    {
        var main = s.Main;
        var column = TreeColumn(s.Window);
        var saves = 0;
        void OnSave(object? sender, EventArgs e) => saves++;
        main.SettingsSaveRequested += OnSave;
        try
        {
            Switch(s, G(main, 2));
            var widthBefore = main.Settings.Tree.Width;
            column.Width = new GridLength(340);
            Ui.WaitFor(100);
            var laid = column.ActualWidth;
            s.Window.TreeSplitterDragCompleted();
            saves = 0;
            Switch(s, G(main, 1));
            Isolation.Check(Math.Abs(laid - 340) < 0.5 && !Shown(s.Window) && main.Settings.Tree.Width == 340 && saves == 1,
                $"8 幅を {widthBefore} → 340 にして ({laid:0.#})、400 ms 待たずに G1 (隠す) へ → tree.width {main.Settings.Tree.Width}、保存の頼み {saves} 回 (期待 1)");

            Switch(s, G(main, 2));
            column.Width = new GridLength(300);
            Ui.WaitFor(100);
            s.Window.TreeSplitterDragCompleted();
            Switch(s, G(main, 3));
            var after = column.ActualWidth;
            Ui.WaitFor(500);
            Isolation.Check(Shown(s.Window) && Math.Abs(after - 300) < 0.5 && Math.Abs(column.ActualWidth - 300) < 0.5 && main.Settings.Tree.Width == 300,
                $"8 G2 → G3 (どちらも出す): 幅は 300 のまま ({after:0.#} → {column.ActualWidth:0.#})、tree.width に古い値が戻らない ({main.Settings.Tree.Width})");
        }
        finally
        {
            main.SettingsSaveRequested -= OnSave;
        }
    }

    /// <summary>
    /// 主張 7: 出す G2 から隠す G1 への切り替えで、左ペインを隠すのがアクティブなペインの知らせより前 (ツリーの追従が G1 のパスへ始まらない)。
    /// 逆 (G1 → G2) は、出たあとに G2 のタブへ追従する。
    /// </summary>
    private static void CheckOrder(Session s)
    {
        var main = s.Main;
        var tree = main.Tree;
        var g1Path = G(main, 1).Panes[0].ActiveTab!.IntendedPath;
        var g2Path = G(main, 2).Panes[0].ActiveTab!.IntendedPath;
        s.Window.SetSideMode(TreeSettings.SideModeTree);
        Switch(s, G(main, 2));
        bool SelectedIs(string path) => tree.Selected is { } n && string.Equals(n.ParsingName, path, StringComparison.OrdinalIgnoreCase);
        var followedG2 = Ui.WaitUntil(() => SelectedIs(g2Path), 10_000);
        Ui.WaitFor(200);
        if (!Isolation.Check(followedG2 && tree.IsShown && tree.FollowActiveTab, $"7 始め: G2 でツリーが出て、G2 のタブへ追従した ({followedG2}、出ている {tree.IsShown})"))
        {
            s.Window.SetSideMode(TreeSettings.SideModeFavorites);
            return;
        }

        var shownAtActivePane = new List<bool>();
        var touched = new List<string>();
        void OnMain(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.ActivePane))
            {
                shownAtActivePane.Add(tree.IsShown);
            }
        }
        void OnTree(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(TreeViewModel.SelectedRow) && tree.Selected is { } n)
            {
                touched.Add(n.ParsingName);
            }
        }
        main.PropertyChanged += OnMain;
        tree.PropertyChanged += OnTree;
        tree.LoadGateForHarness = n => { touched.Add(n.ParsingName); return null; };
        tree.ReconcileGateForHarness = n => { touched.Add(n.ParsingName); return null; };
        try
        {
            Switch(s, G(main, 1));
            Ui.WaitFor(500);
        }
        finally
        {
            main.PropertyChanged -= OnMain;
            tree.PropertyChanged -= OnTree;
            tree.LoadGateForHarness = null;
            tree.ReconcileGateForHarness = null;
        }
        var towardG1 = touched.Where(p => string.Equals(p, g1Path, StringComparison.OrdinalIgnoreCase)).ToList();
        Isolation.Check(shownAtActivePane.Count >= 1 && shownAtActivePane.All(v => !v) && !tree.IsShown && !Shown(s.Window),
            $"7 G2 (出す) → G1 (隠す): アクティブなペインの知らせの時点で、ツリーはもう隠れている (知らせ {shownAtActivePane.Count} 回、そのときの IsShown {string.Join(",", shownAtActivePane)})");
        Isolation.Check(towardG1.Count == 0 && !SelectedIs(g1Path),
            $"7 G1 のタブのパスへの追従が無い (選んだ・読んだ行のうち G1 のフォルダー {towardG1.Count} 件、ツリーが触れた行 {touched.Count} 件、終わりの選択 {tree.Selected?.Name ?? "なし"})");

        Switch(s, G(main, 2));
        var followedBack = Ui.WaitUntil(() => SelectedIs(g2Path), 10_000);
        Isolation.Check(followedBack && tree.IsShown && Shown(s.Window), $"7 G1 → G2 (出す): 出たあとに G2 のタブへ追従する ({followedBack}、出ている {tree.IsShown})");
        s.Window.SetSideMode(TreeSettings.SideModeFavorites);
        Switch(s, G(main, 1));
    }

    /// <summary>主張 11 (Review Focus 4): 中身がお気に入りでも親タブごとの出し入れは効き、ツリーは一度も出ない (ドライブを読み始めない)。</summary>
    private static void CheckFavorites(Session s)
    {
        var main = s.Main;
        var tree = main.Tree;
        var everShown = 0;
        void OnTree(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(TreeViewModel.IsShown) && tree.IsShown)
            {
                everShown++;
            }
        }
        tree.PropertyChanged += OnTree;
        bool g1Hidden, g2Shown, g1Toggled, g1Back;
        try
        {
            Switch(s, G(main, 1));
            g1Hidden = !Shown(s.Window);
            Switch(s, G(main, 2));
            g2Shown = Shown(s.Window);
            Switch(s, G(main, 1));
            Toggle(main);
            g1Toggled = Shown(s.Window) && G(main, 1).Model.SideVisible == true;
            Toggle(main);
            g1Back = !Shown(s.Window) && G(main, 1).Model.SideVisible == false;
        }
        finally
        {
            tree.PropertyChanged -= OnTree;
        }
        Isolation.Check(main.Settings.Tree.ShowsFavorites && g1Hidden && g2Shown && g1Toggled && g1Back && main.Settings.Tree.Visible,
            $"11 お気に入り: G1 隠す {g1Hidden}、G2 出す {g2Shown}、G1 で切り替えて出す {g1Toggled}・隠す {g1Back} ({State(s)})");
        // 見張り (直す前から通る)
        Isolation.Check(everShown == 0 && !tree.IsShown, $"11 お気に入り: ツリーは一度も出ていない (IsShown が true になった回数 {everShown})");
    }

    /// <summary>主張 10 (Review Focus 3): 作業場の置き換えの途中は当て直さず、済んだあとに新しい作業場の今の親タブの値が当たる。</summary>
    private static void CheckReplace(SceneContext context, Session s)
    {
        var main = s.Main;
        Switch(s, G(main, 2));
        var before = Shown(s.Window);
        var raised = new List<bool>();
        void OnCheck(object? sender, EventArgs e) => raised.Add(main.ActiveGroup is not null);
        main.SidePaneCheckRequested += OnCheck;
        try
        {
            main.ReloadWorkspace(Workspace(context, DateTimeOffset.UtcNow, g1Hidden: true));
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
        }
        finally
        {
            main.SidePaneCheckRequested -= OnCheck;
        }
        Isolation.Check(before && !Shown(s.Window) && G(main, 1).Model.SideVisible == false && ReferenceEquals(main.ActiveGroup, G(main, 1)),
            $"10 置き換え: 出している状態から、今の親タブが「隠す」を覚えている作業場へ → 隠れる ({before} → {State(s)})");
        // 見張り (直す前から通る)
        Isolation.Check(raised.Count >= 1 && raised.All(v => v),
            $"10 置き換え: 知らせは ActiveGroup が在るときだけ (知らせ {raised.Count} 回、在った {string.Join(",", raised)})");
    }

    /// <summary>主張 12: 新しい親タブは覚えていない (全体の値に従って出る)。</summary>
    private static void CheckNewGroup(Session s)
    {
        var main = s.Main;
        var hidden = !Shown(s.Window);
        main.AddGroupCommand.Execute(null);
        Ui.WaitUntil(() => main.Groups.Count == 4 && ReferenceEquals(main.ActiveGroup, main.Groups[3]), 5_000);
        Ui.WaitFor(300);
        var added = main.Groups.Count == 4 ? main.Groups[3] : null;
        Isolation.Check(hidden && added is not null && ReferenceEquals(main.ActiveGroup, added) && Shown(s.Window) && added.Model.SideVisible is null,
            $"12 G1 (隠す) から新しい親タブへ → 出る (全体の値)、覚えていない ({hidden} → {State(s)})");
    }

    // ---- 起動 (別の窓) ----

    /// <summary>主張 9 (Review Focus 2): 今の親タブが「隠す」を覚えている作業場で窓を作る → 最初から隠れていて、追従 0 回、幅は 0 にならない。</summary>
    private static void CheckStartup(Session s)
    {
        var main = s.Main;
        var tree = main.Tree;
        Isolation.Check(main.Settings.Tree.PerGroupVisible && ReferenceEquals(main.ActiveGroup, G(main, 1)) && G(main, 1).Model.SideVisible == false
                && !Shown(s.Window) && !Mark(main),
            $"9 起動: 見た目 = 隠す、印 = false ({State(s)})");
        // 追従 (FollowAsync) は IsShown の間だけ始まる。FollowNow の回数は「頼み」の数 (ドライブが出たときにも頼む。隠れていれば何もしない) なので主張に使わない
        Isolation.Check(!tree.IsShown && tree.Selected is null,
            $"9 起動: ツリーは出ず、追従は 0 回 (IsShown {tree.IsShown}、選択 {(tree.Selected is null ? "なし" : "あり")}。参考: FollowNow の頼み {tree.FollowNowCount} 回)");
        // 見張り (直す前から通る)
        Isolation.Check(main.Settings.Tree.Width == 260, $"9 起動: tree.width は作る前と同じ (260 → {main.Settings.Tree.Width})");
    }
}
