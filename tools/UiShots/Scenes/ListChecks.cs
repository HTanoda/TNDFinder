using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// ファイル一覧の場面 (list-rows / list-rows-inactive-pane / list-compact / list-rename / list-icons、ui-refresh Task 7、設計書 5.8) が共有する道具と主張。
/// 行の状態は ViewModel と一覧の選択 (ListView.SelectedItems) で作る。ホバーは <see cref="ListRow.ShowHoverProperty"/> を立てる (本物のマウスを使わない)。
/// キーボードのフォーカスは使わない (画面外の窓が前面になる)。
/// </summary>
internal static class ListChecks
{
    public static FileListView FileListOf(PaneView view) => (FileListView)view.FindName("FileList")!;

    public static FileItemViewModel Item(FileListViewModel vm, string name) => vm.Items.Single(i => i.Name == name);

    /// <summary>項目の行 (見える位置へ送って実体化させる)。</summary>
    public static ListViewItem Row(ListView list, FileItemViewModel item)
    {
        list.ScrollIntoView(item);
        list.UpdateLayout();
        return (ListViewItem)list.ItemContainerGenerator.ContainerFromItem(item);
    }

    public static T TemplatePart<T>(ListViewItem row, string name) where T : FrameworkElement => (T)row.Template.FindName(name, row);

    public static T CellPart<T>(ListViewItem row, string name) where T : FrameworkElement => Descendants<T>(row).First(e => e.Name == name);

    public static void Select(ListView list, params FileItemViewModel[] items)
    {
        list.SelectedItems.Clear();
        foreach (var i in items)
        {
            list.SelectedItems.Add(i);
        }
        Ui.Pump();
    }

    /// <summary>行の帯・縦棒・名前と日時の文字の色を、要素のプロパティで主張する。</summary>
    /// <param name="strip">帯の地のリソースキー (null = 透明)。</param>
    /// <param name="ring">帯の内側の 1 px の枠のリソースキー (null = 透明)。</param>
    public static void CheckRowLook(ListViewItem row, string label, string? strip, string? ring, bool bar, string name, string detail, bool faded)
    {
        var s = TemplatePart<Border>(row, "Strip");
        var r = TemplatePart<Border>(row, "Ring");
        var b = TemplatePart<Border>(row, "AccentBar");
        var nameText = CellPart<TextBlock>(row, "NameText");
        var icon = CellPart<Image>(row, "NameIcon");
        var item = (FileItemViewModel)row.DataContext;
        var details = Descendants<TextBlock>(row).Where(t => t.Name != "NameText" && t.Text.Length > 0 && (t.Text == item.ModifiedText || t.Text == item.SizeText || t.Text == item.TypeText)).ToList();
        var stripOk = strip is null ? IsTransparent(s.Background) : Is(s.Background, strip);
        var ringOk = ring is null ? IsTransparent(r.BorderBrush) : Is(r.BorderBrush, ring);
        var barOk = (b.Visibility == Visibility.Visible) == bar;
        var detailOk = details.Count > 0 && details.All(t => Is(t.Foreground, detail));
        var fadeOk = item.IsFaded == faded && (faded ? Math.Abs(icon.Opacity - 0.5) < 0.001 : Math.Abs(icon.Opacity - 1) < 0.001);
        Isolation.Check(stripOk && ringOk && barOk && Is(nameText.Foreground, name) && detailOk && fadeOk,
            $"{label}: 帯 {strip ?? "なし"} / 枠 {ring ?? "なし"} / 縦棒 {(bar ? "あり" : "なし")} / 名前 {name} / 日時など {detail} / 沈める {(faded ? "はい (アイコン 0.5)" : "いいえ")}" +
            $" (帯 {Describe(s.Background)}、枠 {Describe(r.BorderBrush)}、縦棒 {b.Visibility}、名前 {Describe(nameText.Foreground)}、" +
            $"日時など {string.Join(" ", details.Select(t => Describe(t.Foreground)))}、IsFaded {item.IsFaded}、アイコン {icon.Opacity})");
    }

    /// <summary>行の寸法: 高さ、帯 (左右 6 の余白・角丸 5)、縦棒 (3 × 14・角丸 2・Accent・行の縦の中央)。</summary>
    public static void CheckRowGeometry(ListViewItem row, double height, string label)
    {
        var s = TemplatePart<Border>(row, "Strip");
        var b = TemplatePart<Border>(row, "AccentBar");
        var at = s.TransformToAncestor(row).Transform(new Point(0, 0));
        var right = row.ActualWidth - (at.X + s.ActualWidth);
        Isolation.Check(Math.Abs(row.ActualHeight - height) < 0.01 && Math.Abs(at.X - 6) < 0.01 && Math.Abs(right - 6) < 0.01
                && Math.Abs(s.ActualHeight - height) < 0.01 && s.CornerRadius == new CornerRadius(5),
            $"{label}: 行の高さ {height} ({row.ActualHeight:0.##})、帯は左右 6 の余白 ({at.X:0.##} / {right:0.##})・角丸 5 ({s.CornerRadius.TopLeft})");
        if (b.Visibility == Visibility.Visible)
        {
            var bat = b.TransformToAncestor(row).Transform(new Point(0, 0));
            Isolation.Check(Math.Abs(b.ActualWidth - 3) < 0.01 && Math.Abs(b.ActualHeight - 14) < 0.01 && b.CornerRadius == new CornerRadius(2)
                    && Is(b.Background, "Tnd.Accent") && Math.Abs(bat.Y + 7 - row.ActualHeight / 2) < 0.01 && bat.X >= at.X,
                $"{label}: 縦棒 3 × 14 ({b.ActualWidth:0.##} × {b.ActualHeight:0.##})・角丸 2・Accent・縦の中央 (上 {bat.Y:0.##})・帯の中 (x {bat.X:0.##})");
        }
    }

    /// <summary>
    /// 帯の画素: 右端の近く (列の右の空き。文字が無い) が <paramref name="fill"/>、帯の左の余白 (行の x = 3) が Surface、帯の左上の角の画素が丸めで地に近い。
    /// </summary>
    /// <param name="atLeft">帯の地を左端の近く (帯の x = 3。縦棒が無いときの、アイコンより左の空き) で読む。行が一覧の幅より長く右端が見えないとき。</param>
    public static void CheckStripPixels(BitmapSource bmp, FrameworkElement root, ListViewItem row, uint fill, string label, bool atLeft = false)
    {
        var s = TemplatePart<Border>(row, "Strip");
        CheckPixel(bmp, Local(s, root, atLeft ? 3 : s.ActualWidth - 4, s.ActualHeight / 2), fill, $"{label}: 帯の地 ({(atLeft ? "左端" : "右端")}の近く)");
        var surface = ColorOf("Tnd.Surface");
        CheckPixel(bmp, Local(row, root, 3, row.ActualHeight / 2), surface, $"{label}: 帯の左の余白は Surface");
        var scale = VisualTreeHelper.GetDpi(root).DpiScaleX;
        var corner = Local(s, root, 0, 0);
        var cx = (int)Math.Ceiling(corner.X);
        var cy = (int)Math.Ceiling(corner.Y);
        var p = Ui.PixelAt(bmp, cx, cy);
        var mid = Ui.PixelAt(bmp, cx + (int)Math.Round(6 * scale), cy);
        Isolation.Check(fill == surface || (!Near(p, fill, 2) && Near(mid, fill, 0)),
            $"{label}: 角丸 (左上の角の画素 #{p:X6} は地 #{fill:X6} でない、6 DIP 右の上端 #{mid:X6} は地)");
    }

    /// <summary>名前の文字の芯の画素が <paramref name="key"/> の色で、<paramref name="notKey"/> の色の画素は無い (薄い文字が濃く出ていない)。</summary>
    public static void CheckNameInk(BitmapSource bmp, FrameworkElement root, ListViewItem row, string key, string? notKey, string label)
    {
        var text = CellPart<TextBlock>(row, "NameText");
        var d = NearestDistance(bmp, root, text, key);
        var other = notKey is null ? int.MaxValue : NearestDistance(bmp, root, text, notKey);
        Isolation.Check(d <= 8 && (notKey is null || other >= 20),
            $"{label}: 名前の文字の芯が {key} (差 {d}、8 以下){(notKey is null ? "" : $"、{notKey} の画素は無い (差 {other}、20 以上)")}");
    }

    public static ScrollViewer ScrollerOf(ListView list) => Descendants<ScrollViewer>(list).First();

    /// <summary>行の帯が一覧の見えている幅いっぱい (最後の列より右の空きも含む) に伸びている。</summary>
    public static void CheckFullWidth(ListView list, ListViewItem row, string label)
    {
        var sv = ScrollerOf(list);
        var columns = ((GridView)list.View).Columns.Sum(c => c.ActualWidth);
        var rowRight = row.TransformToAncestor(sv).Transform(new Point(row.ActualWidth, 0)).X;
        Isolation.Check(columns < sv.ViewportWidth && Math.Abs(rowRight - sv.ViewportWidth) < 0.6,
            $"{label}: 行は見えている幅いっぱい (列の合計 {columns:0.##} < 表示の幅 {sv.ViewportWidth:0.##}、行の右端 {rowRight:0.##})");
    }
}
