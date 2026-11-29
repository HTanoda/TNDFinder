using System.Windows;
using System.Windows.Controls;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;
using static UiShots.Scenes.SidebarChecks;

namespace UiShots.Scenes;

/// <summary>
/// sidebar-tree: 左ペインのツリー (ui-refresh Task 8、設計書 5.3)。確認用のフォルダーの <c>01_総務\2026年度</c> へ追従させ、
/// 01_総務 の下の 3 つ (2026年度 = 選択、共有_サンプル課 = ホバー、隠し_設定 = 隠しフォルダー) を部位ごとに主張する:
/// 切り替え (高さ 26・選んだ側だけ Surface) / サイドバー (幅 256・Base・余白 8) / 行 (高さ 28・帯の角丸 5・縦棒 3 × 14) / 字下げ 14 / 山形の向き /
/// 隠しフォルダーの名前 (Text3) / ホバー (Base の上の Hover) / 画素。先に浅い項目 (C:\) へ追従させ、横に動かないこと (offset 0) を主張する。
/// </summary>
internal sealed class SidebarTreeScene : IScene
{
    public string Name => "sidebar-tree";

    public void Run(SceneContext context)
    {
        EnsureTreeFixture(context);
        ListBoxItem? hover = null;
        try
        {
            // ---- 浅い項目: 横に動かない ----
            if (FollowTo(context, @"C:\") is { } drive)
            {
                CheckFollowHorizontal(context, drive, "浅い項目 (C:\\)", expectZero: true);
            }

            // ---- 3 階層 ----
            var node = FollowTo(context, PathOf(context, DeepLevels[0], DeepLevels[1]));
            if (node is null)
            {
                return;
            }
            CheckSwitch(context, treeSelected: true);
            var parent = node.Parent!;
            var plain = parent.Children.Single(c => c.Name == PlainName);
            var hidden = parent.Children.Single(c => c.Name == HiddenName);
            // 追従は選んだ行を表示域の下端に出すので、下の 2 行 (共有_サンプル課・隠し_設定) が見える所まで縦に送る (横はマウスの選択と同じく保つ)。
            // 平らな一覧は表示域の外の行の器を作らないので、最後の行が半分見える所まで先に送ってから、その行をマウスで押した扱いで見える位置へ
            var sv0 = TreeView(context).Scroller!;
            var lastIndex = context.Main.Tree.Rows.IndexOf(parent.Children[^1]);
            sv0.ScrollToVerticalOffset(lastIndex * 28 + 14 - sv0.ViewportHeight);
            Ui.Pump();
            var h0 = TreeView(context).Scroller!.HorizontalOffset;
            TreeView(context).BringIntoViewAsPointer(Container(context, parent.Children[^1]));
            Ui.WaitFor(100);
            var h1 = TreeView(context).Scroller!.HorizontalOffset;
            // 横のスクロールバー (表示域に重なる) の下に最後の行が隠れないように、もう 1 行分だけ下へ
            TreeView(context).Scroller!.LineDown();
            Ui.WaitFor(100);
            Isolation.Check(h0 == h1 && h1 == TreeView(context).Scroller!.HorizontalOffset,
                $"下の行をマウスで押した扱いで見える位置へ送っても横は動かない ({h0} → {h1} → {TreeView(context).Scroller!.HorizontalOffset})");
            var item = Container(context, node);
            var parentItem = Container(context, parent);
            var plainItem = Container(context, plain);
            var hiddenItem = Container(context, hidden);
            hover = plainItem;
            ListRow.SetShowHover(plainItem, true);
            Ui.WaitFor(200);
            var last = TreeView(context).LastFollowHorizontal!.Value;
            CheckFollowHorizontal(context, node, "3 階層 (2026年度)", expectZero: last.RowRight <= last.ViewportWidth);

            CheckRowParts(context, item, "選択行 (2026年度)", selected: true);
            CheckRowParts(context, plainItem, "ホバーの行 (共有_サンプル課)", selected: false);
            CheckRowParts(context, hiddenItem, "隠しフォルダーの行", selected: false);
            CheckRowParts(context, parentItem, "親の行 (01_総務)", selected: false);
            CheckIndent(context, parentItem, item, "01_総務 → 2026年度");
            CheckIndent(context, Container(context, parent.Parent!), parentItem, "tree → 01_総務");
            CheckChevron(parentItem, "開いている親 (01_総務)", expanded: true);
            CheckChevron(item, "閉じている項目 (2026年度、子をまだ読んでいない)", expanded: false);

            Isolation.Check(hidden.Attributes is { } a && (a & 0x2) != 0 && hidden.IsFaded && !plain.IsFaded && !node.IsFaded,
                $"隠しフォルダーは列挙の属性で沈める (属性 0x{hidden.Attributes ?? 0:X}、IsFaded {hidden.IsFaded}。普通のフォルダー {plain.IsFaded}、選択 {node.IsFaded})");
            CheckLabel(hiddenItem, "Tnd.Text3", "隠しフォルダー");
            CheckLabel(plainItem, "Tnd.Text1", "普通のフォルダー (ホバー)");
            // 切断中の行 (最終レビュー C の 4、FC4): 沈める名前と同じ規則 (Text3、ホバー中 Text2、選択中 Text1)。前は Fluent の無効の色
            plain.IsDown = true;
            Ui.WaitFor(150);
            CheckLabel(plainItem, "Tnd.Text2", "切断中の行 (ホバー中)");
            ListRow.SetShowHover(plainItem, false);
            Ui.WaitFor(150);
            CheckLabel(plainItem, "Tnd.Text3", "切断中の行");
            plain.IsSelected = true;
            Ui.WaitFor(150);
            CheckLabel(plainItem, "Tnd.SelectedRowText", "切断中の行 (選択中)");
            node.IsSelected = true;
            plain.IsDown = false;
            ListRow.SetShowHover(plainItem, true);
            Ui.WaitFor(150);
            CheckLabel(item, "Tnd.SelectedRowText", "選択行");
            Isolation.Check(Is(Part<Border>(plainItem, "Strip").Background, "Tnd.Hover"), $"ホバーの帯は Hover ({Describe(Part<Border>(plainItem, "Strip").Background)})");
            Isolation.Check(Is(Part<Border>(item, "Strip").Background, "Tnd.SelectedRow"), $"選択行の帯は SelectedRow ({Describe(Part<Border>(item, "Strip").Background)})");
            Isolation.Check(item.ToolTip is null || item.ToolTip is string, $"ツールチップは項目の ToolTipText のまま ({item.ToolTip ?? "なし"})");

            // ---- 画素 ----
            var bmp = Render(context);
            var root = Root(context);
            var scale = System.Windows.Media.VisualTreeHelper.GetDpi(root).DpiScaleX;
            var bar = Part<Border>(item, "Bar");
            CheckPixel(bmp, Local(bar, root, 1.5, 7), ColorOf("Tnd.Accent"), "縦棒の中央は Accent");
            var strip = Part<Border>(item, "Strip");
            // サイドバーは Base の地。半透明の帯は Base に 1 回だけ重なる (0.2.0 の HoverOnBase は hover を Base に重ねた色と同じだった)
            CheckPixel(bmp, Local(strip, root, 7, strip.ActualHeight / 2), ColorOn("Tnd.SelectedRow", "Tnd.Base"), "選択行の帯 (縦棒と山形の間) = Base の上の SelectedRow");
            var hstrip = Part<Border>(plainItem, "Strip");
            CheckPixel(bmp, Local(hstrip, root, 7, hstrip.ActualHeight / 2), ColorOn("Tnd.Hover", "Tnd.Base"), "ホバーの帯 (山形の左) = Base の上の Hover");
            var side = (FrameworkElement)context.Window.FindName("SidePane")!;
            CheckPixel(bmp, Local(side, root, 4, side.ActualHeight - 4), ColorOf("Tnd.Base"), "サイドバーの地は Base");
            if (!context.HighContrast)
            {
                var d3 = NearestDistance(bmp, root, Label(hiddenItem), "Tnd.Text3");
                var d1 = NearestDistance(bmp, root, Label(hiddenItem), "Tnd.Text1");
                Isolation.Check(d3 <= 8 && d1 >= 20, $"隠しフォルダーの名前の文字の芯は Text3 (差 {d3})、Text1 の画素は無い (差 {d1})");
            }
            Console.WriteLine($"  info 倍率 {scale:0.##}");

            context.Shoot();
            ShootSidebar(context);

            // 選んだ隠しフォルダーの名前は text-1 (選択行の上の沈める項目。前は Text2。ViewModel の選択で選ぶ。フォーカスは渡さない)
            hidden.IsSelected = true;
            Ui.WaitFor(100);
            CheckLabel(hiddenItem, "Tnd.SelectedRowText", "選択した隠しフォルダー (text-1。2026-11-14 の利用者の方針 2)");
            ListRow.SetShowHover(hiddenItem, true);
            Ui.WaitFor(100);
            CheckLabel(hiddenItem, "Tnd.SelectedRowText", "ホバー中の選択した隠しフォルダー (選択が勝つ)");
            hidden.IsSelected = false;
            node.IsSelected = true;
            Ui.WaitFor(100);
            CheckLabel(hiddenItem, "Tnd.Text2", "ホバー中の隠しフォルダー (text-2。方針 2)");
            ListRow.SetShowHover(hiddenItem, false);
            Ui.WaitFor(100);
            node.IsSelected = true;
            Ui.WaitFor(100);
        }
        finally
        {
            hover?.ClearValue(ListRow.ShowHoverProperty);
            Restore(context);
        }
    }
}
