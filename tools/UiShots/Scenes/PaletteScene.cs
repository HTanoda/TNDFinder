using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using TndFinder.App.Controls;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.Core.Layout;
using TndFinder.Core.Listing;
using TndFinder.Core.Model;
using TndFinder.Core.Palette;
using TndFinder.Core.Settings;
using static UiShots.Scenes.GroupViewsChecks;
using static UiShots.Scenes.OverlayChecks;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// palette (設計書 2026-11-23 の 7 章、計画の Task 6): 検索の窓 (タブを探す) を、本物の重ね層に出す。自分の窓を画面外にもう 1 つ開く。
/// 作業場 (フォルダーは今回の作業フォルダーの下の <c>palette</c>。名前は架空): 親タブ「業務」= 左右 2 ペイン、「共通」= 1 ペイン + 非表示のペイン 1 つ、
/// 「資料」= 1 ペイン (ドライブの根 <c>K:\</c> のタブを持つ。一度もアクティブにしない = 読みに行かない)。
/// キーは製品と同じ <see cref="KeyBindingService.HandleKey"/> と、欄のキーの処理 (<see cref="PaletteView.HandleKey"/>) を直接呼ぶ。
/// フォーカスは差し込み口で「頼まれた回数・種類・宛先」を数えるだけ (欄 = <see cref="PaletteView.FocusInputOverride"/>、一覧 = <see cref="FileListView.HarnessFocusFallback"/>)。
/// 時刻の順は、本物の時計で切り替えと切り替えの間を 30 ms 空けて作る (pane-tabs-states と同じ待ち方)。
/// </summary>
internal sealed class PaletteScene : IScene
{
    public string Name => "palette";

    private const string Work = "業務";
    private const string Common = "共通";
    private const string Docs = "資料";

    public void Run(SceneContext context)
    {
        // 速さの測り (計画の Task 7 Step 6、設計書 5.7): --scene palette と名指ししたときだけ、走りの最初の 1 回 (全場面の走りには入れない)
        if (!_measured && NamedOnCommandLine())
        {
            _measured = true;
            Measure(context);
        }
        using var session = Session.Open(context.Fixture, context.Log, context.Theme, workspace: now => Workspace(context, now));
        if (session is null)
        {
            return;
        }
        var window = session.Window;
        var main = session.Main;
        var host = Host(window);
        var view = window.PaletteContent;
        var vm = window.Palette;
        var inputs = new List<TextBox>();
        var requests = new List<Req>();
        var previousFallback = FileListView.HarnessFocusFallback;
        // 口の中では控えるだけ (そのときの層・アクティブなペインとタブも一緒に。主張は外で)
        FileListView.HarnessFocusFallback = (list, kind, _) => requests.Add(new Req(list, kind, host.IsOpen, main.ActivePane, main.ActivePane?.ActiveTab));
        view.FocusInputOverride = inputs.Add;
        var registry = new CommandRegistry();
        TndFinder.App.App.RegisterTabCommands(registry);
        TndFinder.App.App.RegisterListCommands(registry);
        TndFinder.App.App.RegisterViewCommands(registry);
        TndFinder.App.App.RegisterPaletteCommands(registry, window.ShowPalette);
        // 主張 16・17: 実行できるコマンド (回数と、そのときの層・頼みの回数を控えるだけ) と、実行できないコマンド。どちらも、この場面のほかの主張が使わない ID
        var runs = new CommandRuns();
        registry.Register(CommandIds.AppSettings, _ => runs.Add(host.IsOpen, requests.Count));
        registry.Register(CommandIds.ImportExplorerWindows, _ => runs.Add(host.IsOpen, requests.Count), _ => false);
        var keys = new KeyBindingService(Keymap.Default, registry);
        keys.Attach(window, main);
        // 製品の App と同じく、キー割当は開くたびに今の物を引く (keys.Reload で差し替えた物が、次に開いたときに出る)
        vm.UseCommands(registry, () => keys.Keymap);
        Ui.WaitFor(300);
        try
        {
            new Steps(context, session, host, view, vm, inputs, requests, keys, runs).All();
        }
        finally
        {
            vm.Dismiss();
            host.Close(view);
            view.FocusInputOverride = null;
            FileListView.HarnessFocusFallback = previousFallback;
        }
    }

    /// <summary>一覧へのフォーカスの頼み 1 回: 宛先の一覧・種類と、頼まれたときの層 (開いていたか)・アクティブなペインとタブ。</summary>
    private sealed record Req(FileListView List, string Kind, bool LayerOpen, PaneViewModel? ActivePane, TabViewModel? ActiveTab);

    /// <summary>場面の登録簿のコマンドが走った回数と、最後に走ったときの層 (開いていたか)・一覧へのフォーカスの頼みの回数 (口の中では控えるだけ)。</summary>
    private sealed class CommandRuns
    {
        public int Count { get; private set; }

        public bool LayerOpenAtRun { get; private set; }

        public int RequestsAtRun { get; private set; }

        public void Add(bool layerOpen, int requests)
        {
            Count++;
            LayerOpenAtRun = layerOpen;
            RequestsAtRun = requests;
        }
    }

    private static Workspace Workspace(SceneContext context, DateTimeOffset now)
    {
        var root = Path.Combine(Path.GetDirectoryName(context.Fixture.Root)!, "palette");
        var old = now.AddDays(-1);
        TabModel Tab(string relative, string? groupBy = null)
        {
            var path = relative.EndsWith(":\\", StringComparison.Ordinal) ? relative : Path.Combine(root, relative);
            if (!relative.EndsWith(":\\", StringComparison.Ordinal) && !Directory.Exists(path))
            {
                Directory.CreateDirectory(path);
                File.WriteAllBytes(Path.Combine(path, "資料_01.txt"), new byte[64]);
            }
            return new TabModel
            {
                Id = Guid.NewGuid(),
                IntendedPath = path,
                History = new List<string> { path },
                HistoryIndex = 0,
                LastActivated = old,
                GroupBy = groupBy,
                // 主張 6: 写しが「折りたたんだ見出し」を同じ中身の別の入れ物で持つことを見る (見出しのキーは架空)
                CollapsedGroups = groupBy is null ? null : new List<string> { "フォルダー", "テキスト文書" },
            };
        }
        PaneModel Pane(int active, params TabModel[] tabs) => new() { Id = Guid.NewGuid(), Tabs = tabs.ToList(), ActiveTabIndex = active };
        var work = new GroupModel
        {
            Id = Guid.NewGuid(),
            Name = Work,
            Layout = PaneLayout.Default(SplitKind.Cols2),
            // 始めはペイン 2 がアクティブ (主張 3 で、ペイン 1 → ペイン 2 と切り替える)
            ActivePaneIndex = 1,
            Panes = new List<PaneModel>
            {
                Pane(1, Tab(@"業務\見積\ミツモリ_控え"), Tab(@"業務\営業\2026年度_見積")),
                Pane(0, Tab(@"業務\報告書_2026"), Tab(@"業務\見積_控え")),
            },
        };
        var common = new GroupModel
        {
            Id = Guid.NewGuid(),
            Name = Common,
            Layout = PaneLayout.Default(SplitKind.Single),
            Panes = new List<PaneModel> { Pane(0, Tab(@"共通\見積_控え"), Tab(@"共通\会議資料")) },
            HiddenPanes = new List<PaneModel> { Pane(0, Tab(@"共通\依頼\2026_見積依頼", groupBy: ListingColumns.Type), Tab(@"共通\依頼\依頼_控え")) },
        };
        var docs = new GroupModel
        {
            Id = Guid.NewGuid(),
            Name = Docs,
            Layout = PaneLayout.Default(SplitKind.Single),
            Panes = new List<PaneModel> { Pane(0, Tab(@"資料\図面"), Tab("K:\\"), Tab(@"資料\古い控え")) },
        };
        // 主張 18: お気に入りバーの順 (名前は架空。パスは上で作ったフォルダー)
        var favorites = new List<Favorite>
        {
            new() { Name = "見積の置き場", Path = Path.Combine(root, @"業務\営業\2026年度_見積") },
            new() { Name = "会議の資料", Path = Path.Combine(root, @"共通\会議資料") },
            new() { Name = "図面の棚", Path = Path.Combine(root, @"資料\図面") },
        };
        return new Workspace { Groups = new List<GroupModel> { work, common, docs }, Favorites = favorites };
    }

    private static bool _measured;

    /// <summary>コマンドラインが <c>--scene palette</c> か (この場面を名指しした)。</summary>
    private static bool NamedOnCommandLine()
    {
        var args = Environment.GetCommandLineArgs();
        var i = Array.IndexOf(args, "--scene");
        return i >= 0 && i + 1 < args.Length && string.Equals(args[i + 1], "palette", StringComparison.OrdinalIgnoreCase);
    }

    private const int MeasureTabs = 365;
    private const int MeasureRepeat = 5;

    /// <summary>
    /// タブ 365 個 (親タブ 8 つ × ペイン 4 つ) の作業場で、(a) Ctrl+T から中身を層に出してレイアウトが済むまで、(b) 欄の文字を直してから行を置き直して
    /// レイアウトが済むまで、を 5 回ずつ測って、中央の値を標準出力に書く。予算は置かない (主張にしない)。
    /// 各ペインのアクティブなタブだけが本物のフォルダー (読みに行く)。ほかのタブは架空のパスで、アクティブにしないので読みに行かない。
    /// </summary>
    private static void Measure(SceneContext context)
    {
        var real = Path.Combine(Path.GetDirectoryName(context.Fixture.Root)!, "palette-365");
        Directory.CreateDirectory(real);
        using var session = Session.Open(context.Fixture, context.Log, context.Theme, workspace: now => BigWorkspace(real, now));
        if (session is null)
        {
            return;
        }
        var window = session.Window;
        var main = session.Main;
        var host = Host(window);
        var view = window.PaletteContent;
        var vm = window.Palette;
        var previousFallback = FileListView.HarnessFocusFallback;
        FileListView.HarnessFocusFallback = (_, _, _) => { };
        view.FocusInputOverride = _ => { };
        var registry = new CommandRegistry();
        TndFinder.App.App.RegisterPaletteCommands(registry, window.ShowPalette);
        var keys = new KeyBindingService(Keymap.Default, registry);
        keys.Attach(window, main);
        vm.UseCommands(registry, () => keys.Keymap);
        Ui.WaitFor(300);
        try
        {
            var tabs = main.Groups.SelectMany(g => g.AllPanes).Sum(p => p.Tabs.Count);
            if (!Isolation.Check(tabs == MeasureTabs, $"(測り) 作業場のタブは {tabs} 個 (期待 {MeasureTabs})"))
            {
                return;
            }
            // 内訳: 「行の元を作る・絞り込む所」(キーの処理、または欄の文字を入れる所。ViewModel がその場で行を決め、層に出す) と、「置き直す所」(UpdateLayout)
            var times = new Dictionary<string, List<double>>();
            void Add(string key, double ms) => (times.TryGetValue(key, out var l) ? l : times[key] = new List<double>()).Add(ms);
            var sw = new System.Diagnostics.Stopwatch();
            double Time(Action action)
            {
                sw.Restart();
                action();
                sw.Stop();
                return sw.Elapsed.TotalMilliseconds;
            }
            // b1: 架空のパスのタブ 333 個の全部に当たる語 (出すのは 100 行。いちばん重い場合)。b2: 1 つの課 (n % 12 + 1 == 3) の 28 個に当たる語
            var terms = new[] { ("b1", "業務\\第"), ("b2", "第3課") };
            var shown = new Dictionary<string, string>();
            for (var i = 0; i < MeasureRepeat; i++)
            {
                var list = ListOf(ViewOf(window, main.ActivePane!)!).ListControl;
                var vmA = Time(() => keys.HandleKey(Key.T, ModifierKeys.Control, list, isRepeat: false));
                var layoutA = Time(window.UpdateLayout);
                Add("a.vm", vmA);
                Add("a.layout", layoutA);
                Add("a", vmA + layoutA);
                Isolation.Check(host.IsShowing(view) && vm.Rows.Count == PaletteSearch.MaxShown && vm.Total == MeasureTabs,
                    $"(測り) 開いた: 行 {vm.Rows.Count}、件数 {vm.Total}");
                Ui.WaitFor(200);
                foreach (var (key, term) in terms)
                {
                    var vmB = Time(() => view.Input.Text = term);
                    var layoutB = Time(window.UpdateLayout);
                    Add(key + ".vm", vmB);
                    Add(key + ".layout", layoutB);
                    Add(key, vmB + layoutB);
                    shown[key] = $"{vm.Rows.Count} 行 / {vm.Total} 件";
                    Ui.WaitFor(200);
                    view.Input.Text = "";
                    window.UpdateLayout();
                    Ui.WaitFor(200);
                }
                vm.Close();
                Ui.WaitFor(300);
            }
            Isolation.Check(shown["b1"] == $"{PaletteSearch.MaxShown} 行 / {MeasureTabs - 32} 件" && shown["b2"] == "28 行 / 28 件",
                $"(測り) 語の当たり: b1 {shown["b1"]}、b2 {shown["b2"]}");
            CheckVirtualized(window, view, vm, keys, main);
            static double Median(List<double> v) => v.Order().ElementAt(v.Count / 2);
            foreach (var (key, values) in times)
            {
                Console.WriteLine($"  measure palette {key,-10} tabs={MeasureTabs} median={Median(values):0.0} ms  [{string.Join(", ", values.Select(v => v.ToString("0.0")))}]");
            }
            Isolation.CheckOffScreen(window, "palette の測りの終わり");
        }
        finally
        {
            vm.Dismiss();
            host.Close(view);
            view.FocusInputOverride = null;
            FileListView.HarnessFocusFallback = previousFallback;
        }
    }

    /// <summary>
    /// 行の並ぶ所の仮想化 (直し 1 回目): 100 行を出しているとき、作られている行の器は 40 未満。↓ 30 回のあと・↑ 30 回で先頭へ戻ったあと、カーソルの行の器が在り、
    /// 行の並ぶ所の見える範囲に入っている。
    /// </summary>
    private static void CheckVirtualized(Window window, PaletteView view, PaletteViewModel vm, KeyBindingService keys, MainViewModel main)
    {
        keys.HandleKey(Key.T, ModifierKeys.Control, ListOf(ViewOf(window, main.ActivePane!)!).ListControl, isRepeat: false);
        window.UpdateLayout();
        Ui.WaitFor(200);
        var rows = view.RowsControl;
        var generator = rows.ItemContainerGenerator;
        var realized = Enumerable.Range(0, vm.Rows.Count).Count(i => generator.ContainerFromIndex(i) is not null);
        Isolation.Check(vm.Rows.Count == PaletteSearch.MaxShown && realized < 40,
            $"(V) {vm.Rows.Count} 行を出しているとき、作られている行の器は {realized} 個 (40 未満)");
        var scroller = (ScrollViewer)rows.Template.FindName("RowsScroller", rows);
        string Where(int expected)
        {
            var index = vm.Cursor is { } c ? vm.Rows.ToList().IndexOf(c) : -1;
            if (vm.Cursor is null || generator.ContainerFromItem(vm.Cursor) is not FrameworkElement box)
            {
                return $"カーソル {index} (期待 {expected})、器なし";
            }
            var r = box.TransformToAncestor(scroller).TransformBounds(new Rect(box.RenderSize));
            var inside = r.Top >= -0.5 && r.Bottom <= scroller.ActualHeight + 0.5;
            return index == expected && inside ? "ok" : $"カーソル {index} (期待 {expected})、器 {r.Top:0.#}〜{r.Bottom:0.#} / 見える高さ {scroller.ActualHeight:0.#}";
        }
        for (var i = 0; i < 30; i++)
        {
            view.HandleKey(Key.Down, ModifierKeys.None);
            window.UpdateLayout();
        }
        var down = Where(30);
        Isolation.Check(down == "ok", $"(V) ↓ 30 回のあと、カーソルの行の器が在り、見える範囲に入っている ({down})");
        for (var i = 0; i < 30; i++)
        {
            view.HandleKey(Key.Up, ModifierKeys.None);
            window.UpdateLayout();
        }
        var up = Where(0);
        Isolation.Check(up == "ok", $"(V) ↑ 30 回で先頭へ戻ったあと、カーソルの行の器が在り、見える範囲に入っている ({up})");
        vm.Close();
        Ui.WaitFor(300);
    }

    /// <summary>親タブ 8 つ × ペイン 4 つ (2x2) に、タブ 365 個を順に配る。各ペインのアクティブなタブ (先頭) は本物のフォルダー、ほかは架空のパス。</summary>
    private static Workspace BigWorkspace(string real, DateTimeOffset now)
    {
        const int groups = 8;
        const int panes = 4;
        var tabs = new List<TabModel>[groups * panes];
        for (var i = 0; i < tabs.Length; i++)
        {
            tabs[i] = new List<TabModel> { BigTab(real, now) };
        }
        for (var n = tabs.Length + 1; n <= MeasureTabs; n++)
        {
            tabs[n % tabs.Length].Add(BigTab($@"K:\業務\第{n % 12 + 1}課\{2015 + n % 12}年度_見積_{n}", now));
        }
        var list = new List<GroupModel>();
        for (var g = 0; g < groups; g++)
        {
            list.Add(new GroupModel
            {
                Id = Guid.NewGuid(),
                Name = $"業務{g + 1}",
                Layout = PaneLayout.Default(SplitKind.Grid2x2),
                Panes = Enumerable.Range(0, panes).Select(p => new PaneModel { Id = Guid.NewGuid(), Tabs = tabs[g * panes + p], ActiveTabIndex = 0 }).ToList(),
            });
        }
        return new Workspace { Groups = list, Favorites = new List<Favorite>() };
    }

    private static TabModel BigTab(string path, DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(),
        IntendedPath = path,
        History = new List<string> { path },
        HistoryIndex = 0,
        LastActivated = now.AddDays(-1),
    };

    private sealed class Steps(SceneContext context, Session session, OverlayHost host, PaletteView view, PaletteViewModel vm, List<TextBox> inputs,
        List<Req> requests, KeyBindingService keys, CommandRuns runs)
    {
        private readonly Window _window = session.Window;
        private readonly MainViewModel _main = session.Main;

        private FrameworkElement RootGrid => (FrameworkElement)_window.Content;

        private FileListView ActiveList => ListOf(ViewOf(_window, _main.ActivePane!)!);

        private GroupViewModel Group(string name) => _main.Groups.Single(g => g.Name == name);

        private int Real => requests.Count(r => r.Kind == FileListView.FocusForActivationKind);

        private int Logical => requests.Count(r => r.Kind == FileListView.FocusForActivationLogicalKind);

        /// <summary>Ctrl+T を、アクティブなペインの一覧をフォーカスの持ち主にして押す。</summary>
        private bool PressCtrlT(IInputElement? focused = null)
        {
            var handled = keys.HandleKey(Key.T, ModifierKeys.Control, focused ?? ActiveList.ListControl, isRepeat: false);
            Ui.WaitFor(300);
            return handled;
        }

        private void TypeText(string text)
        {
            view.Input.Text = text;
            Ui.WaitFor(150);
        }

        private bool Press(Key key, ModifierKeys modifiers = ModifierKeys.None)
        {
            var handled = view.HandleKey(key, modifiers);
            Ui.WaitFor(150);
            return handled;
        }

        private void Settle()
        {
            Ui.WaitUntil(() => Session.VisibleTabsSettled(_main), 10_000);
            Ui.WaitFor(300);
        }

        /// <summary>親タブ・ペイン・タブのアクティブと、全部のペイン (非表示を含む) のタブの数。</summary>
        private string Shape() =>
            $"{_main.ActiveGroup?.Name}/{_main.ActiveGroup?.Panes.IndexOf(_main.ActivePane!)}/{_main.ActivePane?.ActiveTab?.Title}/"
            + string.Join(",", _main.Groups.SelectMany(g => g.AllPanes).Select(p => p.Tabs.Count));

        /// <summary>検索の窓を出している窓の中身を書く (層が出していなければ書かない)。</summary>
        private void ShootBox(string part)
        {
            if (host.IsShowing(view))
            {
                // この場面の窓 (context.Window ではない) の中身を丸ごと書く (ShootRegion は context.Window だけを描く)
                context.Shoot(_window, part);
            }
        }

        /// <summary>
        /// 作業場の形を参照で控える: 親タブごとに (親タブ、ペイン (見える → 非表示) ごとに (ペイン、タブ…))、最後にアクティブな親タブ・ペイン・タブ。
        /// 同じ名前のタブの入れ替わり・並べ替えも見分ける。
        /// </summary>
        private object?[] Snap()
        {
            var list = new List<object?>();
            foreach (var g in _main.Groups)
            {
                list.Add(g.Model);
                foreach (var p in g.AllPanes)
                {
                    list.Add(p.Model);
                    list.AddRange(p.Tabs.Select(t => t.Model));
                }
            }
            list.Add(_main.ActiveGroup?.Model);
            list.Add(_main.ActivePane?.Model);
            list.Add(_main.ActivePane?.ActiveTab?.Model);
            return list.ToArray();
        }

        private bool Same(object?[] before)
        {
            var now = Snap();
            return now.Length == before.Length && now.Zip(before).All(x => ReferenceEquals(x.First, x.Second));
        }

        private int CursorIndex() => vm.Cursor is { } c ? vm.Rows.ToList().IndexOf(c) : -1;

        public void All()
        {
            Isolation.Check(!host.IsOpen && _main.ActiveGroup?.Name == Work && _main.Groups.Sum(g => g.HiddenPanes.Count) == 1,
                $"始め: 層は空、アクティブな親タブは「{Work}」、非表示のペインは 1 つ ({_main.ActiveGroup?.Name})");
            var beforeOpen = Snap();
            OpenAndPlace();
            CheckCursorColor();
            CheckOpenDoesNotChange(beforeOpen);
            CheckRecentOrder();
            CheckTerms();
            CheckEnterOtherGroup();
            CheckCopy();
            CheckCurrent();
            CheckCloseRoutes();
            CheckReopen();
            CheckIme();
            CheckRemovedTab();
            CheckClick();
            CheckHiddenAfterOpen();
            CheckCommandRows();
            CheckPaging();
            CheckCommandTerms();
            CheckCommandCannotRun();
            CheckCommandRun();
            CheckFavorites();
            CheckBackToTabs();
            CheckSizes();
            CheckToolbarButton();
            CheckBackgroundTabOrder();
            Isolation.CheckOffScreen(_window, "palette の終わり");
        }

        // 0.4.1 (TB): ツールバーの検索のボタン。ボタンと同じ道 (ToolbarViewModel.Execute → main.Commands.Run) で走らせる (本物のクリックは使わない)
        private void CheckToolbarButton()
        {
            TndFinder.App.App.RegisterPaletteCommands(_main.Commands, session.Window.ShowPalette);
            var item = _main.Toolbar.Items.FirstOrDefault(i => i.Key == CommandIds.PaletteTabs);
            if (!Isolation.Check(item is not null, "(TB) ツールバーに検索のボタンが在る"))
            {
                return;
            }
            var real = Real;
            var logical = Logical;
            var asked = inputs.Count;
            _main.Toolbar.Execute(item!);
            Ui.WaitFor(300);
            Isolation.Check(host.IsShowing(view) && vm.IsOpen && vm.Mode == PaletteMode.Tabs && view.Input.Text == ""
                    && inputs.Count == asked + 1 && ReferenceEquals(inputs[^1], view.Input) && Real == real && Logical == logical,
                $"(TB) ボタンで、層が検索の窓を出した ({host.CurrentContent?.GetType().Name ?? "空"})、相手はタブ ({vm.Mode})、欄は空 (「{view.Input.Text}」)、" +
                $"欄へのフォーカスの頼み {inputs.Count - asked} 回 (宛先は欄 {(inputs.Count > asked && ReferenceEquals(inputs[^1], view.Input))})、一覧へのフォーカスの頼みは増えない (本物 {Real - real}・論理 {Logical - logical})");
            ShootBox("toolbar-button");
            vm.Close();
            Ui.WaitFor(300);
        }

        // 0.4.1 (R): 背後に開いたタブ (1 回も見ていない) は、使ったタブの後ろ、今いるタブの前。先頭の行は、直前に見ていたタブ
        private void CheckBackgroundTabOrder()
        {
            _main.Service.ActivateGroup(Group(Work).Model);
            Settle();
            _main.ActivatePaneNumber(2);
            Ui.WaitFor(30);
            _main.ActivatePaneNumber(1);
            Settle();
            var a = _main.ActivePane!.ActiveTab!;
            Ui.WaitFor(30);
            var path = Path.Combine(Path.GetDirectoryName(context.Fixture.Root)!, "palette", @"共通\会議資料");
            var background = _main.Service.OpenTab(_main.ActivePane!.Model, path, activate: false);
            Ui.WaitFor(30);
            _main.ActivatePaneNumber(2);
            Settle();
            var current = _main.ActivePane!.ActiveTab!;
            PressCtrlT();
            var rows = vm.Rows;
            var at = rows.Select((r, i) => (r, i)).Where(x => ReferenceEquals(x.r.Tab?.Model, background)).Select(x => x.i).DefaultIfEmpty(-1).First();
            Isolation.Check(rows.Count > 2 && ReferenceEquals(rows[0].Tab, a) && ReferenceEquals(rows[^1].Tab, current) && at == rows.Count - 2,
                $"(R) 背後に開いたタブ: 先頭の行は {rows.FirstOrDefault()?.Name}@{rows.FirstOrDefault()?.Place} (期待 {a.Title})、背後に開いたタブの行は {at} 番目 (期待 {rows.Count - 2}。" +
                $"使ったタブの後ろ・今いるタブの前)、最後の行は {rows.LastOrDefault()?.Name} (期待 今いるタブ {current.Title})");
            vm.Close();
            Ui.WaitFor(300);
        }

        // 主張 1
        private void OpenAndPlace()
        {
            var real = Real;
            var logical = Logical;
            var handled = PressCtrlT();
            var shown = host.IsShowing(view) && vm.IsOpen && ReferenceEquals(view.DataContext, vm) && view.IsVisible;
            if (!Isolation.Check(handled && shown, $"(1) Ctrl+T で、層が検索の窓を出した (キー処理 {handled}、層 {host.CurrentContent?.GetType().Name ?? "空"})"))
            {
                return;
            }
            var root = RectIn(RootGrid, host);
            var box = RectIn(view, host);
            var expected = OverlayPlacement.Place(host.ActualWidth, host.ActualHeight, new OverlayBox(root.X, root.Y, root.Width, root.Height),
                host.ContentRect.Width, view.DesiredSize.Height, OverlayAlign.TopCenter, 56);
            Isolation.Check(Math.Abs(host.LastSpot.Left - expected.Left) < 0.01 && Math.Abs(host.LastSpot.Top - expected.Top) < 0.01
                    && Math.Abs(box.Width - 640) < Px(_window) && Math.Abs(box.Left - expected.Left) < Px(_window) && Math.Abs(box.Top - expected.Top) < Px(_window),
                $"(1) 位置は TopCenter・すき間 56 の計算と同じ (計算 {expected.Left:0.##},{expected.Top:0.##}、置いた {Describe(box)})、幅 640 ({box.Width:0.##})");
            Isolation.Check(inputs.Count == 1 && ReferenceEquals(inputs[0], view.Input) && Real == real && Logical == logical && view.Input.Text == "",
                $"(1) 欄へのフォーカスの頼み 1 回で宛先は欄 ({inputs.Count})、一覧へのフォーカスの頼みは増えない (本物 {Real - real}・論理 {Logical - logical})、欄は空");
            CheckKeyboardContained(view, "(1) 検索の窓");
            var frame = (Border)view.FindName("Frame")!;
            var edge = (Border)view.FindName("FrameEdge")!;
            var field = (Border)view.FindName("FieldFrame")!;
            var placeholder = (TextBlock)view.FindName("Placeholder")!;
            Isolation.Check(Is(frame.Background, "Tnd.Surface") && Is(edge.BorderBrush, "Tnd.Stroke") && edge.BorderThickness == new Thickness(1)
                    && edge.CornerRadius == new CornerRadius(8) && frame.Effect is null && Is(field.Background, "Tnd.Subtle") && Math.Abs(field.ActualHeight - 32) < 0.01
                    && placeholder.IsVisible && placeholder.Text == "タブを探す  ( > コマンド   / お気に入り )" && Is(placeholder.Foreground, "Tnd.Text2"),
                $"(1) 見た目: Surface・Stroke 1 px・角 8・影なし、欄は Subtle で高さ 32、案内の文字「{placeholder.Text}」(Text2)");
        }

        /// <summary>行の型紙の、地の色を持つ要素 (RowRoot) の地が Tnd.Hover の色か (主張 16 の薄い色と同じ比べ方)。</summary>
        private bool IsHoverBackground(PaletteRow row) =>
            Descendants<Border>(Container(row)).First(e => e.Name == "RowRoot").Background is SolidColorBrush b
            && view.TryFindResource("Tnd.Hover") is SolidColorBrush h && b.Color == h.Color;

        // カーソルの行の地の色 (「使い方」の窓の解説「カーソルの行は、地の色が付きます」の確かめ): 開いた直後は先頭の行、↓ 1 回で 2 行目へ移る
        private void CheckCursorColor()
        {
            var rows = vm.Rows;
            if (!Isolation.Check(rows.Count >= 2 && CursorIndex() == 0, $"(色) 開いた直後、行は 2 つ以上 ({rows.Count})、カーソルは先頭 ({CursorIndex()})"))
            {
                return;
            }
            var first = IsHoverBackground(rows[0]);
            var second = IsHoverBackground(rows[1]);
            Isolation.Check(first && !second, $"(色) 開いた直後: 先頭の行の地は Tnd.Hover ({first})、2 行目の地は Tnd.Hover でない ({!second})");
            Press(Key.Down);
            var firstAfter = IsHoverBackground(rows[0]);
            var secondAfter = IsHoverBackground(rows[1]);
            Isolation.Check(CursorIndex() == 1 && !firstAfter && secondAfter,
                $"(色) ↓ 1 回のあと: カーソルは 2 行目 ({CursorIndex() + 1})、先頭の行の地は Tnd.Hover でない ({!firstAfter})、2 行目の地は Tnd.Hover ({secondAfter})");
        }

        // 主張 2
        private void CheckOpenDoesNotChange(object?[] beforeOpen)
        {
            var opened = Same(beforeOpen);
            TypeText("控え");
            var typed = Same(beforeOpen);
            var down = Press(Key.Down) & Press(Key.Down) & Press(Key.Down);
            var moved = Same(beforeOpen);
            Isolation.Check(opened && typed && moved,
                $"(2) Ctrl+T の前に控えた、親タブ・ペイン (非表示を含む)・タブのモデルの参照の並びと、アクティブな親タブ・ペイン・タブの参照 ({beforeOpen.Length} 個) が、" +
                $"開いた直後 ({opened})・「控え」を打ったあと ({typed})・↓ を 3 回押したあと ({moved}) で同じ");
            Isolation.Check(down && vm.Rows.Count == 5 && CursorIndex() == 3 && host.IsShowing(view),
                $"(2 の補い) 「控え」の 5 行 (ミツモリ_控え・見積_控え 2 つ・依頼_控え・古い控え) で ↓ 3 回: カーソルは 4 行目 ({CursorIndex() + 1} / {vm.Rows.Count})、層は開いたまま");
            vm.Close();
            Ui.WaitFor(300);
        }

        // 主張 3
        private void CheckRecentOrder()
        {
            var work = Group(Work);
            var a = work.Panes[0].ActiveTab!;
            _main.ActivatePaneNumber(1);
            Ui.WaitFor(30);
            _main.ActivatePaneNumber(2);
            Settle();
            var current = _main.ActivePane!.ActiveTab!;
            PressCtrlT();
            var rows = vm.Rows;
            Isolation.Check(rows.Count == 11 && ReferenceEquals(rows[0].Tab, a) && ReferenceEquals(rows[^1].Tab, current) && !ReferenceEquals(a, current)
                    && vm.CountText == "11 件" && vm.HintText == PaletteViewModel.TabsHint,
                $"(3) ペイン 1 の {a.Title} からペイン 2 へ移って開く: 先頭の行は {rows.FirstOrDefault()?.Name}、最後の行は今いるタブ {rows.LastOrDefault()?.Name} (期待 {a.Title} / {current.Title})、" +
                $"件数「{vm.CountText}」、案内「{vm.HintText}」");
            Isolation.Check(rows.Count > 0 && rows.All(r => r.Place.StartsWith(r.GroupName + " › ", StringComparison.Ordinal))
                    && rows.SingleOrDefault(r => r.IsHiddenPane && r.Name == "2026_見積依頼")?.Place == $"{Common} › 非表示"
                    && rows.SingleOrDefault(r => ReferenceEquals(r.Tab, current))?.Place == $"{Work} › ペイン 2",
                $"(3) 場所は「<親タブ> › ペイン <番号>」か「<親タブ> › 非表示」([{string.Join(" | ", rows.Select(r => r.Place).Distinct())}])");
            ShootBox("all");
        }

        // 主張 4
        private void CheckTerms()
        {
            // アイコン: ドライブの根は出し、普通のフォルダーは tabs.showIcons がオフなら出さない
            var drive = vm.Rows.SingleOrDefault(r => r.Tab?.IntendedPath == "K:\\");
            var folder = vm.Rows.SingleOrDefault(r => r.Name == "図面");
            if (!Isolation.Check(drive is not null && folder is not null, "(4) ドライブの根と普通のフォルダーの行がある"))
            {
                return;
            }
            Isolation.Check(!_main.Settings.Tabs.ShowIcons && IconOf(drive!).Visibility == Visibility.Visible && IconOf(folder!).Visibility == Visibility.Collapsed,
                $"(4) アイコン: ドライブの根 ({drive!.Name}) は出し ({IconOf(drive).Visibility})、普通のフォルダー ({folder!.Name}) は tabs.showIcons オフで出さない ({IconOf(folder).Visibility})");

            TypeText("みつもり");
            Isolation.Check(vm.Rows.Count == 1 && vm.Rows[0].Name == "ミツモリ_控え" && vm.CountText == "1 件" && CursorIndex() == 0,
                $"(4) 「みつもり」でカタカナの名前の行が残る ([{string.Join(", ", vm.Rows.Select(r => r.Name))}]、{vm.CountText})");

            TypeText("見積 共通");
            var names = vm.Rows.Select(r => $"{r.Name}@{r.GroupName}").ToList();
            Isolation.Check(vm.Rows.Count == 2 && vm.Rows.All(r => r.Name.Contains("見積", StringComparison.Ordinal) && r.GroupName == Common) && vm.CountText == "2 件",
                $"(4) 「見積 共通」で、名前に「見積」・親タブの名前に「共通」の行が残る ([{string.Join(", ", names)}]、{vm.CountText})");

            TypeText("見積");
            var rows = vm.Rows;
            var lastByName = rows.Select((r, i) => (r, i)).Where(x => x.r.Name.Contains("見積", StringComparison.Ordinal)).Max(x => x.i);
            var firstPathOnly = rows.Select((r, i) => (r, i)).Where(x => !x.r.Name.Contains("見積", StringComparison.Ordinal)).Select(x => x.i).DefaultIfEmpty(-1).Min();
            var same = rows.Where(r => r.Name == "見積_控え").ToList();
            Isolation.Check(firstPathOnly > lastByName && rows[firstPathOnly].Name == "ミツモリ_控え" && vm.CountText == $"{rows.Count} 件" && rows.Count == vm.Total,
                $"(4) 名前に当たる行が、パスだけに当たる行より先 ([{string.Join(", ", rows.Select(r => r.Name))}])、件数は残った行の数 ({vm.CountText})");
            Isolation.Check(same.Count == 2 && (same[0].Place != same[1].Place || same[0].Detail != same[1].Detail),
                $"(4) 同じ名前の 2 つの行は、場所か補足が違う ([{string.Join(" / ", same.Select(r => r.Place))}])");
            ShootBox("terms");
            CheckTrimmedDetail();

            TypeText("該当なしの語");
            var empty = (TextBlock)view.FindName("EmptyLabel")!;
            Isolation.Check(vm.Rows.Count == 0 && empty.IsVisible && empty.Text == "一致するタブはありません" && vm.CountText == "0 件",
                $"(4) 行が無いとき「{empty.Text}」(見えている {empty.IsVisible})、{vm.CountText}");
            ShootBox("none");
            TypeText("");
        }

        /// <summary>補足のパスは末尾を「…」で省き、全体をツールチップに持つ (ツールチップは開かない)。</summary>
        private void CheckTrimmedDetail()
        {
            var row = vm.Rows.First();
            var detail = Descendants<TextBlock>(Container(row)).First(t => t.Name == "DetailText");
            Isolation.Check(detail.TextTrimming == TextTrimming.CharacterEllipsis && Equals(detail.ToolTip, row.Detail) && Is(detail.Foreground, "Tnd.Text2"),
                $"(4) 補足のパスは末尾を「…」で省き (TextTrimming {detail.TextTrimming})、全体をツールチップに (Text2)");
        }

        /// <summary>行の器 (行の並ぶ所は仮想化しているので、先にその行を見える位置へ出す。製品のカーソルの行と同じ寄せ方)。</summary>
        private FrameworkElement Container(PaletteRow row)
        {
            if (view.RowsControl.ItemContainerGenerator.ContainerFromItem(row) is not FrameworkElement)
            {
                view.ScrollRowIntoView(row);
                _window.UpdateLayout();
            }
            return (FrameworkElement)view.RowsControl.ItemContainerGenerator.ContainerFromItem(row);
        }

        private Image IconOf(PaletteRow row) => Descendants<Image>(Container(row)).First(i => i.Name == "Icon");

        // 主張 5
        private void CheckEnterOtherGroup()
        {
            TypeText("会議資料");
            var target = vm.Cursor?.Tab;
            var oldPane = _main.ActivePane!;
            var oldList = ActiveList;
            var start = requests.Count;
            Press(Key.Enter);
            Settle();
            var common = Group(Common);
            var newList = ActiveList;
            var made = requests.Skip(start).ToList();
            string Describe(Req r) => $"{(ReferenceEquals(r.List, oldList) ? "元" : ReferenceEquals(r.List, newList) ? "新" : "他")}の一覧・{r.Kind}・層 {(r.LayerOpen ? "開" : "空")}・動き{(ReferenceEquals(r.ActiveTab, target) ? "後" : "前")}";
            var list = string.Join(" / ", made.Select(Describe));
            Isolation.Check(target is not null && ReferenceEquals(_main.ActiveGroup, common) && ReferenceEquals(_main.ActivePane, common.Panes[0])
                    && ReferenceEquals(_main.ActivePane!.ActiveTab, target) && !host.IsOpen && !vm.IsOpen,
                $"(5) Enter: {target?.Title} が、アクティブな親タブ ({_main.ActiveGroup?.Name}) のアクティブなペインのアクティブなタブ ({_main.ActivePane?.ActiveTab?.Title})。層は空 ({!host.IsOpen})");
            var first = made.FirstOrDefault();
            Isolation.Check(first is not null && !first.LayerOpen && ReferenceEquals(first.ActivePane, oldPane) && !ReferenceEquals(first.ActiveTab, target)
                    && ReferenceEquals(first.List, oldList) && first.Kind == FileListView.FocusForActivationKind,
                $"(5a) 最初の一覧への頼みは、層が空になったあと・動きの前に、元のペインの一覧へ (本物の形) [{list}]");
            Isolation.Check(made.Any(r => ReferenceEquals(r.ActiveTab, target) && ReferenceEquals(r.List, newList)),
                $"(5b) 動きのあと、新しいアクティブなペインの一覧への頼みが出た (KeyBindingService の物) [{list}]");
            Isolation.Check(made.Count(r => !ReferenceEquals(r.ActiveTab, target)) == 1,
                $"(5c) 検索の窓の側からの頼み (動きの前の物) は 1 回だけ [{list}]");
            Isolation.Check(!made.Any(r => ReferenceEquals(r.ActiveTab, target) && ReferenceEquals(r.List, oldList)),
                $"(5d) 動きのあとに、元のペインの一覧への頼みは無い [{list}]");
        }

        // 主張 6
        private void CheckCopy()
        {
            var pane = _main.ActivePane!;
            var hidden = Group(Common).HiddenPanes[0];
            var count = pane.Tabs.Count;
            var hiddenCount = hidden.Tabs.Count;
            PressCtrlT();
            TypeText("2026_見積依頼");
            var source = vm.Cursor?.Tab;
            var hint = vm.HintText;
            Press(Key.Enter);
            Settle();
            var last = pane.Tabs[^1];
            Isolation.Check(source is not null && hint == PaletteViewModel.HiddenTabHint && pane.Tabs.Count == count + 1 && ReferenceEquals(pane.ActiveTab, last)
                    && last.IntendedPath == source.IntendedPath && last.Model.GroupBy == source.Model.GroupBy && last.Model.GroupBy == ListingColumns.Type
                    && hidden.Tabs.Count == hiddenCount && !host.IsOpen,
                $"(6) 非表示のペインのタブで Enter: 案内「{hint}」、アクティブなペインのタブ {count} → {pane.Tabs.Count}、末尾がアクティブ、同じパス・同じグループ化 ({last.Model.GroupBy})、" +
                $"非表示のペインのタブ {hiddenCount} → {hidden.Tabs.Count}");
            var sourceKeys = source?.Model.CollapsedGroups;
            var copyKeys = last.Model.CollapsedGroups;
            var sameKeys = sourceKeys is { Count: > 0 } && copyKeys is not null && copyKeys.SequenceEqual(sourceKeys) && !ReferenceEquals(copyKeys, sourceKeys);
            var copyBefore = copyKeys?.ToArray() ?? Array.Empty<string>();
            sourceKeys?.Add("元だけに足した見出し");
            var independent = copyKeys is not null && copyKeys.SequenceEqual(copyBefore);
            sourceKeys?.Remove("元だけに足した見出し");
            Isolation.Check(sameKeys && independent,
                $"(6) 写しの「折りたたんだ見出し」は元と同じ中身 ([{string.Join(", ", copyBefore)}])、別の入れ物 (同じ物でない {sameKeys}、元を変えても写しは変わらない {independent})");

            var docsPane = Group(Docs).Panes[0];
            var docsCount = docsPane.Tabs.Count;
            count = pane.Tabs.Count;
            PressCtrlT();
            TypeText("図面");
            var drawing = vm.Cursor?.Tab;
            Press(Key.Enter, ModifierKeys.Shift);
            Settle();
            Isolation.Check(drawing is not null && pane.Tabs.Count == count + 1 && ReferenceEquals(pane.ActiveTab, pane.Tabs[^1]) && pane.Tabs[^1].IntendedPath == drawing.IntendedPath
                    && docsPane.Tabs.Count == docsCount && docsPane.Tabs.Contains(drawing) && ReferenceEquals(_main.ActivePane, pane),
                $"(6) 見えるペインのタブで Shift+Enter: 今のペインのタブ {count} → {pane.Tabs.Count}、元のタブは元のペインに残る ({docsCount} → {docsPane.Tabs.Count})");
        }

        // 主張 7
        private void CheckCurrent()
        {
            var before = Shape();
            PressCtrlT();
            Press(Key.PageDown);
            Press(Key.PageDown);
            var atLast = vm.Cursor is { } c && ReferenceEquals(c, vm.Rows.LastOrDefault()) && ReferenceEquals(c.Tab, _main.ActivePane!.ActiveTab);
            var list = ActiveList;
            var start = requests.Count;
            Press(Key.Enter);
            Settle();
            var made = requests.Skip(start).ToList();
            Isolation.Check(atLast, $"(7 の前提) PageDown 2 回でカーソルは最後の行 = 今いるタブ ({atLast})");
            Isolation.Check(!host.IsOpen && Shape() == before,
                $"(7) 今いるタブの行で Enter: 層は空、タブの数もアクティブなタブも変わらない ({before} → {Shape()})");
            Isolation.Check(made.Count == 1 && ReferenceEquals(made[0].List, list) && ReferenceEquals(list, ActiveList),
                $"(7) Settle のあと、一覧へのフォーカスの頼みはちょうど 1 回 ({made.Count})、宛先は今の一覧 ({made.Select(r => ReferenceEquals(r.List, list)).FirstOrDefault()})");
        }

        // 主張 8
        private void CheckCloseRoutes()
        {
            void Route(string label, OverlayCloseReason reason, Action close, int realDelta, int logicalDelta)
            {
                PressCtrlT();
                var real = Real;
                var logical = Logical;
                close();
                Ui.WaitFor(300);
                CheckClosed(host, view, reason, $"(8) {label}");
                Isolation.Check(!vm.IsOpen && Real - real == realDelta && Logical - logical == logicalDelta,
                    $"(8) {label}: ViewModel も閉じ、一覧へのフォーカスの頼みは本物 {Real - real} (期待 {realDelta})・論理だけ {Logical - logical} (期待 {logicalDelta})");
            }
            Route("欄の Esc", OverlayCloseReason.Owner, () => Press(Key.Escape), 1, 0);
            Route("窓まで来た Esc", OverlayCloseReason.Escape, () => RaiseKey(_window, _window, Keyboard.KeyDownEvent, Key.Escape), 1, 0);
            Route("外側の押下", OverlayCloseReason.OutsidePress, host.PressOutside, 1, 0);
            Route("非アクティブ化", OverlayCloseReason.WindowDeactivated, () => RaiseDeactivated(_window), 0, 1);
            Route("タイトルバーの押下", OverlayCloseReason.NonClientPress, () => host.OnNonClientMessage(0x00A1), 1, 0);
            Route("窓の大きさの変更", OverlayCloseReason.WindowResized, () => NudgeWindowSize(_window), 1, 0);

            // フォーカスが窓の外の生きた要素へ移ったら閉じる (中身の中への移動では閉じない)
            PressCtrlT();
            void Lost(UIElement to) =>
                view.Input.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, view.Input, to) { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
            Lost(view.RowsControl);
            Ui.WaitFor(100);
            var kept = host.IsShowing(view) && vm.IsOpen;
            var total = requests.Count;
            Lost(ActiveList.ListControl);
            Ui.WaitFor(300);
            CheckClosed(host, view, OverlayCloseReason.Owner, "(8) フォーカスが外の一覧へ移った");
            Isolation.Check(kept && !vm.IsOpen && requests.Count == total,
                $"(8) フォーカスが中身の中へ移っても開いたまま ({kept})、外の生きた要素へ移ったら閉じ、一覧へのフォーカスは頼まない ({requests.Count - total})");
        }

        // 主張 9
        private void CheckReopen()
        {
            PressCtrlT();
            var total = requests.Count;
            var inputsBefore = inputs.Count;
            var handled = keys.HandleKey(Key.P, ModifierKeys.Control | ModifierKeys.Shift, view.Input, isRepeat: false);
            Ui.WaitFor(300);
            Isolation.Check(inputs.Count == inputsBefore + 1 && ReferenceEquals(inputs[^1], view.Input),
                $"(9) Ctrl+Shift+P で開き直すと、欄へのフォーカスの頼みが 1 回増え ({inputs.Count - inputsBefore})、宛先は欄");
            var empty = (TextBlock)view.FindName("EmptyLabel")!;
            Isolation.Check(handled && host.IsShowing(view) && vm.IsOpen && view.Input.Text == ">" && view.Input.CaretIndex == 1 && vm.Mode == PaletteMode.Commands
                    && empty.Text == "一致するコマンドはありません" && vm.HintText == PaletteViewModel.CommandsHint,
                $"(9) 開いている間の Ctrl+Shift+P: 層は検索の窓のまま、欄「{view.Input.Text}」(キャレット {view.Input.CaretIndex})、相手 {vm.Mode}、「{empty.Text}」");
            Isolation.Check(requests.Count == total, $"(9) Ctrl+Shift+P のあと、一覧へのフォーカスの頼みは増えない ({requests.Count - total})");
            TypeText("/");
            // 行は作業場のお気に入り 3 つ (Task 7 で足した。行が無いときの文字は主張 20)
            Isolation.Check(vm.Mode == PaletteMode.Favorites && vm.Rows.Count == _main.Favorites.Items.Count && vm.Rows.All(r => r.IsFavorite) && vm.HintText == PaletteViewModel.FavoritesHint,
                $"(9) 「/」で相手はお気に入り ({vm.Mode})、行はお気に入りの {vm.Rows.Count} 行 (期待 {_main.Favorites.Items.Count})");
            TypeText("");
            Isolation.Check(vm.Mode == PaletteMode.Tabs && vm.Rows.Count > 0, $"(9) 先頭の文字を消すとタブに戻る ({vm.Mode})");
            vm.Close();
            Ui.WaitFor(300);

            // 「他 N ▾」の一覧が開いているときの Ctrl+T
            var pane = _main.ActivePane!;
            var strip = PaneChecks.StripOf(ViewOf(_window, pane)!);
            var stripRequests = 0;
            strip.OverflowListControl.FocusBoxOverride = _ => { };
            strip.FocusListRequestOverride = () => stripRequests++;
            try
            {
                pane.TabList.ToggleCommand.Execute(null);
                Ui.WaitFor(300);
                var opened = host.IsShowing(strip.OverflowListControl);
                total = requests.Count;
                var inputsAtT = inputs.Count;
                PressCtrlT(strip.OverflowListControl.FilterInput);
                Isolation.Check(inputs.Count == inputsAtT + 1 && ReferenceEquals(inputs[^1], view.Input),
                    $"(9) 「他 N ▾」の一覧を開いたまま Ctrl+T: 欄へのフォーカスの頼みが 1 回増え ({inputs.Count - inputsAtT})、宛先は欄");
                Isolation.Check(opened && !pane.TabList.IsOpen && host.IsShowing(view) && requests.Count == total && stripRequests == 0,
                    $"(9) 「他 N ▾」の一覧を開いたまま Ctrl+T: 一覧は閉じ ({opened} → {pane.TabList.IsOpen})、検索の窓が出て ({host.IsShowing(view)})、一覧へのフォーカスの頼みは増えない ({requests.Count - total}・{stripRequests})");
            }
            finally
            {
                strip.OverflowListControl.FocusBoxOverride = null;
                strip.FocusListRequestOverride = null;
            }
            vm.Close();
            Ui.WaitFor(300);
        }

        // 主張 10
        private void CheckIme()
        {
            PressCtrlT();
            Press(Key.Down);
            var cursor = vm.Cursor;
            var before = Shape();
            var handled = Press(Key.ImeProcessed);
            Settle();
            Isolation.Check(!handled && ReferenceEquals(vm.Cursor, cursor) && host.IsShowing(view) && Shape() == before,
                $"(10) 日本語入力が処理中のキー: 処理しない ({handled})、カーソル・層・アクティブなタブが変わらない ({before} → {Shape()})");
            vm.Close();
            Ui.WaitFor(300);
        }

        // 主張 11
        private void CheckRemovedTab()
        {
            PressCtrlT();
            TypeText("古い控え");
            var row = vm.Cursor;
            if (!Isolation.Check(row is not null, "(11) 「古い控え」の行がある"))
            {
                return;
            }
            _main.Service.CloseTab(row!.Tab!.Model);
            Ui.WaitFor(200);
            var before = Shape();
            Exception? thrown = null;
            try
            {
                Press(Key.Enter);
                Settle();
            }
            catch (Exception ex)
            {
                thrown = ex;
            }
            Isolation.Check(thrown is null && !host.IsOpen && Shape() == before,
                $"(11) 開いたあとに外したタブの行で Enter: 例外なし ({thrown?.GetType().Name ?? "なし"})、層は空、タブは増えない ({before} → {Shape()})");
        }

        // 行のクリック (押した行で離す)
        private void CheckClick()
        {
            PressCtrlT();
            var row = vm.Rows.FirstOrDefault(r => !ReferenceEquals(r.Tab, _main.ActivePane!.ActiveTab) && !r.IsHiddenPane);
            if (!Isolation.Check(row is not null, "行のクリック: 選べる行がある"))
            {
                return;
            }
            // 欄の和音: Ctrl+Enter・Ctrl+↓ は選ばず・動かさず (割り当ての無い和音は通す)
            var shape = Snap();
            var cursor = vm.Cursor;
            var ctrlEnter = Press(Key.Enter, ModifierKeys.Control);
            var ctrlDown = Press(Key.Down, ModifierKeys.Control);
            Isolation.Check(!ctrlEnter && !ctrlDown && host.IsShowing(view) && vm.IsOpen && ReferenceEquals(vm.Cursor, cursor) && Same(shape),
                $"(C) Ctrl+Enter ({ctrlEnter})・Ctrl+↓ ({ctrlDown}) は処理せず、行は選ばれず、カーソルも動かず、層は開いたまま");

            // 押した行と別の行で離す: 選ばない
            var other = vm.Rows.First(r => !ReferenceEquals(r, row));
            view.PressRow(row);
            var chosenOther = view.ReleaseRow(other, shift: false);
            Ui.WaitFor(150);
            Isolation.Check(!chosenOther && host.IsShowing(view) && Same(shape),
                $"(C) 行を押して別の行の上で離す: 選ばない ({chosenOther})、層は開いたまま");

            // 行を押し、行の外 (下の行の案内) で離す → 行の外で押す → 元の行の上で離す: 選ばない (押しかけの行を持ち続けない)
            var hintLabel = (TextBlock)view.FindName("HintLabel")!;
            view.PressRow(row);
            var upOutside = view.PointerUp(hintLabel, shift: false);
            view.PointerDown(hintLabel);
            var chosenStale = view.ReleaseRow(row, shift: false);
            Ui.WaitFor(150);
            Isolation.Check(!upOutside && !chosenStale && host.IsShowing(view) && vm.IsOpen && Same(shape),
                $"(C) 行を押して行の外で離し、行の外で押して元の行の上で離す: 選ばない ({chosenStale})、層は開いたまま ({host.IsShowing(view)})");

            // 同じ行で押して離す: そのタブへ
            view.PressRow(row);
            var chosen = view.ReleaseRow(row, shift: false);
            Settle();
            Isolation.Check(chosen && !host.IsOpen && ReferenceEquals(_main.ActivePane?.ActiveTab, row!.Tab),
                $"行の押下と離し (同じ行): {row!.Name} ({row.Place}) がアクティブになり ({_main.ActivePane?.ActiveTab?.Title})、層は空 ({!host.IsOpen}) (本物のマウスは要手動確認)");

            // Shift を押しながらのクリック: Shift+Enter と同じく、今のペインに写しを開く
            var pane = _main.ActivePane!;
            var count = pane.Tabs.Count;
            PressCtrlT();
            var copyRow = vm.Rows.First(r => !ReferenceEquals(r.Tab, pane.ActiveTab) && !r.IsHiddenPane && !pane.Tabs.Contains(r.Tab!));
            var home = _main.Groups.SelectMany(g => g.AllPanes).First(p => p.Tabs.Contains(copyRow.Tab!));
            var homeCount = home.Tabs.Count;
            view.PressRow(copyRow);
            var shiftChosen = view.ReleaseRow(copyRow, shift: true);
            Settle();
            Isolation.Check(shiftChosen && !host.IsOpen && pane.Tabs.Count == count + 1 && ReferenceEquals(pane.ActiveTab, pane.Tabs[^1])
                    && pane.Tabs[^1].IntendedPath == copyRow.Tab!.IntendedPath && home.Tabs.Count == homeCount && ReferenceEquals(_main.ActivePane, pane),
                $"(C) Shift を押しながらの行のクリック ({copyRow.Name}): 今のペインのタブ {count} → {pane.Tabs.Count}、元のペインは {homeCount} → {home.Tabs.Count}");
        }

        // B: 開いたあとに、行のタブのペインが非表示になった
        private void CheckHiddenAfterOpen()
        {
            var work = Group(Work);
            if (!Isolation.Check(!ReferenceEquals(_main.ActiveGroup, work) && work.Panes.Count == 2 && work.HiddenPanes.Count == 0,
                    $"(B) 前提: 「{Work}」はアクティブでなく、見えるペイン 2・非表示 0 ({work.Panes.Count} / {work.HiddenPanes.Count})"))
            {
                return;
            }
            var pane = _main.ActivePane!;
            var count = pane.Tabs.Count;
            PressCtrlT();
            TypeText("報告書_2026");
            var row = vm.Cursor;
            if (!Isolation.Check(row is { IsHiddenPane: false }, "(B) 「報告書_2026」の行 (開いた時点では見えるペインのタブ)"))
            {
                return;
            }
            // 製品の口 (親タブの右クリックの「分割」と同じ Command) で 1 ペインにして、ペイン 2 を非表示にする
            work.LayoutChoices.Single(c => c.Kind == SplitKind.Single).Command.Execute(null);
            Ui.WaitUntil(() => work.HiddenPanes.Count == 1, 3_000);
            Ui.WaitFor(200);
            var nowHidden = work.HiddenPanes.Any(p => p.Tabs.Contains(row!.Tab!));
            var warns = HiddenPanesChecks.LogLines("古い対象への操作を無視しました");
            Exception? thrown = null;
            try
            {
                Press(Key.Enter);
                Settle();
            }
            catch (Exception ex)
            {
                thrown = ex;
            }
            var warnsAfter = HiddenPanesChecks.LogLines("古い対象への操作を無視しました");
            Isolation.Check(nowHidden && thrown is null && warnsAfter == warns && !host.IsOpen && pane.Tabs.Count == count + 1
                    && ReferenceEquals(pane.ActiveTab, pane.Tabs[^1]) && pane.Tabs[^1].IntendedPath == row!.Tab!.IntendedPath && ReferenceEquals(_main.ActivePane, pane),
                $"(B) 開いたあとにペインが非表示になったタブの行で Enter: 非表示になった ({nowHidden})、例外なし ({thrown?.GetType().Name ?? "なし"})、" +
                $"Guard の知らせ {warns} → {warnsAfter}、今のペインに写しが開いた ({count} → {pane.Tabs.Count})");
            work.LayoutChoices.Single(c => c.Kind == SplitKind.Cols2).Command.Execute(null);
            Ui.WaitUntil(() => work.HiddenPanes.Count == 0, 3_000);
            Ui.WaitFor(200);
        }

        /// <summary>Ctrl+Shift+P を、アクティブなペインの一覧をフォーカスの持ち主にして押す。</summary>
        private bool PressCtrlShiftP()
        {
            var handled = keys.HandleKey(Key.P, ModifierKeys.Control | ModifierKeys.Shift, ActiveList.ListControl, isRepeat: false);
            Ui.WaitFor(300);
            return handled;
        }

        private TextBlock TextOf(PaletteRow row, string name) => Descendants<TextBlock>(Container(row)).First(t => t.Name == name);

        private bool IsDisabledColor(Brush? brush) =>
            brush is SolidColorBrush b && view.TryFindResource("TextFillColorDisabledBrush") is SolidColorBrush d && b.Color == d.Color;

        private static readonly IReadOnlyList<string> CommandRowIds =
            CommandIds.All.Where(id => id is not CommandIds.PaletteTabs and not CommandIds.PaletteCommands).ToArray();

        // 主張 14
        private void CheckCommandRows()
        {
            var handled = PressCtrlShiftP();
            var rows = vm.Rows;
            var ids = rows.Select(r => r.CommandId).ToList();
            Isolation.Check(handled && vm.Mode == PaletteMode.Commands && rows.Count == CommandIds.All.Count - 2 && ids.SequenceEqual(CommandRowIds)
                    && !ids.Any(id => id is null || id.StartsWith("palette.", StringComparison.Ordinal)) && vm.CountText == $"{CommandIds.All.Count - 2} 件",
                $"(14) Ctrl+Shift+P: 行 {rows.Count} (期待 {CommandIds.All.Count - 2})、順は CommandIds.All の順 ({ids.SequenceEqual(CommandRowIds)})、palette.* の行なし、件数「{vm.CountText}」");
            // 0.4.3: 開いた直後のカーソルは、実行できる最初の行 (先頭の行が薄いときは、先頭に乗らない)。
            var firstRunnable = rows.ToList().FindIndex(r => r.CanRun);
            Isolation.Check(rows.Count > 0 && !rows[0].CanRun && firstRunnable > 0 && CursorIndex() == firstRunnable,
                $"(14) 開いた直後のカーソルは、実行できる最初の行: 先頭の行は実行できない ({rows.Count > 0 && !rows[0].CanRun})、実行できる最初の行 {firstRunnable + 1}、カーソル {CursorIndex() + 1}");
            var undo = rows.FirstOrDefault(r => r.CommandId == CommandIds.EditUndo);
            var noKey = rows.FirstOrDefault(r => r.CommandId == CommandIds.ViewToggleHidden);
            if (Isolation.Check(undo is not null && noKey is not null, "(14) edit.undo と view.toggleHidden の行がある"))
            {
                var undoPlace = TextOf(undo!, "PlaceText");
                var noKeyPlace = TextOf(noKey!, "PlaceText");
                Isolation.Check(undo!.Name == CommandDescriptions.For(CommandIds.EditUndo) && undo.Place == CommandDescriptions.GestureText("Ctrl+Z") && undoPlace.Text == undo.Place
                        && undo.Detail == "" && Math.Abs(Container(undo).ActualHeight - 28) < 0.6,
                    $"(14) edit.undo の行: 名前「{undo.Name}」、右「{undoPlace.Text}」(期待 {CommandDescriptions.GestureText("Ctrl+Z")})、1 段 (高さ {Container(undo).ActualHeight:0.##})");
                Isolation.Check(CommandIds.NoDefaultKey.Contains(CommandIds.ViewToggleHidden) && noKey!.Place == "" && noKeyPlace.Text == "",
                    $"(14) 既定のキーの無い view.toggleHidden の行の右は空 (「{noKeyPlace.Text}」)");
            }
            // 上の器を引くのに下の行まで寄せたので、カーソルの行 (先頭) へ戻してから撮る
            if (rows.Count > 0)
            {
                view.ScrollRowIntoView(rows[0]);
                _window.UpdateLayout();
            }
            ShootBox("commands");
            vm.Close();
            Ui.WaitFor(300);

            // キー割当を変えて開き直すと、右の文字が変わる
            var custom = Keymap.Default.Merge(new Keymap(new Dictionary<string, IReadOnlyList<string>> { [CommandIds.EditUndo] = new[] { "Ctrl+Shift+Z" } }));
            keys.Reload(custom);
            try
            {
                PressCtrlShiftP();
                var again = vm.Rows.FirstOrDefault(r => r.CommandId == CommandIds.EditUndo);
                Isolation.Check(again?.Place == CommandDescriptions.GestureText("Ctrl+Shift+Z"),
                    $"(14) edit.undo を Ctrl+Shift+Z だけにして開き直すと、右は「{again?.Place}」");
            }
            finally
            {
                keys.Reload(Keymap.Default);
                vm.Close();
                Ui.WaitFor(300);
            }
        }

        // PageUp / PageDown (Task 8 の直し 1 回目): 12 行以上のコマンドの行で、10 行ずつ動き、端で止まる。添字は ViewModel の行の並びの中 (器は仮想化で無いことがある)
        private void CheckPaging()
        {
            PressCtrlShiftP();
            vm.MoveCursor(-CursorIndex()); // 開いた直後のカーソルは、実行できる最初の行 (0.4.3)。10 行ずつの確かめは、先頭の行から始める
            var steps = new List<int> { CursorIndex() };
            foreach (var key in new[] { Key.PageDown, Key.PageDown, Key.PageUp, Key.PageUp, Key.PageUp })
            {
                Press(key);
                steps.Add(CursorIndex());
            }
            var last = vm.Rows.Count - 1;
            vm.MoveCursor(last - 3 - CursorIndex());
            var nearEnd = CursorIndex();
            Press(Key.PageDown);
            steps.Add(nearEnd);
            steps.Add(CursorIndex());
            Isolation.Check(vm.Rows.Count >= 21 && steps.SequenceEqual(new[] { 0, 10, 20, 10, 0, 0, last - 3, last }),
                $"(P) {vm.Rows.Count} 行: 先頭 → PageDown 2 回 → PageUp 3 回 → 最後から 4 行目 → PageDown のカーソルの添字 [{string.Join(", ", steps)}] (期待 [0, 10, 20, 10, 0, 0, {last - 3}, {last}])");
            vm.Close();
            Ui.WaitFor(300);
        }

        // 主張 15
        private void CheckCommandTerms()
        {
            PressCtrlShiftP();
            TypeText("> 名前");
            var expected = CommandRowIds.Where(id => CommandDescriptions.For(id).Contains("名前", StringComparison.Ordinal)).ToList();
            Isolation.Check(expected.Count > 0 && vm.Rows.Select(r => r.CommandId).SequenceEqual(expected) && vm.Rows.Any(r => r.CommandId == CommandIds.ListRename),
                $"(15) 「> 名前」で、説明に「名前」を含む行が残る ([{string.Join(", ", vm.Rows.Select(r => r.Name))}]、期待 {expected.Count} 行)");
            TypeText("> list.ren");
            Isolation.Check(vm.Rows.Count == 1 && vm.Rows[0].CommandId == CommandIds.ListRename && vm.Mode == PaletteMode.Commands,
                $"(15) 「> list.ren」で、ID に当たる行が残る ([{string.Join(", ", vm.Rows.Select(r => r.CommandId))}])");
            TypeText(">該当なしの語");
            var empty = (TextBlock)view.FindName("EmptyLabel")!;
            Isolation.Check(vm.Rows.Count == 0 && empty.IsVisible && empty.Text == "一致するコマンドはありません" && vm.CountText == "0 件",
                $"(20) コマンドの行が無いとき「{empty.Text}」(見えている {empty.IsVisible})、{vm.CountText}");
            ShootBox("commands-none");
            vm.Close();
            Ui.WaitFor(300);
        }

        // 主張 16
        private void CheckCommandCannotRun()
        {
            PressCtrlShiftP();
            TypeText(">import.explorer");
            var row = vm.Cursor;
            if (!Isolation.Check(vm.Rows.Count == 1 && row is { CommandId: CommandIds.ImportExplorerWindows },
                    $"(16) 「>import.explorer」で実行できないコマンドの行が 1 つ ({vm.Rows.Count})"))
            {
                vm.Close();
                Ui.WaitFor(300);
                return;
            }
            var name = TextOf(row!, "NameText");
            var place = TextOf(row!, "PlaceText");
            Isolation.Check(!row!.CanRun && IsDisabledColor(name.Foreground) && IsDisabledColor(place.Foreground),
                $"(16) 実行できない行は薄い (CanRun {row.CanRun}、名前と右の文字が TextFillColorDisabledBrush)");
            var count = runs.Count;
            var shape = Snap();
            var handled = Press(Key.Enter);
            var afterEnter = host.IsShowing(view) && vm.IsOpen && ReferenceEquals(vm.Cursor, row) && row.IsCursor;
            view.PressRow(row);
            view.ReleaseRow(row, shift: false);
            Ui.WaitFor(150);
            Isolation.Check(handled && afterEnter && runs.Count == count && host.IsShowing(view) && vm.IsOpen && ReferenceEquals(vm.Cursor, row) && Same(shape),
                $"(16) 実行できない行で Enter とクリック: 実行の回数 {count} → {runs.Count}、層は開いたまま ({host.IsShowing(view)})、カーソルは同じ行 ({ReferenceEquals(vm.Cursor, row)})");
            vm.Close();
            Ui.WaitFor(300);
        }

        // 主張 17
        private void CheckCommandRun()
        {
            foreach (var shift in new[] { false, true })
            {
                var label = shift ? "Shift+Enter" : "Enter";
                PressCtrlShiftP();
                TypeText(">app.settings");
                var row = vm.Cursor;
                if (!Isolation.Check(row is { CommandId: CommandIds.AppSettings, CanRun: true }, $"(17) 「>app.settings」で実行できるコマンドの行 ({label})"))
                {
                    vm.Close();
                    Ui.WaitFor(300);
                    continue;
                }
                var count = runs.Count;
                var requestsBefore = requests.Count;
                Press(Key.Enter, shift ? ModifierKeys.Shift : ModifierKeys.None);
                var ran = runs.Count == count + 1;
                var layerAtRun = runs.LayerOpenAtRun;
                var requestsAtRun = runs.RequestsAtRun;
                Settle();
                Isolation.Check(ran && !layerAtRun && !host.IsOpen && !vm.IsOpen,
                    $"(17) {label}: 実行の回数 {count} → {runs.Count}、実行の時点で層は空 ({!layerAtRun})、いまも空 ({!host.IsOpen})");
                Isolation.Check(ran && requestsAtRun == requestsBefore + 1,
                    $"(17) {label}: 実行の時点で、一覧へのフォーカスの頼みは Enter の前より 1 回多い ({requestsAtRun - requestsBefore}。一覧へ戻すのが実行より前)");
                Isolation.Check(ran && requests.Count == requestsAtRun,
                    $"(17) {label}: コマンドが走ったあとに出た一覧へのフォーカスの頼みは 0 回 ({requests.Count - requestsAtRun})");
            }
        }

        // 主張 18
        private void CheckFavorites()
        {
            var items = _main.Favorites.Items.ToList();
            PressCtrlT();
            TypeText("/");
            var rows = vm.Rows;
            Isolation.Check(items.Count == 3 && rows.Select(r => r.Favorite).SequenceEqual(items) && rows.All(r => r.Name == r.Favorite!.Name && r.Detail == r.Favorite.Path && r.Place == "")
                    && vm.HintText == "Enter 今のタブで開く   Shift+Enter 新しいタブで開く   Esc 閉じる" && vm.CountText == "3 件",
                $"(18) 「/」: お気に入りの行 [{string.Join(", ", rows.Select(r => r.Name))}] がバーの順 [{string.Join(", ", items.Select(i => i.Name))}]、補足はパス、案内「{vm.HintText}」、{vm.CountText}");
            ShootBox("favorites");
            TypeText("/該当なしの語");
            var empty = (TextBlock)view.FindName("EmptyLabel")!;
            Isolation.Check(vm.Rows.Count == 0 && empty.IsVisible && empty.Text == "一致するお気に入りはありません" && vm.CountText == "0 件",
                $"(20) お気に入りの行が無いとき「{empty.Text}」(見えている {empty.IsVisible})、{vm.CountText}");
            ShootBox("favorites-none");

            TypeText("/会議");
            var item = vm.Cursor?.Favorite;
            var tab = _main.ActivePane!.ActiveTab;
            Press(Key.Enter);
            Settle();
            Isolation.Check(item?.Name == "会議の資料" && tab is not null && ReferenceEquals(_main.ActivePane!.ActiveTab, tab) && tab.IntendedPath == item.Path && !host.IsOpen,
                $"(18) お気に入りの行で Enter: 今のタブ ({tab?.Title}) のパスが、その項目 ({item?.Name}) のパス ({tab?.IntendedPath == item?.Path})、層は空");

            var pane = _main.ActivePane!;
            var count = pane.Tabs.Count;
            PressCtrlT();
            TypeText("/図面の棚");
            var item2 = vm.Cursor?.Favorite;
            Press(Key.Enter, ModifierKeys.Shift);
            Settle();
            Isolation.Check(item2 is not null && pane.Tabs.Count == count + 1 && ReferenceEquals(pane.ActiveTab, pane.Tabs[^1]) && pane.Tabs[^1].IntendedPath == item2.Path
                    && ReferenceEquals(_main.ActivePane, pane) && !host.IsOpen,
                $"(18) お気に入りの行で Shift+Enter: アクティブなペインのタブ {count} → {pane.Tabs.Count}、末尾がアクティブで、パスはその項目 ({item2?.Name})");
        }

        // 主張 19
        private void CheckBackToTabs()
        {
            PressCtrlT();
            TypeText(">図面");
            var commands = vm.Mode;
            TypeText("図面");
            Isolation.Check(commands == PaletteMode.Commands && vm.Mode == PaletteMode.Tabs && vm.Rows.Count > 0 && vm.Rows.All(r => r.Tab is not null)
                    && vm.Rows.Any(r => r.Name == "図面"),
                $"(19) 「>図面」({commands}) から「>」を消すと、相手がタブ ({vm.Mode}) に戻り、行がタブ ([{string.Join(", ", vm.Rows.Select(r => r.Name))}])");
            vm.Close();
            Ui.WaitFor(300);
        }

        // 主張 12
        private void CheckSizes()
        {
            Isolation.Check(PaletteView.WidthFor(2000) == 640 && PaletteView.WidthFor(500) == 468 && PaletteView.WidthFor(300) == 320,
                $"(12) 幅の関数: 2000 → {PaletteView.WidthFor(2000)}、500 → {PaletteView.WidthFor(500)}、300 → {PaletteView.WidthFor(300)}");
            var width = _window.Width;
            var height = _window.Height;
            try
            {
                _window.Width -= RootGrid.ActualWidth - 500;
                Ui.WaitFor(300);
                Isolation.CheckOffScreen(_window, "幅を詰めたあと");
                PressCtrlT();
                var box = RectIn(view, host);
                Isolation.Check(host.IsShowing(view) && Math.Abs(RootGrid.ActualWidth - 500) < 0.6 && Math.Abs(box.Width - 468) < Px(_window) && Inside(box, host),
                    $"(12) 中身の幅 {RootGrid.ActualWidth:0.##}: 窓の幅 {box.Width:0.##} (468)、右端 {box.Right:0.##} が層 ({host.ActualWidth:0.##}) の中");
                vm.Close();
                Ui.WaitFor(200);
                _window.Height = _window.MinHeight;
                Ui.WaitFor(300);
                Isolation.CheckOffScreen(_window, "高さを詰めたあと");
                PressCtrlT();
                var footer = RectIn((FrameworkElement)view.FindName("Footer")!, host);
                Isolation.Check(host.IsShowing(view) && footer.Bottom <= host.ActualHeight + 0.01 && footer.Height > 23.9,
                    $"(12) 窓の最小の高さ (中身 {RootGrid.ActualWidth:0.##}x{RootGrid.ActualHeight:0.##}。300 にはできない): 下の行の下端 {footer.Bottom:0.##} が層 ({host.ActualHeight:0.##}) の中");
                ShootBox("small");
                vm.Close();
                Ui.WaitFor(200);
            }
            finally
            {
                _window.Width = width;
                _window.Height = height;
                Ui.WaitFor(300);
                Isolation.CheckOffScreen(_window, "大きさを戻したあと");
            }
        }
    }
}
