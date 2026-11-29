using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
/// spotlight (0.5.0、設計書 2026-11-27-spotlight-design.md の 5 章・7 章、計画の Task 2): 分割を変えずに、アクティブなペイン 1 つだけを全面に出す。
/// 自分の窓を画面外にもう 1 つ開く。作業場 (フォルダーは今回の作業フォルダーの下の <c>spotlight</c>。名前は架空):
/// 親タブ「見積」= 2 × 2 (ペイン 1〜4 のタブは 2・3・4・5 個。ペイン 4 のアクティブなタブだけファイル 60 個 = 下へ送れる)、「会議」= 2 × 2 (各 1 個)、「資料」= 1 ペイン。
/// キーは製品と同じ <see cref="KeyBindingService.HandleKey"/> を直接呼ぶ (合成入力は使わない)。一覧へのフォーカスの頼みは
/// <see cref="FileListView.HarnessFocusFallback"/> で、宛先の一覧と種類を控えるだけ (主張は口の外で)。
/// 主張の番号は計画の Task 2 の Step 2 の番号 (ペインの帯は Task 3 の Step 1 の番号に「帯」を付ける。<see cref="StripSteps"/>)。--scene spotlight と名指ししたときだけ、親タブ 8 × ペイン 4 × タブ 365 の作業場でペインの切り替えを測る (Step 7)。
/// </summary>
internal sealed class SpotlightScene : IScene
{
    public string Name => "spotlight";

    private const string Estimate = "見積";
    private const string Meeting = "会議";
    private const string Docs = "資料";
    private const string SettingsLabel = "スポットライト (アクティブなペインだけを全面に表示する)";

    private static bool _measured;

    public void Run(SceneContext context)
    {
        if (!_measured && NamedOnCommandLine())
        {
            _measured = true;
            Measure(context);
        }
        CheckCopySettings();
        Steps(context);
        StartsInSpotlight(context);
        StripSteps(context);
        ToolbarSteps(context);
    }

    /// <summary>
    /// 計画の Task 4 (ツールバー) の主張 2・3・5 (入)・6: Ctrl+Shift+Enter で、スポットライトのボタンが押された見た目 (IsChecked)。ボタンの押下の処理
    /// (<see cref="ToolbarViewModel.Execute"/>。ボタンの Click が呼ぶ物) で切れる。設定画面の行で入れると、押された見た目になる。線の色は、入れた状態でも隣の字の前景と同じ。
    /// 絵は、ツールバーの行を 2 倍で、切・入の 2 枚。
    /// </summary>
    private static void ToolbarSteps(SceneContext context)
    {
        using var session = Open(context);
        if (session is null)
        {
            return;
        }
        var window = session.Window;
        var main = session.Main;
        var previousFallback = FileListView.HarnessFocusFallback;
        FileListView.HarnessFocusFallback = (_, _, _) => { };
        var keys = new KeyBindingService(Keymap.Default, Registry());
        keys.Attach(window, main);
        var vm = new SettingsViewModel(main.Settings, new SettingsApplier(main.Settings, main, window, context.ThemeService, null), session.Saver, main,
            () => Keymap.Default, null, new SettingsActions());
        try
        {
            Settle(session);
            var start = (ToolBarView)window.FindName("ToolBar")!;
            var buttons = Probe.Descendants<Button>(start).Where(b => b.DataContext is ToolbarItemViewModel).ToList();
            var spot = buttons.FirstOrDefault(b => ((ToolbarItemViewModel)b.DataContext).Key == CommandIds.ViewSpotlight);
            if (!Isolation.Check(spot is not null && !main.IsSpotlight, $"(T4) スポットライトのボタンが在り、切れている ({(spot is null ? "無い" : "在る")}、IsSpotlight {main.IsSpotlight})"))
            {
                return;
            }
            var item = (ToolbarItemViewModel)spot!.DataContext;
            var tree = ToolbarScene.ButtonOf(buttons, CommandIds.ViewToggleTree);
            ShootToolbar(context, window, "toolbar-off");

            // ---- 主張 2: キーで入れる → 押された見た目。押下の処理で切る ----
            var list = ListOf(ViewOf(window, main.ActivePane!)!).ListControl;
            keys.HandleKey(Key.Enter, ModifierKeys.Control | ModifierKeys.Shift, list, isRepeat: false);
            Settle(session);
            Isolation.Check(main.IsSpotlight && item.IsChecked, $"(T4-2) Ctrl+Shift+Enter のあと、ボタンが押された見た目 (IsSpotlight {main.IsSpotlight}、IsChecked {item.IsChecked})");
            var mismatch = ToolbarScene.StrokeMismatch(spot, tree);
            Isolation.Check(mismatch is null, $"(T4-5) 入れた状態 (押された見た目): 線の色 = 隣 (左ペイン) の字の前景 ({mismatch ?? "同じ"})");
            ShootToolbar(context, window, "toolbar-on");
            main.Toolbar.Execute(item);
            Settle(session);
            Isolation.Check(!main.IsSpotlight && !item.IsChecked, $"(T4-2) ボタンの押下の処理で切る (IsSpotlight {main.IsSpotlight}、IsChecked {item.IsChecked})");

            // ---- 主張 3: 設定画面の行で入れる → 押された見た目 ----
            var row = vm.Categories.SelectMany(c => c.Items).OfType<ToggleItem>().SingleOrDefault(t => t.Label == SettingsLabel);
            if (Isolation.Check(row is not null, $"(T4-3) 設定画面に行「{SettingsLabel}」が在る"))
            {
                row!.Value = true;
                Settle(session);
                Isolation.Check(main.IsSpotlight && item.IsChecked, $"(T4-3) 設定画面の行で入れる: ボタンが押された見た目 (IsSpotlight {main.IsSpotlight}、IsChecked {item.IsChecked})");
                row.Value = false;
                Settle(session);
                Isolation.Check(!main.IsSpotlight && !item.IsChecked, $"(T4-3) 行で切る: 押された見た目が外れる (IsChecked {item.IsChecked})");
            }
        }
        finally
        {
            vm.Detach();
            FileListView.HarnessFocusFallback = previousFallback;
        }
    }

    /// <summary>ツールバーの行 (高さ 44) を 2 倍で <c>spotlight-&lt;part&gt;-&lt;テーマ&gt;.png</c> に書く (この場面の窓。ShootRegion は context.Window だけを描く)。</summary>
    private static void ShootToolbar(SceneContext context, Window window, string part)
    {
        if (!Isolation.CheckOffScreen(window, $"spotlight の {part} の絵の前"))
        {
            return;
        }
        var root = (FrameworkElement)window.Content;
        var row = (FrameworkElement)window.FindName("ToolBarRow")!;
        var top = row.TransformToAncestor(root).Transform(new Point(0, 0)).Y;
        const double zoom = 2;
        Ui.Pump();
        var bmp = Ui.RenderWindowContent(window, zoom);
        var rect = new Int32Rect(0, (int)Math.Round(top * zoom), Math.Min(bmp.PixelWidth, (int)Math.Round(root.ActualWidth * zoom)), (int)Math.Round(row.ActualHeight * zoom));
        context.WriteImage(new System.Windows.Media.Imaging.CroppedBitmap(bmp, rect), part);
    }

    /// <summary>
    /// F2: 設定の取り込みの写し (<see cref="ImportService.CopySettings"/>) が <c>panes.spotlight</c> を写す。あわせて、窓の位置 (この PC の物を残す) のほかの節が
    /// 全部写ることを、<see cref="AppSettings"/> の節 (クラスの型のプロパティ) を全部たどって見る (節を足したときの写し忘れの見張り)。
    /// </summary>
    private static void CheckCopySettings()
    {
        var from = new AppSettings();
        from.Panes.Spotlight = true;
        var to = new AppSettings();
        ImportService.CopySettings(from, to);
        var missed = typeof(AppSettings).GetProperties()
            .Where(p => p.CanWrite && p.PropertyType.IsClass && p.PropertyType != typeof(string) && p.Name != nameof(AppSettings.Window))
            .Where(p => !ReferenceEquals(p.GetValue(from), p.GetValue(to)))
            .Select(p => p.Name)
            .ToList();
        Isolation.Check(to.Panes.Spotlight && missed.Count == 0,
            $"(F2) 取り込みの写しが panes.spotlight を写す ({to.Panes.Spotlight})。写さない節 (窓の位置のほか): [{string.Join(", ", missed)}]");
    }

    // ---- 道具 ----

    private static Session? Open(SceneContext context, Action<AppSettings>? configure = null, bool withDrawings = false) =>
        Session.Open(context.Fixture, context.Log, context.Theme, workspace: now => Workspace(context, now, withDrawings), configure: configure);

    /// <summary>ペインの帯の場面だけが足す 4 つ目の親タブ「図面」(2 行 × 3 列。ペイン 3 のタブは全角 40 文字の名前)。</summary>
    private const string Drawings = "図面";

    private static readonly string LongName = string.Concat(Enumerable.Repeat("長い名前の図面の控え", 4));

    private static string SpotlightRoot(SceneContext context) => Path.Combine(Path.GetDirectoryName(context.Fixture.Root)!, "spotlight");

    private static Workspace Workspace(SceneContext context, DateTimeOffset now, bool withDrawings = false)
    {
        var root = SpotlightRoot(context);
        TabModel Tab(string name, int files = 3)
        {
            var path = Path.Combine(root, name);
            if (!Directory.Exists(path))
            {
                Directory.CreateDirectory(path);
                for (var f = 0; f < files; f++)
                {
                    File.WriteAllBytes(Path.Combine(path, $"資料_{f + 1:00}.txt"), new byte[64]);
                }
            }
            return new TabModel { Id = Guid.NewGuid(), IntendedPath = path, History = new List<string> { path }, HistoryIndex = 0, LastActivated = now.AddDays(-1) };
        }
        PaneModel Pane(params TabModel[] tabs) => new() { Id = Guid.NewGuid(), Tabs = tabs.ToList(), ActiveTabIndex = 0 };
        var estimate = new GroupModel
        {
            Id = Guid.NewGuid(),
            Name = Estimate,
            // 既定 (0.5 / 0.5) でない比率 (主張 7 が「既定に戻した」を見分けられるように)
            Layout = new PaneLayout { Kind = SplitKind.Grid2x2, Ratios = new[] { 0.42, 0.58 } },
            Panes = new List<PaneModel>
            {
                Pane(Tab("見積_依頼"), Tab("見積_控え")),
                Pane(Tab("見積_2026"), Tab("見積_2025"), Tab("見積_2024")),
                Pane(Tab("見積_単価"), Tab("見積_原価"), Tab("見積_外注"), Tab("見積_材料")),
                Pane(Tab("見積_一覧", files: ScrollFiles), Tab("見積_古い控え"), Tab("見積_図面"), Tab("見積_写真"), Tab("見積_メモ")),
            },
        };
        var meeting = new GroupModel
        {
            Id = Guid.NewGuid(),
            Name = Meeting,
            Layout = PaneLayout.Default(SplitKind.Grid2x2),
            Panes = new List<PaneModel> { Pane(Tab("会議_議事録")), Pane(Tab("会議_予定")), Pane(Tab("会議_配布")), Pane(Tab("会議_録音")) },
        };
        var docs = new GroupModel
        {
            Id = Guid.NewGuid(),
            Name = Docs,
            Layout = PaneLayout.Default(SplitKind.Single),
            Panes = new List<PaneModel> { Pane(Tab("資料_手引き")) },
        };
        var groups = new List<GroupModel> { estimate, meeting, docs };
        if (withDrawings)
        {
            groups.Add(new GroupModel
            {
                Id = Guid.NewGuid(),
                Name = Drawings,
                Layout = PaneLayout.Default(SplitKind.Grid2x3),
                Panes = new List<PaneModel>
                {
                    Pane(Tab("図面_平面")), Pane(Tab("図面_立面")), Pane(Tab(LongName)), Pane(Tab("図面_詳細")), Pane(Tab("図面_設備")), Pane(Tab("図面_外構")),
                },
            });
        }
        return new Workspace { Groups = groups, Favorites = new List<Favorite>() };
    }

    private static bool NamedOnCommandLine()
    {
        var args = Environment.GetCommandLineArgs();
        var i = Array.IndexOf(args, "--scene");
        return i >= 0 && i + 1 < args.Length && string.Equals(args[i + 1], "spotlight", StringComparison.OrdinalIgnoreCase);
    }

    private static SplitGrid Grid(Window window) => (SplitGrid)window.FindName("PaneGrid")!;

    /// <summary>見えている PaneView (見た目の木の全部から IsVisible の物)。</summary>
    private static List<PaneView> Shown(Window window) => PaneViews(window).Where(v => v.IsVisible).ToList();

    /// <summary>表示の枠 (並べるパネルの座標。中身の PaneView を並べた ContentPresenter の矩形)。</summary>
    private static Rect FrameOf(SplitGrid grid, PaneView view)
    {
        var presenter = (FrameworkElement)System.Windows.Media.VisualTreeHelper.GetParent(view);
        return presenter.TransformToAncestor(grid).TransformBounds(new Rect(presenter.RenderSize));
    }

    private static Rect Full(SplitGrid grid) => new(0, 0, grid.ActualWidth, grid.ActualHeight);

    /// <summary>分割の矩形 (<see cref="SplitGridMath.Cells"/>) を、分割線に接する辺だけ線の半分ずつ内側へ寄せた物 (SplitGrid の並べ方と同じ。照らし合わせの元)。</summary>
    private static List<Rect> Cells(SplitGrid grid, PaneLayout layout)
    {
        var half = SplitGrid.SplitterThickness / 2;
        var w = grid.ActualWidth;
        var h = grid.ActualHeight;
        return SplitGridMath.Cells(layout.Kind, layout.Ratios, new LayoutSize(w, h)).Select(c =>
        {
            double x0 = c.X, y0 = c.Y, x1 = c.X + c.Width, y1 = c.Y + c.Height;
            if (x0 > 0.5) x0 += half;
            if (y0 > 0.5) y0 += half;
            if (x1 < w - 0.5) x1 -= half;
            if (y1 < h - 0.5) y1 -= half;
            return new Rect(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
        }).ToList();
    }

    private static bool Near(Rect a, Rect b) =>
        Math.Abs(a.X - b.X) < 0.5 && Math.Abs(a.Y - b.Y) < 0.5 && Math.Abs(a.Width - b.Width) < 0.5 && Math.Abs(a.Height - b.Height) < 0.5;

    private static string R(Rect r) => $"({r.X:0.#},{r.Y:0.#} {r.Width:0.#}x{r.Height:0.#})";

    private static List<Thumb> Thumbs(SplitGrid grid) => grid.Children.OfType<Thumb>().ToList();

    /// <summary>読み込んでいるタブ (Activate 済み = 表示中)。</summary>
    private static List<TabViewModel> Loaded(MainViewModel main) => main.AllTabs().Where(t => main.IsDisplayedTab(t.Id)).ToList();

    private static bool Settle(Session session)
    {
        var ok = Ui.WaitUntil(() => Session.VisibleTabsSettled(session.Main), 10_000);
        Ui.WaitFor(300);
        return ok;
    }

    private static CommandRegistry Registry()
    {
        var registry = new CommandRegistry();
        TndFinder.App.App.RegisterTabCommands(registry);
        TndFinder.App.App.RegisterListCommands(registry);
        TndFinder.App.App.RegisterViewCommands(registry);
        // ペインの切り替え (製品では App の非公開の登録 RegisterSkeletonCommands。同じ中身)
        for (var n = 1; n <= 6; n++)
        {
            var number = n;
            registry.Register(CommandIds.Pane(number), c => c.Main.ActivatePaneNumber(number));
        }
        registry.Register(CommandIds.PaneCycle, c => c.Main.CyclePane());
        return registry;
    }

    private sealed record Req(FileListView List, string Kind);

    // ---- 主の流れ (主張 1〜7、9〜11、13) ----

    private static void Steps(SceneContext context)
    {
        using var session = Open(context);
        if (session is null)
        {
            return;
        }
        var window = session.Window;
        var main = session.Main;
        var grid = Grid(window);
        var requests = new List<Req>();
        var previousFallback = FileListView.HarnessFocusFallback;
        FileListView.HarnessFocusFallback = (list, kind, _) => requests.Add(new Req(list, kind));
        var saves = 0;
        main.SettingsSaveRequested += (_, _) => saves++;
        var keys = new KeyBindingService(Keymap.Default, Registry());
        keys.Attach(window, main);
        Ui.WaitFor(300);
        FileListView ActiveList() => ListOf(ViewOf(window, main.ActivePane!)!);
        bool Press(Key key, ModifierKeys modifiers)
        {
            var handled = keys.HandleKey(key, modifiers, ActiveList().ListControl, isRepeat: false);
            Settle(session);
            return handled;
        }
        bool Spot() => Press(Key.Enter, ModifierKeys.Control | ModifierKeys.Shift);
        GroupViewModel Group(string name) => main.Groups.Single(g => g.Name == name);
        try
        {
            var est = Group(Estimate);
            Isolation.Check(ReferenceEquals(main.ActiveGroup, est) && !main.IsSpotlight && grid.MaxSets >= 3,
                $"始め: 「見積」がアクティブ、スポットライトは切れている (IsSpotlight {main.IsSpotlight})、残す組 {grid.MaxSets}");

            // ---- 照らし合わせの元 (スポットライトを切った状態): Ctrl+3 の頼みの回数、「資料」の枠 ----
            var before3 = requests.Count;
            var applies3 = grid.ApplyShownCount;
            Press(Key.D3, ModifierKeys.Control);
            var baselineRequests = requests.Count - before3;
            // 直しの 1 回目 F5: スポットライトを切っているときは、アクティブなペインが替わっただけでは見せる表示を決め直さない (測り直しを起こさない)
            Isolation.Check(grid.ApplyShownCount == applies3,
                $"(F5) スポットライトを切った状態の Ctrl+3 で、見せる表示の決め直し (ApplyShown) は走らない ({applies3} → {grid.ApplyShownCount})");
            var baselineTarget = requests.Skip(before3).Select(r => r.List).LastOrDefault();
            Isolation.Check(main.ActivePane == est.Panes[2] && baselineRequests > 0 && ReferenceEquals(baselineTarget, ListOf(ViewOf(window, est.Panes[2])!)),
                $"元: スポットライトを切った状態の Ctrl+3 で、ペイン 3 の一覧へのフォーカスの頼みが {baselineRequests} 回");
            Press(Key.D1, ModifierKeys.Control);
            // 「会議」も 1 回表示しておく (下の「見積」のタブと同じ理由: 初めて表示したタブは、列の既定を作業場に書く)
            Switch(session, Group(Meeting));
            Switch(session, Group(Docs));
            var docsShown = Shown(window);
            var docsFrame = docsShown.Count == 1 ? FrameOf(grid, docsShown[0]) : Rect.Empty;
            Switch(session, est);
            // 「見積」のタブを 1 回ずつ表示しておく: 一覧は、タブを初めて表示したときに、列の既定 (View.Columns) を作業場に書く (スポットライトに依らない、今の動き)。
            // 主張 7 の作業場の比べが、その書き込みではなく、スポットライトの入り切りの違いを見るように
            foreach (var pane in est.Panes)
            {
                var first = pane.Tabs[0];
                foreach (var tab in pane.Tabs.Skip(1).Append(first).ToList())
                {
                    main.Guard(() => main.Service.ActivateTab(tab.Model));
                    Settle(session);
                }
            }
            Press(Key.D1, ModifierKeys.Control);

            // ペイン 4 の一覧を下へ送っておく (主張 7 で、戻ったあとの位置を比べる)
            var scroller4 = ScrollerOf(ListOf(ViewOf(window, est.Panes[3])!));
            scroller4?.ScrollToVerticalOffset(200);
            Ui.WaitFor(300);
            var offset4 = scroller4?.VerticalOffset ?? -1;
            Isolation.Check(offset4 > 0, $"準備: ペイン 4 の一覧を下へ送った (縦の位置 {offset4:0.#})");

            // ---- 主張 1: 入れる前 ----
            var cells = Cells(grid, est.Layout);
            var shown1 = Shown(window);
            var frames1 = est.Panes.Select(p => FrameOf(grid, ViewOf(window, p)!)).ToList();
            var loaded1 = Loaded(main);
            Isolation.Check(shown1.Count == 4 && frames1.Zip(cells).All(x => Near(x.First, x.Second)),
                $"(1) 入れる前: 見えている表示 {shown1.Count} 個、枠が分割の矩形の 4 つ ({string.Join(" ", frames1.Select(R))} / {string.Join(" ", cells.Select(R))})");
            Isolation.Check(loaded1.Count == 4, $"(1) 入れる前: 読み込んでいるタブ {loaded1.Count} 個 (期待 4)");
            var json1 = Normalized(main.Service.Workspace);
            var layoutKind1 = est.Model.Layout.Kind;
            var ratios1 = est.Model.Layout.Ratios.ToArray();

            // ---- 主張 2: Ctrl+Shift+Enter ----
            var savesBefore = saves;
            var handled = Spot();
            var active = main.ActivePane!;
            var activeView = ViewOf(window, active)!;
            var others = est.Panes.Where(p => !ReferenceEquals(p, active)).Select(p => ViewOf(window, p)).ToList();
            Isolation.Check(handled && main.IsSpotlight && main.Settings.Panes.Spotlight, $"(2) Ctrl+Shift+Enter で入る (処理 {handled}、IsSpotlight {main.IsSpotlight}、設定 {main.Settings.Panes.Spotlight})");
            Isolation.Check(Near(FrameOf(grid, activeView), Full(grid)), $"(2) アクティブなペインの表示の枠が全面 ({R(FrameOf(grid, activeView))} / {R(Full(grid))})");
            Isolation.Check(others.All(v => v is not null && ((FrameworkElement)System.Windows.Media.VisualTreeHelper.GetParent(v)).Visibility == Visibility.Collapsed),
                "(2) ほかの 3 つの表示は Collapsed");
            var thumbs = Thumbs(grid);
            Isolation.Check(thumbs.Count > 0 && thumbs.All(t => t.RenderSize.Width == 0 && t.RenderSize.Height == 0),
                $"(2) 分割線のつかみ {thumbs.Count} 本は、どれも大きさ 0 ({string.Join(" ", thumbs.Select(t => $"{t.RenderSize.Width:0.#}x{t.RenderSize.Height:0.#}"))})");
            var loaded2 = Loaded(main);
            var watches2 = main.Services!.Watcher.RequestedFolders.Count;
            Isolation.Check(loaded2.Count == 1 && ReferenceEquals(loaded2[0], active.ActiveTab),
                $"(2) 読み込んでいるタブは 1 つで、アクティブなペインのアクティブなタブ ({loaded2.Count} 個)");
            Isolation.Check(watches2 == 1, $"(2) 見張りの相手は 1 つ ({watches2})");
            Isolation.Check(saves - savesBefore == 1, $"(2) 保存の頼みが 1 回 ({saves - savesBefore})");
            Isolation.Check(est.Model.Layout.Kind == layoutKind1 && est.Model.Layout.Ratios.SequenceEqual(ratios1),
                "(2) GroupModel.Layout の種類と比率は、入れる前と同じ");

            // ---- 主張 3: Ctrl+3 ----
            var before = requests.Count;
            Press(Key.D3, ModifierKeys.Control);
            var p3 = est.Panes[2];
            var shown3 = Shown(window);
            var loaded3 = Loaded(main);
            var reqs3 = requests.Skip(before).ToList();
            Isolation.Check(ReferenceEquals(main.ActivePane, p3) && shown3.Count == 1 && ReferenceEquals(shown3[0].DataContext, p3) && Near(FrameOf(grid, shown3[0]), Full(grid)),
                $"(3) Ctrl+3: アクティブなペインがペイン 3 で、全面に出るのがペイン 3 の表示 (見えている {shown3.Count} 個)");
            Isolation.Check(loaded3.Count == 1 && ReferenceEquals(loaded3[0], p3.ActiveTab), $"(3) 読み込んでいるタブは、ペイン 3 のアクティブなタブだけ ({loaded3.Count} 個)");
            Isolation.Check(reqs3.Count > 0 && reqs3.All(r => ReferenceEquals(r.List, ListOf(ViewOf(window, p3)!))),
                $"(3) 一覧へのフォーカスの頼みの宛先が、ペイン 3 の一覧 ({string.Join(", ", reqs3.Select(r => r.Kind))})");
            Isolation.Check(reqs3.Count == baselineRequests, $"(3) 頼みの回数は、スポットライトを切った状態の Ctrl+3 と同じ ({reqs3.Count} / {baselineRequests})");

            // ---- 主張 4: F6、畳まれたペインのタブを ActivateTab ----
            Press(Key.F6, ModifierKeys.None);
            var p4 = est.Panes[3];
            var shown4 = Shown(window);
            Isolation.Check(ReferenceEquals(main.ActivePane, p4) && shown4.Count == 1 && ReferenceEquals(shown4[0].DataContext, p4),
                $"(4) F6: 次のペイン (4) が全面に出る (見えている {shown4.Count} 個)");
            var p2 = est.Panes[1];
            var p2Count = p2.Tabs.Count;
            var target = p2.Tabs[1];
            main.Guard(() => main.Service.ActivateTab(target.Model));
            Settle(session);
            var shown4b = Shown(window);
            Isolation.Check(ReferenceEquals(main.ActivePane, p2) && ReferenceEquals(p2.ActiveTab, target) && shown4b.Count == 1 && ReferenceEquals(shown4b[0].DataContext, p2)
                    && p2.Tabs.Count == p2Count,
                $"(4) ActivateTab (検索の窓の Enter と同じ入口) で、畳まれたペイン 2 が全面に出て、そのタブがアクティブ。タブの数は増えない ({p2.Tabs.Count} / {p2Count})");

            // ---- 主張 5: タブを別のペインへ移す ----
            var p1 = est.Panes[0];
            var moved = p2.ActiveTab!;
            var movedIndex = p2.Tabs.IndexOf(moved);
            p2.MoveTabToPane(moved, p1);
            Settle(session);
            var shown5 = Shown(window);
            Isolation.Check(ReferenceEquals(main.ActivePane, p1) && shown5.Count == 1 && ReferenceEquals(shown5[0].DataContext, p1),
                $"(5) アクティブなタブをペイン 1 へ移す: ペイン 1 が全面に出る (アクティブ ペイン {est.Panes.IndexOf(main.ActivePane!) + 1})");
            var inactive = p1.Tabs.First(t => !ReferenceEquals(t, p1.ActiveTab));
            var inactiveIndex = p1.Tabs.IndexOf(inactive);
            p1.MoveTabToPane(inactive, p3);
            Settle(session);
            var shown5b = Shown(window);
            Isolation.Check(ReferenceEquals(main.ActivePane, p1) && shown5b.Count == 1 && ReferenceEquals(shown5b[0].DataContext, p1),
                "(5) アクティブでないタブを移しても、見せるペイン (1) は変わらない");
            // 元へ戻す (主張 7 で作業場を比べる)
            p3.MoveTabToPane(inactive, p1, inactiveIndex);
            Settle(session);
            p1.MoveTabToPane(moved, p2, movedIndex);
            Settle(session);

            // ---- 主張 6: 親タブの切り替え ----
            var meet = Group(Meeting);
            Switch(session, meet);
            var shown6 = Shown(window);
            var loaded6 = Loaded(main);
            Isolation.Check(shown6.Count == 1 && ReferenceEquals(shown6[0].DataContext, meet.ActivePane) && loaded6.Count == 1 && Near(FrameOf(grid, shown6[0]), Full(grid)),
                $"(6) 「会議」へ: アクティブなペインだけが全面に見え ({shown6.Count} 個{(shown6.Count == 1 ? "、枠 " + R(FrameOf(grid, shown6[0])) : "")})、読み込んでいるタブは {loaded6.Count} 個");
            Switch(session, Group(Docs));
            var shown6b = Shown(window);
            Isolation.Check(shown6b.Count == 1 && Near(FrameOf(grid, shown6b[0]), Full(grid)) && Near(FrameOf(grid, shown6b[0]), docsFrame),
                $"(6) 「資料」へ: 1 つの表示が全面で、入れる前の「資料」の枠と同じ ({(shown6b.Count == 1 ? R(FrameOf(grid, shown6b[0])) : "-")} / {R(docsFrame)})");

            // ---- 主張 7: 「見積」に戻って切る ----
            Switch(session, est);
            Spot();
            var frames7 = est.Panes.Select(p => FrameOf(grid, ViewOf(window, p)!)).ToList();
            var loaded7 = Loaded(main);
            Isolation.Check(!main.IsSpotlight && Shown(window).Count == 4 && frames7.Zip(frames1).All(x => Near(x.First, x.Second)),
                $"(7) 切る: 4 つの表示の枠が、入れる前と同じ ({string.Join(" ", frames7.Select(R))})");
            Isolation.Check(loaded7.Count == 4, $"(7) 読み込んでいるタブが 4 ({loaded7.Count})");
            var json7 = Normalized(main.Service.Workspace);
            Isolation.Check(json7 == json1, "(7) 保存される作業場の JSON は、アクティブなペイン・タブの番号と「最後に使った時刻」のほかは、入れる前と同じ" +
                (json7 == json1 ? "" : $" (最初に違う所: {FirstDiff(json1, json7)})"));
            var offset7 = ScrollerOf(ListOf(ViewOf(window, p4)!))?.VerticalOffset ?? -1;
            Isolation.Check(Math.Abs(offset7 - offset4) < 0.5, $"(7) ペイン 4 の一覧の縦の位置が同じ ({offset4:0.#} → {offset7:0.#})");

            // ---- 主張 9: 名前の変更の欄、絞り込み欄 ----
            Spot();
            Press(Key.D1, ModifierKeys.Control);
            CheckRenameAndFilter(session, est, Press);

            // ---- 主張 10: 設定画面の行 ----
            CheckSettingsRow(context, session, Spot);

            // ---- 主張 11: 分割の変更 ----
            if (!main.IsSpotlight)
            {
                Spot();
            }
            Press(Key.D4, ModifierKeys.Control);
            est.ChangeLayout(SplitKind.Cols2);
            Settle(session);
            var shown11 = Shown(window);
            Isolation.Check(est.Panes.Count == 2 && shown11.Count == 1 && ReferenceEquals(shown11[0].DataContext, est.ActivePane) && ReferenceEquals(main.ActivePane, est.ActivePane),
                $"(11) ペイン 4 をアクティブにして左右 2 分割: 見えている表示はちょうど 1 つで、決まり直ったアクティブなペイン ({shown11.Count} 個、ペイン {est.Panes.Count} つ)");
            est.ChangeLayout(SplitKind.Grid2x2);
            Settle(session);
            var shown11b = Shown(window);
            Isolation.Check(est.Panes.Count == 4 && shown11b.Count == 1 && ReferenceEquals(shown11b[0].DataContext, est.ActivePane),
                $"(11) 2 × 2 へ戻す: ペイン 3・4 が戻り ({est.Panes.Count} つ)、見えている表示は 1 つのまま ({shown11b.Count})");

            // ---- 主張 13: 絵 (スポットライトと帯) ----
            Isolation.CheckOffScreen(window, "spotlight の絵の前");
            context.Shoot(window);

            // ---- 直しの 1 回目 F1: 分割線のドラッグの途中に入れる ----
            Spot();
            CheckDragDuringSpotlight(session, est, Spot);

            // ---- 直しの 1 回目 F3: 親タブの切り替えで、表示の Visibility が 2 回決まり直らない (残す組 3) ----
            main.Guard(() => main.Service.ActivatePane(Group(Meeting).Model.Panes[2]));
            Settle(session);
            main.Guard(() => main.Service.ActivatePane(est.Model.Panes[1]));
            Settle(session);
            Spot();
            CheckSwitchVisibility(session, Group(Meeting), est, $"残す組 {grid.MaxSets}");
            Spot();
        }
        finally
        {
            FileListView.HarnessFocusFallback = previousFallback;
        }
    }

    /// <summary>
    /// F1: スポットライトを切った状態で分割線のドラッグを始めて動かし (比率が変わることを対照に見る)、ドラッグの途中で入れ、もう 1 回動かす →
    /// 作業場の比率は入れた時点と同じで、LayoutChanged が増えない。終えて切る → 4 つの枠が、入れた時点の比率の枠。
    /// つかみのイベントを直接起こし、ポインターの位置は差し込み口 (<see cref="SplitGrid.PointerForHarness"/>) で渡す (合成入力・マウスの取り込みは使わない)。
    /// </summary>
    private static void CheckDragDuringSpotlight(Session session, GroupViewModel est, Func<bool> spot)
    {
        var window = session.Window;
        var main = session.Main;
        var grid = Grid(window);
        if (!Isolation.Check(!main.IsSpotlight && Thumbs(grid).Count > 0, "(F1) スポットライトを切った状態で、分割線のつかみがある"))
        {
            return;
        }
        var changes = 0;
        void OnChanged(object? sender, PaneLayout e) => changes++;
        grid.LayoutChanged += OnChanged;
        var pointer = new Point();
        grid.PointerForHarness = () => pointer;
        var thumb = Thumbs(grid)[0];
        try
        {
            var start = est.Model.Layout.Ratios.ToArray();
            var x = start[0] * grid.ActualWidth;
            pointer = new Point(x, 100);
            thumb.RaiseEvent(new DragStartedEventArgs(0, 0));
            pointer = new Point(x - 40, 100);
            thumb.RaiseEvent(new DragDeltaEventArgs(-40, 0));
            Ui.WaitFor(200);
            var atSpot = est.Model.Layout.Ratios.ToArray();
            Isolation.Check(changes >= 1 && !atSpot.SequenceEqual(start),
                $"(F1) 対照: 入れる前のドラッグは比率を変える (LayoutChanged {changes} 回、{string.Join("/", start)} → {string.Join("/", atSpot)})");
            spot();
            var changesAtSpot = changes;
            pointer = new Point(x - 120, 100);
            thumb.RaiseEvent(new DragDeltaEventArgs(-80, 0));
            Ui.WaitFor(200);
            var after = est.Model.Layout.Ratios.ToArray();
            Isolation.Check(main.IsSpotlight && after.SequenceEqual(atSpot) && changes == changesAtSpot,
                $"(F1) ドラッグの途中に入れて動かしても、比率は入れた時点のまま ({string.Join("/", atSpot)} → {string.Join("/", after)})、LayoutChanged は増えない ({changesAtSpot} → {changes})");
            thumb.RaiseEvent(new DragCompletedEventArgs(0, 0, false));
            // 入れたあと (つかみの当たりが 0 になる配置の前) に、新しく始まるドラッグも、比率を書かない。
            var freshChanges = changes;
            pointer = new Point(x, 100);
            thumb.RaiseEvent(new DragStartedEventArgs(0, 0));
            pointer = new Point(x - 60, 100);
            thumb.RaiseEvent(new DragDeltaEventArgs(-60, 0));
            Ui.WaitFor(200);
            var afterFresh = est.Model.Layout.Ratios.ToArray();
            thumb.RaiseEvent(new DragCompletedEventArgs(0, 0, false));
            Isolation.Check(main.IsSpotlight && afterFresh.SequenceEqual(atSpot) && changes == freshChanges,
                $"(F1) 入れたあとに新しく始めたドラッグも、比率は入れた時点のまま ({string.Join("/", atSpot)} → {string.Join("/", afterFresh)})、LayoutChanged は増えない ({freshChanges} → {changes})");
            spot();
            var frames = est.Panes.Select(p => FrameOf(grid, ViewOf(window, p)!)).ToList();
            var cells = Cells(grid, new PaneLayout { Kind = est.Model.Layout.Kind, Ratios = atSpot });
            Isolation.Check(!main.IsSpotlight && est.Model.Layout.Ratios.SequenceEqual(atSpot) && frames.Zip(cells).All(f => Near(f.First, f.Second)),
                $"(F1) 切る: 4 つの枠が、入れた時点の比率の枠 ({string.Join(" ", frames.Select(R))} / {string.Join(" ", cells.Select(R))})");
        }
        finally
        {
            grid.LayoutChanged -= OnChanged;
            grid.PointerForHarness = null;
        }
    }

    /// <summary>
    /// F3: スポットライトで、アクティブなペインが位置 0 でない親タブへ切り替え、戻る。切り替えの 1 回ごとに、並べるパネルの表示 (ContentPresenter) の
    /// Visibility が変わった回数を数える (数えるのはフックの中、主張は外)。どの表示も 0 回か 1 回。
    /// </summary>
    private static void CheckSwitchVisibility(Session session, GroupViewModel to, GroupViewModel back, string label)
    {
        var grid = Grid(session.Window);
        foreach (var target in new[] { to, back })
        {
            var position = target.Panes.IndexOf(target.ActivePane!) + 1;
            using var counter = new VisibilityCounter(grid);
            target.ActivateCommand.Execute(null);
            Settle(session);
            var shown = Shown(session.Window);
            Isolation.Check(session.Main.IsSpotlight && position > 1 && counter.Max <= 1 && shown.Count == 1 && ReferenceEquals(shown[0].DataContext, target.ActivePane),
                $"(F3) {label}: スポットライトで「{target.Name}」(アクティブなペイン {position}) へ切り替え: どの表示も Visibility の変化は 1 回まで ({counter.Describe()})");
        }
    }

    /// <summary>並べるパネルの子の表示ごとに、Visibility が変わった回数を数える (作った時点の子だけ。Dispose で外す)。</summary>
    private sealed class VisibilityCounter : IDisposable
    {
        private static readonly System.ComponentModel.DependencyPropertyDescriptor Descriptor =
            System.ComponentModel.DependencyPropertyDescriptor.FromProperty(UIElement.VisibilityProperty, typeof(UIElement));

        private readonly List<(ContentPresenter Presenter, EventHandler Handler)> _hooks = new();
        private readonly Dictionary<ContentPresenter, int> _counts = new();

        public VisibilityCounter(SplitGrid grid)
        {
            foreach (var presenter in grid.Children.OfType<ContentPresenter>())
            {
                _counts[presenter] = 0;
                EventHandler handler = (_, _) => _counts[presenter]++;
                Descriptor.AddValueChanged(presenter, handler);
                _hooks.Add((presenter, handler));
            }
        }

        public int Max => _counts.Values.DefaultIfEmpty(0).Max();

        /// <summary>変わった表示ごとに「中身のペインの番号 (親タブの中の位置):回数」。</summary>
        public string Describe() =>
            $"表示 {_counts.Count} 個、変わった物 [{string.Join(", ", _counts.Where(c => c.Value > 0).Select(c => $"{(c.Key.Content as PaneViewModel)?.Number.ToString() ?? "?"}:{c.Value}"))}]";

        public void Dispose()
        {
            foreach (var (presenter, handler) in _hooks)
            {
                Descriptor.RemoveValueChanged(presenter, handler);
            }
        }
    }

    /// <summary>主張 9: 名前の変更の欄を開いたまま Ctrl+2 → 欄が閉じる。絞り込みの文字を入れたまま Ctrl+2 → 例外なし、戻ると文字が残る。</summary>
    private static void CheckRenameAndFilter(Session session, GroupViewModel est, Func<Key, ModifierKeys, bool> press)
    {
        var window = session.Window;
        var p1 = est.Panes[0];
        var view = ListOf(ViewOf(window, p1)!);
        var list = p1.ActiveTab?.List;
        var item = list?.Items.FirstOrDefault();
        if (!Isolation.Check(ReferenceEquals(session.Main.ActivePane, p1) && list is not null && item is not null, "(9) ペイン 1 の一覧に項目がある"))
        {
            return;
        }
        var focused = new List<TextBox>();
        view.FocusRenameBoxOverride = focused.Add;
        try
        {
            list!.BeginRename(item);
            Ui.WaitFor(200);
            var editing = item!.IsEditing;
            press(Key.D2, ModifierKeys.Control);
            Isolation.Check(editing && !item.IsEditing && ReferenceEquals(session.Main.ActivePane, est.Panes[1]),
                $"(9) 名前の変更の欄を開いたまま Ctrl+2: 欄が閉じる (開いた {editing} → 編集中 {item.IsEditing})");
            press(Key.D1, ModifierKeys.Control);
            list.FilterText = "資料";
            Exception? error = null;
            try
            {
                press(Key.D2, ModifierKeys.Control);
                press(Key.D1, ModifierKeys.Control);
            }
#pragma warning disable CA1031 // 主張に使う
            catch (Exception ex)
            {
                error = ex;
            }
#pragma warning restore CA1031
            Isolation.Check(error is null && list.FilterText == "資料",
                $"(9) 絞り込みの文字を入れたまま Ctrl+2 → 戻る: 例外なし ({error?.GetType().Name ?? "なし"})、文字は残る (「{list.FilterText}」)");
        }
        finally
        {
            if (item!.IsEditing)
            {
                list!.CancelRename(item);
            }
            list!.FilterText = "";
            Ui.WaitFor(500);
            view.FocusRenameBoxOverride = null;
        }
    }

    /// <summary>主張 10: 設定画面 (窓は出さず ViewModel だけ) の行が、キーでの入り切りを追い、行で切るとスポットライトが切れる。</summary>
    private static void CheckSettingsRow(SceneContext context, Session session, Func<bool> spot)
    {
        var main = session.Main;
        var window = session.Window;
        var vm = new SettingsViewModel(main.Settings, new SettingsApplier(main.Settings, main, window, context.ThemeService, null), session.Saver, main,
            () => Keymap.Default, null, new SettingsActions());
        try
        {
            var row = vm.Categories.SelectMany(c => c.Items).OfType<ToggleItem>().SingleOrDefault(t => t.Label == SettingsLabel);
            if (!Isolation.Check(row is not null && row.Value == main.IsSpotlight, $"(10) 設定画面に行「{SettingsLabel}」があり、今の値 ({main.IsSpotlight}) を見せる"))
            {
                return;
            }
            spot();
            Isolation.Check(row!.Value == main.IsSpotlight && !main.IsSpotlight, $"(10) Ctrl+Shift+Enter で切ると、行の値が追う ({row.Value})");
            spot();
            Isolation.Check(row.Value && main.IsSpotlight, $"(10) もう一度入れると、行の値が追う ({row.Value})");
            row.Value = false;
            Settle(session);
            Isolation.Check(!main.IsSpotlight && Shown(window).Count == 4, $"(10) 設定画面の行で切る: 4 つの表示が見え ({Shown(window).Count})、IsSpotlight が false");
            var savedOff = Saved(session);
            spot();
            var savedOn = Saved(session);
            // 保存の口が書くはずだった写し (メモリの上の設定ではない) を読む: キーで入れる → 行で切る → キーで入れる の、それぞれのあと
            Isolation.Check(savedOff == false && savedOn == true && main.IsSpotlight && row.Value,
                $"(10) 保存された値は、最後の操作の値 (行で切ったあと {savedOff?.ToString() ?? "なし"}、キーで入れたあと {savedOn?.ToString() ?? "なし"})");
        }
        finally
        {
            vm.Detach();
        }
    }

    /// <summary>
    /// 待っている保存を書かせ (Flush。待ち時間の 500 ms がもう過ぎて書いていれば何もしない)、保存の口が最後に書いた写しの <c>panes.spotlight</c> を読む
    /// (一度も書かれていなければ null)。書き込みはワーカーで入るので、少し待つ。
    /// </summary>
    private static bool? Saved(Session session)
    {
        session.Saver.Flush();
        Ui.WaitUntil(() => !session.Saver.IsPending, 3_000);
        Ui.WaitFor(300);
        return session.Saved.Last?.Panes.Spotlight;
    }

    // ---- 主張 8 と 12: 設定が true で始める (残す組 1) ----

    private static void StartsInSpotlight(SceneContext context)
    {
        using var session = Open(context, s =>
        {
            s.Panes.Spotlight = true;
            s.Tabs.KeptGroups = 1;
        });
        if (session is null)
        {
            return;
        }
        var window = session.Window;
        var main = session.Main;
        var grid = Grid(window);
        var previousFallback = FileListView.HarnessFocusFallback;
        FileListView.HarnessFocusFallback = (_, _, _) => { };
        try
        {
            var shown = Shown(window);
            var loaded = Loaded(main);
            Isolation.Check(grid.MaxSets == 1 && main.IsSpotlight && shown.Count == 1 && Near(FrameOf(grid, shown[0]), Full(grid)) && loaded.Count == 1,
                $"(8) 設定が true で新しい主窓 (残す組 {grid.MaxSets}): 最初から 1 つの表示が全面 ({shown.Count} 個)、読み込むタブは {loaded.Count} 個");
            var est = main.Groups.Single(g => g.Name == Estimate);
            var meet = main.Groups.Single(g => g.Name == Meeting);
            var points = new List<string>();
            var ok = true;
            foreach (var group in new[] { meet, est })
            {
                group.ActivateCommand.Execute(null);
                // 切り替えの直後 (配置の前)、配置のあと、読み終わったあとの 3 つの時点で見る
                Check("直後");
                window.UpdateLayout();
                Check("配置のあと");
                Settle(session);
                Check("読み終わったあと");
                void Check(string when)
                {
                    var s = Shown(window);
                    var good = s.Count == 1 && ReferenceEquals(s[0].DataContext, main.ActiveGroup?.ActivePane) && ReferenceEquals(main.ActiveGroup, group);
                    ok &= good;
                    points.Add($"{group.Name}・{when} {s.Count}{(good ? "" : " 違う")}");
                }
            }
            Isolation.Check(ok, $"(12) 残す組 1 で「見積」→「会議」→「見積」: どの時点でも見えている表示はちょうど 1 つで、アクティブな親タブのアクティブなペイン ({string.Join(" / ", points)})");

            // F3 (残す組 1 = つなぎ替え): アクティブなペインが位置 0 でない親タブの間で切り替える
            main.Guard(() => main.Service.ActivatePane(meet.Model.Panes[2]));
            Settle(session);
            main.Guard(() => main.Service.ActivatePane(est.Model.Panes[1]));
            Settle(session);
            CheckSwitchVisibility(session, meet, est, $"残す組 {grid.MaxSets}");
        }
        finally
        {
            FileListView.HarnessFocusFallback = previousFallback;
        }
    }

    // ---- ペインの帯 (計画の Task 3。主張の番号は Task 3 の Step 1 の番号に「帯」を付ける) ----

    /// <summary>帯とカードの間 (DIP): 帯の下の端から PaneGrid の上の端まで = PaneGrid の上の余白 7。見える枠どうしの間は 8 で、ペインの間と同じ。</summary>
    private const double StripGap = 7;

    private const double StripHeight = 28;

    private static FrameworkElement? Strip(Window window) => window.FindName("PaneStrip") as FrameworkElement;

    /// <summary>帯の区画 (見た目の木の順 = 番号の順)。</summary>
    private static List<Button> Parts(FrameworkElement? strip) =>
        strip is null ? new List<Button>() : Probe.Descendants<Button>(strip).Where(b => b.Name == "Part").ToList();

    private static TextBlock PartText(Button part, string name) => Probe.Descendants<TextBlock>(part).First(t => t.Name == name);

    /// <summary>区画にアクティブの見せ方 (ペインの選択中のタブと同じ AccentTint の地と AccentRing の枠) が付いているか。</summary>
    private static bool IsLit(Window window, Button part) =>
        part.Template.FindName("Look", part) is Border look
        && ReferenceEquals(look.Background, window.FindResource(ThemeService.AccentTintKey))
        && ReferenceEquals(look.BorderBrush, window.FindResource(ThemeService.AccentRingKey));

    private static string PartsText(List<Button> parts) =>
        string.Join(" | ", parts.Select(p => $"{PartText(p, "PartNumber").Text} {PartText(p, "PartTitle").Text} {PartText(p, "PartCount").Text}"));

    /// <summary>区画の文字が、その位置のペインの番号・アクティブなタブの名前・タブの数か。</summary>
    private static bool PartsMatch(List<Button> parts, GroupViewModel group) =>
        parts.Count == group.Panes.Count && parts.Zip(group.Panes).All(x =>
            ReferenceEquals(x.First.DataContext, x.Second)
            && PartText(x.First, "PartNumber").Text == x.Second.Number.ToString(System.Globalization.CultureInfo.InvariantCulture)
            && PartText(x.First, "PartTitle").Text == (x.Second.ActiveTab?.Title ?? "")
            && PartText(x.First, "PartCount").Text == $"({x.Second.Tabs.Count})");

    /// <summary>アクティブの見せ方が付いている区画の位置 (0 始まり)。</summary>
    private static List<int> LitIndexes(Window window, List<Button> parts) => parts.Select((p, i) => (p, i)).Where(x => IsLit(window, x.p)).Select(x => x.i).ToList();

    /// <summary>区画を押す: 押下の処理 (ボタンのコマンド) を直接呼ぶ (合成入力は使わない)。</summary>
    private static void PressPart(Session session, Button part)
    {
        part.Command.Execute(part.CommandParameter);
        Settle(session);
    }

    private static void StripSteps(SceneContext context)
    {
        using var session = Open(context, withDrawings: true);
        if (session is null)
        {
            return;
        }
        var window = session.Window;
        var main = session.Main;
        var grid = Grid(window);
        var root = (FrameworkElement)window.Content;
        var previousFallback = FileListView.HarnessFocusFallback;
        FileListView.HarnessFocusFallback = (_, _, _) => { };
        GroupViewModel Group(string name) => main.Groups.Single(g => g.Name == name);
        Rect Bounds(FrameworkElement e) => e.TransformToAncestor(root).TransformBounds(new Rect(e.RenderSize));
        try
        {
            Settle(session);
            var est = Group(Estimate);
            var strip = Strip(window);

            // ---- 帯 1: 入れる前と、入れたあとの置き場所 ----
            var height0 = grid.ActualHeight;
            Isolation.Check(strip is not null && !strip.IsVisible && strip.ActualHeight == 0 && !main.ShowsPaneStrip,
                $"(帯 1) 入れる前: 帯は見えない ({(strip is null ? "帯が無い" : $"{strip.Visibility}、高さ {strip.ActualHeight:0.#}")})");
            main.ToggleSpotlight();
            Settle(session);
            if (!Isolation.Check(strip is not null && strip.IsVisible && main.ShowsPaneStrip,
                    $"(帯 1) 入れたあと: 帯が見える ({(strip is null ? "帯が無い" : strip.Visibility.ToString())}、ShowsPaneStrip {main.ShowsPaneStrip})"))
            {
                return;
            }
            var sb = Bounds(strip!);
            var gb = Bounds(grid);
            Isolation.Check(Math.Abs(sb.Height - StripHeight) < 0.5 && Math.Abs(sb.Left - gb.Left) < 0.5 && Math.Abs(sb.Right - gb.Right) < 0.5 && Math.Abs(gb.Top - sb.Bottom - StripGap) < 0.5,
                $"(帯 1) 帯 {R(sb)}: 高さ {StripHeight}、左右の端が PaneGrid {R(gb)} と同じ、PaneGrid の上の端との間 {gb.Top - sb.Bottom:0.#} (期待 {StripGap})");
            Isolation.Check(Math.Abs(grid.ActualHeight - (height0 - StripHeight - StripGap)) < 0.5,
                $"(帯 1) PaneGrid の高さが、帯と間の分だけ縮む ({height0:0.#} → {grid.ActualHeight:0.#}、期待 {height0 - StripHeight - StripGap:0.#})");

            // ---- 帯 2: 区画 4 つ、幅、文字、アクティブの見せ方 ----
            var parts = Parts(strip);
            var widths = parts.Select(p => Bounds(p).Width).ToList();
            Isolation.Check(parts.Count == 4 && widths.Max() - widths.Min() <= 1,
                $"(帯 2) 区画 {parts.Count} 個 (期待 4)、幅 [{string.Join(", ", widths.Select(w => w.ToString("0.#")))}] の差が 1 以内");
            Isolation.Check(PartsMatch(parts, est), $"(帯 2) 区画の文字が、番号・アクティブなタブの名前・タブの数 ({PartsText(parts)})");
            var active = est.Panes.IndexOf(main.ActivePane!);
            var lit = LitIndexes(window, parts);
            Isolation.Check(lit.Count == 1 && lit[0] == active, $"(帯 2) アクティブの見せ方は、アクティブなペイン {active + 1} の区画 1 つだけ ([{string.Join(", ", lit.Select(i => i + 1))}])");

            // ---- 帯 3: 区画 3 を押す、もう一度押す ----
            var p3 = est.Panes[2];
            PressPart(session, parts[2]);
            var shown3 = Shown(window);
            lit = LitIndexes(window, parts);
            Isolation.Check(ReferenceEquals(main.ActivePane, p3) && shown3.Count == 1 && ReferenceEquals(shown3[0].DataContext, p3) && lit.SequenceEqual(new[] { 2 }),
                $"(帯 3) 区画 3 を押す: アクティブなペインが 3 (今 {est.Panes.IndexOf(main.ActivePane!) + 1})、全面に出るのが 3 (見えている {shown3.Count} 個)、見せ方が区画 [{string.Join(", ", lit.Select(i => i + 1))}]");
            var changes = 0;
            void OnChanged() => changes++;
            main.Service.Changed += OnChanged;
            try
            {
                PressPart(session, parts[2]);
            }
            finally
            {
                main.Service.Changed -= OnChanged;
            }
            Isolation.Check(changes == 0 && ReferenceEquals(main.ActivePane, p3) && LitIndexes(window, parts).SequenceEqual(new[] { 2 }),
                $"(帯 3) アクティブな区画 3 をもう一度押す: 何も変わらない (Changed の知らせ {changes} 回)");

            // ---- 帯 4: ペイン 3 でタブを開く、切り替える ----
            var added = Path.Combine(SpotlightRoot(context), "見積_追加");
            Directory.CreateDirectory(added);
            var count3 = p3.Tabs.Count;
            main.Guard(() => main.Service.OpenTab(p3.Model, added));
            Settle(session);
            var part3 = Parts(strip)[2];
            Isolation.Check(PartText(part3, "PartCount").Text == $"({count3 + 1})" && PartText(part3, "PartTitle").Text == "見積_追加",
                $"(帯 4) ペイン 3 でタブを開く: 区画 3 が「{PartText(part3, "PartTitle").Text} {PartText(part3, "PartCount").Text}」(期待「見積_追加 ({count3 + 1})」)");
            var first3 = p3.Tabs[0];
            main.Guard(() => main.Service.ActivateTab(first3.Model));
            Settle(session);
            Isolation.Check(PartText(part3, "PartTitle").Text == first3.Title, $"(帯 4) タブを切り替える: 名前が追う (「{PartText(part3, "PartTitle").Text}」/「{first3.Title}」)");
            // 直しの 1 回目 M3: 別名で、アクティブなタブの名前 (Title の通知) が変わる → 区画の名前が追う。タブを閉じる → 数が 1 減る
            first3.Model.Alias = "見積_別名";
            main.Sync();
            Settle(session);
            Isolation.Check(first3.Title == "見積_別名" && PartText(part3, "PartTitle").Text == "見積_別名",
                $"(帯 4) アクティブなタブに別名を付ける: 区画 3 の名前が追う (「{PartText(part3, "PartTitle").Text}」/ Title「{first3.Title}」)");
            var addedTab = p3.Tabs.Single(t => t.Model.IntendedPath == added);
            main.Guard(() => main.Service.CloseTab(addedTab.Model));
            Settle(session);
            Isolation.Check(PartText(part3, "PartCount").Text == $"({count3})", $"(帯 4) 「見積_追加」を閉じる: 区画 3 の数が 1 減る ({PartText(part3, "PartCount").Text}、期待 ({count3}))");
            CheckEmptyPart(window, main);

            // ---- 帯 7: UI オートメーションの名前 ----
            var names = Parts(strip).Select(p => new System.Windows.Automation.Peers.ButtonAutomationPeer(p).GetName()).ToList();
            var expectedNames = est.Panes.Select(p => $"ペイン {p.Number}、{p.ActiveTab?.Title}、タブ {p.Tabs.Count} 個").ToList();
            Isolation.Check(names.SequenceEqual(expectedNames), $"(帯 7) UI オートメーションの名前 [{string.Join(" / ", names)}] (期待 [{string.Join(" / ", expectedNames)}])");

            // ---- 帯 8: 絵 (アクティブが中の区画 3、端の区画 4) ----
            Isolation.CheckOffScreen(window, "spotlight の帯の絵の前");
            context.Shoot(window, "strip-middle");
            PressPart(session, Parts(strip)[3]);
            context.Shoot(window, "strip-end");

            // ---- 帯 5: 親タブの切り替え、分割の変更 ----
            var meet = Group(Meeting);
            Switch(session, meet);
            parts = Parts(strip);
            Isolation.Check(strip!.IsVisible && PartsMatch(parts, meet), $"(帯 5) 「会議」へ: 区画の中身が「会議」のペイン ({PartsText(parts)})");
            Switch(session, Group(Docs));
            Isolation.Check(!strip.IsVisible && !main.ShowsPaneStrip && Math.Abs(grid.ActualHeight - height0) < 0.5,
                $"(帯 5) 「資料」(1 ペイン) へ: 帯は見えず ({strip.Visibility})、PaneGrid の高さが入れる前と同じ ({grid.ActualHeight:0.#} / {height0:0.#})");
            Switch(session, est);
            est.ChangeLayout(SplitKind.Cols2);
            Settle(session);
            parts = Parts(strip);
            Isolation.Check(strip.IsVisible && parts.Count == 2 && PartsMatch(parts, est), $"(帯 5) スポットライトで左右 2 分割: 区画が 2 つ ({PartsText(parts)})");
            est.ChangeLayout(SplitKind.Grid2x2);
            Settle(session);

            // ---- 帯 6: 6 ペインと長い名前を、狭い主窓で ----
            CheckNarrow(context, session, Group(Drawings), Bounds);
        }
        finally
        {
            FileListView.HarnessFocusFallback = previousFallback;
        }
    }

    /// <summary>
    /// 直しの 1 回目 M2: タブが 0 個のペインの区画は、名前が空で「(0)」(設計書 5.4)。作業場はペインを空にしない (閉じると PC のタブを開く) ので、
    /// 帯と同じ区画のテンプレート (<c>PaneStripPartTemplate</c>) を、窓の外のタブの無いペインの ViewModel で組み立てて読む。
    /// </summary>
    private static void CheckEmptyPart(Window window, MainViewModel main)
    {
        var template = (DataTemplate)((FrameworkElement)window.FindName("PaneArea")!).FindResource("PaneStripPartTemplate");
        var pane = new PaneViewModel(main, new PaneModel { Id = Guid.NewGuid(), Tabs = new List<TabModel>() });
        var presenter = new ContentPresenter { Content = pane, ContentTemplate = template };
        presenter.Measure(new Size(200, StripHeight));
        presenter.Arrange(new Rect(0, 0, 200, StripHeight));
        var part = Probe.Descendants<Button>(presenter).FirstOrDefault(b => b.Name == "Part");
        Isolation.Check(part is not null && pane.Tabs.Count == 0 && PartText(part, "PartTitle").Text == "" && PartText(part, "PartCount").Text == "(0)",
            $"(帯 4) タブが 0 個のペインの区画: 名前が空で「(0)」({(part is null ? "区画が無い" : $"「{PartText(part, "PartTitle").Text}」「{PartText(part, "PartCount").Text}」")})");
    }

    /// <summary>
    /// 帯 6 (Review Focus 5): 「図面」(2 行 × 3 列。ペイン 3 は全角 40 文字の名前) を、主窓の幅を最小 (MinWidth) にして見る。
    /// 区画が 6 つ、どの区画も帯の中、長い名前は切れていて、番号と「(数)」は切れていない。絵は 6 区画 (広い窓)。
    /// 左ペインを隠した最小の窓 (帯 約 466) で全部を主張する。左ペインを出した最小の窓 (帯 約 209、区画 約 31) では「(数)」が区画に入りきらない
    /// (分かっている限界。設計書 11 章)。そこでは、区画 6 つ・はみ出さない・番号が枠の内側、を主張し、「(数)」の切れは info で出す (名前は幅 0 なので見ない)。
    /// </summary>
    private static void CheckNarrow(SceneContext context, Session session, GroupViewModel drawings, Func<FrameworkElement, Rect> bounds)
    {
        var window = session.Window;
        Switch(session, drawings);
        context.Shoot(window, "strip-six");
        var width = window.Width;
        window.Width = window.MinWidth;
        window.UpdateLayout();
        Settle(session);
        try
        {
            CheckNarrowParts(session, bounds, "左ペインあり", numbersMustFit: false);
            session.Main.Tree.RequestToggle();
            Settle(session);
            CheckNarrowParts(session, bounds, "左ペインなし", numbersMustFit: true);
            session.Main.Tree.RequestToggle();
            Settle(session);
        }
        finally
        {
            window.Width = width;
            window.UpdateLayout();
            Settle(session);
        }
    }

    private static void CheckNarrowParts(Session session, Func<FrameworkElement, Rect> bounds, string label, bool numbersMustFit)
    {
        var window = session.Window;
        var strip = Strip(window)!;
        var parts = Parts(strip);
        var sb = bounds(strip);
        var outside = parts.Where(p => bounds(p).Right > sb.Right + 0.5 || bounds(p).Left < sb.Left - 0.5).Count();
        Isolation.Check(parts.Count == 6 && outside == 0,
            $"(帯 6) {label}、主窓の幅 {window.ActualWidth:0.#} (最小): 区画 {parts.Count} 個 (期待 6)、帯 {R(sb)} からはみ出す区画 {outside} 個 ([{string.Join(" ", parts.Select(p => R(bounds(p))))}])");
        if (parts.Count != 6)
        {
            return;
        }
        static double Wanted(TextBlock t)
        {
            var copy = new TextBlock { Text = t.Text, FontSize = t.FontSize, FontFamily = t.FontFamily, FontWeight = t.FontWeight };
            copy.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return copy.DesiredSize.Width;
        }
        if (numbersMustFit)
        {
            // 左ペインを出した側では、名前の列の幅が 0 になり「切れている」が中身の無いまま通るので、こちら (名前が見えている幅) だけで見る
            var title = PartText(parts[2], "PartTitle");
            Isolation.Check(title.Text == LongName && title.ActualWidth > 0 && title.ActualWidth < Wanted(title),
                $"(帯 6) {label}: 長い名前の区画 3 の文字が切れている (実際の幅 {title.ActualWidth:0.#} < 望む幅 {Wanted(title):0.#})");
        }
        // 切れていない = 望む幅のまま描かれ、区画の枠 (Look の内側、枠の 1 px の内) に収まっている (Grid の Auto の列は、狭いと枠の外へはみ出して切られる)
        List<string> Clipped(string name) => parts.Select(p => (Part: p, Text: PartText(p, name)))
            .Where(x => x.Text.ActualWidth + 0.5 < Wanted(x.Text)
                || bounds(x.Text).Left < bounds((FrameworkElement)x.Part.Template.FindName("Look", x.Part)).Left + 1 - 0.5
                || bounds(x.Text).Right > bounds((FrameworkElement)x.Part.Template.FindName("Look", x.Part)).Right - 1 + 0.5)
            .Select(x => $"{x.Text.Text} {R(bounds(x.Text))} / 区画の枠 {R(bounds((FrameworkElement)x.Part.Template.FindName("Look", x.Part)))}")
            .ToList();
        var numbers = Clipped("PartNumber");
        Isolation.Check(numbers.Count == 0, $"(帯 6) {label}: 番号の文字は、どの区画でも区画の枠の内側に全部収まっている (切れた物 [{string.Join(", ", numbers)}])");
        var counts = Clipped("PartCount");
        if (numbersMustFit)
        {
            Isolation.Check(counts.Count == 0, $"(帯 6) {label}: 「(数)」は、どの区画でも切れていない (切れた物 [{string.Join(", ", counts)}])");
        }
        else
        {
            Console.WriteLine($"  info (帯 6) {label}: 「(数)」が区画に入りきらない物 {counts.Count} 個。分かっている限界 (設計書 11 章: 6 区画 × 主窓の最小幅 × 左ペインあり) [{string.Join(", ", counts)}]");
        }
    }

    // ---- 作業場の比べ ----

    /// <summary>アクティブなペイン・タブの番号と「最後に使った時刻」を消した、保存される作業場の JSON。</summary>
    private static string Normalized(Workspace workspace)
    {
        var copy = WorkspaceJson.Deserialize(WorkspaceJson.Serialize(workspace));
        foreach (var g in copy.Groups)
        {
            g.ActivePaneIndex = 0;
            foreach (var p in g.Panes.Concat(g.HiddenPanes ?? new List<PaneModel>()))
            {
                p.ActiveTabIndex = 0;
                foreach (var t in p.Tabs)
                {
                    t.LastActivated = default;
                }
            }
        }
        return WorkspaceJson.Serialize(copy);
    }

    private static string FirstDiff(string a, string b)
    {
        var i = 0;
        while (i < a.Length && i < b.Length && a[i] == b[i])
        {
            i++;
        }
        string Around(string s) => s.Substring(Math.Max(0, i - 60), Math.Min(140, s.Length - Math.Max(0, i - 60)));
        return $"{i} 文字目。前「{Around(a)}」、後「{Around(b)}」";
    }

    // ---- 速さ (Step 7) ----

    private const int MeasureTabs = 365;

    /// <summary>
    /// 親タブ 8 × ペイン 4 × タブ 365 の作業場で、スポットライトを入れ、<see cref="TndFinder.Core.Workspaces.WorkspaceService.ActivatePane"/> から、新しいペインの一覧が
    /// 控え (または読み終わり) を出して配置が済むまでを測る。(i) 初めて見せるペイン (表示を作る) 3 つ、(ii) 2 回目以降 5 回。予算 (ii) 100 ms は主張にせず、超えたら WARN。
    /// 各ペインのアクティブなタブだけが本物のフォルダー (読みに行く)。ほかのタブは架空のパスで、アクティブにしない。
    /// </summary>
    private static void Measure(SceneContext context)
    {
        var real = Path.Combine(Path.GetDirectoryName(context.Fixture.Root)!, "spotlight-365");
        Directory.CreateDirectory(real);
        if (Directory.GetFiles(real).Length == 0)
        {
            for (var f = 0; f < 30; f++)
            {
                File.WriteAllBytes(Path.Combine(real, $"見積_{f + 1:00}.txt"), new byte[64]);
            }
        }
        using var session = Session.Open(context.Fixture, context.Log, context.Theme, workspace: now => BigWorkspace(real, now), perfEnabled: true);
        if (session is null)
        {
            return;
        }
        var window = session.Window;
        var main = session.Main;
        var previousFallback = FileListView.HarnessFocusFallback;
        FileListView.HarnessFocusFallback = (_, _, _) => { };
        var keys = new KeyBindingService(Keymap.Default, Registry());
        keys.Attach(window, main);
        try
        {
            var tabs = main.Groups.SelectMany(g => g.AllPanes).Sum(p => p.Tabs.Count);
            if (!Isolation.Check(tabs == MeasureTabs, $"(測り) 作業場のタブは {tabs} 個 (期待 {MeasureTabs})"))
            {
                return;
            }
            main.ToggleSpotlight();
            Settle(session);
            var group = main.ActiveGroup!;
            var sw = new System.Diagnostics.Stopwatch();
            (double Sync, double Ready) Time(PaneViewModel pane)
            {
                sw.Restart();
                main.Guard(() => main.Service.ActivatePane(pane.Model));
                window.UpdateLayout();
                var sync = sw.Elapsed.TotalMilliseconds;
                Ui.WaitUntil(() => pane.ActiveTab is { } t && t.Status is not (ListingStatus.Empty or ListingStatus.Loading), 10_000);
                var ready = sw.Elapsed.TotalMilliseconds;
                Ui.WaitFor(300);
                return (sync, ready);
            }
            var first = new List<(double Sync, double Ready)>();
            for (var i = 1; i <= 3; i++)
            {
                first.Add(Time(group.Panes[i]));
            }
            var again = new List<(double Sync, double Ready)>();
            foreach (var i in new[] { 0, 1, 2, 3, 0 })
            {
                again.Add(Time(group.Panes[i]));
            }
            Isolation.Check(Shown(window).Count == 1, $"(測り) 測りのあとも見えている表示は 1 つ ({Shown(window).Count})");
            static double Median(IEnumerable<double> v)
            {
                var list = v.Order().ToList();
                return list[list.Count / 2];
            }
            string Line(string key, List<(double Sync, double Ready)> values) =>
                $"  measure spotlight {key,-8} tabs={MeasureTabs} sync median={Median(values.Select(v => v.Sync)):0.0} ms [{string.Join(", ", values.Select(v => v.Sync.ToString("0.0")))}]" +
                $"  ready median={Median(values.Select(v => v.Ready)):0.0} ms [{string.Join(", ", values.Select(v => v.Ready.ToString("0.0")))}]";
            Console.WriteLine(Line("first", first));
            Console.WriteLine(Line("again", again));
            if (Median(again.Select(v => v.Ready)) > 100)
            {
                Isolation.Warn($"(測り) 2 回目以降のペインの切り替えの中央の値が 100 ms を超えた ({Median(again.Select(v => v.Ready)):0.0} ms)");
            }
            main.ToggleSpotlight();
            Settle(session);
            Isolation.CheckOffScreen(window, "spotlight の測りの終わり");
        }
        finally
        {
            FileListView.HarnessFocusFallback = previousFallback;
        }
    }

    private static Workspace BigWorkspace(string real, DateTimeOffset now)
    {
        const int groups = 8;
        const int panes = 4;
        TabModel Tab(string path) => new() { Id = Guid.NewGuid(), IntendedPath = path, History = new List<string> { path }, HistoryIndex = 0, LastActivated = now.AddDays(-1) };
        var tabs = new List<TabModel>[groups * panes];
        for (var i = 0; i < tabs.Length; i++)
        {
            tabs[i] = new List<TabModel> { Tab(real) };
        }
        for (var n = tabs.Length + 1; n <= MeasureTabs; n++)
        {
            tabs[n % tabs.Length].Add(Tab($@"K:\業務\第{n % 12 + 1}課\{2015 + n % 12}年度_見積_{n}"));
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
}
