using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;
using TndFinder.Core.Layout;
using TndFinder.Shell;
using static UiShots.Scenes.OverlayChecks;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.SidebarChecks;

namespace UiShots.Scenes;

/// <summary>
/// sidebar-tree-new-folder (0.2.4 Task 10、設計書 5.2・5.3 (d)、K02): ツリーの行の右クリックの「新しいフォルダー…」。
/// <list type="bullet">
/// <item>(a) メニューの行の並び: 「新しいフォルダー…」は「更新」の直前。「PC」・切断中に見せた行・お気に入りの行では無効。「…さらに」と仮の子の行は作れない (メニューも出ない)。</item>
/// <item>(m) 0.2.5 L05: 「デスクトップ」の行は、実パスが求まっていなければ無効、求まっていれば作れる。作成の口に渡る場所はハーネスの架空のデスクトップ
/// (<see cref="TreeViewModel.SetDesktopFolderForHarness"/>。作業フォルダーの中で、本物のデスクトップではないことを場面の最初に主張する)。行の子もそこから読む
/// (<see cref="TreeViewModel.DesktopListingForHarness"/>)。作ったあと、「デスクトップ」の行が開いて新しい行が出る。</item>
/// <item>(b) 項目の Click → 窓の重ね層に名前の欄が出る (右クリックした行の器の左下、幅 280、「＋」の欄と同じ面)。名前は「新しいフォルダー」で全体を選び、
/// フォーカスの頼みは <c>tree-new-folder-name</c> で 1 回 (<see cref="FocusSeam"/> で控えるだけ。本物のフォーカスは要手動確認)。</item>
/// <item>(c) 使えない名前 (<c>a:b</c>) → 赤字、欄は開いたまま、何も作られない。</item>
/// <item>(e) 作成の口が Failed → 赤字は「作成できませんでした。…」、欄は開いたまま。</item>
/// <item>(d) 「企画_01」で確定 → フォルダーが在る、閉じていた節が開いて行が出る、ほかの展開は保たれる、アクティブなタブのパスとツリーの選択は変わらない、
/// そのフォルダーを表示しているタブの一覧に出る。</item>
/// <item>(u) 作成の口が Unconfirmed → 赤字は「作成の結果を確認できませんでした。…」、欄は開いたまま、ツリーと一覧は読み直してある。</item>
/// <item>(r) 作れたあとの突き合わせが例外 (差し込み口 <see cref="TreeViewModel.ReconcileGateForHarness"/> が失敗の Task を返す) → 作れたことは失敗にしない
/// (欄は閉じ、赤字なし)。そのあとの突き合わせは普通に動く。</item>
/// <item>(k) 作成の口が Cancelled → 赤字なしで閉じ、一覧の読み直しは頼む ((e) の Failed でも頼む。「＋」と同じ)。</item>
/// <item>(h) 作れたら、突き合わせを差し込み口で止めている間に欄が閉じる (共有フォルダーの列挙を待たない)。放すと行が出る。</item>
/// <item>(n) まだ読んでいない節に作る → 開くことで読み、新しいフォルダーの行が出る。</item>
/// <item>(i) 隠し項目を表示しない設定で <c>~$</c> で始まる名前を作る → 行は出ず、状態バーに「隠し項目のため表示していません」。</item>
/// <item>(f) Esc → 欄が閉じ、何も作られない。</item>
/// <item>(p) 表示域の下端の行では欄が行の上。(q) 同じ行を横へ送って左端が表示域の外のとき、欄の左端は重ね層の左端 0 に寄り、縦は (p) と同じ。</item>
/// <item>位置を比べる (b)(p) の前に、ツリーの横のスクロールを 0 に戻して主張する (追従の横の位置合わせが送ることがある。ハイコントラストでは行が広い)。</item>
/// </list>
/// 作成はシェルに渡さない (<see cref="ShellFileOps.CreateOverrideForHarness"/>。シェルの作成は利用者の「元に戻す」の記録に入る): 差し替えの中で、
/// この場面の枝 (ハーネスの今回の作業フォルダーの中) にだけ <see cref="Directory.CreateDirectory(string)"/> で本当に作る。メニューは開かずに組み立てて項目を見る。
/// </summary>
internal sealed class SidebarTreeNewFolderScene : IScene
{
    private const string FolderName = "企画_01";

    public string Name => "sidebar-tree-new-folder";

    private enum Mode
    {
        Done,
        Failed,
        Unconfirmed,
        Cancelled,
    }

    public void Run(SceneContext context)
    {
        EnsureTreeFixture(context);
        EnsureBigFixture(context);
        var main = context.Main;
        var vm = main.Tree;
        var services = main.Services;
        var window = context.Window;
        var tree = TreeView(context);
        var host = Host(window);
        if (!Isolation.Check(services is not null && services.FileOps is null && main.Settings.List.ShowHidden && vm.ReconcileGateForHarness is null,
                "新しいフォルダー: 窓につないだ FileOps は無い (ハーネスの差し替えだけを使う)、共通の準備は「表示する」、差し込み口は空"))
        {
            return;
        }
        var branch = PathOf(context, "07_新規_" + context.Theme + (context.HighContrast ? "-hc" : ""));
        if (Directory.Exists(branch))
        {
            Directory.Delete(branch, recursive: true);
        }
        Directory.CreateDirectory(Path.Combine(branch, "既存_01", "中_01"));
        Directory.CreateDirectory(Path.Combine(branch, "既存_02"));
        if (!Isolation.Check(ConfirmChecks.IsInHarnessWorkFolder(context, branch, out var where), $"新しいフォルダー: 場面の枝はハーネスの今回の作業フォルダーの中 ({where})"))
        {
            return;
        }
        // (m) の架空のデスクトップ (0.2.5 L05)。最初に、ハーネスの作業フォルダーの中で、本物のデスクトップ (利用者・共通・製品が求めた実パス) ではないことを主張する。
        // 落ちたら何も作らずに終わる (作成の口は、場面の枝とこのフォルダーの外には作らない)
        var realDesktop = vm.DesktopFolder;
        var fakeDesktop = PathOf(context, "08_机上_" + context.Theme + (context.HighContrast ? "-hc" : ""));
        var userDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var commonDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
        if (!Isolation.Check(ConfirmChecks.IsInHarnessWorkFolder(context, fakeDesktop, out var deskWhere)
                && !IsSameOrUnder(fakeDesktop, userDesktop) && !IsSameOrUnder(fakeDesktop, commonDesktop) && !IsSameOrUnder(fakeDesktop, realDesktop),
                $"新しいフォルダー: 架空のデスクトップはハーネスの今回の作業フォルダーの中 ({deskWhere})、本物のデスクトップではない"))
        {
            return;
        }
        if (Directory.Exists(fakeDesktop))
        {
            Directory.Delete(fakeDesktop, recursive: true);
        }
        Directory.CreateDirectory(Path.Combine(fakeDesktop, "机上_既存"));

        var mode = Mode.Done;
        var creates = new List<string>();
        using var worker = new ShellStaWorker();
        var ops = new ShellFileOps(IntPtr.Zero, context.Log, worker)
        {
            CreateOverrideForHarness = (dir, name, folder) =>
            {
                var path = Path.Combine(dir, name);
                creates.Add(path);
                if (mode == Mode.Cancelled)
                {
                    // シェルの確認で利用者が取りやめた形 (何も作らない)
                    return new ShellOpResult(ShellOpOutcome.Cancelled, null);
                }
                // 場面の枝の外には作らない (隔離)
                if (!folder || mode == Mode.Failed || !ConfirmChecks.IsInHarnessWorkFolder(context, path, out _)
                    || !(IsUnder(path, branch) || IsUnder(path, fakeDesktop)))
                {
                    return new ShellOpResult(ShellOpOutcome.Failed, null);
                }
                Directory.CreateDirectory(path);
                return mode == Mode.Unconfirmed ? new ShellOpResult(ShellOpOutcome.Unconfirmed, null) : new ShellOpResult(ShellOpOutcome.Done, path);
            },
        };
        var focused = new List<(string Kind, UIElement Target)>();
        var savedFallback = FocusSeam.Fallback;
        var expanded = new List<TreeNodeViewModel>();
        try
        {
            services!.UseFileOpsForHarness(ops);
            FocusSeam.Fallback = (kind, target) => focused.Add((kind, target));
            // 選択中の行・一覧へのフォーカスの戻し (FocusSeam を通らない経路) も控えるだけ
            tree.FocusRowOverride = row => focused.Add(("tree-row", row));
            tree.FocusListOverride = () => focused.Add(("tree-list", tree));
            Run(context, vm, tree, host, branch, fakeDesktop, expanded, focused, creates, m => mode = m);
        }
        finally
        {
            tree.NewFolder?.Close();
            vm.ReconcileGateForHarness = null;
            // 架空のデスクトップを外し、「デスクトップ」の行を閉じて読み直しの形 (仮の子) に戻す (後の場面が架空の子を見ない)
            vm.DesktopNode.IsExpanded = false;
            vm.DesktopListingForHarness = null;
            vm.SetDesktopFolderForHarness(realDesktop);
            vm.Refresh(vm.DesktopNode);
            // 後の場面は「表示する」を前提にしている ((i) が非表示にする)
            if (!main.Settings.List.ShowHidden)
            {
                main.Settings.List.ShowHidden = true;
                main.ApplyShowHidden();
            }
            main.StatusBar.ShowTransient("", 0);
            FocusSeam.Fallback = savedFallback;
            tree.FocusRowOverride = null;
            tree.FocusListOverride = null;
            services!.UseFileOpsForHarness(null);
            for (var i = expanded.Count - 1; i >= 0; i--)
            {
                expanded[i].IsExpanded = false;
            }
            Ui.Pump();
            Restore(context);
        }
    }

    /// <summary><paramref name="path"/> が <paramref name="root"/> の中 (root 自身は含まない)。</summary>
    internal static bool IsUnder(string path, string root) =>
        Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary><paramref name="path"/> が <paramref name="root"/> そのものか、その中 (root が空なら false)。</summary>
    internal static bool IsSameOrUnder(string path, string? root) =>
        !string.IsNullOrEmpty(root)
        && (string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), StringComparison.OrdinalIgnoreCase)
            || IsUnder(path, root));

    private static void Run(SceneContext context, TreeViewModel vm, FolderTree tree, OverlayHost host, string branch, string fakeDesktop, List<TreeNodeViewModel> expanded,
        List<(string Kind, UIElement Target)> focused, List<string> creates, Action<Mode> setMode)
    {
        var main = context.Main;
        var window = context.Window;
        var content = tree.NewFolderContent;
        var input = tree.NewFolderNameInput;
        void Expand(TreeNodeViewModel n)
        {
            n.IsExpanded = true;
            expanded.Add(n);
            Ui.WaitUntil(() => n.IsLoaded, 10_000);
            Ui.Pump();
        }
        int Focused(string kind) => focused.Count(f => f.Kind == kind);
        // 横のスクロールを 0 に置いて、0 であることを前提として主張する。追従の横の位置合わせ (folder-tree.md #21) は、選んだ行の名前の右端が表示域に入るように
        // 横へ送る。行の幅は名前の描き方で変わり (ハイコントラストでは広い)、場面の途中の追従 ((i) の切り替え) でも送られうるので、位置を比べる前に戻す
        bool HorizontalAtZero(string at)
        {
            var s = tree.Scroller!;
            Ui.WaitFor(200);
            var was = s.HorizontalOffset;
            s.ScrollToHorizontalOffset(0);
            Ui.Pump();
            Ui.WaitFor(200);
            Ui.Pump();
            return Isolation.Check(s.HorizontalOffset == 0,
                $"{at} 前提: ツリーの横のスクロールは 0 ({s.HorizontalOffset:0.##}。戻す前は {was:0.##})");
        }

        // ---- 準備: 場面の枝へ追従 (タブの一覧がこのフォルダーを表示する)、枝と「既存_01」を開いてから枝だけを閉じる ----
        var branchNode = FollowTo(context, branch);
        if (branchNode is null)
        {
            return;
        }
        var tab = main.ActivePane!.ActiveTab!;
        var list = tab.List!;
        Ui.WaitUntil(() => list.IsActive && list.Status is TndFinder.Core.Listing.ListingStatus.Live, 10_000);
        Expand(branchNode);
        var kept = branchNode.AllChildren.SingleOrDefault(c => c.Name == "既存_01");
        var later = branchNode.AllChildren.SingleOrDefault(c => c.Name == "既存_02");
        if (!Isolation.Check(kept is not null && later is not null, $"準備: 場面の枝を読んだ ({string.Join(" / ", branchNode.AllChildren.Select(c => c.Name))})")
            || kept is null || later is null)
        {
            return;
        }
        Expand(kept);
        var inner = kept.AllChildren.Single(c => c.Name == "中_01");
        branchNode.IsExpanded = false;
        Ui.Pump();
        Isolation.Check(!branchNode.IsExpanded && branchNode.IsLoaded && ReferenceEquals(vm.SelectedRow, branchNode) && !later.IsLoaded,
            $"準備: 枝は読み済みで閉じている、選択は枝 ({vm.SelectedRow?.Name})、「既存_02」はまだ読んでいない");

        // ---- (a) メニューの行の並びと、使えない行 ----
        MenuItem? NewFolderItem(ContextMenu m) => m.Items.OfType<MenuItem>().FirstOrDefault(i => Equals(i.Header, "新しいフォルダー…"));
        var menu = tree.BuildMenu(vm, branchNode);
        var headers = menu.Items.Cast<object>().Select(i => i is MenuItem mi ? mi.Header?.ToString() ?? "" : "―").ToList();
        var at = headers.IndexOf("新しいフォルダー…");
        var item = NewFolderItem(menu);
        if (!Isolation.Check(at >= 0 && at + 1 < headers.Count && headers[at + 1] == "更新" && item is { IsEnabled: true },
                $"(a) 枝の行のメニュー: 「新しいフォルダー…」が「更新」の直前で、押せる ([{string.Join(", ", headers)}])") || item is null)
        {
            return;
        }
        var pcItem = NewFolderItem(tree.BuildMenu(vm, vm.PcNode));
        later.IsDown = true;
        var downItem = NewFolderItem(tree.BuildMenu(vm, later));
        later.IsDown = false;
        // 「デスクトップ」の行は、実パスが求まっていれば作れる (0.2.5 L05)。(m) で架空のデスクトップを使って見る
        Isolation.Check(pcItem is { IsEnabled: false } && downItem is { IsEnabled: false },
            $"(a) 「PC」・切断中に見せた行では「新しいフォルダー…」は無効 ({pcItem?.IsEnabled} / {downItem?.IsEnabled})");
        var bigNode = branchNode.Parent?.AllChildren.SingleOrDefault(c => c.Name == BigName);
        TreeNodeViewModel? more = null;
        if (bigNode is not null)
        {
            Expand(bigNode);
            more = bigNode.AllChildren.LastOrDefault(c => c.Kind == TreeNodeKind.More);
        }
        var dummy = later.AllChildren.FirstOrDefault();
        Isolation.Check(more is not null && !vm.CanCreateFolderIn(more) && dummy is { Kind: TreeNodeKind.Dummy } && !vm.CanCreateFolderIn(dummy) && !vm.CanCreateFolderIn(vm.FavoritesNode),
            $"(a) 「{more?.Name}」の行・仮の子・「お気に入り」の見出しには作れない (右クリックのメニューも出ない行)");
        // お気に入りの 1 件 (ファイルシステムのフォルダーを指す行でも): 「新しいフォルダー…」は無効 (「更新」と同じ。最終レビューの F3)
        var favorite = vm.FavoritesNode.AllChildren.FirstOrDefault(c => c.Kind == TreeNodeKind.Favorite && c.IsNavigable && FileListViewModel.IsFileSystemPath(c.ParsingName));
        var favoriteItem = favorite is null ? null : NewFolderItem(tree.BuildMenu(vm, favorite));
        Isolation.Check(favorite is not null && !vm.CanCreateFolderIn(favorite) && favoriteItem is { IsEnabled: false },
            $"(a) お気に入りの行「{favorite?.Name}」では「新しいフォルダー…」は無効 (作れる {(favorite is null ? "行なし" : vm.CanCreateFolderIn(favorite).ToString())}、項目 {favoriteItem?.IsEnabled})");
        if (bigNode is not null)
        {
            bigNode.IsExpanded = false;
            Ui.Pump();
        }

        // ---- (b) 項目の Click → 名前の欄が重ね層に出る ----
        // 追従は選んだ行を表示域の下端に出す。下に欄の入る場所があるように、枝の行を上から 4 行目へ (下端の行は最後の (p) で見る)
        ScrollTopTo(context, Math.Max(0, vm.Rows.IndexOf(branchNode) - 3), 0);
        if (!HorizontalAtZero("(b)"))
        {
            return;
        }
        var before = focused.Count;
        TreeNewFolderViewModel? Open(TreeNodeViewModel node)
        {
            var mi = NewFolderItem(tree.BuildMenu(vm, node))!;
            mi.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, mi));
            Ui.WaitFor(300);
            return tree.NewFolder;
        }
        var box = Open(branchNode);
        var row = Container(context, branchNode);
        var rowRect = RectIn(row, host);
        var rect = host.ContentRect;
        if (!Isolation.Check(box is not null && host.IsShowing(content) && ReferenceEquals(content.DataContext, box) && ReferenceEquals(box.Node, branchNode) && box.IsOpen,
                $"(b) 「新しいフォルダー…」で名前の欄が窓の重ね層に出た (DataContext は TreeNewFolderViewModel {ReferenceEquals(content.DataContext, box)})") || box is null)
        {
            return;
        }
        CheckKeyboardContained(content, "ツリーの名前の欄");
        var nameFocus = focused.Skip(before).Where(f => f.Kind == "tree-new-folder-name").ToList();
        Isolation.Check(box.Name == "新しいフォルダー" && input.Text == "新しいフォルダー" && nameFocus.Count == 1 && ReferenceEquals(nameFocus[0].Target, input)
                && input.SelectionStart == 0 && input.SelectionLength == input.Text.Length,
            $"(b) 名前「{input.Text}」の全体を選ぶ ({input.SelectionStart}, {input.SelectionLength})、フォーカスの頼みは tree-new-folder-name で 1 回 ({nameFocus.Count} 回。本物のフォーカスは要手動確認)");
        Isolation.Check(Math.Abs(rect.Left - rowRect.Left) < Px(window) && Math.Abs(rect.Top - rowRect.Bottom) < Px(window) && Math.Abs(rect.Width - 280) < 0.01 && Inside(rect, host)
                && !host.LastSpot.Above,
            $"(b) 位置: 右クリックした行 {Describe(rowRect)} の左下にそろえ (すき間 0)、幅 280、窓の中 (欄 {Describe(rect)})");
        var frame = (Border)tree.FindName("TreeNewFolderBox")!;
        var edge = (Border)tree.FindName("TreeNewFolderEdge")!;
        var error = (TextBlock)tree.FindName("TreeNewFolderError")!;
        var ok = (Button)tree.FindName("TreeNewFolderOkButton")!;
        var cancel = (Button)tree.FindName("TreeNewFolderCancelButton")!;
        Isolation.Check(Is(frame.Background, "Tnd.Surface") && frame.BorderThickness == default && ReferenceEquals(frame.Child, edge)
                && Is(edge.BorderBrush, "Tnd.Stroke") && edge.BorderThickness == new Thickness(1) && IsTransparent(edge.Background)
                && frame.CornerRadius == default && edge.CornerRadius == default && frame.Effect is null && edge.Padding == new Thickness(10, 8, 10, 8)
                && input.FontSize == 12 && ok.MinWidth == 72 && cancel.MinWidth == 72 && cancel.Margin == new Thickness(8, 0, 0, 0)
                && (string)ok.Content == "OK" && (string)cancel.Content == "キャンセル" && !ok.Focusable && !cancel.Focusable,
            $"(b) 面: 「＋」の欄と同じ (Surface の上に Stroke の 1 px・角丸なし・影なし・内側の余白 10,8、名前 12、OK / キャンセル 72。地 {Describe(frame.Background)}、枠 {Describe(edge.BorderBrush)})");
        Isolation.Check(error.Visibility == Visibility.Collapsed && ok.IsEnabled && ok.IsVisible && cancel.IsVisible && !Probe.Descendants<RadioButton>(content).Any(),
            "(b) 中身: 種類の切り替えは無く、名前の欄・赤字なし・OK / キャンセル");
        CheckBoxEdge(window, RectIn(content, host), "Tnd.Surface", "(b) 欄の画素");
        context.Shoot();
        context.ShootRegion(Around(rect, Root(context)), 2, "box");

        // ---- (c) 使えない名前 ----
        var created = creates.Count;
        box.Name = "a:b";
        Ui.Pump();
        ok.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Ui.WaitFor(200);
        Isolation.Check(box.IsOpen && host.IsShowing(content) && box.HasError && error.IsVisible && Is(error.Foreground, "Tnd.ErrorBrush") && creates.Count == created
                && !branchNode.IsExpanded,
            $"(c) 使えない名前「a:b」: 赤字「{error.Text}」(Tnd.ErrorBrush)、欄は開いたまま、作成の口は呼ばれない ({creates.Count - created} 回)、節は閉じたまま");
        context.ShootRegion(Around(host.ContentRect, Root(context)), 2, "invalid");

        // ---- (e) 作成の口が Failed ----
        setMode(Mode.Failed);
        var failRereads = list.RefreshRequests;
        box.Name = "企画_失敗";
        ok.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Ui.WaitUntil(() => !box.IsBusy && box.HasError, 5_000);
        Ui.WaitFor(200);
        // 期待の文は場面の側で文字列として持つ (製品の定数を引くと、文を誤って変えても通る)
        const string failedText = "作成できませんでした。詳細はログを確認してください";
        Isolation.Check(box.IsOpen && host.IsShowing(content) && error.IsVisible && error.Text == failedText && creates.Count == created + 1
                && !Directory.Exists(Path.Combine(branch, "企画_失敗")),
            $"(e) 作成の口が Failed: 赤字「{error.Text}」(期待「{failedText}」)、欄は開いたまま、フォルダーは無い");
        // 「＋」と同じく、失敗でもシェルが途中まで作ったかもしれないので、そのフォルダーを表示しているタブの一覧は読み直す (最終レビューの F2)
        Isolation.Check(list.RefreshRequests > failRereads,
            $"(e) 作成の口が Failed: そのフォルダーを表示しているタブの一覧の読み直しを頼んだ ({list.RefreshRequests - failRereads} 回)");
        context.ShootRegion(Around(host.ContentRect, Root(context)), 2, "error");

        // ---- (d) 「企画_01」で確定 ----
        setMode(Mode.Done);
        var path = tab.Model.IntendedPath;
        var selected = vm.SelectedRow;
        var reconciles = vm.ReconcileCount;
        var rereads = list.RefreshRequests;
        before = focused.Count;
        box.Name = FolderName;
        RaiseKey(input, window, Keyboard.PreviewKeyDownEvent, Key.Enter);
        var newPath = Path.Combine(branch, FolderName);
        Ui.WaitUntil(() => !box.IsOpen && branchNode.Children.Any(c => c.Name == FolderName) && list.Items.Any(i => i.Name == FolderName), 10_000);
        Ui.WaitFor(300);
        var newNode = branchNode.Children.FirstOrDefault(c => c.Name == FolderName);
        CheckClosed(host, content, OverlayCloseReason.Owner, "(d) 確定 (作れた)");
        Isolation.Check(Directory.Exists(newPath) && !box.IsOpen && box.Finished && !box.HasError && tree.NewFolder is null
                && content.ReadLocalValue(FrameworkElement.DataContextProperty) == DependencyProperty.UnsetValue,
            $"(d) 「{FolderName}」で確定: フォルダーが在る ({Directory.Exists(newPath)})、欄は閉じて赤字なし、中身の DataContext は外した");
        Isolation.Check(branchNode.IsExpanded && newNode is not null && vm.Rows.Contains(newNode) && vm.ReconcileCount - reconciles == 1,
            $"(d) 節が開いて「{FolderName}」の行が出た (開いた {branchNode.IsExpanded}、行 {newNode is not null && vm.Rows.Contains(newNode)}、突き合わせ {vm.ReconcileCount - reconciles} 回)");
        Isolation.Check(branchNode.AllChildren.Contains(kept) && kept.IsExpanded && kept.AllChildren.Contains(inner) && vm.Rows.Contains(inner),
            $"(d) ほかの展開は保たれる (「既存_01」は同じインスタンスで開いたまま {kept.IsExpanded}、「中_01」の行 {vm.Rows.Contains(inner)})");
        Isolation.Check(string.Equals(tab.Model.IntendedPath, path, StringComparison.Ordinal) && ReferenceEquals(main.ActivePane!.ActiveTab, tab)
                && ReferenceEquals(vm.SelectedRow, selected) && selected is not null && selected.IsSelected,
            $"(d) アクティブなタブのパスは変わらない ({Path.GetFileName(tab.Model.IntendedPath)})、ツリーの選択も変わらない ({vm.SelectedRow?.Name})");
        Isolation.Check(list.Items.Any(i => i.Name == FolderName) && list.RefreshRequests > rereads,
            $"(d) そのフォルダーを表示しているタブの一覧に「{FolderName}」が出た (読み直し {list.RefreshRequests - rereads} 回)");
        Isolation.Check(Focused("tree-after-new-folder") == 1 && focused.Skip(before).All(f => f.Kind != "tree-row"),
            $"(d) 閉じたあと、ツリーへのフォーカスの頼みが 1 回 ({focused.Count - before} 件: {string.Join(", ", focused.Skip(before).Select(f => f.Kind))}。本物のフォーカスは要手動確認)");
        CheckRowsConsistent(context, "(d) 作ったあと");
        context.Shoot();

        // ---- (k) 作成の口が Cancelled (シェルの確認で取りやめた) → 赤字なしで閉じ、一覧の読み直しは頼む (「＋」と同じ。最終レビューの F2) ----
        setMode(Mode.Cancelled);
        box = Open(branchNode);
        if (!Isolation.Check(box is not null, "(k) 欄をもう一度開いた") || box is null)
        {
            return;
        }
        rereads = list.RefreshRequests;
        box.Name = "企画_中止";
        ok.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Ui.WaitUntil(() => !box.IsBusy && !box.IsOpen, 5_000);
        Ui.WaitFor(200);
        Isolation.Check(!box.IsOpen && box.Finished && !box.HasError && !host.IsShowing(content) && !Directory.Exists(Path.Combine(branch, "企画_中止"))
                && list.RefreshRequests > rereads,
            $"(k) 作成の口が Cancelled: 欄は赤字なしで閉じ (開いている {box.IsOpen}、赤字 {box.Error ?? "なし"})、フォルダーは無い、一覧の読み直しを頼んだ ({list.RefreshRequests - rereads} 回)");

        // ---- (u) 作成の口が Unconfirmed ----
        setMode(Mode.Unconfirmed);
        box = Open(branchNode);
        if (!Isolation.Check(box is not null, "(u) 欄をもう一度開いた") || box is null)
        {
            return;
        }
        rereads = list.RefreshRequests;
        box.Name = "企画_未確認";
        ok.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Ui.WaitUntil(() => !box.IsBusy && box.HasError && branchNode.Children.Any(c => c.Name == "企画_未確認"), 10_000);
        Ui.WaitFor(300);
        const string unconfirmedText = "作成の結果を確認できませんでした。一覧を更新して確かめてください";
        Isolation.Check(box.IsOpen && host.IsShowing(content) && error.Text == unconfirmedText && branchNode.Children.Any(c => c.Name == "企画_未確認")
                && list.RefreshRequests > rereads,
            $"(u) 結果を確かめられなかった: 赤字「{error.Text}」(期待「{unconfirmedText}」)、欄は開いたまま、ツリーの行と一覧は読み直した ({list.RefreshRequests - rereads} 回)");
        RaiseKey(input, window, Keyboard.PreviewKeyDownEvent, Key.Escape);
        Ui.WaitFor(200);

        // ---- (r) 作れたあとの突き合わせが例外 → 作れたことは失敗にしない ----
        setMode(Mode.Done);
        box = Open(branchNode);
        if (!Isolation.Check(box is not null, "(r) 欄をもう一度開いた") || box is null)
        {
            return;
        }
        // 0.2.5 Task 6: タブがこの枝を表示しているので、作ったあとの突き合わせ (1 回目、差し込み口で失敗させる) のあと、一覧の読み直しとの食い違いで
        // ツリーが同じ行をもう 1 回突き合わせる (2 回目 = 立ち直り)。立ち直りは差し込み口で止め、止めている間は行がまだ無いことを、放したあとに行が出ることを見る
        var gated = 0;
        TaskCompletionSource? recoveryHold = null;
        vm.ReconcileGateForHarness = n =>
        {
            if (!ReferenceEquals(n, branchNode))
            {
                return null;
            }
            gated++;
            if (gated == 1)
            {
                return Task.FromException(new InvalidOperationException("harness: reconcile failed"));
            }
            recoveryHold ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return recoveryHold.Task;
        };
        int gatedWhileHeld;
        bool recoveryStarted, notYet, appeared;
        try
        {
            box.Name = "企画_03";
            ok.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Ui.WaitUntil(() => !box.IsBusy && (!box.IsOpen || box.HasError), 10_000);
            recoveryStarted = Ui.WaitUntil(() => gated >= 2, 10_000);
            Ui.Pump();
            gatedWhileHeld = gated;
            notYet = !branchNode.Children.Any(c => c.Name == "企画_03");
            recoveryHold?.TrySetResult();
            appeared = Ui.WaitUntil(() => branchNode.Children.Any(c => c.Name == "企画_03"), 10_000);
            Ui.Pump();
        }
        finally
        {
            recoveryHold?.TrySetResult();
            vm.ReconcileGateForHarness = null;
        }
        Isolation.Check(Directory.Exists(Path.Combine(branch, "企画_03")) && !box.IsOpen && box.Finished && !box.HasError && !host.IsShowing(content),
            $"(r) 突き合わせが例外でも、作れたので欄は閉じ、赤字なし (開いている {box.IsOpen}、赤字 {box.Error ?? "なし"})");
        Isolation.Check(recoveryStarted && gatedWhileHeld == 2 && gated == 2 && notYet && appeared,
            $"(r) 段ごとの突き合わせ: 作ったあとの 1 回 (失敗) と、一覧との食い違いからの立ち直り 1 回 (止めている間 {gatedWhileHeld} 回、終わりまでに {gated} 回、期待 2 / 2)。" +
            $"立ち直りを止めている間は行が無く ({notYet})、放すと出る ({appeared})");
        var again = vm.ReconcileAsync(branchNode);
        Ui.WaitUntil(() => again.IsCompleted, 10_000);
        Ui.Pump();
        Isolation.Check(again.IsCompletedSuccessfully && again.Result && branchNode.Children.Any(c => c.Name == "企画_03"),
            $"(r) 例外のあとの突き合わせは普通に動く (結果 {(again.IsCompletedSuccessfully ? again.Result.ToString() : again.Status.ToString())}、「企画_03」の行 {branchNode.Children.Any(c => c.Name == "企画_03")})");

        // ---- (h) 作れたら、ツリーの読み直し (突き合わせ) を待たずに欄が閉じる。一覧の読み直しも待たずに頼む (最終レビューの F1。共有フォルダーの列挙は遅い) ----
        box = Open(branchNode);
        if (!Isolation.Check(box is not null, "(h) 欄をもう一度開いた") || box is null)
        {
            return;
        }
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var held = 0;
            vm.ReconcileGateForHarness = n =>
            {
                if (!ReferenceEquals(n, branchNode))
                {
                    return null;
                }
                held++;
                return hold.Task;
            };
            rereads = list.RefreshRequests;
            box.Name = "企画_04";
            ok.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Ui.WaitUntil(() => !box.IsOpen, 3_000);
            Ui.WaitFor(200);
            // 主張は差し込み口の外で (差し込み口の中では数えるだけ)
            var closedWhileHeld = !box.IsOpen && !box.IsBusy && box.Finished && !box.HasError && !host.IsShowing(content) && !hold.Task.IsCompleted;
            Isolation.Check(closedWhileHeld && held == 1 && Directory.Exists(Path.Combine(branch, "企画_04")),
                $"(h) 突き合わせを止めている間に欄は閉じた (開いている {box.IsOpen}、作成中 {box.IsBusy}、止めた突き合わせ {held} 回、まだ止めている {!hold.Task.IsCompleted})");
            Isolation.Check(list.RefreshRequests > rereads && !branchNode.Children.Any(c => c.Name == "企画_04"),
                $"(h) 突き合わせを止めている間に一覧の読み直しは頼んである ({list.RefreshRequests - rereads} 回)、ツリーの行はまだ無い");
            hold.TrySetResult();
            Ui.WaitUntil(() => branchNode.Children.Any(c => c.Name == "企画_04"), 10_000);
            Ui.Pump();
            Isolation.Check(branchNode.Children.FirstOrDefault(c => c.Name == "企画_04") is { } held04 && vm.Rows.Contains(held04),
                "(h) 突き合わせを放すと「企画_04」の行が出る");
        }
        finally
        {
            hold.TrySetResult();
            vm.ReconcileGateForHarness = null;
            Ui.Pump();
        }

        // ---- (n) まだ読んでいない節 (「既存_02」) に作る → 開いて読み、行が出る ----
        box = Open(later);
        if (!Isolation.Check(box is not null && !later.IsLoaded, "(n) まだ読んでいない「既存_02」に欄を開いた") || box is null)
        {
            return;
        }
        reconciles = vm.ReconcileCount;
        box.Name = "企画_02";
        ok.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Ui.WaitUntil(() => !box.IsOpen && later.IsLoaded && later.Children.Any(c => c.Name == "企画_02"), 10_000);
        Ui.Pump();
        expanded.Add(later);
        var made = later.Children.FirstOrDefault(c => c.Name == "企画_02");
        Isolation.Check(later.IsExpanded && later.IsLoaded && made is not null && vm.Rows.Contains(made) && vm.ReconcileCount == reconciles
                && ReferenceEquals(vm.SelectedRow, selected),
            $"(n) 「既存_02」は開いて読まれ、「企画_02」の行が出た (行 {made is not null && vm.Rows.Contains(made)}、突き合わせ {vm.ReconcileCount - reconciles} 回、選択 {vm.SelectedRow?.Name})");

        // ---- (i) 隠し項目を表示しない設定で、隠し項目になる名前 (~$ で始まる) を作る → 行は出ず、状態バーで 1 回知らせる (一覧の側と同じ文。最終レビューの F4) ----
        main.Settings.List.ShowHidden = false;
        main.ApplyShowHidden();
        Ui.Pump();
        main.StatusBar.ShowTransient("", 0);
        setMode(Mode.Done);
        box = Open(branchNode);
        if (!Isolation.Check(box is not null, "(i) 非表示の設定で欄を開いた") || box is null)
        {
            return;
        }
        const string hiddenName = "~$企画_隠し";
        const string hiddenNotice = "隠し項目のため表示していません";
        box.Name = hiddenName;
        ok.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Ui.WaitUntil(() => !box.IsBusy && !box.IsOpen, 5_000);
        Ui.WaitUntil(() => main.StatusBar.TransientText == hiddenNotice, 3_000);
        Ui.WaitFor(500);
        Isolation.Check(!box.IsOpen && !box.HasError && Directory.Exists(Path.Combine(branch, hiddenName)) && main.StatusBar.TransientText == hiddenNotice
                && !branchNode.Children.Any(c => c.Name == hiddenName),
            $"(i) 隠し項目になる名前「{hiddenName}」: 欄は閉じ、行は出ず、状態バー「{main.StatusBar.TransientText}」(期待「{hiddenNotice}」)");
        main.StatusBar.ShowTransient("", 0);
        main.Settings.List.ShowHidden = true;
        main.ApplyShowHidden();
        Ui.WaitUntil(() => branchNode.Children.Any(c => c.Name == hiddenName), 5_000);
        Ui.Pump();

        // ---- (f) Esc → 閉じ、何も作られない ----
        box = Open(branchNode);
        if (!Isolation.Check(box is not null, "(f) 欄をもう一度開いた") || box is null)
        {
            return;
        }
        created = creates.Count;
        before = focused.Count;
        box.Name = "企画_取消";
        RaiseKey(input, window, Keyboard.PreviewKeyDownEvent, Key.Escape);
        Ui.WaitFor(200);
        CheckClosed(host, content, OverlayCloseReason.Owner, "(f) Esc");
        Isolation.Check(!box.IsOpen && !box.Finished && tree.NewFolder is null && creates.Count == created && !Directory.Exists(Path.Combine(branch, "企画_取消"))
                && focused.Skip(before).Count(f => f.Kind == "tree-after-new-folder") == 1,
            $"(f) Esc: 欄は閉じ、作成の口は呼ばれず ({creates.Count - created} 回)、フォルダーは無い、ツリーへのフォーカスの頼み 1 回");
        CheckRowsConsistent(context, "(f) のあと");

        // ---- (p) 表示域の下端の行: 下に入らなければ、欄は行の上に出る (重ね層の決まり。行は隠さない) ----
        var sv = tree.Scroller!;
        var rows = (int)Math.Floor(sv.ViewportHeight / tree.RowHeight);
        ScrollTopTo(context, Math.Max(0, vm.Rows.IndexOf(branchNode) - rows + 1), 0);
        if (!HorizontalAtZero("(p)"))
        {
            return;
        }
        box = Open(branchNode);
        if (Isolation.Check(box is not null, "(p) 下端の行で欄を開いた") && box is not null)
        {
            rowRect = RectIn(Container(context, branchNode), host);
            rect = host.ContentRect;
            Isolation.Check((host.LastSpot.Above && Math.Abs(rect.Bottom - rowRect.Top) < Px(window) + 0.01 || !host.LastSpot.Above && Math.Abs(rect.Top - rowRect.Bottom) < Px(window))
                    && Math.Abs(rect.Left - rowRect.Left) < Px(window) && Inside(rect, host) && (rect.Bottom <= rowRect.Top + Px(window) || rect.Top >= rowRect.Bottom - Px(window)),
                $"(p) 下端の行 {Describe(rowRect)}: 欄は{(host.LastSpot.Above ? "行の上" : "行の下")}に出て、行を隠さない (欄 {Describe(rect)})");
            context.ShootRegion(Around(rect, Root(context)), 2, "above");
            RaiseKey(input, window, Keyboard.PreviewKeyDownEvent, Key.Escape);
            Ui.WaitFor(200);
            Isolation.Check(!box.IsOpen && !host.IsShowing(content), "(p) Esc で閉じた");

            // ---- (q) 同じ行を、横のスクロールで左端が表示域の外へ出た状態で開く → 欄の左端は重ね層の左端 (0) に寄せ、縦の位置は (p) と同じ (行の真上)。
            // 利用者にも起きる形 (深いフォルダーへの追従が横へ送ったあと、浅い行を右クリックする)。重ね層の決まり (OverlayPlacement の横の寄せ) をわざと通す ----
            var pRect = rect;
            var side = Math.Min(sv.ScrollableWidth, 20);
            sv.ScrollToHorizontalOffset(side);
            Ui.Pump();
            Ui.WaitFor(200);
            Ui.Pump();
            box = Open(branchNode);
            if (Isolation.Check(box is not null, "(q) 横へ送った下端の行で欄を開いた") && box is not null)
            {
                rowRect = RectIn(Container(context, branchNode), host);
                rect = host.ContentRect;
                var viewLeft = RectIn(sv, host).Left;
                Isolation.Check(Math.Abs(sv.HorizontalOffset - side) < 0.01 && rowRect.Left < 0,
                    $"(q) 前提: ツリーを横へ {sv.HorizontalOffset:0.##} 送り、行の左端 {rowRect.Left:0.##} は表示域の外 (ツリーの表示域の左端 {viewLeft:0.##})");
                Isolation.Check(Math.Abs(rect.Left) < Px(window) && Math.Abs(rect.Width - 280) < 0.01 && Inside(rect, host)
                        && host.LastSpot.Above && Math.Abs(rect.Top - pRect.Top) < Px(window) && Math.Abs(rect.Bottom - rowRect.Top) < Px(window) + 0.01,
                    $"(q) 行 {Describe(rowRect)}: 欄の左端は重ね層の左端 0 に寄り、縦は (p) と同じ行の真上 (欄 {Describe(rect)}、(p) の欄 {Describe(pRect)})");
                RaiseKey(input, window, Keyboard.PreviewKeyDownEvent, Key.Escape);
                Ui.WaitFor(200);
                Isolation.Check(!box.IsOpen && !host.IsShowing(content), "(q) Esc で閉じた");
            }
            HorizontalAtZero("(q) のあと");
        }

        // ---- (m) 0.2.5 L05: 「デスクトップ」の行。実パスが求まっていれば作れる。作る場所は実パス (ここでは架空のデスクトップ)、行の突き合わせはその行に ----
        var desktop = vm.DesktopNode;
        vm.SetDesktopFolderForHarness(null);
        var unresolvedItem = NewFolderItem(tree.BuildMenu(vm, desktop));
        Isolation.Check(!vm.CanCreateFolderIn(desktop) && vm.CreateTargetOf(desktop) is null && unresolvedItem is { IsEnabled: false },
            $"(m) 実パスが求まっていない「デスクトップ」の行では「新しいフォルダー…」は無効 (作れる {vm.CanCreateFolderIn(desktop)}、項目 {unresolvedItem?.IsEnabled})");
        // 行の子を架空のデスクトップから読む (利用者のデスクトップを読まない)。前に読んだ子は「更新」で捨てる (閉じているので読み直しは起きない)
        desktop.IsExpanded = false;
        vm.DesktopListingForHarness = fakeDesktop;
        vm.Refresh(desktop);
        vm.SetDesktopFolderForHarness(fakeDesktop);
        var deskItem = NewFolderItem(tree.BuildMenu(vm, desktop));
        var deskTarget = vm.CreateTargetOf(desktop);
        Isolation.Check(vm.CanCreateFolderIn(desktop) && string.Equals(deskTarget, fakeDesktop, StringComparison.Ordinal) && deskItem is { IsEnabled: true },
            $"(m) 実パスが求まった「デスクトップ」の行: 「新しいフォルダー…」は押せる (項目 {deskItem?.IsEnabled})、作る場所は架空のデスクトップの実パス (" +
            $"{(deskTarget is null ? "なし" : string.Equals(deskTarget, fakeDesktop, StringComparison.Ordinal) ? Path.GetFileName(deskTarget) : "架空のデスクトップではない")})");
        ScrollTopTo(context, 0, 0);
        box = Open(desktop);
        if (Isolation.Check(box is not null && ReferenceEquals(box.Node, desktop), "(m) 「デスクトップ」の行で欄を開いた") && box is not null)
        {
            const string deskName = "企画_机上";
            var deskCreated = creates.Count;
            selected = vm.SelectedRow;
            box.Name = deskName;
            ok.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Ui.WaitUntil(() => !box.IsBusy && !box.IsOpen && desktop.Children.Any(c => c.Name == deskName), 10_000);
            Ui.WaitFor(300);
            Ui.Pump();
            var deskPath = Path.Combine(fakeDesktop, deskName);
            var passed = creates.Skip(deskCreated).ToList();
            // 渡った場所は、架空のデスクトップの下なら名前だけを書く (それ以外のパスは画面にも記録にも写さない)
            var passedText = string.Join(" / ", passed.Select(p => IsUnder(p, fakeDesktop) ? Path.GetFileName(fakeDesktop) + "\\" + Path.GetFileName(p) : "架空のデスクトップの外"));
            Isolation.Check(passed.Count == 1 && string.Equals(passed[0], deskPath, StringComparison.OrdinalIgnoreCase) && Directory.Exists(deskPath) && !box.HasError,
                $"(m) 作成の口に渡った場所は架空のデスクトップの実パスの下 ({passedText})、フォルダーが在る ({Directory.Exists(deskPath)})、赤字 {box.Error ?? "なし"}");
            var deskNode = desktop.Children.FirstOrDefault(c => c.Name == deskName);
            Isolation.Check(desktop.IsExpanded && deskNode is not null && ReferenceEquals(deskNode.Parent, desktop) && vm.Rows.Contains(deskNode)
                    && ReferenceEquals(vm.SelectedRow, selected),
                $"(m) 「デスクトップ」の行が開いて、その下に「{deskName}」の行が出た (開いた {desktop.IsExpanded}、行 {deskNode is not null && vm.Rows.Contains(deskNode)})、" +
                $"ツリーの選択は変わらない ({vm.SelectedRow?.Name})");
            CheckRowsConsistent(context, "(m) 作ったあと");
            context.Shoot();
        }
        Isolation.CheckOffScreen(window, "sidebar-tree-new-folder の終わり");
    }
}
