using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;
using TndFinder.Core.Layout;
using TndFinder.Shell;
using static UiShots.Scenes.OverlayChecks;
using static UiShots.Scenes.PaneChecks;

namespace UiShots.Scenes;

/// <summary>
/// overlay-new-item (feedback-3 H10): ペインの「＋」の小窓を、窓の中の重ね層に本物で開く (Popup の頃はハーネスで開けなかった)。
/// 位置 (「＋」の左下にそろえる、幅 280)、DataContext (開いている間だけ NewItemViewModel)、見た目 (Surface・Stroke の 1 px・角丸なし・影なし、
/// ラジオ・名前の欄・OK / キャンセル、失敗の赤字)、名前の欄へのフォーカスの宛先と選択の範囲 (差し込み口)、閉じる経路:
/// 名前の欄の Esc・「キャンセル」・外側の押下・非クライアントの押下・名前の欄のフォーカスが外れた・確定 (作れた / 作れなかった)。
/// 確定は作成をシェルに渡さない (<see cref="ShellFileOps.CreateOverrideForHarness"/>。引数を控えて「作れた」と答えるだけで、何も作らない)。
/// 一覧へのフォーカスの依頼は BreadcrumbBar の差し込み口で数える (本物のフォーカスは動かさない)。
/// </summary>
internal sealed class OverlayNewItemScene : IScene
{
    public string Name => "overlay-new-item";

    public void Run(SceneContext context)
    {
        var window = context.Window;
        var root = Root(context);
        var host = Host(window);
        var pane = context.Main.ActiveGroup!.Panes[0];
        // アクティブなタブの「+」の働き: 窓の上の行のボタン・箱・差し込み口と、その ViewModel (R09)
        var bar = AddressRows.TopBar(window);
        var newButton = (Button)bar.FindName("NewButton")!;
        var item = AddressRows.TopVm(pane.ActiveTab!).NewItem;
        var content = bar.NewItemContent;
        var nameFocus = new List<TextBox>();
        var requests = 0;
        bar.NewItemFocusOverride = nameFocus.Add;
        bar.FocusListRequestOverride = () => requests++;
        using var worker = new ShellStaWorker();
        var creates = new List<(string Dir, string Name, bool Folder)>();
        var ops = new ShellFileOps(IntPtr.Zero, context.Log, worker)
        {
            // 何も作らない (確認用のフォルダーの中身はほかの場面が数える)。作れたと答えるだけ
            CreateOverrideForHarness = (dir, name, folder) =>
            {
                creates.Add((dir, name, folder));
                return new ShellOpResult(ShellOpOutcome.Done, Path.Combine(dir, name));
            },
        };
        try
        {
            Run(context, window, root, host, pane, bar, newButton, item, content, nameFocus, () => requests, ops, creates);
        }
        finally
        {
            item.Close();
            context.Main.Services!.UseFileOpsForHarness(null);
            bar.NewItemFocusOverride = null;
            bar.FocusListRequestOverride = null;
            Ui.WaitFor(200);
        }
    }

    private static void Run(SceneContext context, Window window, FrameworkElement root, OverlayHost host, PaneViewModel pane, BreadcrumbBar bar,
        Button newButton, NewItemViewModel item, FrameworkElement content, List<TextBox> nameFocus, Func<int> requests, ShellFileOps ops,
        List<(string Dir, string Name, bool Folder)> creates)
    {
        var name = bar.NewItemNameInput;
        Isolation.Check(pane.ActiveTab!.Breadcrumb.CanCreate && !item.IsOpen && VisualTreeHelper.GetParent(content) is null && content.ReadLocalValue(FrameworkElement.DataContextProperty) == DependencyProperty.UnsetValue,
            "開く前: 「＋」は押せる。小窓の中身は親を持たず、DataContext も持たない (閉じた中身の束縛を動かさない)");

        void Open()
        {
            newButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Ui.WaitFor(300);
        }

        // ---- 開く ----
        Open();
        var plus = RectIn(newButton, host);
        var box = host.ContentRect;
        Isolation.Check(item.IsOpen && host.IsShowing(content) && host.ChildCount == 1 && ReferenceEquals(content.DataContext, item) && content.IsVisible
                && ReferenceEquals(Window.GetWindow(content), window),
            $"「＋」で小窓が窓の重ね層に出た (子 {host.ChildCount}、DataContext は NewItemViewModel {ReferenceEquals(content.DataContext, item)})");
        CheckKeyboardContained(content, "「＋」の小窓");
        Isolation.Check(nameFocus.Count == 1 && ReferenceEquals(nameFocus[0], name) && name.SelectionStart == 0 && name.SelectionLength == item.SelectionLength
                && item.SelectionLength == NewItemViewModel.DefaultFolderName.Length,
            $"名前の欄へのフォーカスの宛先 (差し込み口 {nameFocus.Count} 回) と選択 ({name.SelectionStart}, {name.SelectionLength}) = 「{name.Text}」全体。本物のフォーカスと日本語入力は要手動確認");
        Isolation.Check(Math.Abs(box.Left - plus.Left) < Px(window) && Math.Abs(box.Top - plus.Bottom) < Px(window) && Math.Abs(box.Width - 280) < 0.01 && Inside(box, host)
                && !host.LastSpot.Above,
            $"位置: 「＋」{Describe(plus)} の左下にそろえ (すき間 0)、幅 280、窓の中 (小窓 {Describe(box)})");
        var frame = (Border)bar.FindName("NewItemBox")!;
        var folder = (RadioButton)bar.FindName("FolderRadio")!;
        var file = (RadioButton)bar.FindName("FileRadio")!;
        var error = (TextBlock)bar.FindName("NewItemError")!;
        var ok = (Button)bar.FindName("NewItemOkButton")!;
        var cancel = (Button)bar.FindName("NewItemCancelButton")!;
        // 枠 (半透明の Stroke) は内側の NewItemEdge が、箱自身の Surface の上に描く (下に何があっても同じ 1 本の線)
        var edge = (Border)bar.FindName("NewItemEdge")!;
        Isolation.Check(Is(frame.Background, "Tnd.Surface") && frame.BorderThickness == default && ReferenceEquals(frame.Child, edge)
                && Is(edge.BorderBrush, "Tnd.Stroke") && edge.BorderThickness == new Thickness(1) && IsTransparent(edge.Background)
                && frame.CornerRadius == default && edge.CornerRadius == default && frame.Effect is null && edge.Padding == new Thickness(10, 8, 10, 8),
            $"面: Surface の上に Stroke の 1 px・角丸なし・影なし・内側の余白 10,8 (今の「＋」の箱と同じ。地 {Describe(frame.Background)}、枠 {Describe(edge.BorderBrush)})");
        Isolation.Check(folder.IsChecked == true && file.IsChecked == false && error.Visibility == Visibility.Collapsed && ok.IsEnabled && ok.IsVisible && cancel.IsVisible
                && name.Text == NewItemViewModel.DefaultFolderName,
            $"中身: 「フォルダー」が選ばれ、名前「{name.Text}」、赤字なし、OK / キャンセル");
        var actual = RectIn(content, host);
        Isolation.Check(IsWhole(actual.Left, window) && IsWhole(actual.Top, window) && Math.Abs(actual.Left - box.Left) < 1.01 && Math.Abs(actual.Top - box.Top) < 1.01,
            $"小窓の枠はデバイス ピクセルにそろう (計算 {Describe(box)}、実際 {Describe(actual)})");
        CheckBoxEdge(window, actual, "Tnd.Surface", "小窓の画素");
        context.Shoot();
        context.ShootRegion(Around(box, root), 2, "box");

        // 「ファイル」に替える: 名前が既定のファイル名になり、拡張子の手前を選ぶ (NameReset のフォーカスも差し込み口)
        item.IsFile = true;
        Ui.WaitFor(200);
        Isolation.Check(name.Text == NewItemViewModel.DefaultFileName && name.SelectionStart == 0 && name.SelectionLength == item.SelectionLength
                && item.SelectionLength == NewItemViewModel.DefaultFileName.Length - 4 && nameFocus.Count == 2 && host.IsShowing(content),
            $"「ファイル」: 名前「{name.Text}」の拡張子の手前 ({name.SelectionLength}) を選ぶ (差し込み口 {nameFocus.Count} 回)、開いたまま");
        item.IsFolder = true;
        Ui.WaitFor(100);

        // ---- 閉じる経路 ----
        var before = requests();
        OverlayChecks.RaiseKey(name, window, Keyboard.PreviewKeyDownEvent, Key.Escape);
        Ui.WaitFor(200);
        CheckClosed(host, content, OverlayCloseReason.Owner, "名前の欄の Esc");
        Isolation.Check(!item.IsOpen && requests() == before + 1 && content.ReadLocalValue(FrameworkElement.DataContextProperty) == DependencyProperty.UnsetValue,
            $"名前の欄の Esc: ViewModel も閉じ、一覧へのフォーカスの依頼 1 回 ({requests() - before})、中身の DataContext は外した");

        before = requests();
        Open();
        cancel.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Ui.WaitFor(200);
        CheckClosed(host, content, OverlayCloseReason.Owner, "「キャンセル」");
        Isolation.Check(!item.IsOpen && requests() == before + 1, $"「キャンセル」: フォーカスの依頼 1 回 ({requests() - before})");

        // 以下の 3 つは、バーの差し込み口を外して PaneView までの本物の経路を通し、一覧のフォーカスの種類を FileListView の差し込み口で受ける
        // (本物のフォーカスは動かさない)
        var fileList = ListChecks.FileListOf(ViewOf(context, pane));
        List<string> RealPath(Action act)
        {
            var kinds = new List<string>();
            var saved = bar.FocusListRequestOverride;
            bar.FocusListRequestOverride = null;
            fileList.FocusRequestOverride = (kind, _) => kinds.Add(kind);
            try
            {
                act();
                Ui.WaitFor(300);
            }
            finally
            {
                fileList.FocusRequestOverride = null;
                bar.FocusListRequestOverride = saved;
            }
            return kinds;
        }

        // 修正 S6: 外側の押下 (利用者の閉じ) の戻しは、選択もスクロールも変えない形 (「アクティブになったとき」と同じ)
        var selectedBefore = fileList.ListControl.SelectedItems.Count;
        var outside = RealPath(() =>
        {
            Open();
            host.PressOutside();
        });
        CheckClosed(host, content, OverlayCloseReason.OutsidePress, "外側の押下");
        Isolation.Check(!item.IsOpen && outside.SequenceEqual(new[] { FileListView.FocusForActivationKind }) && fileList.ListControl.SelectedItems.Count == selectedBefore,
            $"外側の押下: ViewModel も閉じ、一覧へのフォーカスは「アクティブになったとき」の形 1 回 ([{string.Join(", ", outside)}])、一覧の選択は変わらない ({selectedBefore} → {fileList.ListControl.SelectedItems.Count})");

        // 修正 S7: タイトルバーの押下は、マウスのボタンが押されている (実機と同じ) と答えても、離しを待たずにその場で戻す
        before = requests();
        Open();
        OverlayHost.MouseButtonsPressedOverride = () => true;
        bool nc;
        try
        {
            nc = host.OnNonClientMessage(0x00A4);
            Ui.WaitFor(200);
        }
        finally
        {
            OverlayHost.MouseButtonsPressedOverride = () => false;
        }
        CheckClosed(host, content, OverlayCloseReason.NonClientPress, "タイトルバーの右ボタンの押下 (WM_NCRBUTTONDOWN)");
        Isolation.Check(nc && !item.IsOpen && requests() == before + 1 && !host.IsWaitingForRelease,
            $"非クライアントの押下 (ボタンは押されている): 既定の処理へ渡さず閉じ、離しを待たずに一覧へのフォーカスの依頼 1 回 ({requests() - before}、待ち {host.IsWaitingForRelease})");

        // 修正 S4: 窓の非アクティブ化で閉じた: 窓の論理フォーカスだけを一覧へ (本物のフォーカスは取らない)
        var deactivated = RealPath(() =>
        {
            Open();
            RaiseDeactivated(window);
        });
        CheckClosed(host, content, OverlayCloseReason.WindowDeactivated, "窓の非アクティブ化");
        Isolation.Check(!item.IsOpen && deactivated.SequenceEqual(new[] { FileListView.FocusForActivationLogicalKind }),
            $"窓の非アクティブ化: 一覧へは窓の論理フォーカスだけ ([{string.Join(", ", deactivated)}])");

        // 名前の欄のフォーカスが小窓の外 (一覧) へ移った: 閉じるだけ (移った先を動かさない)
        // 修正 S14: 名前の欄の編集のメニュー (貼り付けなど) へフォーカスが移っても閉じない。メニューは作るだけで開かない (ハーネスの決まり)
        Open();
        var editMenu = new ContextMenu { PlacementTarget = name };
        var editItem = new MenuItem { Header = "貼り付け" };
        editMenu.Items.Add(editItem);
        foreach (var to in new UIElement[] { editMenu, editItem })
        {
            name.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, name, to) { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
        }
        Ui.WaitFor(100);
        Isolation.Check(item.IsOpen && host.IsShowing(content),
            $"フォーカスが名前の欄の編集のメニュー (とその項目) へ移っても、「＋」は閉じない (開いている {item.IsOpen}。本物の右クリック・Shift+F10 は要手動確認)");
        // 最終レビュー C の 2 (FC2): 開いたメニューの中のキー (Enter・Esc) は、トンネルで名前の欄の PreviewKeyDown を通る。メニューの中から来たキーは
        // 「＋」の確定・取り消しにしない (メニューが「貼り付け」などを実行する)。開いたメニューの経路は作れないので、名前の欄のハンドラーに、
        // 元がメニューの項目のキーを直接渡す (本物の Shift+F10 → ↓ → Enter は要手動確認)
        foreach (var key in new[] { Key.Enter, Key.Escape })
        {
            var fromMenu = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent, Source = editItem };
            bar.OnNewItemPreviewKeyDown(name, fromMenu);
            Ui.WaitFor(200);
            Isolation.Check(item.IsOpen && !item.HasError && !fromMenu.Handled && creates.Count == 0,
                $"メニューの項目から来た {key}: 「＋」は確定も取り消しもしない (開いている {item.IsOpen}、作成の失敗の赤字 {item.HasError}、処理済み {fromMenu.Handled}、作成の口 {creates.Count} 回)");
        }
        var fromBox = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent, Source = name };
        bar.OnNewItemPreviewKeyDown(name, fromBox);
        Ui.WaitFor(100);
        Isolation.Check(!item.IsOpen && fromBox.Handled, "名前の欄から来た Esc は今までどおり取り消して閉じる");
        item.Close();
        Ui.WaitFor(100);

        before = requests();
        Open();
        name.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, name, fileList.ListControl) { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
        Ui.WaitFor(200);
        CheckClosed(host, content, OverlayCloseReason.Owner, "名前の欄のフォーカスが外れた");
        Isolation.Check(!item.IsOpen && requests() == before, $"フォーカスが外れた: フォーカスの依頼なし ({requests() - before})");

        // 確定 (作れない: 窓に作成の口が無い): 開いたまま、赤字「作成できませんでした」(重ね層の中で文字の色が引けている)
        context.Main.Services!.UseFileOpsForHarness(null);
        before = requests();
        Open();
        item.Name = $"新規_重ね層_{context.Theme}";
        ok.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Ui.WaitUntil(() => item.HasError, 5_000);
        Ui.WaitFor(300);
        box = host.ContentRect;
        Isolation.Check(item.IsOpen && host.IsShowing(content) && error.IsVisible && error.Text == NewItemViewModel.FailedMessage && Is(error.Foreground, "Tnd.ErrorBrush")
                && requests() == before && Inside(box, host),
            $"確定に失敗: 開いたまま、赤字「{error.Text}」(Tnd.ErrorBrush)、フォーカスの依頼なし、小窓 {Describe(box)}");
        var errBmp = Ui.RenderWindowContent(window, VisualTreeHelper.GetDpi(window).DpiScaleX);
        var de = NearestDistance(errBmp, root, error, "Tnd.ErrorBrush");
        Isolation.Check(de <= 8, $"赤字の芯の画素が Tnd.ErrorBrush (差 {de}、8 以下)");
        context.ShootRegion(Around(box, root), 2, "error");

        // 確定 (シェルは成功を返したが、結果の項目を受け取れなかった。Task 5 F8): 失敗とは別の文を出し、一覧を読み直す。作成の口は差し替え (何も作らない)
        var created = ops.CreateOverrideForHarness;
        ops.CreateOverrideForHarness = (_, _, _) => new ShellOpResult(ShellOpOutcome.Unconfirmed, null);
        context.Main.Services!.UseFileOpsForHarness(ops);
        if (!CheckCreateIsolated(context, pane, ops))
        {
            return;
        }
        var list = pane.ActiveTab!.List!;
        var rereadsBefore = list.RefreshRequests;
        item.Name = $"新規_重ね層_確認できず_{context.Theme}";
        ok.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Ui.WaitUntil(() => item.HasError, 5_000);
        Ui.WaitFor(300);
        // 期待の文は場面の側で文字列として持つ (製品の定数を引くと、文を誤って変えても通る。修正 T9)
        const string unconfirmedText = "作成の結果を確認できませんでした。一覧を更新して確かめてください";
        Isolation.Check(item.IsOpen && error.IsVisible && error.Text == unconfirmedText && list.RefreshRequests > rereadsBefore,
            $"確定の結果を確かめられなかった: 赤字「{error.Text}」(期待「{unconfirmedText}」)、一覧を読み直した ({list.RefreshRequests - rereadsBefore} 回)");
        ops.CreateOverrideForHarness = created;
        item.Name = $"新規_重ね層_{context.Theme}";

        // 確定 (作れた): 閉じて一覧へ戻る。作成はシェルに渡さない差し替えが受ける (何も作らない)
        context.Main.Services!.UseFileOpsForHarness(ops);
        if (!CheckCreateIsolated(context, pane, ops))
        {
            return;
        }
        ok.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Ui.WaitUntil(() => !item.IsOpen, 5_000);
        Ui.WaitFor(300);
        CheckClosed(host, content, OverlayCloseReason.Owner, "確定 (作れた)");
        var fixtureRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(context.Fixture.Root));
        Isolation.Check(creates.Count == 1 && creates[0].Folder && creates[0].Name == $"新規_重ね層_{context.Theme}"
                && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(creates[0].Dir)), fixtureRoot, StringComparison.OrdinalIgnoreCase)
                && requests() == before + 1,
            $"確定 (作れた): 作成の口がフォルダー「{creates.FirstOrDefault().Name}」(確認用のフォルダーの中) を受け (シェルには渡さず、何も作らない)、フォーカスの依頼 1 回 ({requests() - before})");

        // 修正 S4: 作れた知らせが、窓が非アクティブの間に来た: 一覧へは窓の論理フォーカスだけ (本物のフォーカスは取らない)
        var inactive = RealPath(() =>
        {
            Open();
            item.Name = $"新規_重ね層_非アクティブ_{context.Theme}";
            if (!CheckCreateIsolated(context, pane, ops))
            {
                return;
            }
            OverlayHost.WindowActiveOverride = () => false;
            try
            {
                ok.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Ui.WaitUntil(() => !item.IsOpen, 5_000);
                Ui.WaitFor(300);
            }
            finally
            {
                OverlayHost.WindowActiveOverride = () => true;
            }
        });
        Isolation.Check(creates.Count == 2 && !item.IsOpen && inactive.SequenceEqual(new[] { FileListView.FocusForActivationLogicalKind }),
            $"窓が非アクティブの間に作れた: 一覧へは窓の論理フォーカスだけ ([{string.Join(", ", inactive)}]、作成の口 {creates.Count} 回)");
        context.Main.Services!.UseFileOpsForHarness(null);
        Isolation.CheckOffScreen(window, "overlay-new-item の終わり");
    }

    /// <summary>
    /// 修正 S11: 確定を流す前の隔離の主張。作成の口が差し替え (シェルに渡らない) で、ペインのフォルダーがハーネスの今回の作業フォルダーの下。落ちたら流さない。
    /// </summary>
    private static bool CheckCreateIsolated(SceneContext context, PaneViewModel pane, ShellFileOps ops)
    {
        var folder = pane.ActiveTab?.List?.FolderParsingName ?? "";
        var work = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetDirectoryName(context.Fixture.Root)!));
        var temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        var underWork = folder.Length > 0 && Path.GetFullPath(folder).StartsWith(work + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        var workShape = Path.GetFileName(work).StartsWith("TndFinder-UiShots-", StringComparison.Ordinal)
                        && string.Equals(Path.GetDirectoryName(work), temp, StringComparison.OrdinalIgnoreCase);
        return Isolation.Check(ReferenceEquals(context.Main.Services!.FileOps, ops) && ops.CreateOverrideForHarness is not null && underWork && workShape,
            $"隔離 (確定を流す前): 作成の口は差し替え (シェルに渡らない)、ペインのフォルダーはハーネスの今回の作業フォルダー ({Path.GetFileName(work)}) の下");
    }
}
