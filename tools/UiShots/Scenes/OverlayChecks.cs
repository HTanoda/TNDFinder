using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TndFinder.App.Controls;
using TndFinder.Core.Layout;
using static UiShots.Scenes.PaneChecks;

namespace UiShots.Scenes;

/// <summary>
/// overlay-* の場面 (feedback-3 H10: 入力欄のある小窓を Popup から窓の中の重ね層 <see cref="OverlayHost"/> へ移した) が共有する道具と主張。
/// 重ね層は主窓の中なので、ハーネスは本物を開いてよい (画面には出ない)。閉じる経路は製品の口を直接呼ぶ (外側の押下 = <see cref="OverlayHost.PressOutside"/>、
/// 非クライアントの押下 = <see cref="OverlayHost.OnNonClientMessage"/>、Esc = 窓へ KeyDown のルーティング イベントを流す)。合成入力・本物のフォーカスは使わない
/// (フォーカスは製品の差し込み口が呼ばれたことだけを主張する)。マウスのボタンの状態は Program が「離れている」に差し替えてある。
/// </summary>
internal static class OverlayChecks
{
    public static OverlayHost Host(Window window) => OverlayHost.GetHost(window)!;

    /// <summary>要素の枠 (重ね層の座標)。</summary>
    public static Rect RectIn(FrameworkElement element, Visual to) => element.TransformToVisual(to).TransformBounds(new Rect(element.RenderSize));

    public static BreadcrumbBar BarOf(TndFinder.App.Views.PaneView view) => (BreadcrumbBar)view.FindName("Breadcrumb")!;

    /// <summary>
    /// 閉じたあとの主張: 層は何も出しておらず (子 0)、当たり判定も外側の面も無く、中身は親を持たず (層は参照を残さない)、最後の理由が <paramref name="expected"/>。
    /// </summary>
    public static bool CheckClosed(OverlayHost host, UIElement content, OverlayCloseReason expected, string label)
    {
        var visualParent = VisualTreeHelper.GetParent(content);
        var logicalParent = LogicalTreeHelper.GetParent(content);
        return Isolation.Check(!host.IsOpen && host.ChildCount == 0 && host.CurrentContent is null && visualParent is null && logicalParent is null
                && host.LastCloseReason == expected && !host.IsHitTestVisible && host.Shield.Visibility == Visibility.Collapsed,
            $"{label}: 層は閉じた (理由 {host.LastCloseReason}、期待 {expected}。子 {host.ChildCount}、中身の親 {visualParent?.GetType().Name ?? "なし"} / {logicalParent?.GetType().Name ?? "なし"}、" +
            $"当たり判定 {host.IsHitTestVisible}、外側の面 {host.Shield.Visibility})");
    }

    /// <summary>
    /// 中身の入れ物 (層の中の、中身の親) が Tab / Ctrl+Tab / 矢印のフォーカス移動を中で回す (Cycle) か (修正 S2)。囲いが無いと、Tab で主窓の次の止まり場所へ
    /// フォーカスが出る (Popup のころは別の視覚の根なので中で回っていた)。本物の Tab は要手動確認。
    /// </summary>
    public static bool CheckKeyboardContained(UIElement content, string label)
    {
        var frame = VisualTreeHelper.GetParent(content) as DependencyObject;
        var tab = frame is null ? default : KeyboardNavigation.GetTabNavigation(frame);
        var ctrl = frame is null ? default : KeyboardNavigation.GetControlTabNavigation(frame);
        var dir = frame is null ? default : KeyboardNavigation.GetDirectionalNavigation(frame);
        return Isolation.Check(frame is not null && tab == KeyboardNavigationMode.Cycle && ctrl == KeyboardNavigationMode.Cycle && dir == KeyboardNavigationMode.Cycle,
            $"{label}: 中身の入れ物は Tab / Ctrl+Tab / 矢印のフォーカス移動を中で回す (Tab {tab}、Ctrl+Tab {ctrl}、矢印 {dir}。本物の Tab は要手動確認)");
    }

    /// <summary>キーのルーティング イベントを要素に直接流す (合成入力ではない。フォーカスも動かさない)。</summary>
    public static void RaiseKey(UIElement target, Window window, RoutedEvent routedEvent, Key key) =>
        target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, Environment.TickCount, key) { RoutedEvent = routedEvent });

    /// <summary>
    /// 窓の非アクティブ化を、製品が購読している <see cref="Window.Deactivated"/> の経路で起こす (窓の保護されたメソッド OnDeactivated を呼ぶ。
    /// ハーネスの窓は一度もアクティブにならないので、本物の非アクティブ化は来ない。OS のアクティブ状態は変えない)。
    /// </summary>
    public static void RaiseDeactivated(Window window) =>
        typeof(Window).GetMethod("OnDeactivated", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { EventArgs.Empty });

    /// <summary>
    /// 窓の大きさを 1 DIP だけ変えて戻す (製品が購読している SizeChanged の経路。左上は動かさないので画面外のまま。戻したあとで (c) を確かめ直す)。
    /// </summary>
    public static void NudgeWindowSize(Window window)
    {
        window.Width += 1;
        Ui.Pump();
        window.Width -= 1;
        Ui.WaitFor(300);
        Isolation.CheckOffScreen(window, "窓の大きさを 1 DIP 変えて戻したあと");
    }

    /// <summary>層の中の点 (DIP) の当たり判定が外側の面か。</summary>
    public static bool HitsShield(FrameworkElement root, OverlayHost host, Point inHost)
    {
        var p = host.TranslatePoint(inHost, root);
        return OverlayHost.IsShield(root.InputHitTest(p));
    }

    /// <summary>
    /// 箱 (<paramref name="box"/>、窓の中身の DIP) の 4 辺の縁の画素を、窓の DPI の画像で読む。どの辺も、縁の画素 (外側の 1 デバイス px) が
    /// 「箱の地 (<paramref name="fillKey"/>) の上に <c>Tnd.Stroke</c> を 1 回重ねた色」そのもの (枠は箱自身の地の上に描くので、箱の下が Surface でも Base でも
    /// 線の画素や文字でも同じ。中身をデバイス ピクセルにそろえて置くので、にじまない)、その外は枠の色でない、5 DIP 内側は <paramref name="fillKey"/> の色。
    /// 左右の辺は箱の高さの中央、上下の辺は幅の中央で読む。枠の色と地の色が違うこと (ハイコントラストでも枠が見える) も見る。
    /// </summary>
    public static void CheckBoxEdge(Window window, Rect box, string fillKey, string label)
    {
        var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
        var bmp = Ui.RenderWindowContent(window, scale);
        var fill = ColorOf(fillKey);
        var stroke = ColorOn("Tnd.Stroke", fill);
        var left = (int)Math.Round(box.Left * scale);
        var top = (int)Math.Round(box.Top * scale);
        var right = (int)Math.Round(box.Right * scale) - 1;
        var bottom = (int)Math.Round(box.Bottom * scale) - 1;
        var midX = (int)Math.Round((box.Left + box.Width / 2) * scale);
        var midY = (int)Math.Round((box.Top + box.Height / 2) * scale);
        var inset = (int)Math.Round(5 * scale);
        // ハイコントラストでは枠も隣の欄の枠も同じ WindowText なので、外の画素が同じ色でも枠の外とは見分けられない (上の辺は欄の下の枠に接する)
        var highContrast = ReferenceEquals(Application.Current.Resources["Tnd.Stroke"], SystemColors.WindowTextBrush);
        foreach (var (side, ex, ey, dx, dy) in new[]
                 {
                     ("左", left, midY, -1, 0), ("右", right, midY, 1, 0), ("上", midX, top, 0, -1), ("下", midX, bottom, 0, 1),
                 })
        {
            var run = Enumerable.Range(-2, 5).Select(d => $"#{Ui.PixelAt(bmp, ex - d * dx, ey - d * dy):X6}");
            var edge = Ui.PixelAt(bmp, ex, ey);
            var outside = Ui.PixelAt(bmp, ex + dx, ey + dy);
            var inner = Ui.PixelAt(bmp, ex - inset * dx, ey - inset * dy);
            // 免除は上の辺だけ (欄の下の枠に接するのは上の辺。左・右・下はハイコントラストでも外が枠の色でないことを主張する)
            Isolation.Check(edge == stroke && (outside != stroke || (highContrast && side == "上")) && Distance(inner, fill) <= 2 && Distance(stroke, fill) > 0,
                $"{label}: {side}の縁のデバイス px が {fillKey} の上の Tnd.Stroke #{stroke:X6} そのもの (外から内へ {string.Join(" ", run)}、({ex},{ey})、倍率 {scale})、" +
                $"外は #{outside:X6}、5 DIP 内側は {fillKey} #{fill:X6} (#{inner:X6})");
        }
    }

    public static int Distance(uint p, uint q) =>
        Math.Max(Math.Abs((int)((p >> 16) & 0xFF) - (int)((q >> 16) & 0xFF)),
            Math.Max(Math.Abs((int)((p >> 8) & 0xFF) - (int)((q >> 8) & 0xFF)), Math.Abs((int)(p & 0xFF) - (int)(q & 0xFF))));

    /// <summary>箱のまわり 12 DIP を含めて、窓の中に収めた矩形 (部位を目で見る切り出し用)。</summary>
    public static Rect Around(Rect box, FrameworkElement root)
    {
        var r = new Rect(box.Left - 12, box.Top - 12, box.Width + 24, box.Height + 24);
        r.Intersect(new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        return new Rect(Math.Floor(r.X), Math.Floor(r.Y), Math.Floor(r.Width), Math.Floor(r.Height));
    }

    /// <summary>層が置いた矩形が、層の中に収まっている。</summary>
    public static bool Inside(Rect box, OverlayHost host) =>
        box.Left >= -0.01 && box.Top >= -0.01 && box.Right <= host.ActualWidth + 0.01 && box.Bottom <= host.ActualHeight + 0.01;

    /// <summary>1 デバイス ピクセル (DIP) + 小さな余裕。置く矩形の左上はデバイス ピクセルにそろえるので、基準との差はこれ未満 (修正 S9)。</summary>
    public static double Px(Window window) => 1 / VisualTreeHelper.GetDpi(window).DpiScaleX + 0.01;

    /// <summary>DIP の値が窓の DPI のデバイス ピクセルの整数か。</summary>
    public static bool IsWhole(double dip, Window window)
    {
        var device = dip * VisualTreeHelper.GetDpi(window).DpiScaleX;
        return Math.Abs(device - Math.Round(device)) < 0.01;
    }

    public static string Describe(Rect r) => $"({r.Left:0.##},{r.Top:0.##})-({r.Right:0.##},{r.Bottom:0.##})";

    public static TextBox Box(FrameworkElement root, string name) => (TextBox)root.FindName(name)!;
}
