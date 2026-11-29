using System.Windows;
using System.Windows.Controls;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Listing;
using TndFinder.Core.Model;
using static UiShots.Scenes.ListChecks;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// trim-tip: 省略された文字のホバー表示 (ui-refresh Task 11、設計書 5.11)。ツールチップそのものは開かない (ポップアップの窓になる)。
/// 代わりに、判定 <c>TrimTip.IsClipped</c> と、<c>ToolTipOpening</c> の処理そのもの <c>TrimTip.TryPrepare</c> を呼んで主張する:
/// 名前の列の幅 120 で 40 文字の名前は true、6 文字の名前は false / 幅 600 にすると両方 false / 再利用された (文字が入れ替わった) セルでも
/// 今の文字で決まり、前の文字を持ち越さない / サイズの列と見出しは幅を狭めると true / アイコン表示で 3 行に折り返す名前は true。
/// 閉じている間は、どのセルも共有の 1 つの置き物 (<c>TrimTip.Placeholder</c>) を持つ (final F7)。閉じる処理は <c>TrimTip.Restore</c> を直接呼ぶ。
/// 名前の文字は、行の NameText / TileName の Text を <c>SetCurrentValue</c> で入れ替えて作る (フィクスチャの名前は増やさない)。最後に元へ戻す。
/// 本物のツールチップが出ること・出ないことは「要手動確認」。
/// </summary>
internal sealed class TrimTipScene : IScene
{
    public string Name => "trim-tip";

    private const string Long40 = "20261106_【ABC】見積書_最終版_修正反映済み_配布用資料_第2版確認"; // 40 文字 (下で確かめる)
    private const string Long40B = "20261107_【DEF】発注書_確認済み_差し替え版_保管用資料_第3版確認";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var service = main.Service;
        var group1 = main.ActiveGroup!;
        var group2 = main.Groups[1];
        ListView? list = null;
        FileListViewModel? vm = null;
        var savedMode = ViewMode.Details;
        GridView? grid = null;
        var savedWidths = new List<(GridViewColumn Column, double Width)>();
        try
        {
            Isolation.Check(Long40.Length == 40 && Long40B.Length == 40, $"見本の長い名前は 40 文字 ({Long40.Length} / {Long40B.Length})");
            service.ActivateGroup(group2.Model);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
            var pane = main.ActiveGroup!.Panes[0];
            list = FileListOf(ViewOf(context, pane)).ListControl;
            grid = (GridView)list.View;
            vm = pane.ActiveTab!.List!;
            savedMode = vm.Mode;
            vm.SetMode(ViewMode.Details);
            Ui.WaitFor(300);
            foreach (var c in grid.Columns)
            {
                savedWidths.Add((c, double.IsNaN(c.Width) ? c.ActualWidth : c.Width));
            }
            var nameCol = grid.Columns.Single(c => KeyOf(c) == ListingColumns.Name);
            var sizeCol = grid.Columns.Single(c => KeyOf(c) == ListingColumns.Size);

            var longItem = Item(vm, "見積書.xlsx");
            var shortItem = Item(vm, "メモ.txt");
            var longText = CellPart<TextBlock>(Row(list, longItem), "NameText");
            var shortText = CellPart<TextBlock>(Row(list, shortItem), "NameText");
            longText.SetCurrentValue(TextBlock.TextProperty, Long40);
            Isolation.Check(shortText.Text.Length == 6, $"短い名前は 6 文字 ({shortText.Text})");

            Set(list, nameCol, 120);
            var nameCells = Descendants<TextBlock>(list).Where(t => t.Name == "NameText").ToList();
            Isolation.Check(TrimTip.GetEnabled(longText) && ReferenceEquals(longText.ToolTip, TrimTip.Placeholder) && ReferenceEquals(shortText.ToolTip, longText.ToolTip)
                    && nameCells.Count >= 2 && nameCells.All(t => ReferenceEquals(t.ToolTip, TrimTip.Placeholder)),
                $"名前のセルに TrimTip が付き、閉じている間は {nameCells.Count} 個のセルとも同じ 1 つの置き物を共有する (ToolTip をセルごとに作らない。final F7)");
            var clippedLong = TrimTip.IsClipped(longText);
            var clippedShort = TrimTip.IsClipped(shortText);
            Isolation.Check(clippedLong && !clippedShort, $"名前の列 120: 40 文字は切れている ({clippedLong})、6 文字は切れていない ({clippedShort}) (幅 {longText.ActualWidth:0.#} / {shortText.ActualWidth:0.#})");
            var preparedLong = TrimTip.TryPrepare(longText, out var longContent);
            var tip = longText.ToolTip as TextBlock;
            var preparedShort = TrimTip.TryPrepare(shortText, out var shortContent);
            Isolation.Check(preparedLong && longContent == Long40 && tip?.Text == Long40 && tip.TextWrapping == TextWrapping.Wrap && tip.MaxWidth == TrimTip.MaxTipWidth
                    && !preparedShort && shortContent.Length == 0 && ReferenceEquals(shortText.ToolTip, TrimTip.Placeholder),
                $"ToolTipOpening の処理: 長い名前はその回の中身に全文 ({preparedLong}、{TrimTip.MaxTipWidth} で折り返す) を入れて開く、短い名前は開かず置き物のまま ({preparedShort})");
            TrimTip.Restore(longText);
            Isolation.Check(ReferenceEquals(longText.ToolTip, TrimTip.Placeholder) && ReferenceEquals(longText.ToolTip, shortText.ToolTip),
                "ToolTipClosing の処理: 閉じたら共有の置き物に戻る (2 つのセルが同じ 1 つを指す)");
            context.Shoot("narrow");

            // 再利用: 同じセルの文字が入れ替わっても、今の文字で決まる (前の文字を持ち越さない)
            TrimTip.TryPrepare(longText, out _);
            longText.SetCurrentValue(TextBlock.TextProperty, shortText.Text);
            var afterShort = TrimTip.TryPrepare(longText, out var afterShortContent);
            var staleCleared = ReferenceEquals(longText.ToolTip, TrimTip.Placeholder);
            longText.SetCurrentValue(TextBlock.TextProperty, Long40B);
            var afterLong = TrimTip.TryPrepare(longText, out var afterLongContent);
            var freshText = (longText.ToolTip as TextBlock)?.Text;
            TrimTip.Restore(longText);
            Isolation.Check(!afterShort && afterShortContent.Length == 0 && staleCleared && afterLong && afterLongContent == Long40B && freshText == Long40B,
                $"再利用されたセル: 短い文字に替わると開かず前の全文は残らない ({afterShort} / 置き物に戻った {staleCleared})、別の長い文字に替わると新しい全文 ({afterLong})");

            // 列を広げて配置し直すと両方収まる
            longText.SetCurrentValue(TextBlock.TextProperty, Long40);
            Set(list, nameCol, 600);
            var wideLong = TrimTip.IsClipped(longText);
            var wideShort = TrimTip.IsClipped(shortText);
            Isolation.Check(!wideLong && !wideShort && !TrimTip.TryPrepare(longText, out _),
                $"名前の列 600: 40 文字も 6 文字も切れていない ({wideLong} / {wideShort}、幅 {longText.ActualWidth:0.#}、必要 {TrimTip.MeasureWidth(longText):0.#})");

            // サイズの列 (TextTrimming なし) と見出し
            var sizeCell = Descendants<TextBlock>(Row(list, longItem)).First(t => t.Text == longItem.SizeText);
            var sizeHeader = HeaderText(list, ListingColumns.Size);
            var sizeFits = TrimTip.IsClipped(sizeCell) || TrimTip.IsClipped(sizeHeader);
            Set(list, sizeCol, 22);
            sizeCell = Descendants<TextBlock>(Row(list, longItem)).First(t => t.Text == longItem.SizeText);
            sizeHeader = HeaderText(list, ListingColumns.Size);
            Isolation.Check(!sizeFits && TrimTip.IsClipped(sizeCell) && TrimTip.IsClipped(sizeHeader) && TrimTip.GetEnabled(sizeCell) && TrimTip.GetEnabled(sizeHeader),
                $"サイズの列: 既定の幅では切れず ({sizeFits})、22 に狭めるとセルも見出しも切れている (セル {TrimTip.IsClipped(sizeCell)}、見出し {TrimTip.IsClipped(sizeHeader)})");
            var nameHeader = HeaderText(list, ListingColumns.Name);
            Isolation.Check(!TrimTip.IsClipped(nameHeader) && !TrimTip.TryPrepare(nameHeader, out _), "名前の列の見出し (幅 600) は収まっていて開かない");
            Set(list, sizeCol, savedWidths.Single(w => w.Column == sizeCol).Width);

            // アイコン表示: 3 行に折り返す名前
            Set(list, nameCol, savedWidths.Single(w => w.Column == nameCol).Width);
            vm.SetMode(ViewMode.Icons);
            Ui.WaitFor(300);
            var tileLong = CellPart<TextBlock>(Row(list, longItem), "TileName");
            var tileShort = CellPart<TextBlock>(Row(list, shortItem), "TileName");
            tileLong.SetCurrentValue(TextBlock.TextProperty, Long40 + Long40B);
            list.UpdateLayout();
            Ui.WaitFor(200);
            Isolation.Check(tileLong.TextWrapping == TextWrapping.Wrap && TrimTip.GetEnabled(tileLong) && TrimTip.IsClipped(tileLong) && !TrimTip.IsClipped(tileShort),
                $"アイコン表示: 折り返す長い名前は切れている (高さ {tileLong.ActualHeight:0.#})、短い名前は切れていない (高さ {tileShort.ActualHeight:0.#})");
            Isolation.Check(TrimTip.TryPrepare(tileLong, out var tileContent) && tileContent == Long40 + Long40B && !TrimTip.TryPrepare(tileShort, out _), "アイコン表示: 開く処理は長い名前だけ全文を入れる");
            TrimTip.Restore(tileLong);
            var tiles = Descendants<TextBlock>(list).Where(t => t.Name == "TileName").ToList();
            Isolation.Check(tiles.Count >= 2 && tiles.All(t => ReferenceEquals(t.ToolTip, TrimTip.Placeholder)),
                $"アイコン表示: 閉じている間は {tiles.Count} 個の名前とも同じ 1 つの置き物 (ToolTip を名前ごとに作らない)");
            context.Shoot("icons");

            // 親タブの名前
            var groupNames = Descendants<GroupBar>(context.Window).SelectMany(Descendants<TextBlock>).Where(t => TrimTip.GetEnabled(t)).ToList();
            Isolation.Check(groupNames.Count >= 1 && groupNames.All(t => ReferenceEquals(t.ToolTip, TrimTip.Placeholder)), $"親タブの名前 {groupNames.Count} 個に TrimTip が付いている (共有の置き物)");
        }
        finally
        {
            if (vm is not null)
            {
                vm.SetMode(ViewMode.Details);
                Ui.WaitFor(300);
            }
            if (list is not null)
            {
                foreach (var (column, width) in savedWidths)
                {
                    column.Width = width;
                }
                list.UpdateLayout();
            }
            if (vm is not null)
            {
                vm.SetMode(savedMode);
            }
            service.ActivateGroup(group1.Model);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
        }
    }

    private static string KeyOf(GridViewColumn c) => (string)((GridViewColumnHeader)c.Header).Tag;

    private static void Set(ListView list, GridViewColumn column, double width)
    {
        column.Width = width;
        list.UpdateLayout();
        Ui.WaitFor(200);
    }

    private static TextBlock HeaderText(ListView list, string key) =>
        Descendants<TextBlock>(Descendants<GridViewColumnHeader>(list).First(h => h.Role == GridViewColumnHeaderRole.Normal && h.Tag is string t && t == key)).First();
}
