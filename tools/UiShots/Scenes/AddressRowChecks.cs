using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Settings;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>1 つの address-row 場面の条件。</summary>
/// <param name="PaneWidth">ペインの幅 (DIP)。</param>
/// <param name="FilterText">絞り込みの文字 (空なら入れない)。</param>
/// <param name="FilterOn">Features.FilterBar。</param>
/// <param name="Interaction">タブの切り替え・list.filter・Esc・消去の × の確認までやるか (address-row と address-row-filtered)。</param>
internal sealed record AddressRowCase(double PaneWidth, string FilterText, bool FilterOn, bool Interaction);

/// <summary>
/// address-row 系の場面 (ui-refresh Task 6、設計書 5.7) が共有する。グループ 2 (1 ペイン) のペインの幅を決めて、アドレス行を部位ごとに数値で確かめる:
/// 3 つのボタン (28 × 28・角丸 6) / パンくず欄 (高さ 28・角丸 6・Subtle の地、末尾の太字と Text1、ほかは Text2、区切りは 10・Text3) /
/// 絞り込み欄 (幅 230 か 150・高さ 28・角丸 6・Subtle、漏斗、プレースホルダー、「Ctrl+E」か ×) / 行の高さ 36 と下の線が無いこと / 末尾のパンくずが欄の中に見えること。
/// </summary>
internal static class AddressRowChecks
{
    public static void Run(SceneContext context, string scene, AddressRowCase c)
    {
        var main = context.Main;
        var service = main.Service;
        var root = Root(context);
        var group1 = main.ActiveGroup!;
        var group2 = main.Groups[1];
        var opened = new List<TndFinder.Core.Model.TabModel>();
        PaneView? view = null;
        var savedFilterBar = main.Settings.Features.FilterBar;
        try
        {
            service.ActivateGroup(group2.Model);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
            var pane = main.ActiveGroup!.Panes[0];
            view = ViewOf(context, pane);
            view.HorizontalAlignment = HorizontalAlignment.Left;
            view.Width = c.PaneWidth;
            var list = pane.ActiveTab!.List!;
            list.FilterText = c.FilterText;
            main.Settings.Features.FilterBar = c.FilterOn;
            var bar = (BreadcrumbBar)view.FindName("Breadcrumb")!;
            var filter = (FilterField)view.FindName("Filter")!;
            var row = (FrameworkElement)view.FindName("AddressRow")!;
            filter.ApplyDisplaySettings();
            Ui.WaitFor(400);
            Isolation.Check(Math.Abs(view.ActualWidth - c.PaneWidth) < 0.01, $"{scene}: ペインの幅 {c.PaneWidth} ({view.ActualWidth:0.##})");

            CheckButtons(scene, bar);
            CheckFieldHover(scene);
            CheckField(scene, bar, row, c);
            CheckFilter(scene, filter, bar, row, c);
            var scale = VisualTreeHelper.GetDpi(context.Window).DpiScaleX;
            var bmp = Ui.RenderWindowContent(context.Window, scale);
            CheckPixels(scene, bmp, root, bar, filter, c);
            if (c.FilterOn)
            {
                CheckHits(scene, filter, c);
            }
            if (c.Interaction)
            {
                CheckAddressEmptyArea(scene, bar);
            }
            if (c.Interaction)
            {
                CheckInteraction(context, scene, main, pane, view, filter, opened);
            }

            context.Shoot();
            var origin = Offset(row, root);
            context.ShootRegion(new Rect(origin.X, origin.Y - 2, row.ActualWidth, row.ActualHeight + 4), 2, "row");
            if (c.Interaction && c.FilterText.Length == 0)
            {
                ShootEdit(context, scene, pane, bar, row, root);
            }
        }
        finally
        {
            if (view is not null)
            {
                view.ClearValue(FrameworkElement.WidthProperty);
                view.ClearValue(FrameworkElement.HorizontalAlignmentProperty);
            }
            foreach (var t in opened)
            {
                service.CloseTab(t);
            }
            if (main.ActiveGroup?.Panes[0].ActiveTab?.List is { } l)
            {
                l.FilterText = "";
            }
            main.Settings.Features.FilterBar = savedFilterBar;
            if (view?.FindName("Filter") is FilterField f)
            {
                f.ApplyDisplaySettings();
            }
            service.ActivateGroup(group1.Model);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
        }
    }

    /// <summary>
    /// アドレスの編集の見た目 (パンくず欄の中に入力欄が入る)。BeginEdit は入力欄に本物のフォーカスを入れる (画面外の窓が前面になる) ので呼ばず、
    /// 状態だけを ViewModel に入れる (EditText → IsEditing の順で、候補の検索は始まらない)。
    /// </summary>
    private static void ShootEdit(SceneContext context, string scene, PaneViewModel pane, BreadcrumbBar bar, FrameworkElement row, FrameworkElement root)
    {
        var vm = pane.ActiveTab!.Breadcrumb;
        var area = (Border)bar.FindName("AddressArea")!;
        var frame = (Border)bar.FindName("EditFrame")!;
        var host = (FrameworkElement)bar.FindName("CrumbHost")!;
        vm.EditText = pane.ActiveTab.Model.IntendedPath ?? "";
        vm.IsEditing = true;
        Ui.WaitFor(200);
        try
        {
            var f = frame.TransformToAncestor(area).TransformBounds(new Rect(frame.RenderSize));
            Isolation.Check(frame.Visibility == Visibility.Visible && host.Visibility == Visibility.Collapsed && f.Width > 100 && f.Height > 20,
                $"{scene}: 編集中は入力欄がパンくず欄の中に出て、パンくずは隠れる (入力欄 {f.Width:0.#}×{f.Height:0.#}、欄 {area.ActualWidth:0.#}×{area.ActualHeight:0.#})");
            var origin = Offset(row, root);
            context.ShootRegion(new Rect(origin.X, origin.Y - 2, row.ActualWidth, row.ActualHeight + 4), 2, "edit");
        }
        finally
        {
            vm.CancelEdit();
            Ui.Pump();
        }
    }

    /// <summary>
    /// 欄の中のホバーの背景 (Tnd.FieldHover) が、欄の地と見分けられる (各チャンネルの差の最大が 6 以上)。欄の地は Surface の上の Subtle、
    /// ホバーはその上にもう 1 回重なる (どちらも半透明)。
    /// </summary>
    private static void CheckFieldHover(string scene)
    {
        var subtle = ColorOn("Tnd.Subtle", "Tnd.Surface");
        uint hover = ColorOn("Tnd.FieldHover", subtle), plain = ColorOn("Tnd.Hover", subtle);
        static int Dist(uint a, uint b) => Math.Max(Math.Abs((int)((a >> 16) & 0xFF) - (int)((b >> 16) & 0xFF)),
            Math.Max(Math.Abs((int)((a >> 8) & 0xFF) - (int)((b >> 8) & 0xFF)), Math.Abs((int)(a & 0xFF) - (int)(b & 0xFF))));
        Console.WriteLine($"  info {scene}: 欄の地 (Surface の上の Subtle) #{subtle:X6} に対して FieldHover #{hover:X6} (差 {Dist(subtle, hover)})、Hover #{plain:X6} (差 {Dist(subtle, plain)})");
        Isolation.Check(Dist(subtle, hover) >= 6, $"{scene}: 欄の中のホバーの背景は欄の地と見分けられる (差 {Dist(subtle, hover)}、6 以上)");
        // 欄の中のホバーは自分のトークン (2026-11-14 に利用者が決めた: ライトは Hover と同じ、ダークだけ白の α 0x10。ハイコントラストではどちらも ControlLight)
        var dark = ((SolidColorBrush)Application.Current.Resources["Tnd.Text1"]).Color.R > 0x80;
        var highContrast = ReferenceEquals(Application.Current.Resources["Tnd.Hover"], SystemColors.ControlLightBrush);
        var expectedHover = highContrast ? ArgbOf("Tnd.Hover") : TndFinder.Core.Theme.DesignTokens.Get(TndFinder.Core.Theme.Token.FieldHover, dark);
        Isolation.Check(ArgbOf("Tnd.FieldHover") == expectedHover && (highContrast || dark || ArgbOf("Tnd.FieldHover") == ArgbOf("Tnd.Hover")),
            $"{scene}: 欄の中のホバー (Tnd.FieldHover #{ArgbOf("Tnd.FieldHover"):X8}) = トークン #{expectedHover:X8} (ライトは Tnd.Hover #{ArgbOf("Tnd.Hover"):X8} と同じ)");
    }

    private static string HitName(DependencyObject? d)
    {
        for (var n = d; n is not null; n = VisualTreeHelper.GetParent(n))
        {
            if (n is TextBox or Button or Border { Name: "Frame" })
            {
                return $"{n.GetType().Name}{(n is FrameworkElement { Name.Length: > 0 } fe ? "#" + fe.Name : "")}";
            }
            if (n is FilterField)
            {
                break;
            }
        }
        return d?.GetType().Name ?? "なし";
    }

    /// <summary>欄の中の点 (欄の枠の座標) を当たり判定して、何に当たるか。</summary>
    private static string Hit(FilterField filter, double x, double y) =>
        HitName(filter.FrameBorder.InputHitTest(new Point(x, y)) as DependencyObject);

    private static void CheckHits(string scene, FilterField filter, AddressRowCase c)
    {
        var frame = filter.FrameBorder;
        var w = frame.ActualWidth;
        var h = frame.ActualHeight;
        var box = filter.Box;
        var boxLeft = box.TransformToAncestor(frame).Transform(new Point(0, 0)).X;
        var points = new (string Name, double X, double Y)[]
        {
            ("上端の 2 px 下 (文字の欄の上)", boxLeft + box.ActualWidth / 2, 2),
            ("下端の 2 px 上 (文字の欄の下)", boxLeft + box.ActualWidth / 2, h - 2),
            ("漏斗", 14, h / 2),
            ("文字の欄の中央", boxLeft + box.ActualWidth / 2, h / 2),
            ("右端のヒント / ×", w - 14, h / 2),
        };
        // 欄の中のどこを押しても欄にキャレットが入る: 文字の欄 (TextBox) に当たる点は TextBox 自身が処理する (本物のフォーカスなので要手動確認)。
        // 枠 (Frame) に当たる点 (漏斗・「Ctrl+E」) は枠の処理が欄へフォーカスを入れる (差し替え口が欄を受けて 1 回呼ばれる)。× は × のボタンに当たる。
        var focused = new List<TextBox>();
        filter.FocusBoxOverride = focused.Add;
        try
        {
            var hasText = c.FilterText.Length > 0;
            foreach (var p in points)
            {
                var hit = Hit(filter, p.X, p.Y);
                var last = p.Name.StartsWith("右端", StringComparison.Ordinal);
                var expected = last && hasText ? "Button#ClearButton" : last || p.Name == "漏斗" ? "Border#Frame" : "TextBox#FilterBox";
                var before = focused.Count;
                string route;
                if (hit == "Border#Frame")
                {
                    // 枠への押下を流す (合成入力ではなく、ルーティング イベントを枠に起こすだけ)
                    var e = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                    {
                        RoutedEvent = UIElement.MouseLeftButtonDownEvent,
                        Source = frame,
                    };
                    frame.RaiseEvent(e);
                    route = focused.Count == before + 1 && ReferenceEquals(focused[^1], box) ? "枠 → 欄へフォーカス (差し替え口 1 回)" : "フォーカスが入らない";
                }
                else
                {
                    route = hit == "TextBox#FilterBox" ? "文字の欄が自分で処理" : hit == "Button#ClearButton" ? "× のボタンが処理 (枠は動かない)" : "?";
                }
                var ok = hit == expected && (hit != "Border#Frame" || route.StartsWith("枠", StringComparison.Ordinal)) && (hit == "Border#Frame" || focused.Count == before);
                Isolation.Check(ok, $"{scene}: 当たり判定 {p.Name} ({p.X:0.#}, {p.Y:0.#}) → {hit} (期待 {expected})、{route}");
            }
        }
        finally
        {
            filter.FocusBoxOverride = null;
        }
    }

    /// <summary>パンくず欄の空いた所 (パンくずの右) は、パンくずのボタンではなく欄そのものに当たる (押すと編集に入る。OnAddressAreaMouseDown)。</summary>
    private static void CheckAddressEmptyArea(string scene, BreadcrumbBar bar)
    {
        var area = (Border)bar.FindName("AddressArea")!;
        var texts = Descendants<TextBlock>(bar).Where(t => t.Name == "CrumbText" && t.DataContext is Crumb).ToList();
        var right = texts.Max(t => t.TransformToAncestor(area).TransformBounds(new Rect(t.RenderSize)).Right) + 24;
        var glyph = (FrameworkElement)bar.FindName("StateGlyph")!;
        if (right + 10 >= area.ActualWidth)
        {
            Console.WriteLine($"  info {scene}: パンくずの右に空きが無い (欄 {area.ActualWidth:0.#}) ので空きの当たり判定は省く");
            return;
        }
        var x = (right + area.ActualWidth) / 2;
        var hit = area.InputHitTest(new Point(x, 14)) as DependencyObject;
        var inButton = false;
        var inArea = false;
        for (var n = hit; n is not null; n = VisualTreeHelper.GetParent(n))
        {
            inButton |= n is ButtonBase;
            inArea |= ReferenceEquals(n, area);
        }
        Isolation.Check(hit is not null && inArea && !inButton && glyph.Visibility != Visibility.Visible,
            $"{scene}: パンくずの右の空き ({x:0.#}, 14) は {hit?.GetType().Name ?? "なし"} に当たり、ボタンではなく欄の中 (押すと編集に入る。従来どおり)");
    }

    private static void CheckButtons(string scene, BreadcrumbBar bar)
    {
        var names = new[] { "BackButton", "ForwardButton", "NewButton" };
        var buttons = names.Select(n => (Button)bar.FindName(n)!).ToList();
        var sizes = string.Join(" ", buttons.Select(b => $"{b.ActualWidth:0.##}×{b.ActualHeight:0.##}"));
        var radii = buttons.Select(b => Descendants<Border>(b).First(x => x.Name == "Bg").CornerRadius).ToList();
        Isolation.Check(buttons.All(b => Math.Abs(b.ActualWidth - 28) < 0.01 && Math.Abs(b.ActualHeight - 28) < 0.01) && radii.All(r => r == new CornerRadius(6)),
            $"{scene}: 戻る・進む・「+」は 28×28・角丸 6 ({sizes}、角丸 {string.Join(" ", radii.Select(r => r.TopLeft))})");
        Isolation.Check(Math.Abs(bar.ActualHeight - 36) < 0.01, $"{scene}: アドレス行の高さ 36 ({bar.ActualHeight:0.##})");
        Isolation.Check(!Descendants<Border>(bar).Any(b => b.Height == 1 && b.ActualWidth > 100), $"{scene}: 行の下の 1 px の線の要素が無い");
    }

    private static void CheckField(string scene, BreadcrumbBar bar, FrameworkElement row, AddressRowCase c)
    {
        var area = (Border)bar.FindName("AddressArea")!;
        Isolation.Check(Math.Abs(area.ActualHeight - 28) < 0.01 && area.CornerRadius == new CornerRadius(6) && Is(area.Background, "Tnd.Subtle"),
            $"{scene}: パンくず欄は高さ 28・角丸 6・Subtle ({area.ActualHeight:0.##}、{area.CornerRadius.TopLeft}、{Describe(area.Background)})");

        var texts = Descendants<TextBlock>(bar).Where(t => t.Name == "CrumbText" && t.DataContext is Crumb).OrderBy(t => Offset(t, bar).X).ToList();
        var last = texts[^1];
        var others = texts.Take(texts.Count - 1).ToList();
        Isolation.Check(((Crumb)last.DataContext).IsLast && last.FontWeight == FontWeights.SemiBold && Is(last.Foreground, "Tnd.Text1"),
            $"{scene}: 末尾のパンくず「{last.Text}」は Text1・SemiBold ({Describe(last.Foreground)} {last.FontWeight})");
        Isolation.Check(others.All(t => Is(t.Foreground, "Tnd.Text2") && t.FontWeight != FontWeights.SemiBold && t.FontSize == 12),
            $"{scene}: ほかのパンくず {others.Count} 個は 12・Text2・太字でない");
        var chevrons = Descendants<TextBlock>(bar).Where(t => t.Text == char.ConvertFromUtf32(0xE76C) && t.IsVisible).ToList();
        Isolation.Check(chevrons.All(t => t.FontSize == 10 && Is(t.Foreground, "Tnd.Text3")),
            $"{scene}: 見えている区切りの山形 {chevrons.Count} 個は 10・Text3");
        // final F12: 末尾 (今のフォルダー) の後ろには山形を出さない (指す先が無い。畳んだ山形の枠は Collapsed)。見えているほかのパンくずの後ろには出す
        static FrameworkElement AreaOf(TextBlock crumbText)
        {
            DependencyObject d = crumbText;
            while (d is not DockPanel)
            {
                d = VisualTreeHelper.GetParent(d);
            }
            return Descendants<FrameworkElement>(d).First(e => e.Name == "ChevronArea");
        }
        static bool ShowsChevron(FrameworkElement area) =>
            area.IsVisible && Descendants<TextBlock>(area).Any(t => t.Text == char.ConvertFromUtf32(0xE76C) && t.IsVisible);
        var shownOthers = others.Where(t => t.IsVisible).ToList();
        Isolation.Check(AreaOf(last).Visibility == Visibility.Collapsed && !ShowsChevron(AreaOf(last))
                && shownOthers.All(t => ShowsChevron(AreaOf(t))) && chevrons.Count == shownOthers.Count,
            $"{scene}: 末尾のパンくず「{last.Text}」の後ろに山形なし、見えているほかの {shownOthers.Count} 個の後ろには山形あり");

        var area0 = area.TransformToAncestor(bar).TransformBounds(new Rect(area.RenderSize));
        var lastBounds = last.TransformToAncestor(bar).TransformBounds(new Rect(last.RenderSize));
        var natural = new TextBlock { Text = last.Text, FontSize = last.FontSize, FontWeight = last.FontWeight, FontFamily = last.FontFamily };
        natural.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var trimmed = last.ActualWidth + 0.5 < natural.DesiredSize.Width;
        Isolation.Check(last.ActualWidth > 0 && lastBounds.Left >= area0.Left && lastBounds.Right <= area0.Right + 0.01,
            $"{scene}: 末尾のパンくずが欄の中に見えている (欄 {area0.Left:0.#}〜{area0.Right:0.#}、末尾 {lastBounds.Left:0.#}〜{lastBounds.Right:0.#}、" +
            $"文字は{(trimmed ? "「…」で詰めてある" : "全部見えている")}、畳んだ個数 {bar.CrumbPanel?.HiddenCount})");
        var overflow = (Button)bar.FindName("OverflowButton")!;
        // 畳んだ個数が 0 のとき、このボタンは Collapsed のまま一度も配置されないので、中身の TextBlock は見た目の木に入っていない
        // (前の場面がボタンを出していたときだけ入っていた)。場面だけで走らせても確かめられるよう、ボタンの中身そのものを見る
        var overflowGlyph = overflow.Content as TextBlock ?? Descendants<TextBlock>(overflow).FirstOrDefault();
        Isolation.Check(overflowGlyph?.Text == "…", $"{scene}: 畳みのボタンの見た目は「…」(今は {(overflow.Visibility == Visibility.Visible ? "出ている" : "出ていない")})");
        if (!c.FilterOn)
        {
            var right = area.TransformToAncestor(row).TransformBounds(new Rect(area.RenderSize)).Right;
            Isolation.Check(Math.Abs(right - (row.ActualWidth - 8)) < 0.01, $"{scene}: 絞り込み欄が無いとき、パンくず欄は右端の余白 8 までいっぱい ({right:0.##} / {row.ActualWidth - 8:0.##})");
        }
    }

    private static void CheckFilter(string scene, FilterField filter, BreadcrumbBar bar, FrameworkElement row, AddressRowCase c)
    {
        if (!c.FilterOn)
        {
            Isolation.Check(filter.Visibility == Visibility.Collapsed, $"{scene}: Features.FilterBar が false のとき絞り込み欄だけが消える ({filter.Visibility})");
            Isolation.Check(bar.Visibility == Visibility.Visible && bar.ActualWidth > 0, $"{scene}: パンくず欄は残る");
            return;
        }
        var frame = filter.FrameBorder;
        var narrow = row.ActualWidth < PaneView.FilterNarrowBelow;
        var expectedWidth = narrow ? FilterField.NarrowWidth : FilterField.NormalWidth;
        Isolation.Check(filter.IsNarrow == narrow && Math.Abs(frame.ActualWidth - expectedWidth) < 0.01,
            $"{scene}: アドレス行の幅 {row.ActualWidth:0.##} → 絞り込み欄の幅 {expectedWidth} ({frame.ActualWidth:0.##})");
        Isolation.Check(Math.Abs(frame.ActualHeight - 28) < 0.01 && frame.CornerRadius == new CornerRadius(6) && Is(frame.Background, "Tnd.Subtle"),
            $"{scene}: 絞り込み欄は高さ 28・角丸 6・Subtle ({frame.ActualHeight:0.##}、{frame.CornerRadius.TopLeft}、{Describe(frame.Background)})");
        var expectedHolder = narrow ? FilterField.NarrowPlaceholder : FilterField.NormalPlaceholder;
        var funnel = Descendants<TextBlock>(frame).First(t => t.Text == char.ConvertFromUtf32(0xE71C));
        Isolation.Check(funnel.Visibility == Visibility.Visible && Is(funnel.Foreground, "Tnd.Text3"), $"{scene}: 左に漏斗の印 (Text3)");
        var hasText = c.FilterText.Length > 0;
        var placeholder = filter.PlaceholderText;
        var hint = filter.HintText;
        var clear = filter.ClearButtonControl;
        // プレースホルダーと「Ctrl+E」は Text2 (2026-11-14 の利用者の方針 3。前は Text3。漏斗の印は Text3 のまま)
        Isolation.Check(placeholder.Text == expectedHolder && Is(placeholder.Foreground, "Tnd.Text2")
                && (placeholder.Visibility == Visibility.Visible) == !hasText,
            $"{scene}: プレースホルダー「{placeholder.Text}」(Text2 {Describe(placeholder.Foreground)})、{(hasText ? "文字があるので出ない" : "文字が無いので出る")} ({placeholder.Visibility})");
        Isolation.Check(hint.Text == "Ctrl+E" && hint.FontSize == 11 && Is(hint.Foreground, "Tnd.Text2") && (hint.Visibility == Visibility.Visible) == !hasText
                && (clear.Visibility == Visibility.Visible) == hasText,
            $"{scene}: 右端は{(hasText ? "消去の × (「Ctrl+E」は出ない)" : "「Ctrl+E」(11・Text2)、× は出ない")} (ヒント {hint.Visibility} {Describe(hint.Foreground)}、× {clear.Visibility})");
        if (hasText)
        {
            var p = clear.TransformToAncestor(frame).TransformBounds(new Rect(clear.RenderSize));
            Isolation.Check(Math.Abs(clear.ActualWidth - 20) < 0.01 && p.Right <= frame.ActualWidth + 0.01 && filter.Box.Text == c.FilterText,
                $"{scene}: × は欄の右端に収まる、欄の文字は「{filter.Box.Text}」");
        }
        var frameBounds = frame.TransformToAncestor(row).TransformBounds(new Rect(frame.RenderSize));
        var field = (Border)bar.FindName("AddressArea")!;
        var fieldBounds = field.TransformToAncestor(row).TransformBounds(new Rect(field.RenderSize));
        Isolation.Check(Math.Abs(frameBounds.Top - fieldBounds.Top) < 0.01 && Math.Abs(frameBounds.Height - fieldBounds.Height) < 0.01
                && Math.Abs(row.ActualWidth - frameBounds.Right - 8) < 0.01 && Math.Abs(fieldBounds.Right + 8 - frameBounds.Left) < 0.01,
            $"{scene}: 2 つの欄は同じ高さにそろい、間 8、絞り込み欄の右に余白 8 (欄 {fieldBounds.Left:0.#}〜{fieldBounds.Right:0.#}、絞り込み {frameBounds.Left:0.#}〜{frameBounds.Right:0.#}、行 {row.ActualWidth:0.#})");
    }

    private static void CheckPixels(string scene, System.Windows.Media.Imaging.BitmapSource bmp, FrameworkElement root, BreadcrumbBar bar,
        FilterField filter, AddressRowCase c)
    {
        var area = (Border)bar.FindName("AddressArea")!;
        // 欄の地は、カードの Surface に Subtle を 1 回重ねた色 (二重に塗っていない)
        CheckPixel(bmp, Local(area, root, 2, 14), ColorOn("Tnd.Subtle", "Tnd.Surface"), $"{scene}: パンくず欄の地 = Surface の上の Subtle");
        // 行の下の端 (下の線があったところ) はカードの面のまま
        CheckPixel(bmp, Local(bar, root, 2, 35), ColorOf("Tnd.Surface"), $"{scene}: 行の下の端の画素は Surface のまま (線が無い)");
        if (c.FilterOn)
        {
            CheckPixel(bmp, Local(filter.FrameBorder, root, 3, 14), ColorOn("Tnd.Subtle", "Tnd.Surface"), $"{scene}: 絞り込み欄の地 = Surface の上の Subtle");
        }
        // 畳んだクラムは欄の外 (左の遠く) に置かれるので、欄の中に見えている親のクラムを選ぶ
        var crumb = Descendants<Button>(bar).FirstOrDefault(b => b.Name == "CrumbButton" && b.IsVisible && b.DataContext is Crumb { IsLast: false }
            && b.TransformToAncestor(area).TransformBounds(new Rect(b.RenderSize)) is var r && r.Left >= 0 && r.Right <= area.ActualWidth);
        if (crumb is null)
        {
            Console.WriteLine($"  info {scene}: 見えている親のクラムが無いので、クラムのホバーの画素は省く");
        }
        else
        {
            CheckFieldButtonHover(scene, root, crumb, "クラム");
        }
        if (c.FilterOn && filter.ClearButtonControl.IsVisible)
        {
            // ダークの × だけ各チャンネル 1 の差を許す (理由は CheckFieldButtonHover の注記)
            var dark = ((SolidColorBrush)Application.Current.Resources["Tnd.Surface"]).Color.R < 0x80;
            CheckFieldButtonHover(scene, root, filter.ClearButtonControl, "絞り込み欄の消去の ×", tolerance: dark ? 1 : 0);
        }
    }

    /// <summary>
    /// 欄の中のボタン (クラム・消去の ×) のホバー: 塗り (半透明の FieldHover) は欄の地 (Surface の上の Subtle) の上に 1 回だけ重なる。本物のマウスは
    /// 使えないので、トリガーが入れるのと同じ FieldHover をボタンの塗りの部品 (Bg) に入れて描き、戻す。画素は塗りの左端から 2 DIP の所 (印・文字の外)。
    /// </summary>
    private static void CheckFieldButtonHover(string scene, FrameworkElement root, Button button, string what, int tolerance = 0)
    {
        var fill = Descendants<Border>(button).First(b => b.Name == "Bg");
        fill.SetResourceReference(Border.BackgroundProperty, "Tnd.FieldHover");
        Ui.Pump();
        try
        {
            var window = Window.GetWindow(root)!;
            var bmp = Ui.RenderWindowContent(window, VisualTreeHelper.GetDpi(window).DpiScaleX);
            var field = ColorOn("Tnd.Subtle", "Tnd.Surface");
            var once = ColorOn("Tnd.FieldHover", field);
            var twice = ColorOn("Tnd.FieldHover", once);
            var at = Local(fill, root, 2, fill.ActualHeight / 2);
            var actual = Ui.PixelAt(bmp, (int)Math.Round(at.X), (int)Math.Round(at.Y));
            // 呼び出し側が許す差 (tolerance) はダークの消去の × だけ 1。その × は塗り全体が #45464B (1 回ずつの重ねは #44464A) になる。
            // 原因: カードの中身は角丸の切り抜き (PaneView の CardContent.Clip) の中で、透明の中間の層に描いてからカードの Surface に重なる。
            // 絞り込み欄の下 (PaneView の AddressRow) には層の中に不透明の物が無いので、Subtle と FieldHover が層の中で先に合わさってから Surface に重なる
            // (パンくず欄は BreadcrumbBar の DockPanel が不透明の Surface を層の中に塗るので 1 回ずつ)。U-A 修正 V3 で、ハーネスの中だけ AddressRow に
            // 一時的に Surface の地を入れると × も #44464A になることを 1 回確かめた (製品は変えていない)。二重に塗った色とは十分に離れていることも主張する
            // (ハイコントラストでは FieldHover が不透明の ControlLight なので、何回塗っても同じ色。そのときは二重の主張を省く)
            Isolation.Check(Near(actual, once, tolerance) && (twice == once || OverlayChecks.Distance(actual, twice) > 4),
                $"{scene}: ホバー中の{what}の地 #{actual:X6} = 欄の地 #{field:X6} の上の FieldHover #{once:X6} (各チャンネル {tolerance} まで。二重に塗ると #{twice:X6})");
        }
        finally
        {
            fill.ClearValue(Border.BackgroundProperty);
            Ui.Pump();
        }
    }

    /// <summary>
    /// タブの切り替えで欄の文字が替わる / list.filter でフォーカスと全選択 / 古いタブの通知で動かない / 消去の × / Esc (文字があれば消す、無ければ一覧へ戻る)。
    /// </summary>
    private static void CheckInteraction(SceneContext context, string scene, MainViewModel main, PaneViewModel pane, PaneView view, FilterField filter,
        List<TndFinder.Core.Model.TabModel> opened)
    {
        // 本物のキーボード フォーカスは使わない: 画面外の窓の欄に Focus() すると窓が前面になり、利用者の入力先を奪う (この確認の最初の版で起きた)。
        // 窓の中の欄は、フォーカスを入れる処理を「論理フォーカスだけ」に差し替える (FilterField.FocusBoxOverride)。
        // キー・× の確認は、窓に入っていない FilterField (同じ一覧につなぐ) で行う: 窓に入っていない要素には Focus() が届かず、
        // 一覧へ戻す先 (PaneView → FileListView.FocusList の本物のフォーカス) にも繋がらない
        var box = filter.Box;
        var tabA = pane.ActiveTab!;
        var listA = tabA.List!;
        var textA = listA.FilterText;
        var focusCalls = 0;
        filter.FocusBoxOverride = _ => focusCalls++;
        var keyboardBefore = Keyboard.FocusedElement;
        try
        {
            // ---- list.filter: フォーカスと全選択 ----
            var ctx = main.ContextForActive();
            Isolation.Check(main.Commands.CanRun(CommandIds.ListFilter, ctx), $"{scene}: list.filter が実行できる");
            main.Commands.Run(CommandIds.ListFilter, ctx);
            Ui.Pump();
            Isolation.Check(focusCalls == 1, $"{scene}: list.filter で絞り込み欄にフォーカスを入れる処理が 1 回呼ばれる (呼び出し {focusCalls} 回)");
            Isolation.Check(box.SelectionLength == box.Text.Length && box.Text == textA, $"{scene}: list.filter で全選択 ({box.SelectionStart}, {box.SelectionLength} / {box.Text.Length})");
            if (!Isolation.CheckOffScreen(context.Window, $"{scene}: list.filter のあと") || !ReferenceEquals(Keyboard.FocusedElement, keyboardBefore))
            {
                Isolation.Check(false, $"{scene}: list.filter のあとキーボード フォーカスが動いた (前 {keyboardBefore?.GetType().Name ?? "null"}、後 {Keyboard.FocusedElement?.GetType().Name ?? "null"})");
                return;
            }

            // ---- タブの切り替え ----
            var service = main.Service;
            var second = service.OpenTab(pane.Model, context.Fixture.Documents, activate: false);
            opened.Add(second);
            service.ActivateTab(second);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
            var tabB = VmOf(pane, second);
            var listB = tabB.List!;
            Isolation.Check(ReferenceEquals(filter.DataContext, listB) && box.Text == listB.FilterText,
                $"{scene}: 別のタブに替えると欄はそのタブの一覧につながる (文字「{box.Text}」)");
            listB.FilterText = "ab";
            Ui.Pump();
            service.ActivateTab(tabA.Model);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(200);
            Isolation.Check(ReferenceEquals(filter.DataContext, listA) && box.Text == textA && box.Text != "ab",
                $"{scene}: 元のタブへ戻すと欄の文字が元のタブのものに替わる (「ab」→「{box.Text}」、期待「{textA}」)");
            service.ActivateTab(second);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(200);
            Isolation.Check(ReferenceEquals(filter.DataContext, listB) && box.Text == "ab", $"{scene}: またタブ B にすると「ab」に替わる (「{box.Text}」)");
            // 前のタブの一覧の通知には反応しない (つなぎ替えで外してある)、いまのタブの一覧の通知には全選択で応える
            box.Select(0, 0);
            var before = focusCalls;
            listA.FocusFilter();
            Isolation.Check(box.SelectionLength == 0 && focusCalls == before, $"{scene}: 前のタブの一覧の FocusFilterRequested には反応しない (選択 {box.SelectionLength}、呼び出し {focusCalls - before} 回)");
            listB.FocusFilter();
            Isolation.Check(box.SelectionLength == 2 && focusCalls == before + 1, $"{scene}: いまのタブの一覧の FocusFilterRequested には全選択で応える (選択 {box.SelectionLength}、呼び出し {focusCalls - before} 回)");
            listB.FilterText = "";
            service.ActivateTab(tabA.Model);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(200);
            if (!Isolation.CheckOffScreen(context.Window, $"{scene}: タブの切り替えのあと"))
            {
                return;
            }
            CheckSoloKeys(scene, context, listA);
        }
        finally
        {
            filter.FocusBoxOverride = null;
            listA.FilterText = textA;
            Ui.Pump();
        }
    }

    /// <summary>
    /// 消去の × / Esc / Enter。窓に入っていない FilterField を同じ一覧につないで確かめる (フォーカスの処理は差し替えて数える。上の説明を参照)。
    /// × は文字を消して欄にフォーカスを戻す (処理が 1 回)。Esc は文字があれば消すだけ (欄に残る)、無ければ一覧へ戻る。Enter も一覧へ戻る。
    /// </summary>
    private static void CheckSoloKeys(string scene, SceneContext context, FileListViewModel list)
    {
        var solo = new FilterField { DataContext = list };
        // 窓に入れずに、レイアウトだけ通す (束縛が働き出す。PresentationSource を持たないのでキーボード フォーカスは取れない)
        solo.Measure(new Size(400, 36));
        solo.Arrange(new Rect(0, 0, 400, 36));
        solo.UpdateLayout();
        var focusCalls = 0;
        var listRequests = 0;
        solo.FocusBoxOverride = _ => focusCalls++;
        solo.FocusListRequested += (_, _) => listRequests++;
        var source = PresentationSource.FromVisual(context.Window)!;
        var saved = list.FilterText;
        try
        {
            list.FilterText = "見積";
            var clear = solo.ClearButtonControl;
            Isolation.Check(solo.Box.Text == "見積" && clear.Visibility == Visibility.Visible && solo.HintText.Visibility != Visibility.Visible,
                $"{scene}: 文字があると × が出て、「Ctrl+E」は出ない (欄「{solo.Box.Text}」、× {clear.Visibility}、ヒント {solo.HintText.Visibility})");
            clear.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Isolation.Check(list.FilterText == "" && solo.Box.Text == "" && clear.Visibility != Visibility.Visible && solo.HintText.Visibility == Visibility.Visible
                    && focusCalls == 1 && listRequests == 0,
                $"{scene}: × で文字が消え、欄にフォーカスを戻す (文字「{solo.Box.Text}」、× {clear.Visibility}、ヒント {solo.HintText.Visibility}、フォーカス {focusCalls} 回、一覧へ {listRequests} 回)");

            list.FilterText = "見積";
            Press(solo.Box, source, Key.Escape);
            Isolation.Check(list.FilterText == "" && listRequests == 0, $"{scene}: Esc: 文字があれば消すだけ (文字「{list.FilterText}」、一覧へ戻した回数 {listRequests})");
            Press(solo.Box, source, Key.Escape);
            Isolation.Check(listRequests == 1, $"{scene}: Esc: 文字が無ければ一覧へ戻る (FocusListRequested {listRequests} 回)");
            Press(solo.Box, source, Key.Enter);
            Press(solo.Box, source, Key.Down);
            Isolation.Check(listRequests == 3, $"{scene}: Enter・↓ も一覧へ戻る ({listRequests} 回)");
        }
        finally
        {
            solo.DataContext = null;
            list.FilterText = saved;
            Ui.Pump();
        }
    }

    /// <summary>PreviewKeyDown を欄へ流す (合成入力ではなく、ルーティング イベントを要素に起こすだけ)。</summary>
    private static void Press(TextBox box, PresentationSource source, Key key)
    {
        var e = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        box.RaiseEvent(e);
        Ui.Pump();
    }
}
