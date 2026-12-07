using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Layout;
using TndFinder.Core.Model;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>ペインのカードとタブの場面 (pane-tabs-states / pane-tabs-6rows / panes-2x2、ui-refresh Task 5) が共有する道具と主張。</summary>
internal static class PaneChecks
{
    public static FrameworkElement Root(SceneContext context) => (FrameworkElement)context.Window.Content;

    /// <summary>アクティブなグループのペインの View (並びは ViewModel のペインの順)。</summary>
    public static PaneView ViewOf(SceneContext context, PaneViewModel pane) =>
        Descendants<PaneView>(Root(context)).First(v => ReferenceEquals(v.DataContext, pane));

    public static TabStrip StripOf(PaneView view) => (TabStrip)view.FindName("TabBar")!;

    public static FrameworkElement Card(PaneView view) => (FrameworkElement)view.FindName("Card")!;

    public static ScrollViewer Scroller(TabStrip strip) => (ScrollViewer)strip.FindName("Scroller")!;

    /// <summary>タブの見た目の枠 (TabTemplate の TabRoot)。並びは表示の順。</summary>
    public static List<Border> TabRoots(TabStrip strip) =>
        Descendants<Border>(strip).Where(b => b.Name == "TabRoot" && b.DataContext is TabViewModel).ToList();

    public static Border RootOf(TabStrip strip, TabViewModel tab) => TabRoots(strip).Single(b => ReferenceEquals(b.DataContext, tab));

    public static T Part<T>(Border tabRoot, string name) where T : FrameworkElement =>
        Descendants<T>(tabRoot).First(e => e.Name == name);

    public static TabViewModel VmOf(PaneViewModel pane, TabModel model) => pane.Tabs.Single(t => ReferenceEquals(t.Model, model));

    /// <summary>ブラシの色がリソース <paramref name="key"/> (Tnd.* など) の色と同じか (透明どうしも同じとみなす)。</summary>
    public static bool Is(Brush? brush, string key)
    {
        if (brush is not SolidColorBrush b || Application.Current.Resources[key] is not SolidColorBrush r)
        {
            return false;
        }
        return b.Color == r.Color || (b.Color.A == 0 && r.Color.A == 0);
    }

    public static bool IsTransparent(Brush? brush) => brush is null || brush is SolidColorBrush { Color.A: 0 };

    /// <summary>
    /// 不透明のリソース (Tnd.Base、Tnd.Text1 …) の色 (0xRRGGBB)。半透明のトークン (Subtle / Stroke / Hover / AccentTint / AccentRing と、それを使う派生のキー) は
    /// 画素の色が下の面で決まるので、ここでは受け付けない (<see cref="ColorOn(string, string)"/> を使う)。
    /// </summary>
    public static uint ColorOf(string key)
    {
        var c = ((SolidColorBrush)Application.Current.Resources[key]).Color;
        if (c.A != 0xFF)
        {
            throw new InvalidOperationException($"{key} は半透明 (#{c.A:X2}{Rgb(c):X6}) なので、下の面を決めて ColorOn で重ねた色を使います");
        }
        return Rgb(c);
    }

    /// <summary>リソースのブラシの色 (0xAARRGGBB。半透明のトークンも比べられる)。</summary>
    public static uint ArgbOf(string key) => Argb(((SolidColorBrush)Application.Current.Resources[key]).Color);

    /// <summary>リソース <paramref name="key"/> のブラシを、リソース <paramref name="underKey"/> の色 (不透明) の面に 1 回重ねた画素の色 (0xRRGGBB)。</summary>
    public static uint ColorOn(string key, string underKey) => ColorOn(key, ColorOf(underKey));

    /// <summary>リソース <paramref name="key"/> のブラシを、不透明の面 <paramref name="under"/> (0xRRGGBB) に 1 回重ねた画素の色 (0xRRGGBB)。</summary>
    public static uint ColorOn(string key, uint under) =>
        TndFinder.Core.Theme.ContrastMath.Over(Argb(((SolidColorBrush)Application.Current.Resources[key]).Color), 0xFF000000u | under) & 0xFFFFFFu;

    public static string Describe(Brush? brush) => brush is SolidColorBrush b ? $"#{b.Color.A:X2}{Rgb(b.Color):X6}" : brush?.ToString() ?? "null";

    /// <summary>
    /// カードの左の縁を、ある高さ (カードの中の DIP) で左から右へ読む。返すのは「縁の色の画素の数」と「縁の内側の最初の画素の X」(デバイス px)。
    /// アクティブ: Accent の画素が外 + 内の輪の数だけ並ぶ。非アクティブ: Base (外の輪、地と同じ) のあとに Stroke の画素が内の輪の数だけ並ぶ。
    /// </summary>
    public static void CheckEdge(BitmapSource bmp, FrameworkElement root, PaneView view, double yInCard, bool active, double scale, string label,
        out int contentX)
    {
        var card = Card(view);
        var (outer, inner) = CardEdgeMath.EdgePx(scale);
        var at = Local(card, root, 0, yInCard);
        var y = (int)Math.Round(at.Y);
        var x0 = (int)Math.Round(at.X);
        var accent = ColorOf("Tnd.Accent");
        // 内の輪 (CardEdge の枠) は外のカードの Surface の地の上に描かれる (Border は地を枠の内側にだけ塗る)
        var stroke = ColorOn("Tnd.Stroke", "Tnd.Surface");
        var row = new List<uint>();
        for (var x = x0 - 3; x <= x0 + outer + inner + 3; x++)
        {
            row.Add(Ui.PixelAt(bmp, x, y));
        }
        var accents = row.Count(p => p == accent);
        var strokes = row.Count(p => p == stroke && p != accent);
        var lastEdge = row.FindLastIndex(p => p == (active ? accent : stroke));
        contentX = lastEdge < 0 ? -1 : x0 - 3 + lastEdge + 1;
        var text = string.Join(" ", row.Select(p => $"#{p:X6}"));
        if (active)
        {
            Isolation.Check(accents == outer + inner, $"{label}: 縁が Accent の {outer + inner} デバイス px ({accents} 個: {text})");
        }
        else
        {
            Isolation.Check(accents == 0 && strokes == inner && row.IndexOf(stroke) > 0 && row[row.IndexOf(stroke) - 1] == ColorOf("Tnd.Base"),
                $"{label}: 縁が Base の外の輪 + Stroke の {inner} デバイス px (Stroke {strokes} 個、Accent {accents} 個: {text})");
        }
    }

    /// <summary>
    /// 矩形 (要素の中の DIP) の画素のうち、<paramref name="key"/> の色に最も近いものの差 (チャンネルの差の最大)。文字の芯の画素が文字の色そのものかを見る。
    /// </summary>
    public static int NearestDistance(BitmapSource bmp, FrameworkElement root, FrameworkElement element, string key)
    {
        var target = ColorOf(key);
        var a = Local(element, root, 0, 0);
        var b = Local(element, root, element.ActualWidth, element.ActualHeight);
        var best = int.MaxValue;
        for (var y = (int)Math.Floor(a.Y); y <= (int)Math.Ceiling(b.Y); y++)
        {
            for (var x = (int)Math.Floor(a.X); x <= (int)Math.Ceiling(b.X); x++)
            {
                var p = Ui.PixelAt(bmp, x, y);
                var d = Math.Max(Math.Abs((int)((p >> 16) & 0xFF) - (int)((target >> 16) & 0xFF)),
                    Math.Max(Math.Abs((int)((p >> 8) & 0xFF) - (int)((target >> 8) & 0xFF)), Math.Abs((int)(p & 0xFF) - (int)(target & 0xFF))));
                best = Math.Min(best, d);
            }
        }
        return best;
    }

    /// <summary>行 (タブの上端の Y) の数。</summary>
    public static int RowCount(TabStrip strip)
    {
        var surface = (FrameworkElement)strip.FindName("Surface")!;
        return TabRoots(strip).Select(r => Math.Round(r.TransformToAncestor(surface).Transform(new Point(0, 0)).Y, 1)).Distinct().Count();
    }

    /// <summary>
    /// 寸法 (設計 5.6、間は UI 仕様書「ペインのタブ」): どのタブも高さ 26・角丸 6、同じ行で隣り合うタブの間はタブバーの <see cref="TabStrip.TabGap"/>
    /// (区切り線ありで 9、なしで 2)、最初のタブがタブの列の左上から (8, 6)、どの行の最後のタブもタブの列の右端から 8 以上内側 (「他 N ▾」も)、
    /// 最後の行の下からタブの列の下端まで 4 (スクロールバーが無いとき)。
    /// </summary>
    public static void CheckGeometry(TabStrip strip, string label)
    {
        // 表示しているタブだけ、表示の順に (行の数の上限で隠れたタブは大きさ 0 で左上に置かれるので数えない)
        var roots = strip.RowPanel is { } panel
            ? panel.DisplayOrder.Select(i => Descendants<Border>(panel.ChildAt(i)!).First(b => b.Name == "TabRoot")).ToList()
            : TabRoots(strip);
        var bad = roots.Where(r => Math.Abs(r.ActualHeight - 26) > 0.01 || r.CornerRadius != new CornerRadius(6)).ToList();
        Isolation.Check(roots.Count > 0 && bad.Count == 0, $"{label}: タブ {roots.Count} 個がどれも高さ 26・角丸 6 (違うもの {bad.Count})");
        // 位置の決まりは、スクロールする所 (Scroller) の中の物。ペインのつかむ印の列 (R06) はその外なので、原点は Scroller にする
        var area = Scroller(strip);
        var rects = roots.Select(r => r.TransformToAncestor(area).TransformBounds(new Rect(r.RenderSize))).ToList();
        var gaps = new List<double>();
        for (var i = 1; i < rects.Count; i++)
        {
            if (Math.Abs(rects[i].Top - rects[i - 1].Top) < 0.5)
            {
                gaps.Add(rects[i].Left - rects[i - 1].Right);
            }
        }
        var gap = strip.TabGap;
        Isolation.Check(gaps.All(g => Math.Abs(g - gap) < 0.01),
            $"{label}: 同じ行のタブの間 {gap} ({string.Join(" ", gaps.Select(g => g.ToString("0.##")).Distinct())})");
        Isolation.Check(Math.Abs(rects[0].Left - 8) < 0.01 && Math.Abs(rects[0].Top - 6) < 0.01,
            $"{label}: 最初のタブはタブの列のスクロールする所の左上から (8, 6) ({rects[0].Left:0.##}, {rects[0].Top:0.##})");
        var scrollBar = area.ComputedVerticalScrollBarVisibility == Visibility.Visible;
        var rightmost = rects.Where(r => r.Width > 0).Max(r => r.Right);
        if (strip.RowPanel is { IsMoreShown: true })
        {
            rightmost = Math.Max(rightmost, strip.MoreButton.TransformToAncestor(area).TransformBounds(new Rect(strip.MoreButton.RenderSize)).Right);
        }
        Isolation.Check(scrollBar || rightmost <= area.ActualWidth - 8 + 0.01,
            $"{label}: 右端のタブ (と「他 N ▾」) はタブの列のスクロールする所の右端から 8 以上内側 (右端 {rightmost:0.##} / スクロールする所の幅 {area.ActualWidth:0.##}{(scrollBar ? "、スクロールバーあり: 見ない" : "")})");
        if (area.ComputedVerticalScrollBarVisibility != Visibility.Visible)
        {
            var bottom = area.ActualHeight - rects.Max(r => r.Bottom);
            Isolation.Check(Math.Abs(bottom - 4) < 0.01, $"{label}: 最後の行の下からタブの列のスクロールする所の下端まで 4 ({bottom:0.##})");
        }
    }
}
