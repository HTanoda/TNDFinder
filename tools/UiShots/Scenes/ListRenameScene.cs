using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using TndFinder.App.ViewModels;
using static UiShots.Scenes.ListChecks;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// list-rename: 名前の編集の欄の位置合わせ (ui-refresh Task 7、名前の文字 13)。グループ 2 の一覧で 1 行を選び、編集の前と、
/// 製品の経路 (<see cref="FileListViewModel.BeginRename"/>) で編集に入った後を 4 倍の画像にして、名前の文字の濃い画素の外接矩形
/// (左端・上端・下端 = 基線のあたり) を比べる。0.5 DIP 以内なら合格。
/// 欄へのフォーカスは <see cref="TndFinder.App.Controls.FileListView.FocusRenameBoxOverride"/> で控えるだけにする
/// (本物のフォーカスを入れると画面外の窓が前面になる)。差し替え口が編集の欄を受けて呼ばれたことと、窓が前面になっていないことを主張する。
/// 編集は最後に取りやめる (名前は変えない)。
/// </summary>
internal sealed class ListRenameScene : IScene
{
    private const double Zoom = 4;

    public string Name => "list-rename";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var service = main.Service;
        var root = Root(context);
        var group1 = main.ActiveGroup!;
        var group2 = main.Groups[1];
        ListView? list = null;
        FileItemViewModel? item = null;
        FileListViewModel? vm = null;
        TndFinder.App.Controls.FileListView? fileList = null;
        try
        {
            service.ActivateGroup(group2.Model);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
            var pane = main.ActiveGroup!.Panes[0];
            fileList = FileListOf(ViewOf(context, pane));
            list = fileList.ListControl;
            vm = pane.ActiveTab!.List!;
            item = Item(vm, "見積書.xlsx");
            Select(list, item);
            var row = Row(list, item);
            var name = CellPart<TextBlock>(row, "NameText");
            Ui.WaitFor(200);
            var region = Region(name, root);
            var before = Ui.RenderWindowContent(context.Window, Zoom);
            var inkBefore = Ink(before, region, "Tnd.SelectedRowText");

            var focused = new List<TextBox>();
            fileList.FocusRenameBoxOverride = focused.Add;
            vm.BeginRename(item);
            Ui.WaitFor(400);
            var box = CellPart<TextBox>(Row(list, item), "RenameBox");
            Isolation.Check(item.IsEditing && box.IsVisible && focused.Count == 1 && ReferenceEquals(focused[0], box),
                $"BeginRename で編集の欄が出て、フォーカスの差し替え口が欄を受けて 1 回呼ばれた (編集中 {item.IsEditing}、欄 {box.Visibility}、呼ばれた回数 {focused.Count})");
            Isolation.CheckOffScreen(context.Window, "編集に入った後 (窓が前面になっていない)");
            var after = Ui.RenderWindowContent(context.Window, Zoom);
            // 編集の欄は Fluent の TextBox の色で描く。ふだんはその文字の色も SelectedRowText と同じ (Text1) だが、ハイコントラストでは違う
            // (SelectedRowText は HighlightText、欄はシステムの文字の色)。ハイコントラストでは欄そのものの文字と地の色で探す (final F13)
            var inkAfter = context.HighContrast
                ? Ink(after, region, SolidRgb(box.Foreground) ?? ColorOf("Tnd.Text1"), BoxBackground(box))
                : Ink(after, region, "Tnd.SelectedRowText");
            if (context.HighContrast)
            {
                Console.WriteLine($"  info ハイコントラスト: 欄の文字 #{SolidRgb(box.Foreground):X6}・地 #{BoxBackground(box):X6} で文字の芯を探した");
            }
            Console.WriteLine($"  info 名前の文字の外接矩形 (DIP): 前 {Describe(inkBefore)} / 編集中 {Describe(inkAfter)}");
            if (inkBefore is { } a && inkAfter is { } b)
            {
                var dl = b.Left - a.Left;
                var dt = b.Top - a.Top;
                var db = b.Bottom - a.Bottom;
                Isolation.Check(Math.Abs(dl) <= 0.5 && Math.Abs(dt) <= 0.5 && Math.Abs(db) <= 0.5,
                    $"編集に入っても名前の文字の左端・上端・下端 (基線) が動かない (差 左 {dl:0.##}・上 {dt:0.##}・下 {db:0.##} DIP、0.5 以内)");
            }
            else
            {
                Isolation.Check(false, "名前の文字の画素が見つからない");
            }
            Isolation.Check(box.ActualHeight <= row.ActualHeight + 0.01,
                $"編集の欄は行に収まる (欄の高さ {box.ActualHeight:0.##}、行 {row.ActualHeight:0.##})");
            context.Shoot();
            var o = Offset(row, root);
            context.ShootRegion(new Rect(o.X, o.Y - 4, 360, row.ActualHeight + 8), Zoom, "edit");
            vm.CancelRename(item);
            Ui.WaitFor(200);
            context.ShootRegion(new Rect(o.X, o.Y - 4, 360, row.ActualHeight + 8), Zoom, "name");
        }
        finally
        {
            if (fileList is not null)
            {
                fileList.FocusRenameBoxOverride = null;
            }
            if (item is not null && vm is not null && item.IsEditing)
            {
                vm.CancelRename(item);
            }
            list?.SelectedItems.Clear();
            service.ActivateGroup(group1.Model);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
        }
    }

    /// <summary>名前の TextBlock の矩形 (窓の中の DIP)。左は 3 DIP 内側から (編集の欄の左の枠を数えない)、上下は文字の行の高さ。</summary>
    private static Rect Region(TextBlock name, FrameworkElement root)
    {
        var p = Offset(name, root);
        return new Rect(p.X - 2, p.Y, Math.Min(name.ActualWidth, 120) + 4, name.ActualHeight);
    }

    /// <summary>矩形の中で、文字の色との差が地との差の 1/4 より小さい画素 (文字の芯) の外接矩形 (DIP)。無ければ null。</summary>
    private static Rect? Ink(BitmapSource bmp, Rect region, string textKey) => Ink(bmp, region, ColorOf(textKey), SelectedRowOnSurface);

    /// <summary>選択行の地の画素: カードの Surface の上に SelectedRow (ふだんは半透明の AccentTint) を 1 回重ねた色。</summary>
    private static uint SelectedRowOnSurface => ColorOn("Tnd.SelectedRow", "Tnd.Surface");

    private static uint? SolidRgb(System.Windows.Media.Brush? brush) =>
        brush is System.Windows.Media.SolidColorBrush { Color.A: 255 } b ? Rgb(b.Color) : null;

    /// <summary>編集の欄の地: 欄 (と、欄の中の枠) の不透明な地の色。透明なら、下に見える選択の行の地。</summary>
    private static uint BoxBackground(TextBox box) =>
        SolidRgb(box.Background)
        ?? Descendants<Border>(box).Select(b => SolidRgb(b.Background)).FirstOrDefault(c => c is not null)
        ?? SelectedRowOnSurface;

    private static Rect? Ink(BitmapSource bmp, Rect region, uint text, uint bg)
    {
        int Diff(uint p, uint q) => Math.Max(Math.Abs((int)((p >> 16) & 0xFF) - (int)((q >> 16) & 0xFF)),
            Math.Max(Math.Abs((int)((p >> 8) & 0xFF) - (int)((q >> 8) & 0xFF)), Math.Abs((int)(p & 0xFF) - (int)(q & 0xFF))));
        // 文字の芯 (文字の色との差が、文字と地の差の 1/4 未満) だけを数える。編集の欄の枠 (灰色) と地の切り替わりを拾わない
        var limit = Diff(text, bg) / 4;
        int x0 = int.MaxValue, y0 = int.MaxValue, x1 = -1, y1 = -1;
        for (var y = (int)Math.Floor(region.Top * Zoom); y < (int)Math.Ceiling(region.Bottom * Zoom); y++)
        {
            for (var x = (int)Math.Floor(region.Left * Zoom); x < (int)Math.Ceiling(region.Right * Zoom); x++)
            {
                if (Diff(Ui.PixelAt(bmp, x, y), text) < limit)
                {
                    x0 = Math.Min(x0, x);
                    y0 = Math.Min(y0, y);
                    x1 = Math.Max(x1, x);
                    y1 = Math.Max(y1, y);
                }
            }
        }
        return x1 < 0 ? null : new Rect(x0 / Zoom, y0 / Zoom, (x1 + 1 - x0) / Zoom, (y1 + 1 - y0) / Zoom);
    }

    private static string Describe(Rect? r) => r is { } v ? $"左 {v.Left:0.##}・上 {v.Top:0.##}・下 {v.Bottom:0.##}・幅 {v.Width:0.##}" : "なし";
}
