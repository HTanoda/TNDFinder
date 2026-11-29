using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;
using TndFinder.Core.Model;
using static UiShots.Scenes.ListChecks;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// list-icons: アイコン表示・小アイコン・タイル (ui-refresh Task 7、設計書 5.8 の「同じ色を使うだけ」)。グループ 2 の一覧を各表示形式にして、
/// 選択 2 個 (うち 1 個は沈める項目 <c>~$見積書.xlsx</c>) と選択していない沈める項目 (<c>隠し設定.ini</c>) の色を要素と画素で主張する
/// (選択の地は SelectedRow、沈める項目の名前は Text3 で選択の上では Text2、アイコンは不透明度 0.5)。最後に元の表示形式へ戻す。
/// </summary>
internal sealed class ListIconsScene : IScene
{
    public string Name => "list-icons";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var service = main.Service;
        var root = Root(context);
        var group1 = main.ActiveGroup!;
        var group2 = main.Groups[1];
        ListView? list = null;
        FileListViewModel? vm = null;
        var savedMode = ViewMode.Details;
        try
        {
            service.ActivateGroup(group2.Model);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
            var pane = main.ActiveGroup!.Panes[0];
            list = FileListOf(ViewOf(context, pane)).ListControl;
            vm = pane.ActiveTab!.List!;
            savedMode = vm.Mode;
            foreach (var (mode, part) in new[] { (ViewMode.Icons, "icons"), (ViewMode.SmallIcons, "small"), (ViewMode.Tiles, "tiles") })
            {
                vm.SetMode(mode);
                Ui.WaitFor(300);
                var sel = Item(vm, "02_文書");
                var selFaded = Item(vm, "~$見積書.xlsx");
                var hidden = Item(vm, "隠し設定.ini");
                Select(list, sel, selFaded);
                Ui.WaitFor(200);
                CheckItem(Row(list, sel), $"{part}: 選択", "Tnd.SelectedRow", "Tnd.SelectedRowText", faded: false);
                CheckItem(Row(list, selFaded), $"{part}: 選択した沈める項目", "Tnd.SelectedRow", "Tnd.SelectedRowText", faded: true);
                CheckItem(Row(list, hidden), $"{part}: 沈める項目", null, "Tnd.Text3", faded: true);
                // ホバー中の沈める項目は text-2 (2026-11-14 の利用者の方針 2)
                ListRow.SetShowHover(Row(list, hidden), true);
                Ui.WaitFor(150);
                CheckItem(Row(list, hidden), $"{part}: ホバー中の沈める項目", "Tnd.Hover", "Tnd.Text2", faded: true);
                ListRow.SetShowHover(Row(list, hidden), false);
                Ui.WaitFor(150);
                var scale = VisualTreeHelper.GetDpi(context.Window).DpiScaleX;
                var bmp = Ui.RenderWindowContent(context.Window, scale);
                var strip = TemplatePart<Border>(Row(list, sel), "Strip");
                CheckPixel(bmp, Local(strip, root, 2.5, strip.ActualHeight / 2), ColorOn("Tnd.SelectedRow", "Tnd.Surface"), $"{part}: 選択の地 (Surface の上の SelectedRow)");
                if (!context.HighContrast)
                {
                    var name = Descendants<TextBlock>(Row(list, hidden)).First(t => t.Name == "TileName");
                    var d3 = NearestDistance(bmp, root, name, "Tnd.Text3");
                    var d1 = NearestDistance(bmp, root, name, "Tnd.Text1");
                    Isolation.Check(d3 <= 8 && d1 >= 20, $"{part}: 沈める項目の名前の芯が Text3 (差 {d3})、Text1 の画素は無い (差 {d1})");
                }
                context.Shoot(part);
            }
        }
        finally
        {
            if (vm is not null)
            {
                vm.SetMode(savedMode);
            }
            list?.SelectedItems.Clear();
            service.ActivateGroup(group1.Model);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
        }
    }

    private static void CheckItem(ListViewItem item, string label, string? strip, string name, bool faded)
    {
        var s = TemplatePart<Border>(item, "Strip");
        var text = Descendants<TextBlock>(item).First(t => t.Name == "TileName");
        var icon = Descendants<Image>(item).First(i => i.Name == "TileIcon");
        var stripOk = strip is null ? IsTransparent(s.Background) : Is(s.Background, strip);
        Isolation.Check(stripOk && Is(text.Foreground, name) && Math.Abs(icon.Opacity - (faded ? 0.5 : 1)) < 0.001 && s.CornerRadius == new CornerRadius(5),
            $"{label}: 地 {strip ?? "なし"} / 名前 {name} / アイコン {(faded ? 0.5 : 1)} (地 {Describe(s.Background)}、名前 {Describe(text.Foreground)}、アイコン {icon.Opacity})");
    }
}
