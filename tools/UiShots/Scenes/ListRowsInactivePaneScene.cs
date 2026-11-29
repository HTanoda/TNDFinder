using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TndFinder.App.Controls;
using static UiShots.Scenes.ListChecks;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// list-rows-inactive-pane: 非アクティブなペインの選択行 (ui-refresh Task 7、設計書 5.8)。グループ 1 (2×2) の左上のペインで 3 行 (うち 1 行は沈める項目) を選び、
/// 右上のペインをアクティブにする。左上の選択行は Subtle の地・縦棒なし・沈める項目の名前は Text2 (ハイコントラストでは WindowText の 1 px の枠)。
/// 続けて左上をアクティブに戻し、同じ行が AccentTint + 縦棒に戻ることを主張する。
/// </summary>
internal sealed class ListRowsInactivePaneScene : IScene
{
    public string Name => "list-rows-inactive-pane";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var service = main.Service;
        var root = Root(context);
        var group = main.ActiveGroup!;
        var paneA = group.Panes[0];
        var paneB = group.Panes[1];
        var viewA = ViewOf(context, paneA);
        var fileListA = FileListOf(viewA);
        var list = fileListA.ListControl;
        var vm = paneA.ActiveTab!.List!;
        try
        {
            service.ActivatePane(paneA.Model);
            Ui.WaitFor(200);
            var selFaded = Item(vm, "~$見積書.xlsx");
            var sel = Item(vm, "readme.md");
            var hidden = Item(vm, "隠し設定.ini");
            var normal = Item(vm, "メモ.txt");
            Select(list, selFaded, sel);
            list.ScrollIntoView(hidden);
            Ui.WaitFor(200);

            service.ActivatePane(paneB.Model);
            Ui.WaitFor(300);
            Isolation.Check(paneB.IsActive && !paneA.IsActive && !ListRow.GetIsPaneActive(fileListA) && ListRow.GetIsPaneActive(Row(list, sel)) == false,
                "右上がアクティブ、左上の一覧と行の IsPaneActive は false");
            var ring = context.HighContrast ? "Tnd.InactiveSelectionRing" : null;
            CheckRowLook(Row(list, sel), "選択 (非アクティブなペイン)", strip: "Tnd.Subtle", ring: ring, bar: false, name: "Tnd.Text1", detail: "Tnd.Text2", faded: false);
            // 2026-11-14 の利用者の方針 2: 選択中の行の沈める文字は text-1 (非アクティブなペインの選択でも。前は text-2)
            CheckRowLook(Row(list, selFaded), "選択した沈める項目 (非アクティブなペイン)", strip: "Tnd.Subtle", ring: ring, bar: false, name: "Tnd.Text1", detail: "Tnd.Text2", faded: true);
            CheckRowLook(Row(list, hidden), "沈める項目 (選択なし)", strip: null, ring: null, bar: false, name: "Tnd.Text3", detail: "Tnd.Text2", faded: true);
            CheckRowLook(Row(list, normal), "通常", strip: null, ring: null, bar: false, name: "Tnd.Text1", detail: "Tnd.Text2", faded: false);
            CheckRowGeometry(Row(list, sel), 28, "非アクティブなペインの選択行");

            var scale = VisualTreeHelper.GetDpi(context.Window).DpiScaleX;
            var bmp = Ui.RenderWindowContent(context.Window, scale);
            CheckStripPixels(bmp, root, Row(list, sel), ColorOn("Tnd.Subtle", "Tnd.Surface"), "非アクティブなペインの選択行 (Surface の上の Subtle)", atLeft: true);
            if (!context.HighContrast)
            {
                // 芯が Text1 (文字の縁のにじみには Text3 に近い灰色もあるので、「Text3 の画素は無い」は主張しない)
                CheckNameInk(bmp, root, Row(list, selFaded), "Tnd.Text1", null, "沈める項目 (非アクティブなペインの選択行)");
                CheckNameInk(bmp, root, Row(list, hidden), "Tnd.Text3", "Tnd.Text1", "沈める項目 (選択なし)");
            }
            context.Shoot();
            var origin = Offset(viewA, root);
            context.ShootRegion(new Rect(origin.X, origin.Y, viewA.ActualWidth * 2 + 10, viewA.ActualHeight), 2, "panes");

            service.ActivatePane(paneA.Model);
            Ui.WaitFor(300);
            CheckRowLook(Row(list, sel), "選択 (アクティブに戻ったペイン)", strip: "Tnd.SelectedRow", ring: null, bar: true, name: "Tnd.SelectedRowText", detail: "Tnd.SelectedRowText2", faded: false);
            CheckRowLook(Row(list, selFaded), "選択した沈める項目 (アクティブに戻ったペイン)", strip: "Tnd.SelectedRow", ring: null, bar: true, name: "Tnd.SelectedRowText", detail: "Tnd.SelectedRowText2", faded: true);
        }
        finally
        {
            service.ActivatePane(paneA.Model);
            list.SelectedItems.Clear();
            Ui.WaitFor(200);
        }
    }
}
