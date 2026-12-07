using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TndFinder.App;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Network;
using TndFinder.Core.Settings;
using TndFinder.Core.Theme;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// toolbar: ツールバーの行 (ui-refresh Task 4、設計書 5.2)。ドライブは架空の 7 つ (<see cref="BarFixture"/>): ローカル 2 つ、ネットワーク 4 つ
/// (接続・再接続中・切断・未確認)、UNC だけの根 1 つ。状態は ViewModel に直接入れる (本物の共有に触れない)。
/// 部位の確認を数値で行う: 行の高さ 44 と下の Stroke の 1 px / 並び (新しいタブ → 分割 → 左ペイン → お気に入り → 表示形式 → 取り込む → ドライブ → 検索 → 「?」→ 設定。検索は 0.4.1) /
/// 区切り 3 本 (幅 1・高さ 20) / 文字のラベル 3 つ / 設定が右端 (「?」はその左。ヘルプ メニュー 0.3.4) / ボタン 32 (角丸 6) / アイコンだけのボタンのツールチップ /
/// ドライブのボタン (高さ 28・左右の余白 9・角丸 6・Stroke の 1 px の枠) / 丸の 3 種類と「丸なし」(画素と塗り・輪郭) / UNC だけの根 (アイコンなし・共有名・最大幅 120)。
/// </summary>
internal sealed class ToolbarScene : IScene
{
    public string Name => "toolbar";

    public void Run(SceneContext context)
    {
        var window = context.Window;
        var main = context.Main;
        var root = (FrameworkElement)window.Content;
        var dark = context.Theme == "dark";
        var hc = context.HighContrast;

        main.DriveBar.HarnessItems = BarFixture.DriveButtons(new IconProvider());
        main.DriveBar.Sync();
        Ui.WaitFor(300);
        try
        {
            Check(context, window, main, root, dark, hc);
            context.Shoot();
            context.ShootRegion(new Rect(0, 0, 1280, 90), 2, "top");
            CheckLineAboveFavoritesBar(context, window, main, root, dark, hc);
        }
        finally
        {
            main.DriveBar.HarnessItems = null;
            main.DriveBar.Sync();
            Ui.WaitFor(200);
        }
    }

    /// <summary>
    /// お気に入りバーを出したとき (U-A 修正 V2): ツールバーの下の線は Surface と Surface の間でも、行の Surface の上の Stroke のまま。線の下はお気に入りバーの Surface。
    /// 設定を入れて <see cref="MainWindow.ApplyBarSettings"/> で出し、画像を撮って戻す。
    /// </summary>
    private static void CheckLineAboveFavoritesBar(SceneContext context, MainWindow window, MainViewModel main, FrameworkElement root, bool dark, bool hc)
    {
        var saved = main.Settings.Features.FavoritesBar;
        main.Settings.Features.FavoritesBar = true;
        window.ApplyBarSettings();
        Ui.WaitFor(300);
        try
        {
            var row = (FrameworkElement)window.FindName("ToolBarRow")!;
            var favorites = (FrameworkElement)window.FindName("FavoritesRow")!;
            // R09: ツールバーとお気に入りバーの間には、窓の上のアドレスの行が在る
            var topRow = AddressRows.TopRow(window);
            var surface = hc ? Rgb(SystemColors.WindowColor) : Opaque(DesignTokens.Get(Token.Surface, dark));
            var stroke = hc ? Rgb(SystemColors.WindowTextColor) : Over(DesignTokens.Get(Token.Stroke, dark), surface);
            var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
            var bmp = Ui.RenderWindowContent(window, scale);
            var x = root.ActualWidth - 60;
            Isolation.Check(favorites.IsVisible && Math.Abs(Offset(favorites, root).Y - (Offset(topRow, root).Y + topRow.ActualHeight)) < 0.01,
                $"お気に入りバーが窓の上のアドレスの行のすぐ下に出た (上端 {Offset(favorites, root).Y:0.##}、アドレスの行の下端 {Offset(topRow, root).Y + topRow.ActualHeight:0.##})");
            CheckPixel(bmp, Local(row, root, x, 43.5), stroke, "お気に入りバーあり: ツールバーの下の 1 px = 行の Surface の上の Stroke");
            CheckPixel(bmp, Local(topRow, root, x, 1.5), surface, "お気に入りバーあり: 線の下は窓の上のアドレスの行の Surface");
            context.ShootRegion(new Rect(0, 40, 1280, 80), 2, "favorites-bar");
        }
        finally
        {
            main.Settings.Features.FavoritesBar = saved;
            window.ApplyBarSettings();
            Ui.WaitFor(200);
        }
    }

    private static void Check(SceneContext context, MainWindow window, MainViewModel main, FrameworkElement root, bool dark, bool hc)
    {
        var row = (FrameworkElement)window.FindName("ToolBarRow")!;
        var start = (ToolBarView)window.FindName("ToolBar")!;
        var end = (ToolBarView)window.FindName("ToolBarEnd")!;
        var driveBar = (DriveBar)window.FindName("DriveBarView")!;
        var divider = (FrameworkElement)window.FindName("DriveBarDivider")!;
        var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
        var surface = hc ? Rgb(SystemColors.WindowColor) : Opaque(DesignTokens.Get(Token.Surface, dark));
        // 区切り・ドライブのボタンの枠・行の下の線は、どれも行の Surface の上に重なる (下の線は内側の ToolBarEdge が、外の行の Surface の地の上に描く。U-A 修正 V2)
        var stroke = hc ? Rgb(SystemColors.WindowTextColor) : Over(DesignTokens.Get(Token.Stroke, dark), surface);
        var text3 = hc ? Rgb(SystemColors.GrayTextColor) : Opaque(DesignTokens.Get(Token.Text3, dark));
        var okColor = hc ? Rgb(SystemColors.WindowTextColor) : Opaque(DesignTokens.Get(Token.Ok, dark));

        // ---- 行: 高さ 44、surface、下に stroke の 1 px (行の上端 = 40 はタイトルバーの場面が主張する) ----
        Isolation.Check(Math.Abs(row.ActualHeight - 44) < 0.01, $"ツールバーの行の高さ 44 ({row.ActualHeight:0.##})");
        var edge = window.FindName("ToolBarEdge") as Border;
        Isolation.Check(row is Border { BorderThickness: { Bottom: 0, Top: 0, Left: 0, Right: 0 } } outer && PaneChecks.Is(outer.Background, "Tnd.Surface")
                && edge is { BorderThickness: { Bottom: 1, Top: 0, Left: 0, Right: 0 } } && ReferenceEquals(outer.Child, edge) && PaneChecks.Is(edge.BorderBrush, "Tnd.Stroke")
                && PaneChecks.IsTransparent(edge.Background) && edge.Padding == new Thickness(6, 0, 8, 0) && Math.Abs(edge.ActualHeight - 44) < 0.01
                && System.Windows.Shell.WindowChrome.GetIsHitTestVisibleInChrome(row) && row.SnapsToDevicePixels && row.UseLayoutRounding,
            $"行は Surface の地 (枠なし) の中に、下の 1 px の線と余白 6,0,8,0 を持つ内側の ToolBarEdge (高さ 44)。当たり判定 (IsHitTestVisibleInChrome) と丸めの設定は行のまま" +
            $" (内側 {(edge is null ? "無い" : $"{edge.BorderThickness} / {edge.Padding} / {edge.ActualHeight:0.##}")})");
        var bmp = Ui.RenderWindowContent(window, scale);
        var top = Offset(row, root).Y;

        // ---- 並び: 左から 新しいタブ → 分割 → 左ペイン → お気に入り → 表示形式 → 取り込む → 区切り → ドライブ 7 つ → 設定 ----
        var startButtons = Descendants<Button>(start).Where(b => b.DataContext is ToolbarItemViewModel).ToList();
        // スポットライト (0.5.0) は分割の次、左ペインの前
        var expectedKeys = new[] { "tab.new", "split", CommandIds.ViewSpotlight, "view.toggleTree", "favorites", "viewMode", "import.explorerWindows" };
        var order = startButtons.OrderBy(b => Offset(b, root).X).Select(b => ((ToolbarItemViewModel)b.DataContext).Key).ToList();
        Isolation.Check(order.SequenceEqual(expectedKeys), $"左側のボタンは左から 7 個: {string.Join(", ", order)}");
        CheckSpotlightButton(main, startButtons);
        var endButtons = Descendants<Button>(end).Where(b => b.DataContext is ToolbarItemViewModel).OrderBy(b => Offset(b, root).X).ToList();
        var endKeys = endButtons.Select(b => ((ToolbarItemViewModel)b.DataContext).Key).ToList();
        Isolation.Check(endKeys.SequenceEqual(new[] { CommandIds.PaletteTabs, ToolbarViewModel.HelpKey, "app.settings" }),
            $"右端の領域は 検索 →「?」→ 設定 の 3 個 ({endButtons.Count} 個: {string.Join(", ", endKeys)})");
        CheckSearchButton(main, endButtons, root);
        var settings = endButtons[^1];
        var helpAt = Offset(endButtons[0], root);
        var driveButtons = Descendants<Button>(driveBar).Where(b => b.DataContext is DriveButtonViewModel).ToList();
        Isolation.Check(driveButtons.Count == 7, $"ドライブのボタンは 7 個 ({driveButtons.Count})");

        var lastStart = startButtons.Last();
        var lastStartRight = Offset(lastStart, root).X + lastStart.ActualWidth;
        var firstDrive = driveButtons.First();
        var lastDrive = driveButtons.Last();
        var lastDriveRight = Offset(lastDrive, root).X + lastDrive.ActualWidth;
        var settingsAt = Offset(settings, root);
        Isolation.Check(lastStartRight < Offset(divider, root).X && Offset(divider, root).X + divider.ActualWidth < Offset(firstDrive, root).X
            && driveButtons.Zip(driveButtons.Skip(1)).All(p => Offset(p.First, root).X + p.First.ActualWidth <= Offset(p.Second, root).X)
            && lastDriveRight < settingsAt.X,
            $"ボタン → 区切り → ドライブ → 設定の順 (取り込む右端 {lastStartRight:0.#}、区切り {Offset(divider, root).X:0.#}、先頭のドライブ {Offset(firstDrive, root).X:0.#}、" +
            $"末尾のドライブ右端 {lastDriveRight:0.#}、設定 {settingsAt.X:0.#})");
        Isolation.Check(Math.Abs(settingsAt.X + settings.ActualWidth - (root.ActualWidth - 8)) < 0.01,
            $"設定が右端 (右端 {settingsAt.X + settings.ActualWidth:0.##} / 行の内側の右端 {root.ActualWidth - 8:0.##})");
        Isolation.Check(helpAt.X - lastDriveRight > 40, $"ドライブと右端の「?」の間は広く空いている ({helpAt.X - lastDriveRight:0.#})");

        // ---- 区切り 3 本 (幅 1・高さ 20、stroke) ----
        var separators = Descendants<Border>(start).Where(b => b.Name == "Separator" && b.IsVisible).ToList();
        var allSeparators = separators.Append((Border)divider).ToList();
        Isolation.Check(allSeparators.Count == 3, $"区切りは 3 本 (ボタンの間 {separators.Count} + ドライブの前 1)");
        // 幅はレイアウトの丸めで 1 DIP をデバイス px の整数にする (拡大率 125 % なら 1.25 px → 1 px = 0.8 DIP)。高さ 20 は 25 px で丸めの影響なし
        Isolation.Check(allSeparators.All(s => Math.Abs(s.ActualWidth * scale - Math.Round(scale)) < 0.01 && Math.Abs(s.ActualHeight - 20) < 0.01),
            $"区切りは幅 1 (デバイス px で {Math.Round(scale)})・高さ 20 (" + string.Join(", ", allSeparators.Select(s => $"{s.ActualWidth * scale:0.##} px × {s.ActualHeight:0.##}")) + ")");
        Isolation.Check(allSeparators.All(s => SameColor(s.Background, "Tnd.Stroke")), "区切りの色 = Stroke");
        double SeparatorX(int i) => Offset(allSeparators[i], root).X;
        double ButtonX(string key) => Offset(startButtons.First(b => ((ToolbarItemViewModel)b.DataContext).Key == key), root).X;
        Isolation.Check(ButtonX("tab.new") < SeparatorX(0) && SeparatorX(0) < ButtonX("split")
            && ButtonX("view.toggleTree") < SeparatorX(1) && SeparatorX(1) < ButtonX("favorites")
            && SeparatorX(2) > ButtonX("import.explorerWindows"),
            "区切りの位置: 新しいタブの右、左ペインの右、取り込むの右 (ドライブの前)");
        var sepMid = Local(allSeparators[0], root, 0.5, 10);
        var sepRow = Enumerable.Range(-1, 4).Select(dx => Ui.PixelAt(bmp, (int)Math.Round(sepMid.X) + dx, (int)Math.Round(sepMid.Y))).ToList();
        Isolation.Check(sepRow.Count(p => p == stroke) >= 1,
            $"1 本目の区切りの中央の行に Stroke の画素がある (x {Math.Round(sepMid.X) - 1}〜{Math.Round(sepMid.X) + 2}: {string.Join(" ", sepRow.Select(p => $"#{p:X6}"))})");

        // ---- 文字のラベルは 3 つ (新しいタブ / 分割 / お気に入り)、ほかはアイコンだけ ----
        var labels = Descendants<TextBlock>(start).Where(t => t.Name == "LabelText" && t.IsVisible).Select(t => t.Text).ToList();
        Isolation.Check(labels.SequenceEqual(new[] { "新しいタブ", "分割", "お気に入り" }), $"文字のラベルは 3 つ: {string.Join(" / ", labels)}");
        Isolation.Check(Descendants<TextBlock>(start).Where(t => t.Name == "LabelText" && t.IsVisible).All(t => Math.Abs(t.FontSize - 12) < 0.01),
            "ラベルの文字は 12");
        var chevrons = Descendants<TextBlock>(start).Where(t => t.Name == "ChevronMark" && t.IsVisible).ToList();
        Isolation.Check(chevrons.Count == 1 && ((ToolbarItemViewModel)Owner(chevrons[0]).DataContext).Key == "split", "▾ は分割だけ");
        var iconOnly = startButtons.Concat(endButtons).Where(b => !((ToolbarItemViewModel)b.DataContext).HasLabel).ToList();
        // スポットライト (0.5.0)・左ペイン・表示形式・取り込む・検索 (0.4.1)・「?」・設定
        Isolation.Check(iconOnly.Count == 7 && iconOnly.All(b => b.ActualWidth is > 31.99 and < 32.01),
            "アイコンだけのボタンは 7 個で幅 32 (" + string.Join(", ", iconOnly.Select(b => $"{b.ActualWidth:0.##}")) + ")");
        Isolation.Check(iconOnly.All(b => b.ToolTip is string { Length: > 0 }), "アイコンだけのボタンには必ずツールチップ");
        Isolation.Check(startButtons.Concat(endButtons).All(b => Math.Abs(b.ActualHeight - 32) < 0.01), "ボタンの高さ 32");
        Isolation.Check(startButtons.Concat(endButtons).All(b => CornerOf(b) == 6), "ボタンの角丸 6");
        var iconSizes = Descendants<TextBlock>(start).Concat(Descendants<TextBlock>(end)).Where(t => t.FontFamily.Source.StartsWith("Segoe Fluent", StringComparison.Ordinal) && t.Name == "")
            .Select(t => t.FontSize).Distinct().ToList();
        Isolation.Check(iconSizes.Count == 1 && Math.Abs(iconSizes[0] - 16) < 0.01, $"アイコンの大きさ 16 ({string.Join(",", iconSizes)})");
        CheckTreeToggleLook(window, root, startButtons, scale, dark, hc, surface);

        // ---- 行の下の 1 px: Stroke、その 1 つ上は Surface (ボタンの無い所) ----
        var emptyX = (lastDriveRight + helpAt.X) / 2;
        CheckPixel(bmp, Local(row, root, emptyX, 43.5), stroke, "行の下の 1 px (y 43) = 行の Surface の上の Stroke");
        CheckPixel(bmp, Local(row, root, emptyX, 42.5), surface, "その 1 つ上 (y 42) = Surface");
        CheckPixel(bmp, Local(row, root, emptyX, 20), surface, "行の地 = Surface");
        // R09: 線のすぐ下は、窓の上のアドレスの行の Surface (お気に入りバーなし。ありの形は CheckLineAboveFavoritesBar)
        CheckPixel(bmp, Local(AddressRows.TopRow(window), root, emptyX, 1.5), surface, "お気に入りバーなし: 線の下は窓の上のアドレスの行の Surface");

        // ---- ドライブのボタン ----
        var kinds = driveButtons.Select(b => ((DriveButtonViewModel)b.DataContext).DotKind).ToList();
        Isolation.Check(kinds.SequenceEqual(new[] { DotKind.None, DotKind.None, DotKind.Ok, DotKind.Caution, DotKind.Outline, DotKind.None, DotKind.Ok }),
            "丸の種類 (C: D: K: L: M: N: UNC) = " + string.Join(" ", kinds));
        Isolation.Check(driveButtons.All(b => Math.Abs(b.ActualHeight - 28) < 0.01), "ドライブのボタンの高さ 28");
        Isolation.Check(driveButtons.All(b => b.Padding.Left == 9 && b.Padding.Right == 9), "ドライブのボタンの左右の余白 9");
        Isolation.Check(driveButtons.All(b => CornerOf(b) == 6), "ドライブのボタンの角丸 6");
        Isolation.Check(driveButtons.All(b => BorderOf(b) is { } bd && bd.BorderThickness == new Thickness(1) && SameColor(bd.BorderBrush, "Tnd.Stroke")),
            "ドライブのボタンの枠 = Stroke の 1 px");
        // 枠の画素: C: のボタンの上端の線
        var c = driveButtons[0];
        var cTop = Local(c, root, c.ActualWidth / 2, 0);
        var topPixels = Enumerable.Range(0, 3).Select(dy => Ui.PixelAt(bmp, (int)Math.Round(cTop.X), (int)Math.Round(cTop.Y) + dy)).ToList();
        Isolation.Check(topPixels[0] == stroke && topPixels[1] == surface,
            $"C: のボタンの上端の画素 = Stroke の 1 px、その下は地 (y {Math.Round(cTop.Y)}〜: {string.Join(" ", topPixels.Select(p => $"#{p:X6}"))})");
        Isolation.Check(driveButtons.Take(6).All(b => Descendants<Image>(b).Any(i => i.IsVisible && Math.Abs(i.Width - 16) < 0.01 && i.Source is not null)),
            "ドライブ 6 つにアイコン 16");
        var labelsText = driveButtons.Select(b => Descendants<TextBlock>(b).First(t => t.Name == "DriveLetter").Text).ToList();
        Isolation.Check(labelsText.SequenceEqual(new[] { "C:", "D:", "K:", "L:", "M:", "N:", "共有_サンプル課" }), "ドライブの文字: " + string.Join(" ", labelsText));

        var dotNames = new[] { "なし", "なし", "接続 (塗り ok)", "再接続中 (塗り Caution)", "切断 (輪郭 text-3)", "なし (未確認)", "UNC 接続 (塗り ok)" };
        var cautionColor = Rgb(((SolidColorBrush)Application.Current.Resources["SystemFillColorCautionBrush"]).Color);
        for (var i = 0; i < driveButtons.Count; i++)
        {
            var dot = Descendants<ConnectionDot>(driveButtons[i]).Single();
            var kind = kinds[i];
            if (kind == DotKind.None)
            {
                if (!driveButtons[i].IsVisible || !((DriveButtonViewModel)driveButtons[i].DataContext).IsNetwork)
                {
                    Isolation.Check(!dot.IsVisible, $"{labelsText[i]}: ローカルのドライブは丸なし・場所も取らない");
                    continue;
                }
                // 未確認のネットワーク: 丸は描かないが場所は取る (確認後にボタンの幅が変わらない)
                var known = driveButtons[2];
                // 文字の幅 (K: と N: は字の幅が違う) を除いた、ボタンの幅が同じ = 丸の場所 (6 + 余白 6) を取っている
                double Chrome(Button b) => b.ActualWidth - Descendants<TextBlock>(b).First(t => t.Name == "DriveLetter").ActualWidth;
                Isolation.Check(Math.Abs(Chrome(driveButtons[i]) - Chrome(known)) < 0.01,
                    $"{labelsText[i]}: 未確認のボタンの文字以外の幅 {Chrome(driveButtons[i]):0.##} = 接続中の K: の {Chrome(known):0.##} (同じ 2 文字の名前。丸の場所を取っている)");
                Isolation.Check(Math.Abs(dot.ActualWidth - 6) < 0.01 && !dot.Shape.IsVisible, $"{labelsText[i]}: 丸の場所 6 は取り、丸の形は描かれない");
                var unknownBg = Ui.PixelAt(bmp, (int)Math.Round(Local(driveButtons[i], root, 3, 14).X), (int)Math.Round(Local(driveButtons[i], root, 3, 14).Y));
                var drawn = RingPixels(bmp, dot, root, scale).Count(p => p != unknownBg);
                Isolation.Check(drawn == 0, $"{labelsText[i]}: 丸の場所の画素はすべてボタンの地 (違う画素 {drawn} 個)");
                continue;
            }
            Isolation.Check(Math.Abs(dot.ActualWidth - 6) < 0.01 && Math.Abs(dot.ActualHeight - 6) < 0.01, $"{labelsText[i]}: 丸の直径 6 ({dot.ActualWidth:0.##}×{dot.ActualHeight:0.##})");
            var shape = dot.Shape;
            var center = Local(dot, root, 3, 3);
            var bg = Ui.PixelAt(bmp, (int)Math.Round(Local(driveButtons[i], root, 3, 14).X), (int)Math.Round(Local(driveButtons[i], root, 3, 14).Y));
            switch (kind)
            {
                case DotKind.Ok:
                    Isolation.Check(shape.Fill is SolidColorBrush && SameColor(shape.Fill, "Tnd.Ok") && shape.Stroke is null, $"{labelsText[i]}: {dotNames[i]}: 塗りは Tnd.Ok");
                    CheckPixel(bmp, center, okColor, $"{labelsText[i]}: {dotNames[i]}の中心の画素");
                    break;
                case DotKind.Caution:
                    Isolation.Check(shape.Fill is SolidColorBrush f && Rgb(f.Color) == cautionColor && shape.Stroke is null, $"{labelsText[i]}: {dotNames[i]}: 塗りは Caution");
                    CheckPixel(bmp, center, cautionColor, $"{labelsText[i]}: {dotNames[i]}の中心の画素");
                    break;
                case DotKind.Outline:
                    Isolation.Check(shape.Fill is null && SameColor(shape.Stroke, "Tnd.Text3"), $"{labelsText[i]}: {dotNames[i]}: 塗りなし・輪郭は Tnd.Text3");
                    CheckPixel(bmp, center, bg, $"{labelsText[i]}: {dotNames[i]}の中心の画素 = ボタンの地 (塗られていない)");
                    var ring = RingPixels(bmp, dot, root, scale).Where(p => p != bg).ToList();
                    Isolation.Check(ring.Count > 0 && ring.Any(p => Near(p, text3, 70)),
                        $"{labelsText[i]}: 輪郭の画素がある (地と違う画素 {ring.Count} 個。最も濃い #{(ring.Count == 0 ? 0 : ring.OrderBy(p => Distance(p, bg)).Last()):X6})");
                    break;
            }
        }
        // 塗りの丸 2 つ (接続・再接続中) と輪郭の丸は、色の違いだけに頼らず形でも区別できる
        var dots = driveButtons.Select(b => Descendants<ConnectionDot>(b).Single()).ToList();
        Isolation.Check(dots[2].Shape.Fill is not null && dots[3].Shape.Fill is not null && dots[4].Shape.Fill is null,
            "接続・再接続中は塗り、切断は輪郭だけ (形で区別できる。ハイコントラストでも同じ)");
        // 切断中のボタンの文字は沈む (Text3)
        var downLetter = Descendants<TextBlock>(driveButtons[4]).First(t => t.Name == "DriveLetter");
        var downIcon = Descendants<Image>(driveButtons[4]).First();
        Isolation.Check(SameColor(downLetter.Foreground, "Tnd.Text3") && Math.Abs(downIcon.Opacity - 0.45) < 0.001, "切断中のボタン: 文字 = Text3、アイコンの不透明度 0.45");
        // ホバー中は Text2 (2026-11-14 の利用者の答え 3。本物のマウスの代わりに ListRow.ShowHover)
        TndFinder.App.Controls.ListRow.SetShowHover(driveButtons[4], true);
        Ui.WaitFor(100);
        Isolation.Check(SameColor(downLetter.Foreground, "Tnd.Text2"), $"ホバー中の切断中のボタン: 文字 = Text2 ({PaneChecks.Describe(downLetter.Foreground)})");
        TndFinder.App.Controls.ListRow.SetShowHover(driveButtons[4], false);
        Ui.WaitFor(100);
        Isolation.Check(SameColor(downLetter.Foreground, "Tnd.Text3"), "ホバーが外れると Text3 に戻る");
        // 再接続中は薄くしない (Caution の塗りの丸だけで示す。設計書 5.2)
        var reLetter = Descendants<TextBlock>(driveButtons[3]).First(t => t.Name == "DriveLetter");
        var reIcon = Descendants<Image>(driveButtons[3]).First();
        Isolation.Check((SameColor(reLetter.Foreground, "Tnd.Text1") || SameColor(reLetter.Foreground, "Tnd.Text2")) && Math.Abs(reIcon.Opacity - 1) < 0.001,
            "再接続中のボタンは薄くしない: 文字 = Text1、アイコンの不透明度 1");

        // ---- UNC だけの根: 末尾、アイコンなし、共有名、最大幅 120、押すとその根へ (Open は同じ経路) ----
        var unc = driveButtons[6];
        var uncVm = (DriveButtonViewModel)unc.DataContext;
        Isolation.Check(uncVm.IsUncRoot && uncVm.Root == BarFixture.UncOnlyRoot, "末尾のボタンは UNC だけの根");
        Isolation.Check(Descendants<Image>(unc).All(i => !i.IsVisible), "UNC だけの根にはアイコンがない");
        var uncText = Descendants<TextBlock>(unc).First(t => t.Name == "DriveLetter");
        Isolation.Check(uncText.MaxWidth == 120 && uncText.TextTrimming == TextTrimming.CharacterEllipsis, $"共有名は最大幅 120・末尾を「…」 (MaxWidth {uncText.MaxWidth})");
        Isolation.Check(unc.ToolTip is string tip && tip.StartsWith(BarFixture.UncOnlyRoot, StringComparison.Ordinal), "UNC だけの根のツールチップは UNC");

        // 長い共有名 (一時の項目を足して測る。測ったら外す)
        var longName = new string('あ', 30);
        var longVm = BarFixture.Unc(@"\\192.0.2.20\" + longName, DriveState.Disconnected);
        var items = main.DriveBar.HarnessItems!.Append(longVm).ToList();
        main.DriveBar.HarnessItems = items;
        main.DriveBar.Sync();
        Ui.Pump();
        var longButton = Descendants<Button>(driveBar).Single(b => ReferenceEquals(b.DataContext, longVm));
        var longText = Descendants<TextBlock>(longButton).First(t => t.Name == "DriveLetter");
        // 「…」を付けて切るので、幅は 120 以下で、1 文字 (約 13) 以内に収まる
        Isolation.Check(longText.ActualWidth <= 120.01 && longText.ActualWidth > 105, $"長い共有名 (30 文字) の文字の幅は 120 で止まる ({longText.ActualWidth:0.##}。MaxWidth 120)");
        main.DriveBar.HarnessItems = items.Take(7).ToList();
        main.DriveBar.Sync();
        Ui.Pump();
    }

    /// <summary>
    /// 0.4.1: 検索の窓を開くボタン。「?」のすぐ左、印は U+2318 (0.5.0。前は U+E721)、ツールチップは「タブを探す」に、今のキー割当の 1 つ目を付けた物
    /// (既定は Ctrl+T。tab.new に Ctrl+T を取ったキー割当では、キーを付けない)。キー割当は <see cref="ToolbarViewModel.Keymap"/> に入れて Refresh で見る。
    /// </summary>
    private static void CheckSearchButton(MainViewModel main, List<Button> endButtons, FrameworkElement root)
    {
        var search = endButtons.FirstOrDefault(b => ((ToolbarItemViewModel)b.DataContext).Key == CommandIds.PaletteTabs);
        var help = endButtons.FirstOrDefault(b => ((ToolbarItemViewModel)b.DataContext).Key == ToolbarViewModel.HelpKey);
        if (!Isolation.Check(search is not null && help is not null, $"検索のボタンが在る ({(search is null ? "無い" : "在る")})"))
        {
            return;
        }
        var item = (ToolbarItemViewModel)search!.DataContext;
        var searchRight = Offset(search, root).X + search.ActualWidth;
        var gap = Offset(help!, root).X - searchRight;
        // 「?」と設定のすき間 (同じ Margin 2。拡大率によってはデバイス px に丸めた値) と同じ
        var settingsGap = Offset(endButtons[^1], root).X - (Offset(help!, root).X + help!.ActualWidth);
        // 0.5.0: 虫めがね (U+E721) から「⌘」(U+2318) に替えた
        Isolation.Check(item.Glyph == char.ConvertFromUtf32(0x2318) && item.CommandId == CommandIds.PaletteTabs && !item.HasLabel && item.Kind == ToolbarItemKind.Button
                && gap > 0 && Math.Abs(gap - settingsGap) < 0.01,
            $"検索のボタン: 印 U+{(item.Glyph.Length == 0 ? 0 : char.ConvertToUtf32(item.Glyph, 0)):X4}、コマンド {item.CommandId}、文字なし、「?」のすぐ左 (すき間 {gap:0.##}。「?」と設定の間 {settingsGap:0.##})");
        CheckGlyphFonts(search, endButtons);
        var toolbar = main.Toolbar;
        var saved = toolbar.Keymap;
        try
        {
            toolbar.Keymap = () => Keymap.Default;
            toolbar.Refresh();
            Ui.Pump();
            var expected = $"タブを探す ({CommandDescriptions.GestureText("Ctrl+T")})";
            Isolation.Check(item.ToolTip == expected && search.ToolTip as string == expected,
                $"既定のキー割当: ツールチップ「{item.ToolTip}」(ボタン「{search.ToolTip}」。期待「{expected}」)");
            var taken = Keymap.Default.Merge(new Keymap(new Dictionary<string, IReadOnlyList<string>> { [CommandIds.TabNew] = new[] { "Ctrl+T" } }));
            toolbar.Keymap = () => taken;
            toolbar.Refresh();
            Ui.Pump();
            Isolation.Check(taken.FirstGesture(CommandIds.PaletteTabs) is null && item.ToolTip == "タブを探す" && search.ToolTip as string == "タブを探す",
                $"tab.new に Ctrl+T を取ったキー割当: ツールチップ「{item.ToolTip}」(ボタン「{search.ToolTip}」。期待「タブを探す」)");
        }
        finally
        {
            toolbar.Keymap = saved;
            toolbar.Refresh();
            Ui.Pump();
        }
    }

    /// <summary>
    /// 字を描くフォント: 字の TextBlock の FontFamily の並びの<b>先頭</b>のフォントが字を持っていれば、その名前・グリフの番号・幅。持っていなければ null。
    /// 並びの 2 つ目以降は見ない: 先頭が Segoe Fluent Icons だと、WPF は並びの後ろのフォントへ回さずに豆腐を描く (2026-11-28 に開発機で、
    /// 「Segoe Fluent Icons, Segoe MDL2 Assets, Segoe UI Symbol」の「⌘」が豆腐、「Segoe UI Symbol」だけなら「⌘」になるのを絵で確かめた)。
    /// </summary>
    internal static (string Family, ushort Glyph, double Advance)? GlyphFont(TextBlock text)
    {
        var code = char.ConvertToUtf32(text.Text, 0);
        var name = text.FontFamily.Source.Split(',')[0].Trim();
        var face = new Typeface(new FontFamily(name), text.FontStyle, text.FontWeight, text.FontStretch);
        return face.TryGetGlyphTypeface(out var glyphs) && glyphs.CharacterToGlyphMap.TryGetValue(code, out var index)
            ? (name, index, glyphs.AdvanceWidths[index])
            : null;
    }

    /// <summary>
    /// Task 4 主張 4: 検索の窓の「⌘」。初めはフォント (Segoe UI Symbol) で描き、描くフォントが字を持つこと (豆腐でない) を主張したが、絵で、隣の字より小さく線が太かった
    /// ので、フォーカス枠と同じく線で描くことにした (設計書 5.8)。ここでは、項目の字が U+2318 で、絵は線 (Path 16×16) で、字の TextBlock は見えず (豆腐も出ない)、
    /// 線の色はボタンの前景 (字が受け取る色と同じ) であることを見る。あわせて、ほかの右端のボタンの字 (「?」と設定) は Segoe Fluent Icons で描かれたまま。
    /// </summary>
    private static void CheckGlyphFonts(Button search, List<Button> endButtons)
    {
        TextBlock GlyphOf(Button b) => Descendants<TextBlock>(b).First(t => t.Text == ((ToolbarItemViewModel)b.DataContext).Glyph);
        var item = (ToolbarItemViewModel)search.DataContext;
        var path = Descendants<System.Windows.Shapes.Path>(search).FirstOrDefault(p => p.Name == "ShapeIcon");
        var sign = GlyphOf(search);
        Isolation.Check(item.Glyph == "⌘" && item.HasShape && path is { IsVisible: true, ActualWidth: > 15.99 and < 16.01, ActualHeight: > 15.99 and < 16.01 } && !sign.IsVisible,
            $"(T4-4) 「⌘」: 項目の字 U+{char.ConvertToUtf32(item.Glyph, 0):X4}、絵は線 (Path {(path is null ? "無い" : $"{path.Visibility} {path.ActualWidth:0.##}×{path.ActualHeight:0.##}")})、字の TextBlock は見えない ({sign.Visibility})");
        Isolation.Check(path?.Stroke is SolidColorBrush ps && search.Foreground is SolidColorBrush sf && ps.Color == sf.Color,
            $"(T4-5) 「⌘」の線の色 = ボタンの前景 ({Describe(path?.Stroke)} / {Describe(search.Foreground)})");
        // ハーネスの主窓は検索の窓のコマンドを登録しないので、ボタンは無効の色で写る。製品と同じ有効の状態にして、隣の「?」の字と同じ色になることを見る (次の Refresh で戻る)
        var help = endButtons.First(b => ((ToolbarItemViewModel)b.DataContext).Key == ToolbarViewModel.HelpKey);
        var wasEnabled = item.IsEnabled;
        item.IsEnabled = true;
        Ui.Pump();
        var helpGlyph = GlyphOf(help);
        Isolation.Check(path?.Stroke is SolidColorBrush es && helpGlyph.Foreground is SolidColorBrush hf && es.Color == hf.Color,
            $"(T4-5) 有効にした「⌘」の線の色 = 隣の「?」の字の前景 ({Describe(path?.Stroke)} / {Describe(helpGlyph.Foreground)})");
        item.IsEnabled = wasEnabled;
        Ui.Pump();
        var others = endButtons.Where(b => !ReferenceEquals(b, search)).Select(b => (Key: ((ToolbarItemViewModel)b.DataContext).Key, Font: GlyphFont(GlyphOf(b)))).ToList();
        Isolation.Check(others.All(o => o.Font?.Family == "Segoe Fluent Icons"),
            $"(T4-4) ほかの字は Segoe Fluent Icons で描く ({string.Join(", ", others.Select(o => $"{o.Key}: {o.Font?.Family ?? "無い"}"))})");
        // 右端のボタンの有効・無効と前景 (ハーネスの主窓は検索の窓と設定のコマンドを登録しないので、その 2 つは無効の色で写る)
        Console.WriteLine("  info 右端のボタン: " + string.Join(", ", endButtons.Select(b => $"{((ToolbarItemViewModel)b.DataContext).Key} 有効 {b.IsEnabled} 前景 {Describe(b.Foreground)}")));
    }

    /// <summary>スポットライトの説明の文字 (設計書 2026-11-27 の 4.5・5.8)。</summary>
    internal const string SpotlightTip = "スポットライト (アクティブなペインを全面に表示)";

    /// <summary>
    /// 線で描いた絵 (Path) の線の色が、隣のボタン (左ペインの切り替え) の字の前景と同じか。違えば、違いの説明を返す。
    /// </summary>
    internal static string? StrokeMismatch(Button spot, Button neighbor)
    {
        var path = Descendants<System.Windows.Shapes.Path>(spot).FirstOrDefault(p => p.Name == "ShapeIcon");
        var glyph = Descendants<TextBlock>(neighbor).First(t => t.Text == ((ToolbarItemViewModel)neighbor.DataContext).Glyph);
        if (path is null)
        {
            return "線の絵が無い";
        }
        return path.Stroke is SolidColorBrush s && glyph.Foreground is SolidColorBrush g && s.Color == g.Color
            ? null
            : $"線 {Describe(path.Stroke)} / 隣の字 {Describe(glyph.Foreground)}";
    }

    internal static Button ButtonOf(IEnumerable<Button> buttons, string key) => buttons.First(b => ((ToolbarItemViewModel)b.DataContext).Key == key);

    /// <summary>
    /// Task 4 主張 1 と 5 (切): スポットライトのボタンは Toggle で、絵は線 (Path。字の TextBlock は見えない)、説明の文字に今のキーを添える
    /// (キーを外したキー割当では括弧なし)。線の色は隣の字の前景と同じ (切った状態。無効にした状態も見る)。
    /// </summary>
    private static void CheckSpotlightButton(MainViewModel main, List<Button> startButtons)
    {
        var spot = startButtons.FirstOrDefault(b => ((ToolbarItemViewModel)b.DataContext).Key == CommandIds.ViewSpotlight);
        if (!Isolation.Check(spot is not null, $"(T4-1) スポットライトのボタンが在る ({(spot is null ? "無い" : "在る")})"))
        {
            return;
        }
        var item = (ToolbarItemViewModel)spot!.DataContext;
        var path = Descendants<System.Windows.Shapes.Path>(spot).FirstOrDefault(p => p.Name == "ShapeIcon");
        var glyphVisible = Descendants<TextBlock>(spot).Where(t => t.Name == "" && t.IsVisible).Select(t => t.Text).ToList();
        Isolation.Check(item.Kind == ToolbarItemKind.Toggle && item.CommandId == CommandIds.ViewSpotlight && !item.HasLabel && item.HasShape
                && path is { IsVisible: true, ActualWidth: > 15.99 and < 16.01, ActualHeight: > 15.99 and < 16.01 } && glyphVisible.Count == 0,
            $"(T4-1) スポットライト: Toggle ({item.Kind})、絵は線 (Path {(path is null ? "無い" : $"{path.Visibility} {path.ActualWidth:0.##}×{path.ActualHeight:0.##}")})、見えている字の TextBlock {glyphVisible.Count} 個");
        var toolbar = main.Toolbar;
        var saved = toolbar.Keymap;
        try
        {
            toolbar.Keymap = () => Keymap.Default;
            toolbar.Refresh();
            Ui.Pump();
            var expected = $"{SpotlightTip} ({CommandDescriptions.GestureText("Ctrl+Shift+Enter")})";
            Isolation.Check(item.ToolTip == expected && spot.ToolTip as string == expected,
                $"(T4-1) 既定のキー割当: 説明の文字「{item.ToolTip}」(ボタン「{spot.ToolTip}」。期待「{expected}」)");
            var removed = Keymap.Default.Merge(new Keymap(new Dictionary<string, IReadOnlyList<string>> { [CommandIds.ViewSpotlight] = Array.Empty<string>() }));
            toolbar.Keymap = () => removed;
            toolbar.Refresh();
            Ui.Pump();
            Isolation.Check(removed.FirstGesture(CommandIds.ViewSpotlight) is null && item.ToolTip == SpotlightTip && spot.ToolTip as string == SpotlightTip,
                $"(T4-1) view.spotlight のキーを外したキー割当: 説明の文字「{item.ToolTip}」(期待「{SpotlightTip}」)");
        }
        finally
        {
            toolbar.Keymap = saved;
            toolbar.Refresh();
            Ui.Pump();
        }
        var tree = ButtonOf(startButtons, CommandIds.ViewToggleTree);
        Isolation.Check(!item.IsChecked && StrokeMismatch(spot, tree) is null,
            $"(T4-5) 切った状態: 線の色 = 隣 (左ペイン) の字の前景 ({StrokeMismatch(spot, tree) ?? "同じ"})");
        // 無効の見た目: 字と同じに変わる (ボタンの前景が TextFillColorDisabledBrush になる。押せる状態は次の Refresh で戻す)
        item.IsEnabled = false;
        Ui.Pump();
        var path2 = Descendants<System.Windows.Shapes.Path>(spot).FirstOrDefault(p => p.Name == "ShapeIcon");
        Isolation.Check(path2?.Stroke is SolidColorBrush ds && spot.Foreground is SolidColorBrush df && ds.Color == df.Color && !spot.IsEnabled,
            $"(T4-5) 無効: 線の色 = ボタンの前景 (無効の色) ({Describe(path2?.Stroke)} / {Describe(spot.Foreground)})");
        toolbar.Refresh();
        Ui.Pump();
    }

    private static Button Owner(DependencyObject d)
    {
        for (var p = d; p is not null; p = VisualTreeHelper.GetParent(p))
        {
            if (p is Button b)
            {
                return b;
            }
        }
        throw new InvalidOperationException("ボタンの中ではない");
    }

    /// <summary>
    /// final F11: 左ペインの切り替え (オン・オフのボタン)。オンのときはボタン全体 (高さ 32・角丸 6、ホバーと同じ形) の地が Hover で、アイコンは Text1 のまま
    /// (以前はアイコンの高さだけの塗りの箱が出ていた)。オフのときは地なし。画素はボタンの上端近く (y 3: アイコンの外) と左端近く (x 4) で読む。
    /// </summary>
    private static void CheckTreeToggleLook(MainWindow window, FrameworkElement root, List<Button> startButtons, double scale, bool dark, bool hc, uint surface)
    {
        var toggle = startButtons.First(b => ((ToolbarItemViewModel)b.DataContext).Key == "view.toggleTree");
        var item = (ToolbarItemViewModel)toggle.DataContext;
        var hover = hc ? Rgb(SystemColors.ControlLightColor) : Over(DesignTokens.Get(Token.Hover, dark), surface);
        var glyph = Descendants<TextBlock>(toggle).First(t => t.Text == item.Glyph);
        var bg = BorderOf(toggle);
        var at = Offset(toggle, root);
        Point P(double x, double y) => new((at.X + x) * scale, (at.Y + y) * scale);
        Isolation.Check(item.IsChecked, "左ペインの切り替えはオン (ツリーを出している)");
        var on = Ui.RenderWindowContent(window, scale);
        Isolation.Check(SameColor(glyph.Foreground, "Tnd.Text1") && bg is not null && SameColor(bg.Background, "Tnd.Hover") && bg.CornerRadius == new CornerRadius(6)
                && Math.Abs(bg.ActualHeight - 32) < 0.01,
            $"オン: アイコンは Text1 ({Describe(glyph.Foreground)})、地はボタン全体 (高さ {bg?.ActualHeight:0.##}・角丸 {bg?.CornerRadius.TopLeft}) の Hover ({Describe(bg?.Background)})");
        CheckPixel(on, P(16, 3), hover, "オン: ボタンの上端近く (アイコンの外) の画素は Hover");
        CheckPixel(on, P(4, 16), hover, "オン: ボタンの左端近くの画素は Hover");
        item.IsChecked = false;
        Ui.Pump();
        var off = Ui.RenderWindowContent(window, scale);
        CheckPixel(off, P(16, 3), surface, "オフ: 地なし (行の Surface)");
        item.IsChecked = true;
        Ui.Pump();
    }

    private static string Describe(Brush? brush) => brush is SolidColorBrush b ? $"#{b.Color.A:X2}{b.Color.R:X2}{b.Color.G:X2}{b.Color.B:X2}" : brush?.ToString() ?? "null";

    private static Border? BorderOf(Button b) => Descendants<Border>(b).FirstOrDefault(x => x.Name == "Bg");

    private static double CornerOf(Button b) => BorderOf(b)?.CornerRadius.TopLeft ?? -1;

    private static bool SameColor(Brush? brush, string key) =>
        brush is SolidColorBrush b && Application.Current.Resources[key] is SolidColorBrush r && b.Color == r.Color;

    private static int Distance(uint a, uint b) =>
        Math.Abs((int)((a >> 16) & 0xFF) - (int)((b >> 16) & 0xFF)) + Math.Abs((int)((a >> 8) & 0xFF) - (int)((b >> 8) & 0xFF)) + Math.Abs((int)(a & 0xFF) - (int)(b & 0xFF));

    /// <summary>丸の 6×6 の範囲の画素 (窓の DPI のデバイス px)。</summary>
    internal static IEnumerable<uint> RingPixels(System.Windows.Media.Imaging.BitmapSource bmp, FrameworkElement dot, FrameworkElement root, double scale)
    {
        var origin = Local(dot, root, 0, 0);
        var size = (int)Math.Ceiling(6 * scale);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                yield return Ui.PixelAt(bmp, (int)Math.Round(origin.X) + x, (int)Math.Round(origin.Y) + y);
            }
        }
    }
}
