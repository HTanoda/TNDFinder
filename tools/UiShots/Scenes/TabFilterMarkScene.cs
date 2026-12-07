using System.Windows;
using System.Windows.Controls;
using TndFinder.App;
using TndFinder.App.Controls;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Layout;
using TndFinder.Core.Model;
using static UiShots.Scenes.GroupViewsChecks;
using static UiShots.Scenes.PaneChecks;

namespace UiShots.Scenes;

/// <summary>
/// tab-filter-mark (R09 Task 6、設計書 2026-12-03 の 5.5・8 章の 9): 絞り込みが効いているタブに出す小さい漏斗の印 (FilterGlyph)。自分の窓を開く。
/// 作業場 (確認用のフォルダーだけ): 左右 2 分割。左 A = [ピン + ロック(04_写真)、01_総務 (アクティブ)、03_会議資料、アーカイブ (保存して在る絞り込み「議事」。1 回も表示しない)]、
/// 右 B = [20261106_【ABC】見積、02_文書]。
/// 主張: (1) 入れる・消す (保存の前でも)・空白だけ、(2) 別のフォルダーへ移ると消える、(3) 背後のタブ・アクティブでないペインのタブ、
/// (4) 1 回も表示していないタブ (一覧は null のまま)、(5) ロックとの並び・大きさ・色と絵、(6) 折り返し・あふれの境目の幅 (場面の中で測って決める)、
/// (7) 設定「ペインごとのアドレス欄も出す」がオフの窓でも同じ。フォーカス・合成入力・本物のツールチップ・メニューは使わない (ツールチップは値を読むだけ)。
/// </summary>
internal sealed class TabFilterMarkScene : IScene
{
    private const string Estimate = "見積";
    private const string Minutes = "議事";

    public string Name => "tab-filter-mark";

    public void Run(SceneContext context)
    {
        var previousFallback = FileListView.HarnessFocusFallback;
        var previousSeam = FocusSeam.Fallback;
        FileListView.HarnessFocusFallback = (_, _, _) => { };
        FocusSeam.Fallback = (_, _) => { };
        try
        {
            foreach (var addressRows in new[] { true, false })
            {
                using var session = Session.Open(context.Fixture, context.Log, context.Theme, workspace: now => Workspace(context, now),
                    configure: s =>
                    {
                        s.Features.PaneAddressRows = addressRows;
                        s.Tabs.ShowIcons = true;
                    });
                if (session is null)
                {
                    return;
                }
                var rig = new Rig(context, session, addressRows ? "" : "[ペインの行オフ] ");
                Isolation.Check(session.Main.Settings.Features.PaneAddressRows == addressRows, $"{rig.Label}設定「ペインごとのアドレス欄も出す」を {(addressRows ? "オン" : "オフ")} にして窓を作った");
                rig.Settle();
                Step(rig.Label + "(1) 入れる・消す", rig.CheckTyping);
                Step(rig.Label + "(4) 1 回も表示していないタブ", rig.CheckNeverShown);
                if (!addressRows)
                {
                    // 主張 7: 設定オフでも、同じ印が出る (まとまり 1・4 を、ペインの行の無い窓でも)。背後のタブも見る
                    Step(rig.Label + "(3) 背後のタブ", rig.CheckLeftBehind);
                    Isolation.CheckOffScreen(session.Window, "tab-filter-mark (オフ) の終わり");
                    continue;
                }
                Step("(3) 背後のタブ・アクティブでないペインのタブ", rig.CheckLeftBehind);
                Step("(5) 並びと絵", rig.CheckLookAndShoot);
                Step("(2) 別のフォルダーへ移る", rig.CheckNavigate);
                Step("(6) 境目の幅", rig.CheckBoundary);
                Isolation.CheckOffScreen(session.Window, "tab-filter-mark の終わり");
            }
        }
        finally
        {
            FileListView.HarnessFocusFallback = previousFallback;
            FocusSeam.Fallback = previousSeam;
        }
    }

    /// <summary>主張のまとまり 1 つ。例外は、そのまとまりの FAIL にして、次へ進む。</summary>
    private static void Step(string label, Action check)
    {
        try
        {
            check();
        }
        catch (Exception ex)
        {
            Isolation.Check(false, $"{label}: 例外 {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static Workspace Workspace(SceneContext context, DateTimeOffset now)
    {
        var fx = context.Fixture;
        TabModel Tab(string folder, bool pinned = false, bool locked = false, string? filter = null) => new()
        {
            Id = Guid.NewGuid(),
            IntendedPath = Path.Combine(fx.Root, folder),
            History = new List<string> { Path.Combine(fx.Root, folder) },
            HistoryIndex = 0,
            LastActivated = now,
            Pinned = pinned,
            Locked = locked,
            View = new ViewSettings { Filter = filter },
        };
        PaneModel Pane(int active, params TabModel[] tabs) => new() { Id = Guid.NewGuid(), Tabs = tabs.ToList(), ActiveTabIndex = active };
        var group = new GroupModel
        {
            Id = Guid.NewGuid(),
            Name = "絞り込みの印",
            Layout = PaneLayout.Default(SplitKind.Cols2),
            Panes = new List<PaneModel>
            {
                Pane(1, Tab("04_写真", pinned: true, locked: true), Tab("01_総務"), Tab("03_会議資料"), Tab("アーカイブ", filter: Minutes)),
                Pane(0, Tab("20261106_【ABC】見積"), Tab("02_文書")),
            },
        };
        return new Workspace { Groups = new List<GroupModel> { group }, Favorites = new List<Favorite>() };
    }

    private sealed class Rig
    {
        private readonly SceneContext _context;
        private readonly Session _session;
        private readonly MainViewModel _main;
        private readonly TndFinder.Core.Workspaces.WorkspaceService _service;
        private readonly PaneViewModel _paneA;
        private readonly PaneViewModel _paneB;
        private readonly TabViewModel _locked;
        private readonly TabViewModel _a1;
        private readonly TabViewModel _a2;
        private readonly TabViewModel _hidden;
        private readonly TabViewModel _b1;
        private readonly TabViewModel _b2;

        public Rig(SceneContext context, Session session, string label)
        {
            _context = context;
            _session = session;
            Label = label;
            _main = session.Main;
            _service = _main.Service;
            var group = _main.ActiveGroup!;
            _paneA = group.Panes[0];
            _paneB = group.Panes[1];
            (_locked, _a1, _a2, _hidden) = (_paneA.Tabs[0], _paneA.Tabs[1], _paneA.Tabs[2], _paneA.Tabs[3]);
            (_b1, _b2) = (_paneB.Tabs[0], _paneB.Tabs[1]);
        }

        public string Label { get; }

        private TabStrip StripA => StripOf(ViewOf(_session.Window, _paneA)!);

        private TabStrip StripB => StripOf(ViewOf(_session.Window, _paneB)!);

        private static TabStrip StripOfPane(Window window, PaneViewModel pane) => StripOf(ViewOf(window, pane)!);

        public void Settle()
        {
            Ui.WaitUntil(() => Session.VisibleTabsSettled(_main), 10_000);
            Ui.Pump();
        }

        private TextBlock Glyph(PaneViewModel pane, TabViewModel tab) =>
            Part<TextBlock>(RootOf(StripOfPane(_session.Window, pane), tab), "FilterGlyph");

        private bool Shown(PaneViewModel pane, TabViewModel tab) => Glyph(pane, tab).Visibility == Visibility.Visible;

        /// <summary>タブをアクティブにして (表示して一覧を作らせ)、絞り込みの文字を入れる。入れたあとの切り替えは、呼ぶ側。</summary>
        private void SetFilter(PaneViewModel pane, TabViewModel tab, string text)
        {
            _service.ActivateTab(tab.Model);
            Settle();
            tab.List!.FilterText = text;
            Ui.Pump();
        }

        // ---- 主張 1 ----

        public void CheckTyping()
        {
            var list = _a1.List;
            if (!Isolation.Check(list is not null && _paneA.ActiveTab == _a1, $"{Label}(1) 始め: 01_総務はアクティブで、一覧がある"))
            {
                return;
            }
            Isolation.Check(!Shown(_paneA, _a1), $"{Label}(1) 絞り込みが無いうちは、印が出ていない");
            list!.FilterText = Estimate;
            Ui.Pump();
            var glyph = Glyph(_paneA, _a1);
            Isolation.Check(glyph.Visibility == Visibility.Visible && Equals(glyph.ToolTip, "絞り込み中"),
                $"{Label}(1) 「{Estimate}」を入れる: 印が見える ({glyph.Visibility})、ツールチップは「絞り込み中」({glyph.ToolTip})");
            // 保存 (400 ms の待ち) が済んでから、消して、保存の前に見る
            var saved = Ui.WaitUntil(() => _a1.Model.View?.Filter == Estimate, 3_000);
            list.FilterText = "";
            Ui.Pump();
            var stillSaved = _a1.Model.View?.Filter == Estimate;
            Isolation.Check(saved && stillSaved && !Shown(_paneA, _a1),
                $"{Label}(1) 消した直後 (保存の前: 保存して在る文字 「{_a1.Model.View?.Filter}」) でも、印は消える ({glyph.Visibility})");
            list.FilterText = "   ";
            Ui.Pump();
            Isolation.Check(!Shown(_paneA, _a1), $"{Label}(1) 空白だけでは、印は出ない ({glyph.Visibility})");
            list.FilterText = "";
            Ui.WaitUntil(() => string.IsNullOrEmpty(_a1.Model.View?.Filter), 3_000);
        }

        // ---- 主張 4 ----

        public void CheckNeverShown()
        {
            var before = _hidden.List is null;
            Isolation.Check(before && _hidden.Model.View?.Filter == Minutes && Shown(_paneA, _hidden),
                $"{Label}(4) 1 回も表示していないタブ (一覧は {(before ? "null" : "ある")}。保存して在る絞り込み 「{_hidden.Model.View?.Filter}」): 印が出ている ({Glyph(_paneA, _hidden).Visibility})");
            Isolation.Check(_hidden.List is null && Equals(Glyph(_paneA, _hidden).ToolTip, "絞り込み中"), $"{Label}(4) 印を見ただけでは、一覧を作らない (一覧 {(_hidden.List is null ? "null" : "ある")})");
        }

        // ---- 主張 3 ----

        public void CheckLeftBehind()
        {
            try
            {
                _service.ActivatePane(_paneA.Model);
                _service.ActivateTab(_a1.Model);
                SetFilter(_paneA, _a2, Estimate);
                _service.ActivateTab(_a1.Model);
                Settle();
                Isolation.Check(_paneA.ActiveTab == _a1 && Shown(_paneA, _a2) && !Shown(_paneA, _a1),
                    $"{Label}(3) 同じペインの背後のタブ (03_会議資料): 離れても印が出たまま ({Glyph(_paneA, _a2).Visibility})、アクティブな 01_総務には出ていない");

                _service.ActivatePane(_paneB.Model);
                SetFilter(_paneB, _b1, Estimate);
                _service.ActivatePane(_paneA.Model);
                Settle();
                Isolation.Check(_paneA.IsActive && !_paneB.IsActive && Shown(_paneB, _b1),
                    $"{Label}(3) アクティブでないペイン (右) のアクティブなタブ: 印が出たまま ({Glyph(_paneB, _b1).Visibility})");
            }
            finally
            {
                _a2.List!.FilterText = "";
                _b1.List!.FilterText = "";
                Ui.Pump();
                _service.ActivateTab(_a1.Model);
                Settle();
            }
        }

        // ---- 主張 5 ----

        public void CheckLookAndShoot()
        {
            _service.ActivatePane(_paneA.Model);
            SetFilter(_paneA, _locked, Estimate);
            SetFilter(_paneA, _a1, Estimate);
            Ui.WaitFor(200);
            var strip = StripA;
            var tab = RootOf(strip, _locked);
            var pin = Part<TextBlock>(tab, "PinGlyph");
            var lockGlyph = Part<Grid>(tab, "LockGlyph");
            var glyph = Part<TextBlock>(tab, "FilterGlyph");
            var icon = Part<Image>(tab, "Icon");
            var title = Part<TextBlock>(tab, "TitleText");
            double X(FrameworkElement e) => e.TransformToAncestor(tab).Transform(new Point(0, 0)).X;
            var shown = pin.Visibility == Visibility.Visible && lockGlyph.Visibility == Visibility.Visible && glyph.Visibility == Visibility.Visible && icon.Visibility == Visibility.Visible;
            Isolation.Check(shown && X(pin) < X(lockGlyph) && X(lockGlyph) < X(glyph) && X(glyph) < X(icon) && X(icon) < X(title),
                $"(5) ピン + ロック + 絞り込み中: 並びは ピン → ロック → 絞り込み → アイコン → 題 (x: {X(pin):0.#} {X(lockGlyph):0.#} {X(glyph):0.#} {X(icon):0.#} {X(title):0.#}、全部見える {shown})");
            Isolation.Check(glyph.FontSize == 12 && glyph.Text == char.ConvertFromUtf32(0xE71C) && Is(glyph.Foreground, "Tnd.Text2") && glyph.Margin == new Thickness(0, 0, 4, 0),
                $"(5) 印は 12・漏斗 (U+E71C)・Tnd.Text2・右に 4 (ロックの印は {lockGlyph.ActualWidth:0.#} × {lockGlyph.ActualHeight:0.#}、右に {lockGlyph.Margin.Right}。印の大きさ {glyph.ActualWidth:0.#} × {glyph.ActualHeight:0.#}、色 {Describe(glyph.Foreground)})");
            var active = RootOf(strip, _a1);
            Isolation.Check(Is(Part<TextBlock>(active, "TitleText").Foreground, "Tnd.Text1") && !Is(Part<TextBlock>(active, "FilterGlyph").Foreground, "Tnd.Text1"),
                "(5) アクティブなタブの題 (Text1) より、印は薄い (Text2)");
            // 絵: タブの列 (左ペイン) を 3 倍で
            var window = _session.Window;
            var root = (FrameworkElement)window.Content;
            var bounds = strip.TransformToAncestor(root).TransformBounds(new Rect(strip.RenderSize));
            const double zoom = 3;
            if (Isolation.CheckOffScreen(window, "tab-filter-mark の絵を書く前"))
            {
                Ui.Pump();
                var bmp = Ui.RenderWindowContent(window, zoom);
                var crop = new System.Windows.Media.Imaging.CroppedBitmap(bmp, new Int32Rect((int)Math.Round(bounds.X * zoom), (int)Math.Round(bounds.Y * zoom),
                    (int)Math.Round(bounds.Width * zoom), (int)Math.Round(bounds.Height * zoom)));
                _context.WriteImage(crop, "tabs");
            }
            SetFilter(_paneA, _a1, "");
            SetFilter(_paneA, _locked, "");
            _service.ActivateTab(_a1.Model);
            Settle();
        }

        // ---- 主張 2 ----

        public void CheckNavigate()
        {
            _service.ActivatePane(_paneA.Model);
            _service.ActivateTab(_a1.Model);
            Settle();
            _a1.List!.FilterText = Estimate;
            Ui.Pump();
            var before = Shown(_paneA, _a1);
            _service.Navigate(_a1.Model, _context.Fixture.Documents);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(_main) && _a1.List!.FilterText == "", 10_000);
            Settle();
            Isolation.Check(before && _a1.List!.FilterText == "" && !Shown(_paneA, _a1),
                $"(2) 絞り込みを入れたまま別のフォルダーへ移る: 入れた時は印が出て ({before})、移ると一覧の文字が空になり ({_a1.List!.FilterText.Length} 文字)、印が消える ({Glyph(_paneA, _a1).Visibility})");
        }

        // ---- 主張 6 ----

        /// <summary>
        /// 右ペインのタブの列の幅を変えて、印が付くと折り返し (行の数 1 → 2) とあふれ (「他 N ▾」の N 0 → 1 以上) が変わる幅を、場面の中で測って決める。
        /// 印が無いときに 1 行 (あふれ 0) に収まるいちばん狭い幅を二分探索で探し、その幅で印を付ける (幅は最後に外す)。
        /// </summary>
        public void CheckBoundary()
        {
            _service.ActivatePane(_paneB.Model);
            _service.ActivateTab(_b1.Model);
            Settle();
            var strip = StripB;
            var full = Math.Floor(strip.ActualWidth);
            var settings = _paneB.Settings.Tabs;
            var maxRows = settings.MaxRows;
            try
            {
                // 折り返し (行の数)
                int Rows() => RowCount(strip);
                var narrow = Narrowest(strip, full, () => Rows() == 1);
                SetWidth(strip, narrow);
                var rowsPlain = Rows();
                var rowsBelow = SetWidth(strip, narrow - 1) ? Rows() : -1;
                SetWidth(strip, narrow);
                SetFilter(_paneB, _b1, Estimate);
                SetWidth(strip, narrow);
                var rowsMarked = Rows();
                var widerWith = Narrowest(strip, full, () => Rows() == 1);
                Isolation.Check(narrow > 40 && rowsPlain == 1 && rowsBelow == 2 && rowsMarked == 2 && widerWith > narrow,
                    $"(6) 折り返し: 印が無いとき 1 行に収まるいちばん狭い幅 {narrow} (1 行 {rowsPlain}、1 狭いと {rowsBelow} 行)。同じ幅で 20261106_【ABC】見積に印を付けると {rowsMarked} 行 (期待 2)。印が付くと 1 行に収まる最小の幅は {widerWith} (差 {widerWith - narrow})");
                SetFilter(_paneB, _b1, "");
                SetWidth(strip, narrow);
                Isolation.Check(Rows() == 1, $"(6) 折り返し: 印を消すと、同じ幅で 1 行に戻る ({Rows()} 行)");

                // あふれ (行の上限 1)
                settings.MaxRows = 1;
                strip.ApplyTabSettings();
                SetWidth(strip, full);
                int Hidden() => strip.RowPanel!.HiddenCount;
                var narrowLimited = Narrowest(strip, full, () => Hidden() == 0);
                SetWidth(strip, narrowLimited);
                var hiddenPlain = Hidden();
                SetFilter(_paneB, _b1, Estimate);
                SetWidth(strip, narrowLimited);
                var hiddenMarked = Hidden();
                var label = strip.MoreButton.Content;
                Isolation.Check(hiddenPlain == 0 && hiddenMarked >= 1 && Equals(label, $"他 {hiddenMarked}"),
                    $"(6) あふれ (行の上限 1): 印が無いとき全部が入るいちばん狭い幅 {narrowLimited} で、隠れるタブ {hiddenPlain}。同じ幅で印を付けると {hiddenMarked} (期待 1 以上。ボタンの文字 {label})");
            }
            finally
            {
                settings.MaxRows = maxRows;
                strip.ApplyTabSettings();
                strip.ClearValue(FrameworkElement.WidthProperty);
                _b1.List!.FilterText = "";
                Ui.Pump();
                strip.UpdateLayout();
            }
        }

        private static bool SetWidth(TabStrip strip, double width)
        {
            strip.Width = width;
            strip.UpdateLayout();
            Ui.Pump();
            strip.UpdateLayout();
            return true;
        }

        /// <summary><paramref name="fits"/> が true になるいちばん狭い幅 (整数)。<paramref name="full"/> では true、40 では false とみなす (単調。落ちた主張が出るので、前提が崩れれば気づく)。</summary>
        private static double Narrowest(TabStrip strip, double full, Func<bool> fits)
        {
            double lo = 40, hi = full;
            while (hi - lo > 1)
            {
                var mid = Math.Floor((lo + hi) / 2);
                SetWidth(strip, mid);
                if (fits())
                {
                    hi = mid;
                }
                else
                {
                    lo = mid;
                }
            }
            return hi;
        }
    }
}
