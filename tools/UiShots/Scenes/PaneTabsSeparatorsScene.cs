using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TndFinder.App.Controls;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.Core.Layout;
using TndFinder.Core.Model;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// ペインのタブの区切り線の場面 (Task U-B、UI 仕様書「ペインのタブ」) が共有する主張。線はタブの列の並べるパネル (<see cref="TabRowPanel"/>) が描くので、
/// 「パネルが描くと言っている線」(<see cref="TabRowPanel.DrawnSeparators"/>) と「タブの見た目の枠から別に数えた、線があるべき隙間」を突き合わせ、
/// さらに窓の画像の画素で、隙間ごとに線の色 (<c>Tnd.TabSeparator</c>) の画素を数える。
/// </summary>
internal static class SeparatorChecks
{
    /// <summary>表示の順のタブの見た目の枠 (TabRoot) と ViewModel。</summary>
    public static List<(Border Root, TabViewModel Tab)> Shown(TabStrip strip)
    {
        var panel = strip.RowPanel!;
        var list = new List<(Border, TabViewModel)>();
        foreach (var child in panel.DisplayOrder)
        {
            var container = (ContentPresenter)panel.ChildAt(child)!;
            list.Add((Descendants<Border>(container).First(b => b.Name == "TabRoot"), (TabViewModel)container.Content));
        }
        return list;
    }

    public static Rect In(FrameworkElement element, Visual ancestor) => element.TransformToAncestor(ancestor).TransformBounds(new Rect(element.RenderSize));

    /// <summary>
    /// 線があるべき隙間 (表示の順で隣り合い、上端が同じ = 同じ行、どちらも選択中でもホバー中でもない) を、タブの枠から数える。
    /// 返すのは左のタブの表示の位置。
    /// </summary>
    public static List<int> ExpectedPairs(TabStrip strip, List<(Border Root, TabViewModel Tab)> shown, object? hover)
    {
        var panel = strip.RowPanel!;
        var active = panel.ActiveItem;
        var result = new List<int>();
        for (var k = 0; k + 1 < shown.Count; k++)
        {
            var a = In(shown[k].Root, panel);
            var b = In(shown[k + 1].Root, panel);
            if (Math.Abs(a.Top - b.Top) > 0.5 || b.Left < a.Right)
            {
                continue;
            }
            object[] pair = { shown[k].Tab, shown[k + 1].Tab };
            if (pair.Any(t => ReferenceEquals(t, active) || (hover is not null && ReferenceEquals(t, hover))))
            {
                continue;
            }
            result.Add(k);
        }
        return result;
    }

    /// <summary>
    /// パネルが描く線が、数えた隙間とちょうど同じ組で、どれも隙間の中央 (0.01 以内)・高さ <see cref="TabSeparatorMath.LineHeight"/>・タブの上端から 6 下 (タブ 26 の上下の中央) に
    /// あることを主張する。「他 N ▾」に接する線が無いことも (右の項目が null の線は「他 N ▾」の手前)。
    /// </summary>
    public static void CheckDrawn(TabStrip strip, List<(Border Root, TabViewModel Tab)> shown, List<int> expected, string label)
    {
        var panel = strip.RowPanel!;
        var drawn = panel.DrawnSeparators();
        var drawnPairs = drawn.Select(d => shown.FindIndex(s => ReferenceEquals(s.Tab, d.Left))).ToList();
        var pairsOk = drawnPairs.SequenceEqual(expected)
            && drawn.Zip(expected).All(x => ReferenceEquals(x.First.Right, shown[x.Second + 1].Tab));
        Isolation.Check(pairsOk && drawn.All(d => d.Right is not null),
            $"{label}: 線は数えた隙間 {expected.Count} か所とちょうど同じ組 (描く線 {drawn.Count} 本、「他 N ▾」に接する線 {drawn.Count(d => d.Right is null)} 本)");
        var bad = new List<string>();
        foreach (var (d, k) in drawn.Zip(expected))
        {
            var a = In(shown[k].Root, panel);
            var b = In(shown[k + 1].Root, panel);
            var center = (a.Right + b.Left) / 2;
            if (Math.Abs(d.X - center) > 0.01 || Math.Abs(d.Bottom - d.Top - TabSeparatorMath.LineHeight) > 0.01 || Math.Abs(d.Top - (a.Top + 6)) > 0.01)
            {
                bad.Add($"{k}: X {d.X:0.##} / 中央 {center:0.##}、上端 {d.Top:0.##} / タブ {a.Top:0.##}、高さ {d.Bottom - d.Top:0.##}");
            }
        }
        Isolation.Check(bad.Count == 0, $"{label}: どの線も隙間の中央・高さ 14・タブの上下の中央 (違うもの {bad.Count}{(bad.Count > 0 ? ": " + string.Join("; ", bad.Take(3)) : "")})");
    }

    /// <summary>
    /// 窓の画像の 1 行 (タブの上下の中央の高さ) で、デバイス px の x0〜x1 の間 (両端から 1 px ずつ内側。タブの縁の画素を数えない:
    /// ハイコントラストでは選択中のタブの縁と線が同じ WindowText) にある線の色の画素の X。
    /// </summary>
    public static List<int> LinePixels(BitmapSource bmp, uint color, double x0, double x1, double y)
    {
        var found = new List<int>();
        for (var x = (int)Math.Ceiling(x0) + 1; x < (int)Math.Floor(x1) - 1; x++)
        {
            if (Ui.PixelAt(bmp, x, (int)Math.Round(y)) == color)
            {
                found.Add(x);
            }
        }
        return found;
    }

    /// <summary>
    /// 画素で主張する: 線があるべき隙間には線の色の画素がちょうど 1 列 (1 デバイス px)、その列の縦の長さは 14 × 倍率 (±1)、左右の空きの差は 2 デバイス px 以内
    /// (線の中心が隙間の中央から 1 デバイス px 以内)。
    /// 線を出さない隙間 (選択中・ホバー中に接する。同じ行で隣り合う組のうち expected に無いもの) には線の色が無い。
    /// 各行の先頭の左 (タブの列の左端から) と末尾の右 (次の項目か、タブの列の右端まで) にも無い。
    /// </summary>
    public static void CheckPixels(BitmapSource bmp, FrameworkElement root, TabStrip strip, List<(Border Root, TabViewModel Tab)> shown, List<int> expected,
        double scale, string label)
    {
        var color = ColorOf("Tnd.TabSeparator");
        var panel = strip.RowPanel!;
        var linesOk = 0;
        var silentOk = 0;
        var silentGaps = 0;
        var bad = new List<string>();
        for (var k = 0; k + 1 < shown.Count; k++)
        {
            var a = In(shown[k].Root, panel);
            var b = In(shown[k + 1].Root, panel);
            if (Math.Abs(a.Top - b.Top) > 0.5)
            {
                continue;
            }
            var xa = Local(shown[k].Root, root, shown[k].Root.ActualWidth, 13);
            var xb = Local(shown[k + 1].Root, root, 0, 13);
            var px = LinePixels(bmp, color, xa.X, xb.X, xa.Y);
            if (expected.Contains(k))
            {
                var ok = px.Count == 1;
                if (ok)
                {
                    var column = px[0];
                    var height = 0;
                    for (var y = (int)Math.Floor(xa.Y - 20 * scale); y <= (int)Math.Ceiling(xa.Y + 20 * scale); y++)
                    {
                        height += Ui.PixelAt(bmp, column, y) == color ? 1 : 0;
                    }
                    var leftSpace = column - xa.X;
                    var rightSpace = xb.X - (column + 1);
                    // 線は画面の画素の境目へ寄せる (1 デバイス px の幅): 線の中心は隙間の中央から 1 デバイス px 以内 = 左右の空きの差 2 px 以内
                    // (100 % なら 4 / 4、125 % では間 11.25 px の中に 5.8 / 4.4 のように片寄ることがある)
                    ok = Math.Abs(height - TabSeparatorMath.LineHeight * scale) <= 1 && Math.Abs(leftSpace - rightSpace) <= 2.01;
                    if (!ok)
                    {
                        bad.Add($"{k}: 列 {column}、縦 {height} px、空き 左 {leftSpace:0.#} / 右 {rightSpace:0.#}");
                    }
                }
                else
                {
                    bad.Add($"{k}: 線の色の画素 {px.Count} 個");
                }
                linesOk += ok ? 1 : 0;
            }
            else
            {
                silentGaps++;
                silentOk += px.Count == 0 ? 1 : 0;
                if (px.Count != 0)
                {
                    bad.Add($"{k}: 出さない隙間に線の色 {px.Count} 個");
                }
            }
        }
        Isolation.Check(linesOk == expected.Count && silentOk == silentGaps,
            $"{label}: 画素で、線の隙間 {linesOk} / {expected.Count} か所に #{color:X6} の 1 px × 14 (中央)、出さない隙間 {silentOk} / {silentGaps} か所に線の色なし" +
            (bad.Count > 0 ? $" ({string.Join("; ", bad.Take(4))})" : ""));

        // 行の先頭の左・末尾の右
        var rows = shown.GroupBy(s => Math.Round(In(s.Root, panel).Top, 1)).ToList();
        var stripLeft = Local(strip, root, 0, 0).X;
        var stripRight = Local(strip, root, strip.ActualWidth, 0).X;
        var edgeHits = 0;
        var moreShown = panel.IsMoreShown;
        var more = strip.MoreButton;
        foreach (var row in rows)
        {
            var first = row.First().Root;
            var last = row.Last().Root;
            var y = Local(first, root, 0, 13).Y;
            edgeHits += LinePixels(bmp, color, stripLeft, Local(first, root, 0, 13).X, y).Count;
            // 「他 N ▾」のある行は、ボタンの左端まで (ボタンの枠はハイコントラストでは線と同じ WindowText)
            var moreOnRow = moreShown && Math.Abs(In(more, panel).Top - In(last, panel).Top) < 0.5;
            var end = moreOnRow ? Local(more, root, 0, 13).X : stripRight;
            edgeHits += LinePixels(bmp, color, Local(last, root, last.ActualWidth, 13).X, end, y).Count;
        }
        Isolation.Check(edgeHits == 0,
            $"{label}: 各行 ({rows.Count} 行) の先頭の左と末尾の右{(moreShown ? " (最後の行は「他 N ▾」の手前)" : "")} に線の色なし ({edgeHits} 個)");
    }

    /// <summary>
    /// 「他 N」の N を幅から確かめる (パネルの計算を使わず、要素の幅で): 最後の行の最後のタブの右に「間 + 他 N ▾」が入り、
    /// 次の隠れたタブ (本当の並びで最後の表示の次) を足すと「間 + 幅 + 間 + 他 N ▾」が使える幅を超える。行の幅・次のタブの幅・使える幅を出力する。
    /// </summary>
    public static void CheckHiddenByWidth(TabStrip strip, TabsOverflowSetup setup, string label)
    {
        var panel = strip.RowPanel!;
        var gap = strip.TabGap;
        var available = Scroller(strip).ViewportWidth;
        var shown = setup.Shown();
        var lastRowTop = shown.Max(s => s.Rect.Top);
        // Shown の枠はスクロールする所の基準 (位置の決まりはその中の物。つかむ印の列はその外)。8 は左の余白
        var lastRight = shown.Where(s => Math.Abs(s.Rect.Top - lastRowTop) < 0.5).Max(s => s.Rect.Right) - 8;
        var nextReal = shown.Max(s => s.Real) + 1;
        var nextContainer = (FrameworkElement)panel.ChildAt(nextReal)!;
        var nextWidth = nextContainer.DesiredSize.Width;
        var more = strip.MoreButton.DesiredSize.Width;
        var fits = lastRight + gap + more <= available + 0.01;
        var nextWouldNotFit = lastRight + gap + nextWidth + gap + more > available - 0.01;
        Console.WriteLine($"  info {label}: 使える幅 {available:0.##}、間 {gap}、最後の行の右端 {lastRight:0.##}、次のタブ ({nextReal} 番) の幅 {nextWidth:0.##}、" +
                          $"「他 {panel.HiddenCount} ▾」の幅 {more:0.##}: {lastRight:0.##} + {gap} + {more:0.##} = {lastRight + gap + more:0.##}、" +
                          $"次を足すと {lastRight + gap + nextWidth + gap + more:0.##}");
        Isolation.Check(fits && nextWouldNotFit,
            $"{label}: 幅から数えた「他 N」: 最後の行に「他 N ▾」は入り ({lastRight + gap + more:0.##} ≤ {available:0.##})、次のタブを足すと入らない " +
            $"({lastRight + gap + nextWidth + gap + more:0.##} > {available:0.##})。よって隠れた数 = 60 - 表示 {shown.Count} = {60 - shown.Count} (パネル {panel.HiddenCount})");
    }

    /// <summary>設定画面と同じ経路 (<see cref="SettingsApplier"/> の Tabs の分) で <c>tabs.separators</c> を反映する。</summary>
    public static void ApplySeparators(TndFinder.App.MainWindow window, MainViewModel main, bool on)
    {
        main.Settings.Tabs.Separators = on;
        new SettingsApplier(main.Settings, main, window, null, null).Apply(SettingsScope.Tabs);
        Ui.WaitFor(300);
    }
}

/// <summary>
/// pane-tabs-separators (Task U-B): 左上のペインにタブ 60 個 (既定の 3 行と「他 N ▾」)、右上 (非アクティブ) にタブ 4 個。
/// 線の組・位置・高さ・色を、パネルの描く線とタブの枠と画素で主張する。線を出さない 4 か所 (選択中のタブの左右 / ホバー中のタブの左右 /
/// 各行の先頭と末尾 / 「他 N ▾」の手前) と、非アクティブなペインの選択中のタブの左右。ホバーは製品の入り口 (<see cref="TabStrip.TrackTabHover"/>) に
/// タブの中の要素を渡して作る (マウスは動かさない)。一覧を開いている間はホバーを持たない。並べ替えの線は間 9 の中央。
/// 設定 <c>tabs.separators</c> を設定画面と同じ経路でオフにすると、線が消えて間が 2 に戻り、オンに戻すと元どおり。
/// </summary>
internal sealed class PaneTabsSeparatorsScene : IScene
{
    public string Name => "pane-tabs-separators";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var service = main.Service;
        Isolation.Check(main.Settings.Tabs.Separators, $"tabs.separators の既定は true ({main.Settings.Tabs.Separators})");
        using var setup = new TabsOverflowSetup(context);
        var strip = setup.Strip;
        var panel = setup.Panel;
        var paneB = main.ActiveGroup!.Panes[1];
        var opened = new List<TabModel>();
        var firstB = paneB.Model.Tabs[0];
        try
        {
            for (var i = 1; i <= 3; i++)
            {
                var dir = Path.Combine(context.Fixture.Root, "区切り線", $"{i:00}_文書");
                Directory.CreateDirectory(dir);
                opened.Add(service.OpenTab(paneB.Model, dir, activate: false));
            }
            // 右上 (非アクティブ) は 2 枚目を選ぶ (左右にタブがある)。左上は 1 行目の 3 枚目を選ぶ
            service.ActivateTab(paneB.Model.Tabs[1]);
            service.ActivateTab(setup.Pane.Model.Tabs[2]);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(400);
            var stripB = StripOf(ViewOf(context, paneB));
            Isolation.Check(setup.Pane.IsActive && !paneB.IsActive && paneB.Tabs.Count == 4, $"左上がアクティブ、右上は非アクティブでタブ 4 個 ({paneB.Tabs.Count})");

            Isolation.Check(strip.TabGap == 9 && panel.ItemGap == 9 && Is(panel.SeparatorBrush, "Tnd.TabSeparator") && panel.SeparatorInset == new Thickness(0, 7, 0, 7),
                $"既定: タブの間 9、線の色 Tnd.TabSeparator (間 {strip.TabGap} / パネル {panel.ItemGap}、色 {Describe(panel.SeparatorBrush)})");
            CheckGeometry(strip, "左上 (線あり)");
            setup.CheckLimited(3, "線あり");
            SeparatorChecks.CheckHiddenByWidth(strip, setup, "線あり");
            Console.WriteLine($"  info 線あり: 表示 {setup.Shown().Count}、隠れた {panel.HiddenCount}、行 {TabsOverflowSetup.Rows(setup.Shown())}");

            var root = Root(context);
            var scale = VisualTreeHelper.GetDpi(context.Window).DpiScaleX;
            var shown = SeparatorChecks.Shown(strip);
            var expected = SeparatorChecks.ExpectedPairs(strip, shown, null);
            var activeAt = shown.FindIndex(s => ReferenceEquals(s.Tab, setup.Pane.ActiveTab));
            Isolation.Check(activeAt == 2 && !expected.Contains(1) && !expected.Contains(2) && expected.Contains(0) && expected.Count >= 5,
                $"選択中のタブ (表示の {activeAt} 番) の左右の隙間 (1・2) は線を出さない側に数え、0 番の隙間は出す側 (線の隙間 {expected.Count} か所)");
            SeparatorChecks.CheckDrawn(strip, shown, expected, "左上");
            var bmp = Ui.RenderWindowContent(context.Window, scale);
            SeparatorChecks.CheckPixels(bmp, root, strip, shown, expected, scale, "左上");
            var stripTop = Offset(strip, root);
            context.Shoot();
            context.ShootRegion(new Rect(stripTop.X, stripTop.Y, strip.ActualWidth, strip.ActualHeight), 3, "rows");

            // ---- 非アクティブなペインの選択中のタブの左右 ----
            var shownB = SeparatorChecks.Shown(stripB);
            var expectedB = SeparatorChecks.ExpectedPairs(stripB, shownB, null);
            Isolation.Check(expectedB.SequenceEqual(new[] { 2 }), $"右上 (非アクティブ): 選択中の 2 枚目の左右には線を出さず、3 枚目と 4 枚目の間だけ ([{string.Join(", ", expectedB)}])");
            SeparatorChecks.CheckDrawn(stripB, shownB, expectedB, "右上");
            SeparatorChecks.CheckPixels(bmp, root, stripB, shownB, expectedB, scale, "右上");
            var topB = Offset(stripB, root);
            context.ShootRegion(new Rect(topB.X, topB.Y, Math.Min(stripB.ActualWidth, 520), stripB.ActualHeight), 3, "inactive");

            // ---- ホバー中のタブの左右 (製品の入り口にタブの中の要素を渡す。マウスは動かさない) ----
            // 選択中のタブから離れていて、同じ行の左右にタブがある最初のタブ
            var hoverAt = Enumerable.Range(activeAt + 3, Math.Max(0, shown.Count - activeAt - 4))
                .FirstOrDefault(k => expected.Contains(k - 1) && expected.Contains(k), -1);
            if (!Isolation.Check(hoverAt > 0, $"ホバーするタブ (表示の {hoverAt} 番) は、同じ行の左右にタブがあり、左右の隙間に線がある"))
            {
                return;
            }
            var hoverTab = shown[hoverAt];
            strip.TrackTabHover(Part<TextBlock>(hoverTab.Root, "TitleText"));
            Ui.WaitFor(100);
            var expectedHover = SeparatorChecks.ExpectedPairs(strip, shown, hoverTab.Tab);
            Isolation.Check(ReferenceEquals(panel.HoverItem, hoverTab.Tab) && expectedHover.Count == expected.Count - 2 && !expectedHover.Contains(hoverAt - 1) && !expectedHover.Contains(hoverAt),
                $"ホバー: パネルのホバー中の項目は {hoverTab.Tab.Title}、その左右の 2 か所が消える ({expected.Count} → {expectedHover.Count})");
            SeparatorChecks.CheckDrawn(strip, shown, expectedHover, "ホバー中");
            var bmpHover = Ui.RenderWindowContent(context.Window, scale);
            SeparatorChecks.CheckPixels(bmpHover, root, strip, shown, expectedHover, scale, "ホバー中");
            context.ShootRegion(new Rect(stripTop.X, stripTop.Y, strip.ActualWidth, strip.ActualHeight), 3, "hover");
            strip.TrackTabHover(null);
            Ui.WaitFor(100);
            Isolation.Check(panel.HoverItem is null && panel.DrawnSeparators().Count == expected.Count, $"ホバーが外れると線が戻る ({panel.DrawnSeparators().Count} 本)");

            // ---- 一覧を開いている間はホバーを持たない (本物の重ね層は開かない: 差し込み口) ----
            strip.MoreButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            var listOpen = setup.Pane.TabList.IsOpen;
            strip.TrackTabHover(Part<TextBlock>(hoverTab.Root, "TitleText"));
            Ui.WaitFor(100);
            var hoverWhileOpen = panel.HoverItem;
            setup.Pane.TabList.Dismiss();
            Ui.WaitFor(100);
            strip.TrackTabHover(null);
            Isolation.Check(listOpen && hoverWhileOpen is null && panel.DrawnSeparators().Count == expected.Count,
                $"「他 N ▾」の一覧を開いている間は、タブの上でもホバー中の項目なし (開いた {listOpen}、ホバー {(hoverWhileOpen as TabViewModel)?.Title ?? "なし"})");

            // ---- 並べ替えの線は間 9 の中央 (ShowDropLine は Surface 基準) ----
            var (rects, _) = strip.VisibleTabRects();
            var index = strip.ShowDropLine(new Point(rects[4].Left + 3, rects[4].Top + 13), pinnedTab: false);
            var line = (FrameworkElement)strip.FindName("DropIndicator")!;
            var lineCenter = Canvas.GetLeft(line) + line.Width / 2;
            var gapCenter = (rects[3].Right + rects[4].Left) / 2;
            Isolation.Check(index == 4 && Math.Abs(lineCenter - gapCenter) < 0.01 && Math.Abs(rects[4].Left - rects[3].Right - 9) < 0.01,
                $"並べ替えの線: 4 番目の前、間 9 ({rects[3].Right:0.##}〜{rects[4].Left:0.##}) の中央 (線の中心 {lineCenter:0.##} / 中央 {gapCenter:0.##})");
            strip.HideDropLine();

            // ---- 設定をオフ (設定画面と同じ経路): 線なし・間 2 ----
            var hiddenOn = panel.HiddenCount;
            SeparatorChecks.ApplySeparators(context.Window, main, on: false);
            var shownOff = SeparatorChecks.Shown(strip);
            Isolation.Check(strip.TabGap == 2 && panel.ItemGap == 2 && panel.SeparatorBrush is null && panel.DrawnSeparators().Count == 0
                    && stripB.TabGap == 2 && stripB.RowPanel!.DrawnSeparators().Count == 0,
                $"オフ: 間 2、線の色なし、描く線 0 本 (左上 {panel.DrawnSeparators().Count} / 右上 {stripB.RowPanel!.DrawnSeparators().Count})");
            CheckGeometry(strip, "左上 (線なし)");
            CheckGeometry(stripB, "右上 (線なし)");
            setup.CheckLimited(3, "線なし");
            SeparatorChecks.CheckHiddenByWidth(strip, setup, "線なし");
            Isolation.Check(panel.HiddenCount < hiddenOn,
                $"オフ: 間が詰まって隠れるタブが減る (他 {hiddenOn} → 他 {panel.HiddenCount})");
            var bmpOff = Ui.RenderWindowContent(context.Window, scale);
            SeparatorChecks.CheckPixels(bmpOff, root, strip, shownOff, new List<int>(), scale, "オフの左上");
            context.ShootRegion(new Rect(stripTop.X, stripTop.Y, strip.ActualWidth, strip.ActualHeight), 3, "off");

            // ---- オンに戻す ----
            SeparatorChecks.ApplySeparators(context.Window, main, on: true);
            var shownBack = SeparatorChecks.Shown(strip);
            var expectedBack = SeparatorChecks.ExpectedPairs(strip, shownBack, null);
            Isolation.Check(strip.TabGap == 9 && panel.HiddenCount == hiddenOn && expectedBack.SequenceEqual(expected),
                $"オンに戻すと間 9・他 {panel.HiddenCount} (前 {hiddenOn})・線の隙間は前と同じ {expectedBack.Count} か所");
            SeparatorChecks.CheckDrawn(strip, shownBack, expectedBack, "オンに戻した");
        }
        finally
        {
            SeparatorChecks.ApplySeparators(context.Window, main, on: true);
            service.ActivateTab(firstB);
            foreach (var t in opened)
            {
                service.CloseTab(t);
            }
            Ui.WaitFor(300);
        }
    }
}

/// <summary>
/// pane-tabs-separators-kept (Task U-B、<c>tabs.keptGroups</c>): 表示を残す親タブの数 3 の窓をもう 1 つ開き、親タブ 1 → 2 → 1 と切り替えて
/// 親タブ 2 の表示を隠したまま残す。設定画面と同じ経路で <c>tabs.separators</c> をオフにすると、隠れている親タブ 2 のタブバーにも届き
/// (間 2・線の色なし)、親タブ 2 へ切り替えると同じタブバーが線なし・間 2 で並ぶ。オンに戻して親タブ 1 (今度は隠れていた側) へ戻ると線あり・間 9。
/// </summary>
internal sealed class PaneTabsSeparatorsKeptScene : IScene
{
    public string Name => "pane-tabs-separators-kept";

    public void Run(SceneContext context)
    {
        using var session = GroupViewsChecks.Open(context, keptGroups: 3);
        if (session is null)
        {
            return;
        }
        var main = session.Main;
        var window = session.Window;
        var g1 = main.Groups[0];
        var g2 = main.Groups[1];
        foreach (var (group, label) in new[] { (g1, "親タブ1"), (g2, "親タブ2") })
        {
            for (var i = 1; i <= 4; i++)
            {
                var dir = Path.Combine(context.Fixture.Root, "区切り線_残す", $"{label}_{i:00}_報告書");
                Directory.CreateDirectory(dir);
                main.Service.OpenTab(group.Panes[0].Model, dir, activate: false);
            }
        }
        var ok = GroupViewsChecks.Switch(session, g2) && GroupViewsChecks.Switch(session, g1);
        var hiddenView = GroupViewsChecks.ViewOf(window, g2.Panes[0]);
        if (!Isolation.Check(ok && hiddenView is not null && !hiddenView.IsVisible, "親タブ 1 → 2 → 1: 親タブ 2 の表示は隠れて残っている"))
        {
            return;
        }
        var hiddenStrip = StripOf(hiddenView!);
        Isolation.Check(hiddenStrip.TabGap == 9 && hiddenStrip.TabSeparatorBrush is not null, $"隠れている親タブ 2 のタブバー: 線あり・間 9 ({hiddenStrip.TabGap})");

        SeparatorChecks.ApplySeparators(window, main, on: false);
        Isolation.Check(hiddenStrip.TabGap == 2 && hiddenStrip.TabSeparatorBrush is null && hiddenStrip.RowPanel?.ItemGap == 2,
            $"オフにすると、隠れている親タブ 2 のタブバーにも届く (間 {hiddenStrip.TabGap}、パネル {hiddenStrip.RowPanel?.ItemGap}、線の色 {Describe(hiddenStrip.TabSeparatorBrush)})");
        GroupViewsChecks.Switch(session, g2);
        var shownView = GroupViewsChecks.ViewOf(window, g2.Panes[0]);
        Isolation.Check(ReferenceEquals(shownView, hiddenView) && shownView!.IsVisible, "親タブ 2 へ切り替えると、残っていた同じ表示が見える");
        CheckGeometry(hiddenStrip, "親タブ 2 (線なし)");
        Isolation.Check(hiddenStrip.RowPanel!.DrawnSeparators().Count == 0, $"親タブ 2: 描く線 0 本 ({hiddenStrip.RowPanel!.DrawnSeparators().Count})");
        context.Shoot(window, "off");

        // オンに戻す (今度は親タブ 1 が隠れている)
        var g1Strip = StripOf(GroupViewsChecks.ViewOf(window, g1.Panes[0])!);
        SeparatorChecks.ApplySeparators(window, main, on: true);
        GroupViewsChecks.Switch(session, g1);
        var g1Shown = SeparatorChecks.Shown(g1Strip);
        var g1Expected = SeparatorChecks.ExpectedPairs(g1Strip, g1Shown, null);
        Isolation.Check(g1Strip.TabGap == 9 && g1Expected.Count >= 2, $"オンに戻して親タブ 1 へ: 間 9、線の隙間 {g1Expected.Count} か所");
        CheckGeometry(g1Strip, "親タブ 1 (線あり)");
        SeparatorChecks.CheckDrawn(g1Strip, g1Shown, g1Expected, "親タブ 1");
        context.Shoot(window, "on");
    }
}
