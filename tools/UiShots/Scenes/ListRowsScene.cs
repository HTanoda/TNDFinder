using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;
using TndFinder.Core.Listing;
using static UiShots.Scenes.ListChecks;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// list-rows: ファイル一覧の行 (ui-refresh Task 7、設計書 5.8)。グループ 2 (1 ペイン、アクティブ) の確認用のフォルダーの一覧で、
/// 通常の行・ホバーの行 (<see cref="ListRow.ShowHoverProperty"/> を立てる)・選択 3 行 (うち 1 行は沈める項目 <c>~$見積書.xlsx</c>)・
/// 選択していない沈める項目 (隠し属性の <c>隠し設定.ini</c>) を作り、部位ごとに主張する:
/// 列見出し (高さ 28・文字 12・Text3、並べ替え中の列は Text1 と三角・上下に Stroke の 1 px・列の間の縦線と帯が無い・見出しの文字とセルの文字の位置) /
/// 行の帯 (左右 6・角丸 5・幅いっぱい) / 縦棒 (3 × 14・角丸 2) / 色 (要素と画素) / 沈める項目 / サイズの右寄せ / 等幅の数字 / 文字の大きさ (システム + 1)。
/// キーボードのフォーカスだけの行 (AccentRing の輪) は本物のフォーカスが要るので、テンプレートのトリガーの有無だけを主張する (見た目は要手動確認)。
/// </summary>
internal sealed class ListRowsScene : IScene
{
    public string Name => "list-rows";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var service = main.Service;
        var root = Root(context);
        var group1 = main.ActiveGroup!;
        var group2 = main.Groups[1];
        ListView? list = null;
        ListViewItem? hover = null;
        ListViewItem? hoverSelected = null;
        try
        {
            service.ActivateGroup(group2.Model);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
            var pane = main.ActiveGroup!.Panes[0];
            var view = ViewOf(context, pane);
            var fileList = FileListOf(view);
            list = fileList.ListControl;
            var vm = pane.ActiveTab!.List!;
            Isolation.Check(pane.IsActive && ListRow.GetIsPaneActive(fileList), "ペインはアクティブ (一覧に受け継がれる IsPaneActive も true)");

            var normal = Item(vm, "01_総務");
            var hovered = Item(vm, "メモ.txt");
            var sel1 = Item(vm, "02_文書");
            var sel2 = Item(vm, "03_会議資料");
            var selFaded = Item(vm, "~$見積書.xlsx");
            var hidden = Item(vm, "隠し設定.ini");
            var plainFile = Item(vm, "見積書.xlsx");
            Select(list, sel1, sel2, selFaded);
            hover = Row(list, hovered);
            ListRow.SetShowHover(hover, true);
            // 選択行の上のホバー (2 行目の選択行): 選択の見た目が勝つ (帯は SelectedRow だけ)
            hoverSelected = Row(list, sel2);
            ListRow.SetShowHover(hoverSelected, true);
            Ui.WaitFor(200);
            Isolation.Check(vm.SelectedItems.Count == 3, $"選択 3 行 ({vm.SelectedItems.Count})");

            // ---- 文字の大きさ ----
            var nameText = CellPart<TextBlock>(Row(list, normal), "NameText");
            var expected = SystemFonts.MessageFontSize + 1;
            Isolation.Check(Math.Abs(nameText.FontSize - expected) < 0.001 && Math.Abs(ListText.FontSize - expected) < 0.001,
                $"名前の文字はシステムのメッセージの書体 + 1 ({nameText.FontSize:0.##} = {SystemFonts.MessageFontSize:0.##} + 1)");
            var modified = Descendants<TextBlock>(Row(list, plainFile)).First(t => t.Text == plainFile.ModifiedText);
            var size = Descendants<TextBlock>(Row(list, plainFile)).First(t => t.Text == plainFile.SizeText);
            Isolation.Check(Math.Abs(modified.FontSize - expected) < 0.001 && Math.Abs(size.FontSize - expected) < 0.001,
                $"日時・サイズの文字も行の大きさ ({modified.FontSize:0.##} / {size.FontSize:0.##})");
            Isolation.Check(Typography.GetNumeralAlignment(modified) == FontNumeralAlignment.Tabular && Typography.GetNumeralAlignment(size) == FontNumeralAlignment.Tabular,
                "日時とサイズは Typography.NumeralAlignment = Tabular");
            ReportTabular(modified);

            // ---- 行の状態 (要素) ----
            CheckRowLook(Row(list, normal), "通常", strip: null, ring: null, bar: false, name: "Tnd.Text1", detail: "Tnd.Text2", faded: false);
            CheckRowLook(hover, "ホバー", strip: "Tnd.Hover", ring: null, bar: false, name: "Tnd.Text1", detail: "Tnd.Text2", faded: false);
            CheckRowLook(Row(list, sel1), "選択 (アクティブなペイン)", strip: "Tnd.SelectedRow", ring: null, bar: true, name: "Tnd.SelectedRowText", detail: "Tnd.SelectedRowText2", faded: false);
            CheckRowLook(Row(list, sel2), "選択 (2 行目)", strip: "Tnd.SelectedRow", ring: null, bar: true, name: "Tnd.SelectedRowText", detail: "Tnd.SelectedRowText2", faded: false);
            // 沈める項目の名前 (2026-11-14 の利用者の方針 2、RowText.Faded): 選択中は text-1 (前は text-2)、ホバー中は text-2、どちらでもないときは text-3
            CheckRowLook(Row(list, selFaded), "選択した沈める項目 (~$)", strip: "Tnd.SelectedRow", ring: null, bar: true, name: "Tnd.SelectedRowText", detail: "Tnd.SelectedRowText2", faded: true);
            CheckRowLook(Row(list, hidden), "沈める項目 (隠し属性)", strip: null, ring: null, bar: false, name: "Tnd.Text3", detail: "Tnd.Text2", faded: true);
            ListRow.SetShowHover(Row(list, hidden), true);
            Ui.WaitFor(150);
            CheckRowLook(Row(list, hidden), "ホバー中の沈める項目 (隠し属性)", strip: "Tnd.Hover", ring: null, bar: false, name: "Tnd.Text2", detail: "Tnd.Text2", faded: true);
            ListRow.SetShowHover(Row(list, hidden), false);
            Ui.WaitFor(150);
            if (!context.HighContrast)
            {
                Isolation.Check(ArgbOf("Tnd.SelectedRow") == ArgbOf("Tnd.AccentTint") && ColorOf("Tnd.SelectedRowText") == ColorOf("Tnd.Text1")
                        && ColorOf("Tnd.SelectedRowText2") == ColorOf("Tnd.Text2"),
                    "選択行の色はトークンのまま: SelectedRow = AccentTint、SelectedRowText = Text1、SelectedRowText2 = Text2");
            }
            else
            {
                Isolation.Check(ColorOf("Tnd.SelectedRow") == Rgb(SystemColors.HighlightColor) && ColorOf("Tnd.SelectedRowText") == Rgb(SystemColors.HighlightTextColor)
                        && ColorOf("Tnd.SelectedRowText2") == Rgb(SystemColors.HighlightTextColor),
                    "ハイコントラスト: 選択行は Highlight の地と HighlightText の文字 (縦棒だけに頼らない)");
            }
            CheckFocusTrigger(Row(list, normal));

            // ---- 寸法 ----
            CheckRowGeometry(Row(list, normal), 28, "通常の行");
            CheckRowGeometry(Row(list, sel1), 28, "選択行");
            CheckFullWidth(list, Row(list, sel1), "選択行");
            var rowsAt = new[] { sel1, sel2 }.Select(i => Row(list, i).TransformToAncestor(list).Transform(new Point(0, 0)).Y).ToList();
            Isolation.Check(Math.Abs(rowsAt[1] - rowsAt[0] - 28) < 0.01, $"行どうしの間隔 28 ({rowsAt[1] - rowsAt[0]:0.##})");

            // ---- 列見出し ----
            var headers = Descendants<GridViewColumnHeader>(list).Where(h => h.Role == GridViewColumnHeaderRole.Normal && h.Tag is string).ToList();
            var nameHeader = headers.Single(h => (string)h.Tag == ListingColumns.Name);
            var sizeHeader = headers.Single(h => (string)h.Tag == ListingColumns.Size);
            var modHeader = headers.Single(h => (string)h.Tag == ListingColumns.Modified);
            var padding = Descendants<GridViewColumnHeader>(list).Where(h => h.Role == GridViewColumnHeaderRole.Padding).ToList();
            Isolation.Check(headers.All(h => Math.Abs(h.ActualHeight - 28) < 0.01 && h.FontSize == 12),
                $"列見出し {headers.Count} 個がどれも高さ 28・文字 12 ({string.Join(" ", headers.Select(h => $"{h.ActualHeight:0.##}/{h.FontSize:0.##}"))})");
            Isolation.Check(vm.SortColumn == ListingColumns.Name && Is(nameHeader.Foreground, "Tnd.Text1") && ((string)nameHeader.Content).Contains('▴')
                    && headers.Where(h => h != nameHeader).All(h => Is(h.Foreground, "Tnd.Text3") && !((string)h.Content).Contains('▴') && !((string)h.Content).Contains('▾')),
                $"並べ替え中の列 (名前) だけ Text1 と三角、ほかは Text3 (名前 \"{nameHeader.Content}\" {Describe(nameHeader.Foreground)})");
            // 列見出しのホバー (2026-11-14 の利用者の答え 1: 行と同じく、ホバー中は text-2。並べ替え中の列は text-1 のまま)。本物のマウスの代わりに ListRow.ShowHover
            foreach (var (h, key, what) in new[] { (modHeader, "Tnd.Text2", "並べ替えていない列 (更新日時)"), (nameHeader, "Tnd.Text1", "並べ替え中の列 (名前)") })
            {
                ListRow.SetShowHover(h, true);
                Ui.WaitFor(100);
                Isolation.Check(Is(h.Foreground, key), $"ホバー中の列見出し「{h.Content}」= {key} ({what}、{Describe(h.Foreground)})");
                ListRow.SetShowHover(h, false);
                Ui.WaitFor(100);
            }
            Isolation.Check(Is(modHeader.Foreground, "Tnd.Text3"), $"ホバーが外れると Text3 に戻る ({Describe(modHeader.Foreground)})");
            var nameIcon = CellPart<Image>(Row(list, normal), "NameIcon");
            var headerText = Descendants<ContentPresenter>(nameHeader).First();
            var hx = Offset(headerText, root).X;
            var ix = Offset(nameIcon, root).X;
            Isolation.Check(Math.Abs(hx - ix) < 0.01, $"名前の見出しの文字の左端 = 名前のアイコンの左端 ({hx:0.##} / {ix:0.##})");
            var modPresenter = Descendants<ContentPresenter>(modHeader).First();
            var mx = Offset(modPresenter, root).X;
            var mcx = Offset(modified, root).X;
            Isolation.Check(Math.Abs(mx - mcx) < 0.01, $"更新日時の見出しの文字の左端 = セルの文字の左端 ({mx:0.##} / {mcx:0.##})");
            var sizePresenter = Descendants<ContentPresenter>(sizeHeader).First();
            var shr = Offset(sizePresenter, root).X + sizePresenter.ActualWidth;
            var scr = Offset(size, root).X + size.ActualWidth;
            var colRight = Offset(sizeHeader, root).X + sizeHeader.ActualWidth;
            Isolation.Check(size.HorizontalAlignment == HorizontalAlignment.Right && Math.Abs(scr - (colRight - 6)) < 0.6 && Math.Abs(shr - scr) < 0.6,
                $"サイズは右寄せ: セルの文字の右端 {scr:0.##} = 列の右端 {colRight:0.##} - 6、見出しの文字の右端 {shr:0.##}");

            // ---- 画素 ----
            var scale = VisualTreeHelper.GetDpi(context.Window).DpiScaleX;
            var bmp = Ui.RenderWindowContent(context.Window, scale);
            // 帯の地は、カードの Surface に 1 回だけ重ねた色 (半透明の SelectedRow / Hover。状態の入れ替えで二重に塗らない)
            CheckStripPixels(bmp, root, Row(list, sel1), ColorOn("Tnd.SelectedRow", "Tnd.Surface"), "選択行");
            CheckStripPixels(bmp, root, hover, ColorOn("Tnd.Hover", "Tnd.Surface"), "ホバーの行");
            CheckStripPixels(bmp, root, Row(list, sel2), ColorOn("Tnd.SelectedRow", "Tnd.Surface"), "ホバー中の選択行 (選択の色だけ。Hover を重ねない)");
            CheckStripPixels(bmp, root, Row(list, normal), ColorOf("Tnd.Surface"), "通常の行");
            var bar = TemplatePart<System.Windows.Controls.Border>(Row(list, sel1), "AccentBar");
            CheckPixel(bmp, Local(bar, root, 1.5, 7), ColorOf("Tnd.Accent"), "縦棒の中央は Accent");
            if (!context.HighContrast)
            {
                CheckNameInk(bmp, root, Row(list, normal), "Tnd.Text1", null, "通常の行");
                CheckNameInk(bmp, root, Row(list, hidden), "Tnd.Text3", "Tnd.Text1", "沈める項目 (選択なし)");
                // 芯が Text1 (文字の縁のにじみには Text3 に近い灰色もあるので、「Text3 の画素は無い」は主張しない)
                CheckNameInk(bmp, root, Row(list, selFaded), "Tnd.Text1", null, "沈める項目 (選択行の上)");
            }
            CheckHeaderLines(bmp, root, nameHeader, padding);

            context.Shoot();
            var origin = Offset(list, root);
            context.ShootRegion(new Rect(origin.X, origin.Y, 760, 28 * 14 + 30), 2, "rows");
        }
        finally
        {
            if (hover is not null)
            {
                hover.ClearValue(ListRow.ShowHoverProperty);
            }
            hoverSelected?.ClearValue(ListRow.ShowHoverProperty);
            list?.SelectedItems.Clear();
            service.ActivateGroup(group1.Model);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
        }
    }

    /// <summary>キーボードのフォーカスだけの行: テンプレートに IsKeyboardFocused かつ未選択で Ring を AccentRing にするトリガーがある (見た目は要手動確認)。</summary>
    private static void CheckFocusTrigger(ListViewItem row)
    {
        var found = row.Template.Triggers.OfType<MultiTrigger>().Any(t =>
            t.Conditions.Any(c => c.Property == UIElement.IsKeyboardFocusedProperty && Equals(c.Value, true))
            && t.Conditions.Any(c => c.Property == ListBoxItem.IsSelectedProperty && Equals(c.Value, false))
            && t.Setters.OfType<Setter>().Any(s => s.TargetName == "Ring" && s.Property == System.Windows.Controls.Border.BorderBrushProperty));
        Isolation.Check(found, "フォーカスだけの行: 未選択でキーボードのフォーカスがあると帯の内側に AccentRing の 1 px (トリガーがある。見た目は要手動確認)");
    }

    /// <summary>列見出しの上下の Stroke の線 (名前の列と、最後の列の右の空き)、列の境目に縦線が無い、帯 (Subtle) が無い。</summary>
    private static void CheckHeaderLines(System.Windows.Media.Imaging.BitmapSource bmp, FrameworkElement root, GridViewColumnHeader name, List<GridViewColumnHeader> padding)
    {
        // 線は一覧の上 (カードの Surface) に 1 回重なる
        var surface = ColorOf("Tnd.Surface");
        var stroke = ColorOn("Tnd.Stroke", surface);
        var scale = VisualTreeHelper.GetDpi(root).DpiScaleX;
        void Lines(GridViewColumnHeader h, double x, string what)
        {
            var top = Local(h, root, x, 0);
            var bottom = Local(h, root, x, h.ActualHeight);
            var yTop = (int)Math.Floor(top.Y);
            var yBottom = (int)Math.Ceiling(bottom.Y) - 1;
            var xi = (int)Math.Round(top.X);
            // 1 DIP の線は、拡大率が整数でなく見出しの位置も端数 (ペインの分割の比率) だと 2 つのデバイス px にまたがる。
            // 縁の上下 3 px のうち最も濃い画素の「Surface から Stroke への割合」が 0.7 以上なら線がある
            var topRun = Enumerable.Range(yTop - 1, 3).Select(y => Ui.PixelAt(bmp, xi, y)).ToList();
            var bottomRun = Enumerable.Range(yBottom - 1, 3).Select(y => Ui.PixelAt(bmp, xi, y)).ToList();
            var pMid = Ui.PixelAt(bmp, xi, (int)Math.Round((top.Y + bottom.Y) / 2));
            double Cover(uint p) => (double)ChannelDiff(p, surface) / Math.Max(1, ChannelDiff(stroke, surface));
            var cTop = topRun.Max(Cover);
            var cBottom = bottomRun.Max(Cover);
            Isolation.Check(cTop >= 0.7 && cBottom >= 0.7 && pMid == surface,
                $"{what}: 上の線 ({string.Join(" ", topRun.Select(p => $"#{p:X6}"))}、濃さ {cTop:0.##})・下の線 ({string.Join(" ", bottomRun.Select(p => $"#{p:X6}"))}、濃さ {cBottom:0.##}) " +
                $"が Stroke #{stroke:X6} (0.7 以上)、間 #{pMid:X6} は Surface (帯が無い)");
        }
        Lines(name, name.ActualWidth - 20, "名前の列の見出し");
        if (padding.Count > 0 && padding[0].ActualWidth > 20)
        {
            Lines(padding[0], padding[0].ActualWidth / 2, "最後の列の右の空き");
        }
        CheckHoveredHeader(bmp, root, name, surface);
        CheckHeaderHitTest(name);
        // 列の境目 (名前の列の右端) の、見出しの縦の中央: 縦線が無い
        var edge = Local(name, root, name.ActualWidth, name.ActualHeight / 2);
        var px = new List<uint>();
        for (var dx = -2; dx <= 1; dx++)
        {
            px.Add(Ui.PixelAt(bmp, (int)Math.Round(edge.X) + dx, (int)Math.Round(edge.Y)));
        }
        Isolation.Check(px.All(p => p == surface), $"列の境目に縦線が無い ({string.Join(" ", px.Select(p => $"#{p:X6}"))}、倍率 {scale:0.##})");
    }

    /// <summary>
    /// ホバー中の列見出し: 塗り (半透明の Hover) は上下の線の内側だけで、線の画素はホバーしていないときと同じ (半透明の線を塗りの上に重ねて濃くしない)。
    /// 本物のマウスは使えないので、トリガーが入れるのと同じ Hover を塗りの部品 (HeaderBackground) に入れて描き、戻す。
    /// </summary>
    private static void CheckHoveredHeader(System.Windows.Media.Imaging.BitmapSource plain, FrameworkElement root, GridViewColumnHeader header, uint surface)
    {
        var window = Window.GetWindow(root)!;
        var scale = VisualTreeHelper.GetDpi(root).DpiScaleX;
        var fill = Descendants<System.Windows.Controls.Border>(header).First(b => b.Name == "HeaderBackground");
        fill.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "Tnd.Hover");
        Ui.Pump();
        try
        {
            var hot = Ui.RenderWindowContent(window, scale);
            var x = header.ActualWidth - 20;
            var top = Local(header, root, x, 0);
            var bottom = Local(header, root, x, header.ActualHeight);
            var xi = (int)Math.Round(top.X);
            var rows = Enumerable.Range((int)Math.Floor(top.Y) - 1, 3).Concat(Enumerable.Range((int)Math.Ceiling(bottom.Y) - 2, 3)).ToList();
            var before = rows.Select(y => Ui.PixelAt(plain, xi, y)).ToList();
            var after = rows.Select(y => Ui.PixelAt(hot, xi, y)).ToList();
            var mid = Ui.PixelAt(hot, xi, (int)Math.Round((top.Y + bottom.Y) / 2));
            var hover = ColorOn("Tnd.Hover", surface);
            // 線がまるごと乗るデバイス px (線の色そのもの) はホバーでも変わらない。1 DIP の線が端数の倍率で 2 つ目の px に少しかかる所は、
            // その px の残りに塗りがかかるので変わってよい (線を二重に塗ったのではない)
            var line = ColorOn("Tnd.Stroke", surface);
            var full = Enumerable.Range(0, rows.Count).Where(i => before[i] == line).ToList();
            Isolation.Check(full.Count >= 2 && full.All(i => after[i] == line) && mid == hover,
                $"ホバー中の列見出し: 線の色 #{line:X6} そのものの画素 {full.Count} 個はホバーしていないときと同じ (前 {string.Join(" ", before.Select(p => $"#{p:X6}"))} / " +
                $"ホバー中 {string.Join(" ", after.Select(p => $"#{p:X6}"))})、塗り #{mid:X6} = Surface の上の Hover #{hover:X6}");
        }
        finally
        {
            fill.ClearValue(System.Windows.Controls.Border.BackgroundProperty);
            Ui.Pump();
        }
    }

    /// <summary>
    /// 列見出しの当たり判定は見出しの高さ 28 の全部 (U-A 修正 V1): 上端 0.5 DIP・中央・下端 27.5 DIP の点が、見出し (<see cref="GridViewColumnHeader"/>) の中の要素に当たる。
    /// 外れると押下が一覧の地に届き、並べ替えにならず選択が外れる。つまみ (右端 8) を避けて、見出しの左寄り (x 20) で読む。
    /// </summary>
    private static void CheckHeaderHitTest(GridViewColumnHeader header)
    {
        var results = new List<string>();
        var ok = true;
        foreach (var y in new[] { 0.5, header.ActualHeight / 2, header.ActualHeight - 0.5 })
        {
            var hit = header.InputHitTest(new Point(20, y)) as DependencyObject;
            var inside = false;
            for (var n = hit; n is not null; n = VisualTreeHelper.GetParent(n))
            {
                if (ReferenceEquals(n, header))
                {
                    inside = true;
                    break;
                }
            }
            ok &= inside;
            results.Add($"y {y:0.#} → {hit?.GetType().Name ?? "なし"}{(inside ? "" : " (見出しの外)")}");
        }
        Isolation.Check(ok, $"列見出しの当たり判定は高さの全部 ({string.Join("、", results)})");
    }

    private static int ChannelDiff(uint p, uint q) => Math.Max(Math.Abs((int)((p >> 16) & 0xFF) - (int)((q >> 16) & 0xFF)),
        Math.Max(Math.Abs((int)((p >> 8) & 0xFF) - (int)((q >> 8) & 0xFF)), Math.Abs((int)(p & 0xFF) - (int)(q & 0xFF))));

    /// <summary>等幅の数字が効いているか (同じ桁数の「1111」と「8888」の幅を比べる)。効かない書体ならそのまま (報告するだけ)。</summary>
    private static void ReportTabular(TextBlock sample)
    {
        double Width(string s)
        {
            var t = new TextBlock { Text = s, FontFamily = sample.FontFamily, FontSize = sample.FontSize };
            Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
            t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return t.DesiredSize.Width;
        }
        double Proportional(string s)
        {
            var t = new TextBlock { Text = s, FontFamily = sample.FontFamily, FontSize = sample.FontSize };
            t.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return t.DesiredSize.Width;
        }
        Console.WriteLine($"  info 等幅の数字 ({sample.FontFamily}): Tabular で 1111 = {Width("1111"):0.##}、8888 = {Width("8888"):0.##} / 指定なしで 1111 = {Proportional("1111"):0.##}、8888 = {Proportional("8888"):0.##}");
    }
}
