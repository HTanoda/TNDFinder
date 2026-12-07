using System.Windows;
using System.Windows.Controls;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Listing;
using TndFinder.Core.Model;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// pane-tabs-states: ペインのタブの状態 (ui-refresh Task 5、設計書 5.6 の表)。グループ 1 (2×2) の上の 2 つのペインを使う。
/// 左上 (アクティブ): 選択 (通常のタブ)・通常・ピン・ロック・ピン + ロック・切断中・見つからない (長い名前)・読み込み中。
/// 右上 (非アクティブ): 選択中のロック・ピン・通常。状態の印は一覧を持たないタブの Status を直接入れて作る (ネットワークには出ない)。
/// 表の行ごとに、背景・枠・文字の色と太さ・× と印の有無と並びを要素のプロパティで主張し、選択タブの背景と輪・非アクティブなペインの文字 (Text1)・
/// カードの縁を画素で主張する。続けて右上をアクティブにし、左上の中身の位置が動かないこと (一覧の左上の座標と、縁の内側の最初の画素) を主張する。
/// ホバーは本物のマウスが要るので主張しない (要手動確認)。開いたタブは最後に閉じる。
/// </summary>
internal sealed class PaneTabsStatesScene : IScene
{
    public string Name => "pane-tabs-states";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var service = main.Service;
        var fx = context.Fixture;
        var root = Root(context);
        var group = main.ActiveGroup!;
        var paneA = group.Panes[0];
        var paneB = group.Panes[1];
        var opened = new List<TabModel>();
        var firstA = paneA.Model.Tabs[0];
        TabModel Open(PaneViewModel pane, string path)
        {
            var t = service.OpenTab(pane.Model, path, activate: false);
            opened.Add(t);
            return t;
        }

        try
        {
            var normal = paneA.Model.Tabs[1];
            var pinned = Open(paneA, Path.Combine(fx.Root, "03_会議資料"));
            service.SetPinned(pinned, true);
            var pinLock = Open(paneA, Path.Combine(fx.Root, "アーカイブ"));
            service.SetPinned(pinLock, true);
            service.SetLocked(pinLock, true);
            var locked = Open(paneA, fx.Photos);
            service.SetLocked(locked, true);
            var disconnected = Open(paneA, Path.Combine(fx.Root, "01_総務"));
            var missing = Open(paneA, Path.Combine(fx.Root, "20261106_【ABC】見積 打ち合わせ資料 第2版 お客さま提出用の最終確認"));
            var loading = Open(paneA, fx.Estimate);
            var bLocked = Open(paneB, fx.Estimate);
            service.SetLocked(bLocked, true);
            var bPinned = Open(paneB, Path.Combine(fx.Root, "01_総務"));
            service.SetPinned(bPinned, true);
            service.ActivateTab(bLocked);
            service.ActivateTab(firstA);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            VmOf(paneA, disconnected).Status = ListingStatus.Disconnected;
            VmOf(paneA, missing).Status = ListingStatus.NotFound;
            VmOf(paneA, loading).Status = ListingStatus.Loading;
            Ui.WaitFor(400);
            Isolation.Check(paneA.IsActive && !paneB.IsActive, "左上がアクティブ、右上が非アクティブ");

            var viewA = ViewOf(context, paneA);
            var viewB = ViewOf(context, paneB);
            var stripA = StripOf(viewA);
            var stripB = StripOf(viewB);
            Isolation.Check(viewA.Opacity == 1 && viewB.Opacity == 1, $"どのペインも薄くしない (不透明度 {viewA.Opacity} / {viewB.Opacity})");
            CheckGeometry(stripA, "左上");
            CheckGeometry(stripB, "右上");
            CheckStripInsideCard(viewA, "左上");

            Border a(TabModel m) => RootOf(stripA, VmOf(paneA, m));
            Border b(TabModel m) => RootOf(stripB, VmOf(paneB, m));

            // ---- 表の行 ----
            CheckTab(a(normal), "通常", bg: null, border: null, text: "Tnd.Text2", semiBold: false, close: false);
            CheckTab(a(firstA), "選択 (アクティブなペイン)", bg: "Tnd.AccentTint", border: "Tnd.AccentRing", text: "Tnd.Text1", semiBold: true, close: true);
            CheckTab(b(bLocked), "選択中のロック (非アクティブなペイン)", bg: "Tnd.Subtle", border: "Tnd.InactiveSelectionRing", text: "Tnd.Text1", semiBold: true, close: false);
            CheckMarks(a(pinned), "ピン", pin: true, lockMark: false);
            CheckMarks(a(locked), "ロック", pin: false, lockMark: true);
            CheckMarks(a(pinLock), "ピン + ロック", pin: true, lockMark: true);
            CheckMarks(b(bLocked), "選択中のロック", pin: false, lockMark: true);
            CheckMarks(b(bPinned), "右上のピン", pin: true, lockMark: false);
            Isolation.Check(Part<Button>(a(locked), "CloseButton").Visibility != Visibility.Visible
                && Part<Button>(a(pinLock), "CloseButton").Visibility != Visibility.Visible, "ロックのタブに × を出さない");
            Isolation.Check(Is(Part<TextBlock>(a(disconnected), "TitleText").Foreground, "Tnd.Text3"), "切断中: 名前が Text3");
            // ホバー中は Text2 (2026-11-14 の利用者の答え 3。本物のマウスの代わりに ListRow.ShowHover。選択中のタブは前から Text1)
            TndFinder.App.Controls.ListRow.SetShowHover(a(disconnected), true);
            Ui.WaitFor(100);
            Isolation.Check(Is(Part<TextBlock>(a(disconnected), "TitleText").Foreground, "Tnd.Text2"),
                $"ホバー中の切断中のタブ: 名前が Text2 ({Describe(Part<TextBlock>(a(disconnected), "TitleText").Foreground)})");
            TndFinder.App.Controls.ListRow.SetShowHover(a(disconnected), false);
            Ui.WaitFor(100);
            Isolation.Check(Is(Part<TextBlock>(a(disconnected), "TitleText").Foreground, "Tnd.Text3"), "ホバーが外れると Text3 に戻る");
            var missingTitle = Part<TextBlock>(a(missing), "TitleText");
            var natural = new TextBlock { Text = missingTitle.Text, FontSize = 12 };
            natural.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Isolation.Check(missingTitle.TextDecorations?.Count > 0 && missingTitle.ActualWidth <= 200 + 0.01 && natural.DesiredSize.Width > 200,
                $"見つからない: 取り消し線、長い名前は 200 以内に「…」で切る (幅 {missingTitle.ActualWidth:0.##}、切らなければ {natural.DesiredSize.Width:0.##})");
            Isolation.Check(Part<TextBlock>(a(loading), "StatusDot").Visibility == Visibility.Visible, "読み込み中: × の場所に丸");
            Isolation.Check(paneA.Tabs.TakeWhile(t => t.IsPinned).Count() == 2 && paneA.Tabs.Skip(2).All(t => !t.IsPinned),
                "ピン留めのタブが先頭にまとまる (左上の 2 つ)");

            // ---- 画素 ----
            var scale = System.Windows.Media.VisualTreeHelper.GetDpi(context.Window).DpiScaleX;
            Console.WriteLine($"  info 画素を読むときの倍率 {scale:0.##}");
            var bmp = Ui.RenderWindowContent(context.Window, scale);
            // 半透明の地と輪は、どちらもカードの Surface に 1 回だけ重なる (Border は地を枠の内側にだけ塗るので、輪と地は重ならない)
            CheckPixel(bmp, Local(a(firstA), root, 4, 13), ColorOn("Tnd.AccentTint", "Tnd.Surface"), "左上の選択タブの地 = Surface の上の AccentTint");
            CheckRing(bmp, root, a(firstA), "Tnd.AccentRing", "左上の選択タブの内側の輪 = Surface の上の AccentRing");
            CheckPixel(bmp, Local(b(bLocked), root, 4, 13), ColorOn("Tnd.Subtle", "Tnd.Surface"), "右上の選択タブの地 = Surface の上の Subtle");
            var bTitle = Part<TextBlock>(b(bLocked), "TitleText");
            var d = NearestDistance(bmp, root, bTitle, "Tnd.Text1");
            Isolation.Check(d <= 6, $"非アクティブなペインの選択タブの文字が薄くない (Text1 との差 {d}、6 以下)");
            // 縁を読む高さは、一覧の高さの中央 (R09: アドレスの行の位置に頼らない)
            var bodyB = (FrameworkElement)viewB.FindName("FileList")!;
            CheckEdge(bmp, root, viewA, Offset(bodyB, viewB).Y + bodyB.ActualHeight / 2, active: true, scale, "左上 (アクティブ)", out var contentA1);
            CheckEdge(bmp, root, viewB, Offset(bodyB, viewB).Y + bodyB.ActualHeight / 2, active: false, scale, "右上 (非アクティブ)", out _);
            var listA = (FrameworkElement)viewA.FindName("FileList")!;
            var listA1 = Offset(listA, root);

            // ---- 選んでも幅が変わらない (SemiBold の幅を先に取ってある) ----
            var before = TabRoots(stripA).Select(r => r.TransformToAncestor(stripA).TransformBounds(new Rect(r.RenderSize))).ToList();
            service.ActivateTab(normal);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(200);
            var after = TabRoots(stripA).Select(r => r.TransformToAncestor(stripA).TransformBounds(new Rect(r.RenderSize))).ToList();
            Isolation.Check(before.Count == after.Count && before.Zip(after).All(p => Math.Abs(p.First.Left - p.Second.Left) < 0.01
                    && Math.Abs(p.First.Top - p.Second.Top) < 0.01 && Math.Abs(p.First.Width - p.Second.Width) < 0.01),
                "選ぶタブを変えても、どのタブの位置も幅も変わらない (折り返しが動かない)");
            service.ActivateTab(firstA);
            Ui.WaitFor(200);

            context.Shoot("a");
            var cardA = Card(viewA);
            var cardB = Card(viewB);
            var top = Offset(cardA, root);
            context.ShootRegion(new Rect(top.X - 4, top.Y - 4, Offset(cardB, root).X + cardB.ActualWidth - top.X + 8, stripA.ActualHeight + 12), 3, "tabs-a");

            // ---- 右上をアクティブに: 色だけが入れ替わり、中身は動かない ----
            service.ActivatePane(paneB.Model);
            Ui.WaitFor(300);
            Isolation.Check(paneB.IsActive && !paneA.IsActive, "右上がアクティブになった");
            CheckTab(b(bLocked), "選択中のロック (アクティブになったペイン)", bg: "Tnd.AccentTint", border: "Tnd.AccentRing", text: "Tnd.Text1", semiBold: true, close: false);
            CheckTab(a(firstA), "選択 (非アクティブになったペイン)", bg: "Tnd.Subtle", border: "Tnd.InactiveSelectionRing", text: "Tnd.Text1", semiBold: true, close: true);
            var bmp2 = Ui.RenderWindowContent(context.Window, scale);
            CheckEdge(bmp2, root, viewA, Offset(bodyB, viewB).Y + bodyB.ActualHeight / 2, active: false, scale, "左上 (非アクティブになった)", out var contentA2);
            CheckEdge(bmp2, root, viewB, Offset(bodyB, viewB).Y + bodyB.ActualHeight / 2, active: true, scale, "右上 (アクティブになった)", out _);
            var listA2 = Offset(listA, root);
            Isolation.Check(listA1 == listA2 && contentA1 == contentA2 && contentA1 > 0,
                $"左上の中身が動かない: 一覧の左上 ({listA1.X:0.##}, {listA1.Y:0.##}) → ({listA2.X:0.##}, {listA2.Y:0.##})、縁の内側の最初の画素 x = {contentA1} → {contentA2}");
            context.Shoot("b");
            context.ShootRegion(new Rect(top.X - 4, top.Y - 4, Offset(cardB, root).X + cardB.ActualWidth - top.X + 8, stripA.ActualHeight + 12), 3, "tabs-b");

            CheckPressStamps(service, paneA, paneB, viewA, stripA, firstA, normal);
        }
        finally
        {
            service.ActivatePane(paneA.Model);
            foreach (var t in opened)
            {
                service.SetLocked(t, false);
                service.SetPinned(t, false);
                service.CloseTab(t);
            }
            service.ActivateTab(firstA);
            Ui.WaitFor(300);
        }
    }

    /// <summary>
    /// 0.4.0 Task 2 直し 1 (指摘 A): アクティブでないペインのタブを左ボタンで押すと、ペインの押下 (<see cref="PaneView.MouseDownCore"/>) は先にペインを切り替えず、
    /// タブバー (<see cref="TndFinder.App.Controls.TabStrip.LeftDownCore"/>) の ActivateTab に任せる: 押す前に表示していたタブ (<paramref name="shown"/>) に「最後に使った時刻」が付かない。
    /// 一覧の所・閉じるボタン・右ボタンの押下は、今までどおり、ペインの押下がペインを切り替える (見張り)。本物のマウスは使わず、要素と点を渡して呼ぶ。
    /// 時計は本物なので、押す前に 30 ms 待ち、押す前に控えた値と比べる。
    /// </summary>
    private static void CheckPressStamps(TndFinder.Core.Workspaces.WorkspaceService service, PaneViewModel paneA, PaneViewModel paneB, PaneView viewA,
        TndFinder.App.Controls.TabStrip stripA, TabModel shown, TabModel other)
    {
        var surface = (FrameworkElement)stripA.FindName("Surface")!;
        var otherRoot = RootOf(stripA, VmOf(paneA, other));
        var otherTitle = Part<TextBlock>(otherRoot, "TitleText");
        var inSurface = otherRoot.TransformToAncestor(surface).Transform(new Point(otherRoot.ActualWidth / 2, otherRoot.ActualHeight / 2));
        var inStrip = otherRoot.TransformToAncestor(stripA).Transform(new Point(otherRoot.ActualWidth / 2, otherRoot.ActualHeight / 2));
        var left = System.Windows.Input.MouseButton.Left;

        // 1. 左ボタンでタブを押す: ペインの押下 → タブバーの押下の順 (本物のマウスと同じ順)
        service.ActivatePane(paneB.Model);
        Ui.WaitFor(30);
        var shownBefore = shown.LastActivated;
        var otherBefore = other.LastActivated;
        viewA.MouseDownCore(left, otherTitle, inSurface);
        // 時計に頼らない確かめ: ペインの押下の直後 (タブの切り替えの前) は、押したペインはまだアクティブでない
        Isolation.Check(!paneA.IsActive && paneB.IsActive,
            $"タブの上の左ボタンでは、ペインの押下はペインを切り替えない (押下の直後: 左上 {(paneA.IsActive ? "アクティブ" : "非アクティブ")}、右上 {(paneB.IsActive ? "アクティブ" : "非アクティブ")})");
        stripA.LeftDownCore(otherTitle, inSurface, inStrip);
        stripA.CancelDrag();
        Isolation.Check(paneA.IsActive && ReferenceEquals(service.ActiveTab, other),
            $"アクティブでないペインのタブを押すと、そのペインとそのタブがアクティブ (左上 {(paneA.IsActive ? "アクティブ" : "非アクティブ")})");
        Isolation.Check(shown.LastActivated == shownBefore && other.LastActivated > otherBefore,
            $"押す前に表示していたタブの時刻は変わらない ({shownBefore:HH:mm:ss.fff} → {shown.LastActivated:HH:mm:ss.fff})、押したタブの時刻は新しい ({otherBefore:HH:mm:ss.fff} → {other.LastActivated:HH:mm:ss.fff})");

        // 2. 見張り: 一覧の所 (タブでない所) の押下は、ペインの押下がペインを切り替え、表示しているタブに時刻が付く
        var list = (FrameworkElement)viewA.FindName("FileList")!;
        service.ActivatePane(paneB.Model);
        Ui.WaitFor(30);
        var listBefore = other.LastActivated;
        viewA.MouseDownCore(left, list, new Point(-1, -1));
        Isolation.Check(paneA.IsActive && other.LastActivated > listBefore,
            $"見張り: 一覧の所の押下でペインがアクティブになり、表示しているタブに時刻が付く ({listBefore:HH:mm:ss.fff} → {other.LastActivated:HH:mm:ss.fff})");

        // 3. 見張り: 閉じるボタンの上の左ボタン、タブの上の右ボタンは、ペインのアクティブ化を飛ばさない
        service.ActivatePane(paneB.Model);
        viewA.MouseDownCore(left, Part<Button>(otherRoot, "CloseButton"), inSurface);
        var byClose = paneA.IsActive;
        service.ActivatePane(paneB.Model);
        viewA.MouseDownCore(System.Windows.Input.MouseButton.Right, otherTitle, inSurface);
        var byRight = paneA.IsActive;
        Isolation.Check(byClose && byRight,
            $"見張り: 閉じるボタンの上の左ボタン ({(byClose ? "切り替えた" : "切り替えない")})・タブの上の右ボタン ({(byRight ? "切り替えた" : "切り替えない")}) は、ペインの押下がペインを切り替える");
    }

    private static void CheckTab(Border tab, string label, string? bg, string? border, string text, bool semiBold, bool close)
    {
        var title = Part<TextBlock>(tab, "TitleText");
        var closeButton = Part<Button>(tab, "CloseButton");
        var bgOk = bg is null ? IsTransparent(tab.Background) : Is(tab.Background, bg);
        var borderOk = border is null ? IsTransparent(tab.BorderBrush) : Is(tab.BorderBrush, border);
        Isolation.Check(bgOk && borderOk && Is(title.Foreground, text) && (title.FontWeight == FontWeights.SemiBold) == semiBold
                && (closeButton.Visibility == Visibility.Visible) == close,
            $"{label}: 地 {bg ?? "なし"} / 枠 {border ?? "なし"} / 文字 {text}{(semiBold ? " SemiBold" : "")} / × {(close ? "あり" : "なし")}" +
            $" (地 {Describe(tab.Background)}、枠 {Describe(tab.BorderBrush)}、文字 {Describe(title.Foreground)} {title.FontWeight}、× {closeButton.Visibility})");
    }

    /// <summary>印の有無と色、並び (ピン → ロック → 名前)。ピンは 12 の塗りの印 (Pin)、ロックは 12 × 12 で塗り Lock・輪郭 LockLine。</summary>
    private static void CheckMarks(Border tab, string label, bool pin, bool lockMark)
    {
        var pinGlyph = Part<TextBlock>(tab, "PinGlyph");
        var lockGlyph = Part<Grid>(tab, "LockGlyph");
        var title = Part<TextBlock>(tab, "TitleText");
        Isolation.Check((pinGlyph.Visibility == Visibility.Visible) == pin && (lockGlyph.Visibility == Visibility.Visible) == lockMark,
            $"{label}: ピンの印 {(pin ? "あり" : "なし")}・ロックの印 {(lockMark ? "あり" : "なし")} ({pinGlyph.Visibility} / {lockGlyph.Visibility})");
        var titleX = title.TransformToAncestor(tab).Transform(new Point(0, 0)).X;
        if (pin)
        {
            Isolation.Check(Is(pinGlyph.Foreground, "Tnd.Pin") && pinGlyph.FontSize == 12 && pinGlyph.Text == char.ConvertFromUtf32(0xE842),
                $"{label}: ピンの印は 12・塗り (U+E842)・Pin の色");
            Isolation.Check(pinGlyph.TransformToAncestor(tab).Transform(new Point(0, 0)).X < titleX, $"{label}: ピンの印は名前の左");
        }
        if (lockMark)
        {
            var body = Descendants<Border>(lockGlyph).Single();
            var shackle = Descendants<System.Windows.Shapes.Path>(lockGlyph).Single();
            Isolation.Check(Math.Abs(lockGlyph.ActualWidth - 12) < 0.01 && Math.Abs(lockGlyph.ActualHeight - 12) < 0.01
                    && Is(body.Background, "Tnd.Lock") && Is(body.BorderBrush, "Tnd.LockLine") && Is(shackle.Stroke, "Tnd.LockLine"),
                $"{label}: ロックの印は 12 × 12、塗り Lock・輪郭 LockLine");
            var lockX = lockGlyph.TransformToAncestor(tab).Transform(new Point(0, 0)).X;
            Isolation.Check(lockX < titleX && (!pin || pinGlyph.TransformToAncestor(tab).Transform(new Point(0, 0)).X < lockX),
                $"{label}: ロックの印は名前の左{(pin ? "、ピンの右" : "")}");
        }
    }

    /// <summary>タブの左端の 3 列 (デバイス px) のどこかに輪の色がある (輪は 1 DIP。半端な位置では隣の列にずれる)。</summary>
    private static void CheckRing(System.Windows.Media.Imaging.BitmapSource bmp, FrameworkElement root, Border tab, string key, string what)
    {
        var at = Local(tab, root, 0, 13);
        var expected = ColorOn(key, "Tnd.Surface");
        var seen = new List<string>();
        var found = false;
        for (var dx = -1; dx <= 1; dx++)
        {
            var p = Ui.PixelAt(bmp, (int)Math.Round(at.X) + dx, (int)Math.Round(at.Y));
            seen.Add($"#{p:X6}");
            found |= p == expected;
        }
        Isolation.Check(found, $"{what} #{expected:X6} ({string.Join(" ", seen)})");
    }

    /// <summary>タブの列はカードの中: カードの縁のすぐ内側から始まり、カードの幅いっぱい。</summary>
    private static void CheckStripInsideCard(PaneView view, string label)
    {
        var card = Card(view);
        var strip = StripOf(view);
        var at = strip.TransformToAncestor(card).Transform(new Point(0, 0));
        var edge = view.EdgeThickness;
        Isolation.Check(Math.Abs(at.X - edge) < 0.01 && Math.Abs(at.Y - edge) < 0.01 && Math.Abs(strip.ActualWidth - (card.ActualWidth - 2 * edge)) < 0.01,
            $"{label}: タブの列はカードの中の一番上 (縁 {edge:0.##} の内側 ({at.X:0.##}, {at.Y:0.##})、幅 {strip.ActualWidth:0.##} / カード {card.ActualWidth:0.##})");
    }
}
