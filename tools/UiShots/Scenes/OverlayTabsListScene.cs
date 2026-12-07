using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;
using TndFinder.Core.Layout;
using static UiShots.Scenes.OverlayChecks;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// overlay-tabs-list (feedback-3 H10): 「他 N ▾」の一覧を、窓の中の重ね層に本物で開く (Popup の頃はハーネスで開けなかった)。左上のペインにタブ 60 個 (TabsOverflowSetup)。
/// 位置 (ボタンの右端にそろえ、下 +2、幅 min(320, タブの列)、窓の中)、論理の木と DataContext とリソースの引き当て、見た目 (面・枠・角丸・プレースホルダー・選択中の行・
/// 文字の色の画素)、開いたときのフォーカスの宛先 (差し込み口)、外側の面が下の要素への当たりを止めること、そして閉じる経路を 1 つずつ:
/// 外側の押下・窓まで来た Esc・一覧の中の Esc・非クライアントの押下・窓の大きさの変更・窓の非アクティブ化・行を選ぶ・別の小窓 (「＋」) を開く・
/// 基準 (「他 N ▾」) が見えなくなる・親タブの切り替え。どの経路でも閉じたあと層に子が残らず、フォーカスの依頼の有無が規則どおり (差し込み口で数える)。
/// マウスのボタンが押されたままの外側の押下では、フォーカスの依頼は離したあとに 1 回。生きているほかの要素がフォーカスを持っていれば依頼しない。
/// </summary>
internal sealed class OverlayTabsListScene : IScene
{
    public string Name => "overlay-tabs-list";

    public void Run(SceneContext context)
    {
        using var setup = new TabsOverflowSetup(context);
        var window = context.Window;
        var root = Root(context);
        var host = Host(window);
        var strip = setup.Strip;
        var list = setup.Pane.TabList;
        var view = strip.OverflowListControl;
        var paneView = ViewOf(context, setup.Pane);
        var fileList = ListChecks.FileListOf(paneView);
        var focused = new List<TextBox>();
        // 本物の重ね層に出す (差し込み口を外す)。絞り込みの入力へのフォーカスは差し込み口で控えるだけ
        strip.PopupOpenOverride = null;
        view.FocusBoxOverride = focused.Add;
        try
        {
            Run(context, setup, window, root, host, strip, list, view, fileList, focused);
        }
        finally
        {
            OverlayHost.FocusedElementOverride = null;
            OverlayHost.MouseButtonsPressedOverride = () => false;
            list.Dismiss();
            view.FocusBoxOverride = null;
        }
    }

    private static void Run(SceneContext context, TabsOverflowSetup setup, Window window, FrameworkElement root, OverlayHost host, TabStrip strip,
        TabOverflowListViewModel list, TabOverflowList view, FileListView fileList, List<TextBox> focused)
    {
        // ペインの一覧の左下の近く (タブの一覧の箱の外。箱は「他 N ▾」の右端にそろうので、ペインの左寄りには来ない)
        var listCenter = fileList.TranslatePoint(new Point(24, fileList.ActualHeight - 24), host);
        Isolation.Check(!host.IsOpen && !host.IsHitTestVisible && !HitsShield(root, host, listCenter) && VisualTreeHelper.GetParent(view) is null,
            "開く前: 層は何も出さず、当たり判定を持たない (ペインの一覧への当たりは一覧に届く)。一覧の中身は親を持たない");

        void Open()
        {
            strip.MoreButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Ui.WaitFor(300);
        }

        // ---- 開く ----
        Open();
        var more = RectIn(strip.MoreButton, host);
        // 置いた矩形 (計算) と、デバイス ピクセルにそろえたあとの実際の枠。ずれは 1 デバイス px 未満
        var planned = host.ContentRect;
        var box = RectIn(view, host);
        var px = 1 / VisualTreeHelper.GetDpi(window).DpiScaleX + 0.01;
        var width = Math.Min(320, strip.ActualWidth);
        Isolation.Check(Math.Abs(box.Left - planned.Left) < px && Math.Abs(box.Top - planned.Top) < px && Math.Abs(box.Width - planned.Width) < px
                && IsWhole(box.Left, window) && IsWhole(box.Top, window),
            $"一覧の枠はデバイス ピクセルにそろう (計算 {Describe(planned)}、実際 {Describe(box)})");
        Isolation.Check(list.IsOpen && host.IsShowing(view) && host.ChildCount == 1 && ReferenceEquals(Window.GetWindow(view), window)
                && ReferenceEquals(view.DataContext, list) && view.IsVisible,
            $"「他 N ▾」で一覧が窓の重ね層に出た (子 {host.ChildCount}、DataContext は一覧の ViewModel {ReferenceEquals(view.DataContext, list)}、見えている {view.IsVisible})");
        CheckKeyboardContained(view, "一覧");
        Isolation.Check(focused.Count == 1 && ReferenceEquals(focused[0], view.FilterInput),
            $"開いたときのフォーカスの宛先は絞り込みの入力 (差し込み口 {focused.Count} 回。本物のフォーカスと日本語入力は要手動確認)");
        var expected = OverlayPlacement.Place(host.ActualWidth, host.ActualHeight, new OverlayBox(more.X, more.Y, more.Width, more.Height),
            planned.Width, view.DesiredSize.Height, OverlayAlign.BottomRight, 2);
        Isolation.Check(Math.Abs(box.Right - more.Right) < px && Math.Abs(box.Top - (more.Bottom + 2)) < px && Math.Abs(box.Width - width) < px
                && box.Height <= 420.01 && box.Height > 400 && Inside(box, host) && !host.LastSpot.Above
                && Math.Abs(host.LastSpot.Left - expected.Left) < 0.01 && Math.Abs(host.LastSpot.Top - expected.Top) < 0.01,
            $"位置: 「他 N ▾」{Describe(more)} の右端にそろえ、下 +2、幅 {width:0.##}、高さ 420 まで、窓の中 (一覧 {Describe(box)}、層 {host.ActualWidth:0.##}x{host.ActualHeight:0.##})");
        Isolation.Check(HitsShield(root, host, listCenter) && host.IsHitTestVisible,
            "開いている間: 一覧の外 (ペインの一覧の左下) への当たりは外側の面が受ける (下の要素へ渡さない)");

        // 見た目 (DynamicResource が引けている = 論理の木が窓につながっている)
        var frame = (Border)view.FindName("Frame")!;
        var filterFrame = (Border)view.FindName("FilterFrame")!;
        var placeholder = (TextBlock)view.FindName("Placeholder")!;
        // 枠 (半透明の Stroke) は内側の FrameEdge が、一覧自身の Surface の上に描く (下に何があっても同じ 1 本の線)
        var frameEdge = (Border)view.FindName("FrameEdge")!;
        Isolation.Check(Is(frame.Background, "Tnd.Surface") && frame.BorderThickness == default && ReferenceEquals(frame.Child, frameEdge)
                && Is(frameEdge.BorderBrush, "Tnd.Stroke") && frameEdge.BorderThickness == new Thickness(1) && IsTransparent(frameEdge.Background)
                && frame.CornerRadius == new CornerRadius(8.5) && frameEdge.CornerRadius == new CornerRadius(8) && frame.Effect is null,
            $"面: Surface の上に Stroke の 1 px・角丸 8・影なし (今の一覧と同じ。地 {Describe(frame.Background)}、枠 {Describe(frameEdge.BorderBrush)})");
        // プレースホルダーは Text2 (2026-11-14 の利用者の答え 2: 絞り込み欄と同じ。前は Text3)
        Isolation.Check(placeholder.IsVisible && placeholder.Text == "タブを絞り込み" && Is(placeholder.Foreground, "Tnd.Text2") && Is(filterFrame.Background, "Tnd.Subtle"),
            $"絞り込みの入力: Subtle の地にプレースホルダー「{placeholder.Text}」(Text2 {Describe(placeholder.Foreground)})");
        var activeRow = RowRoot(view, list.Rows.First(r => ReferenceEquals(r.Tab, setup.Pane.ActiveTab)));
        var activeTitle = Descendants<TextBlock>(activeRow).First(t => t.Name == "TitleText");
        Isolation.Check(Is(activeRow.Background, "Tnd.SelectedRow") && Is(activeTitle.Foreground, "Tnd.SelectedRowText"),
            $"選択中の行 (アクティブなタブ) は SelectedRow の地と SelectedRowText の文字 ({Describe(activeRow.Background)} / {Describe(activeTitle.Foreground)})");
        var bmp = Ui.RenderWindowContent(window, VisualTreeHelper.GetDpi(window).DpiScaleX);
        CheckBoxEdge(window, box, "Tnd.Surface", "一覧の画素");
        var d3 = NearestDistance(bmp, root, placeholder, "Tnd.Text3");
        var d1 = NearestDistance(bmp, root, Descendants<TextBlock>(RowRoot(view, list.Rows.First(r => !ReferenceEquals(r.Tab, setup.Pane.ActiveTab)))).First(t => t.Name == "TitleText"), "Tnd.Text1");
        var ds = NearestDistance(bmp, root, activeTitle, "Tnd.SelectedRowText");
        Isolation.Check(d3 <= 8 && d1 <= 8 && ds <= 8, $"文字の芯の画素: プレースホルダー Text3 (差 {d3})、ほかの行 Text1 (差 {d1})、選択中の行 SelectedRowText (差 {ds})。8 以下");
        context.Shoot();
        context.ShootRegion(Around(box, root), 2, "box");
        CheckMarksNotRounded(context, setup, view, list, host, root);

        // ---- 閉じる経路 ----
        var requests = setup.FocusRequests;

        host.PressOutside();
        Ui.WaitFor(200);
        CheckClosed(host, view, OverlayCloseReason.OutsidePress, "外側の押下");
        Isolation.Check(!list.IsOpen && setup.FocusRequests == requests + 1 && !HitsShield(root, host, listCenter),
            $"外側の押下: 一覧の ViewModel も閉じ、フォーカスの依頼 1 回 ({setup.FocusRequests - requests})、当たりはまた下の一覧へ");
        requests = setup.FocusRequests;

        Open();
        RaiseKey(window, window, Keyboard.KeyDownEvent, Key.Escape);
        Ui.WaitFor(200);
        CheckClosed(host, view, OverlayCloseReason.Escape, "窓まで来た Esc");
        Isolation.Check(!list.IsOpen && setup.FocusRequests == requests + 1, $"窓まで来た Esc: フォーカスの依頼 1 回 ({setup.FocusRequests - requests})");
        requests = setup.FocusRequests;

        Open();
        RaiseKey(view.FilterInput, window, Keyboard.PreviewKeyDownEvent, Key.Escape);
        Ui.WaitFor(200);
        CheckClosed(host, view, OverlayCloseReason.Owner, "一覧の中の Esc (一覧が自分で閉じる)");
        Isolation.Check(!list.IsOpen && setup.FocusRequests == requests + 1, $"一覧の中の Esc: フォーカスの依頼 1 回 ({setup.FocusRequests - requests})");
        requests = setup.FocusRequests;

        Open();
        var hitTest = host.OnNonClientMessage(0x0084);
        var stillOpen = host.IsOpen;
        // 実機と同じく、タイトルバーを押している最中はマウスのボタンが押されている (修正 S7: それでも離しを待たずに戻す)
        OverlayHost.MouseButtonsPressedOverride = () => true;
        bool nc;
        try
        {
            nc = host.OnNonClientMessage(0x00A1);
            Ui.WaitFor(200);
        }
        finally
        {
            OverlayHost.MouseButtonsPressedOverride = () => false;
        }
        var ncClosed = host.OnNonClientMessage(0x00A1);
        CheckClosed(host, view, OverlayCloseReason.NonClientPress, "タイトルバーの押下 (WM_NCLBUTTONDOWN)");
        Isolation.Check(!hitTest && stillOpen && nc && !ncClosed && setup.FocusRequests == requests + 1 && !host.IsWaitingForRelease,
            $"非クライアント: WM_NCHITTEST では閉じない ({stillOpen})、押下で閉じて既定の処理へ渡さない ({nc})、閉じたあとの押下は渡す ({!ncClosed})、" +
            $"ボタンが押されていても離しを待たずにフォーカスの依頼 1 回 ({setup.FocusRequests - requests}、待ち {host.IsWaitingForRelease})");
        requests = setup.FocusRequests;

        Open();
        NudgeWindowSize(window);
        CheckClosed(host, view, OverlayCloseReason.WindowResized, "窓の大きさの変更");
        Isolation.Check(!list.IsOpen && setup.FocusRequests == requests + 1, $"窓の大きさの変更: フォーカスの依頼 1 回 ({setup.FocusRequests - requests})");
        requests = setup.FocusRequests;

        Open();
        var logicalBefore = setup.LogicalRequests;
        RaiseDeactivated(window);
        Ui.WaitFor(200);
        CheckClosed(host, view, OverlayCloseReason.WindowDeactivated, "窓の非アクティブ化");
        Isolation.Check(!list.IsOpen && setup.FocusRequests == requests && setup.LogicalRequests == logicalBefore + 1,
            $"窓の非アクティブ化: 本物のフォーカスの依頼なし ({setup.FocusRequests - requests}。ほかのアプリの入力を奪わない)、窓の論理フォーカスだけの依頼 1 回 ({setup.LogicalRequests - logicalBefore}。修正 S4)");
        requests = setup.FocusRequests;

        Open();
        var chosen = list.Rows.Last(r => !ReferenceEquals(r.Tab, setup.Pane.ActiveTab)).Tab;
        list.Choose(chosen);
        Ui.WaitFor(300);
        CheckClosed(host, view, OverlayCloseReason.Owner, "行を選ぶ (確定)");
        Isolation.Check(ReferenceEquals(setup.Pane.ActiveTab, chosen) && setup.FocusRequests == requests + 1,
            $"行を選ぶ: そのタブ ({chosen.Title}) がアクティブになり、フォーカスの依頼 1 回 ({setup.FocusRequests - requests})");
        context.Main.Service.ActivateTab(setup.Pane.Tabs[0].Model);
        Ui.WaitUntil(() => Session.VisibleTabsSettled(context.Main), 10_000);
        Ui.WaitFor(300);
        requests = setup.FocusRequests;

        // 別の小窓 (同じペインの今のタブの「＋」。窓の上の行の物。R09) を開く: 一覧は差し替えで閉じる (フォーカスを動かさない)
        var bar = AddressRows.TopBar(context.Window);
        var nameFocus = new List<TextBox>();
        var barRequests = 0;
        bar.NewItemFocusOverride = nameFocus.Add;
        bar.FocusListRequestOverride = () => barRequests++;
        try
        {
            Open();
            ((Button)bar.FindName("NewButton")!).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Ui.WaitFor(300);
            Isolation.Check(host.IsShowing(bar.NewItemContent) && !list.IsOpen && VisualTreeHelper.GetParent(view) is null && host.ChildCount == 1
                    && setup.FocusRequests == requests && nameFocus.Count == 1,
                $"「＋」を開くと一覧は差し替えで閉じる (一覧の ViewModel {list.IsOpen}、フォーカスの依頼 {setup.FocusRequests - requests})。層には「＋」だけ、名前の欄の差し込み口 {nameFocus.Count} 回");
            host.PressOutside();
            Ui.WaitFor(200);
            CheckClosed(host, bar.NewItemContent, OverlayCloseReason.OutsidePress, "差し替えのあと「＋」を外側の押下で閉じた");
        }
        finally
        {
            bar.NewItemFocusOverride = null;
            bar.FocusListRequestOverride = null;
        }
        requests = setup.FocusRequests;

        // マウスのボタンが押されたままの外側の押下: フォーカスの依頼は離したあとに 1 回だけ
        Open();
        OverlayHost.MouseButtonsPressedOverride = () => true;
        host.PressOutside();
        Ui.WaitFor(200);
        var waiting = host.IsWaitingForRelease && setup.FocusRequests == requests;
        OverlayHost.MouseButtonsPressedOverride = () => false;
        host.NotifyMouseReleased();
        Ui.WaitFor(200);
        Isolation.Check(waiting && !host.IsWaitingForRelease && setup.FocusRequests == requests + 1,
            $"押したままの外側の押下: その場では依頼せず ({waiting})、離したあとに 1 回 ({setup.FocusRequests - requests})");
        requests = setup.FocusRequests;

        // 生きているほかの要素がフォーカスを持っている: 戻さない
        Open();
        OverlayHost.FocusedElementOverride = () => fileList.ListControl;
        host.PressOutside();
        Ui.WaitFor(200);
        OverlayHost.FocusedElementOverride = null;
        Isolation.Check(!host.IsOpen && setup.FocusRequests == requests, $"フォーカスがほかの生きた要素 (一覧) にある: 依頼しない ({setup.FocusRequests - requests})");

        // 修正 S3 の 3: キーボードのフォーカスが中身の外の生きた要素 (下の一覧) へ移ったら閉じる。中身の中 (行の入れ物) へ移ったときは閉じない
        Open();
        void Lost(UIElement to) =>
            view.FilterInput.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, view.FilterInput, to) { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
        Lost(view.RowsControl);
        Ui.WaitFor(100);
        var keptInside = host.IsShowing(view) && list.IsOpen;
        // 修正 S14: 絞り込み欄の編集のメニュー (右クリック・Shift+F10。貼り付けなど) へフォーカスが移っても閉じない。メニューは作るだけで開かない (ハーネスの決まり)
        var editMenu = new ContextMenu { PlacementTarget = view.FilterInput };
        var editItem = new MenuItem { Header = "貼り付け" };
        editMenu.Items.Add(editItem);
        Lost(editMenu);
        Lost(editItem);
        Ui.WaitFor(100);
        Isolation.Check(host.IsShowing(view) && list.IsOpen,
            $"フォーカスが絞り込み欄の編集のメニュー (とその項目) へ移っても、一覧は閉じない (開いている {list.IsOpen}。本物の右クリック・Shift+F10 は要手動確認)");
        // 開いていないメニューは窓につながっていないので、一覧の「生きた要素へ移ったら」の確かめはこの場面では先に「生きていない」で止まる。
        // そこで、2 つの持ち主が使う判定そのものを主張する (本物の開いたメニューは生きているので、この判定が閉じるかを決める)
        Isolation.Check(OverlayHost.IsOwnedByContent(editMenu, view) && OverlayHost.IsOwnedByContent(editItem, view) && OverlayHost.IsOwnedByContent(view.FilterInput, view)
                && !OverlayHost.IsOwnedByContent(fileList.ListControl, view) && !OverlayHost.IsOwnedByContent(new ContextMenu { PlacementTarget = fileList.ListControl }, view),
            "中身の物かの判定: 絞り込み欄・それを置き場所にするメニューとその項目は中身の物、下の一覧・下の一覧のメニューは中身の物でない");
        // 最終レビュー C の 2 (FC2): 開いたメニューの中のキー (↓↑・Enter・Esc) は、トンネルで一覧の PreviewKeyDown を通る。メニューの中から来たキーは
        // 一覧のカーソル・選択・閉じるにしない。開いたメニューの経路は作れないので、一覧のハンドラーに、元がメニューの項目のキーを直接渡す (本物は要手動確認)
        var cursorBefore = list.Cursor;
        var activeBefore = setup.Pane.ActiveTab;
        foreach (var key in new[] { Key.Down, Key.Up, Key.Enter, Key.Escape })
        {
            var fromMenu = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent, Source = editItem };
            view.OnPreviewKeyDown(view, fromMenu);
            Ui.WaitFor(100);
            Isolation.Check(list.IsOpen && ReferenceEquals(list.Cursor, cursorBefore) && ReferenceEquals(setup.Pane.ActiveTab, activeBefore) && !fromMenu.Handled,
                $"メニューの項目から来た {key}: 一覧はカーソルを動かさず、選ばず、閉じない (開いている {list.IsOpen}、カーソル {list.Cursor?.Tab.Title}、処理済み {fromMenu.Handled})");
        }
        Lost(fileList.ListControl);
        Ui.WaitFor(200);
        CheckClosed(host, view, OverlayCloseReason.Owner, "フォーカスが外の一覧へ移った");
        Isolation.Check(keptInside && !list.IsOpen && setup.FocusRequests == requests,
            $"フォーカスが中身の中へ移っても開いたまま ({keptInside})、外の生きた要素へ移ったら閉じ、フォーカスは動かさない (依頼 {setup.FocusRequests - requests})");

        // 基準 (「他 N ▾」) が見えなくなった
        Open();
        strip.MoreButton.Visibility = Visibility.Collapsed;
        Ui.WaitFor(200);
        CheckClosed(host, view, OverlayCloseReason.AnchorGone, "基準が見えなくなった");
        Isolation.Check(!list.IsOpen && setup.FocusRequests == requests, $"基準が見えなくなった: フォーカスの依頼なし ({setup.FocusRequests - requests})");
        strip.MoreButton.Visibility = Visibility.Visible;
        Ui.WaitFor(300);

        // 親タブの切り替え (表示は隠れて残る): 一覧は閉じ、フォーカスは動かさない。戻っても閉じたまま
        Open();
        var g1 = context.Main.ActiveGroup!;
        var g2 = context.Main.Groups.First(g => !ReferenceEquals(g, g1));
        g2.ActivateCommand.Execute(null);
        Ui.WaitUntil(() => ReferenceEquals(context.Main.ActiveGroup, g2) && Session.VisibleTabsSettled(context.Main), 10_000);
        Ui.WaitFor(300);
        var closedReason = host.LastCloseReason;
        Isolation.Check(!host.IsOpen && host.ChildCount == 0 && VisualTreeHelper.GetParent(view) is null && !list.IsOpen && setup.FocusRequests == requests
                && closedReason is OverlayCloseReason.AnchorGone or OverlayCloseReason.Owner,
            $"親タブの切り替え: 一覧は閉じ (理由 {closedReason})、層に子は無く、フォーカスの依頼なし ({setup.FocusRequests - requests})");
        g1.ActivateCommand.Execute(null);
        Ui.WaitUntil(() => ReferenceEquals(context.Main.ActiveGroup, g1) && Session.VisibleTabsSettled(context.Main), 10_000);
        Ui.WaitFor(300);
        Isolation.Check(!host.IsOpen && !list.IsOpen, "親タブ 1 へ戻っても一覧は閉じたまま");
        Isolation.CheckOffScreen(window, "overlay-tabs-list の終わり");
    }

    /// <summary>
    /// 修正 S9: 中身の寸法はデバイス ピクセルに丸めない (0.2.1 の Popup の中身と同じ)。ピン留めとロックの行を作り、鍵の印の胴 (高さ 6.5) が 6.5 のままで、
    /// 中身に丸めが継承されていないことを主張する (層が丸めを使うと、125 % では 8.125 デバイス px → 8 = 6.4 DIP になる)。部位の確認のために、印の行を切り出す。
    /// </summary>
    private static void CheckMarksNotRounded(SceneContext context, TabsOverflowSetup setup, TabOverflowList view, TabOverflowListViewModel list, OverlayHost host,
        FrameworkElement root)
    {
        var pane = setup.Pane;
        var pinModel = pane.Tabs[4].Model;
        var lockModel = pane.Tabs[6].Model;
        context.Main.Service.SetPinned(pinModel, true);
        context.Main.Service.SetLocked(lockModel, true);
        Ui.WaitFor(300);
        try
        {
            var lockRow = RowRoot(view, list.Rows.First(r => ReferenceEquals(r.Tab.Model, lockModel)));
            var lockGlyph = Descendants<Grid>(lockRow).First(g => g.Name == "LockGlyph");
            var body = Descendants<Border>(lockGlyph).First();
            var pinRow = RowRoot(view, list.Rows.First(r => ReferenceEquals(r.Tab.Model, pinModel)));
            var pinGlyph = Descendants<TextBlock>(pinRow).First(t => t.Name == "PinGlyph");
            Isolation.Check(!view.UseLayoutRounding && !host.UseLayoutRounding && Math.Abs(body.ActualHeight - 6.5) < 0.001 && Math.Abs(body.Margin.Top - 5) < 0.001
                    && pinGlyph.Visibility == Visibility.Visible && lockGlyph.Visibility == Visibility.Visible,
                $"中身は丸めない: 層 {host.UseLayoutRounding}・中身 {view.UseLayoutRounding}、鍵の印の胴の高さ {body.ActualHeight:0.###} (6.5)。ピン・鍵の印が出ている");
            var rows = RectIn(pinRow, host);
            rows.Union(RectIn(lockRow, host));
            context.ShootRegion(Around(rows, root), 3, "marks");
        }
        finally
        {
            context.Main.Service.SetLocked(lockModel, false);
            context.Main.Service.SetPinned(pinModel, false);
            Ui.WaitFor(300);
        }
    }

    private static Border RowRoot(TabOverflowList view, TabOverflowRow row)
    {
        var container = (FrameworkElement)view.RowsControl.ItemContainerGenerator.ContainerFromItem(row);
        return Descendants<Border>(container).First(b => b.Name == "RowRoot");
    }
}
