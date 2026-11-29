using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;
using TndFinder.Core.Tree;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// サイドバーの場面 (sidebar-tree / sidebar-tree-follow-deep / sidebar-tree-follow-long / sidebar-favorites、ui-refresh Task 8、設計書 5.3 / 5.4) が共有する道具と主張。
/// <para>
/// ツリーの確認用のフォルダーは、ハーネスの一時フォルダーの中の <c>tree</c> (一覧の確認用のフォルダーの隣。一覧の場面の件数を変えない) に作る。名前はすべて架空。
/// 追従はアクティブなタブを移動して (製品と同じ経路: WorkspaceService.Navigate → MainViewModel の ActivePane の知らせ → TreeViewModel.FollowAsync) 起こす。
/// ツリーに本物のキーボードのフォーカスは渡さない。クリックの代わりに <see cref="FolderTree.BringIntoViewAsPointer"/> を使う (押した行の BringIntoView と同じ扱い)。
/// </para>
/// 一時フォルダーは C: の利用者のフォルダーの下にあるので、ツリーには祖先 (C:\ からの実在のフォルダー) も並ぶ。画像は scratch にだけ書き、出力にはパスを書かない。
/// </summary>
internal static class SidebarChecks
{
    /// <summary>深い経路 (ツリーの確認用のフォルダーの下 9 階層)。</summary>
    public static readonly string[] DeepLevels =
        { "01_総務", "2026年度", "第1四半期", "04_会議", "05_議事録", "06_確定版", "07_配布用", "08_最終", "09_提出" };

    /// <summary>9 階層目の、名前が 60 文字のフォルダー (08_最終 の下、09_提出 の隣)。</summary>
    public static readonly string LongName = string.Concat(Enumerable.Range(1, 12).Select(i => $"見積控{i:00}_"))[..60];

    /// <summary>1 階層目 (01_総務) の下の隠しフォルダー。</summary>
    public const string HiddenName = "隠し_設定";

    /// <summary>01_総務 の下の普通のフォルダー (隠しフォルダーと並べて色を比べる)。</summary>
    public const string PlainName = "共有_サンプル課";

    public static string TreeRoot(SceneContext context) => Path.Combine(Path.GetDirectoryName(context.Fixture.Root)!, "tree");

    /// <summary>ツリーの確認用のフォルダーを作る (何度呼んでもよい)。</summary>
    public static void EnsureTreeFixture(SceneContext context)
    {
        var root = TreeRoot(context);
        var deep = Path.Combine(new[] { root }.Concat(DeepLevels).ToArray());
        Directory.CreateDirectory(deep);
        if (LongName.Length != 60)
        {
            throw new InvalidOperationException($"long name is {LongName.Length} chars");
        }
        Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(deep)!, LongName));
        Directory.CreateDirectory(Path.Combine(root, DeepLevels[0], PlainName));
        var hidden = Directory.CreateDirectory(Path.Combine(root, DeepLevels[0], HiddenName));
        hidden.Attributes |= FileAttributes.Hidden;
    }

    public static string PathOf(SceneContext context, params string[] levels) => Path.Combine(new[] { TreeRoot(context) }.Concat(levels).ToArray());

    /// <summary>子フォルダーが上限 (2000) を超える大きなフォルダー (ツリーの確認用のフォルダーの直下。名前は架空)。</summary>
    public const string BigName = "02_大量";

    /// <summary>大きなフォルダーの子の数 (上限 2000 を超え、末尾に「…さらに 5 件」が出る)。</summary>
    public const int BigCount = 2005;

    /// <summary>大きなフォルダーの次に並ぶフォルダー (大きなフォルダーを閉じたときに、上に見えていた行が動かないことを見る)。</summary>
    public const string AfterBigName = "03_後ろ";

    /// <summary>大きなフォルダーの子の名前 (自然順で番号の順に並ぶ)。</summary>
    public static string BigChild(int i) => $"案件_{i:0000}";

    /// <summary>大きなフォルダーの 1500 番目の子の下の深い枝 (8 段)。</summary>
    public static readonly string[] BigLevels =
        new[] { BigName, BigChild(1500) }.Concat(Enumerable.Range(1, 8).Select(i => $"段_{i}")).ToArray();

    /// <summary>大きなフォルダーとその隣を作る (何度呼んでもよい)。</summary>
    public static void EnsureBigFixture(SceneContext context)
    {
        var big = Path.Combine(TreeRoot(context), BigName);
        if (!Directory.Exists(Path.Combine(big, BigChild(BigCount))))
        {
            for (var i = 1; i <= BigCount; i++)
            {
                Directory.CreateDirectory(Path.Combine(big, BigChild(i)));
            }
        }
        Directory.CreateDirectory(PathOf(context, BigLevels));
        Directory.CreateDirectory(PathOf(context, AfterBigName));
        // 深い枝の 1 つ手前の兄弟 (1499 番目) に子を 20 個 (追従の位置を頼んだあと、配置の前に行が入る場面で開く)
        for (var i = 1; i <= 20; i++)
        {
            Directory.CreateDirectory(PathOf(context, BigName, BigChild(1499), $"子_{i:00}"));
        }
    }

    /// <summary>縦の位置を「行 <paramref name="index"/> の上端から <paramref name="remainder"/> だけ下」へ動かし、配置まで待つ。</summary>
    public static void ScrollTopTo(SceneContext context, int index, double remainder)
    {
        TreeView(context).Scroller!.ScrollToVerticalOffset(index * TreeView(context).RowHeight + remainder);
        Ui.Pump();
        Ui.WaitFor(50);
    }

    public static FolderTree TreeView(SceneContext context) => context.Window.FolderTreeView;

    /// <summary>
    /// 左ペインをツリーにして (Tree.SideMode)、アクティブなタブを <paramref name="path"/> へ移し、追従がその項目を選んで
    /// (横の位置合わせまで) 終わるのを待つ。終わらなければ主張を落として null。
    /// </summary>
    public static TreeNodeViewModel? FollowTo(SceneContext context, string path, bool expectHorizontal = true, int maxSteps = 1)
    {
        var main = context.Main;
        var tree = TreeView(context);
        context.Window.SetSideMode("Tree");
        Ui.WaitUntil(() => main.Tree.DrivesLoaded, 10_000);
        var tab = main.ActivePane!.ActiveTab!;
        main.Service.Navigate(tab.Model, path);
        var ok = Ui.WaitUntil(() => main.Tree.Selected is { } s && string.Equals(s.ParsingName, path, StringComparison.OrdinalIgnoreCase)
                                    && tree.LastScrollSteps >= 0 && (!expectHorizontal || tree.LastFollowHorizontal is not null), 30_000);
        Ui.WaitFor(200);
        if (!ok)
        {
            var s = main.Tree.Selected;
            var sv = tree.Scroller!;
            Console.WriteLine($"  info 追従が終わらない: 選択 {s?.Name}、行の番号 {(s is null ? -1 : main.Tree.Rows.IndexOf(s))} / {main.Tree.Rows.Count}、器 {(s is not null && tree.ContainerFor(s) is not null ? "あり" : "なし")}、" +
                              $"縦の位置 {sv.VerticalOffset:0.#} / 中身 {sv.ExtentHeight:0.#}、表示域 {sv.ViewportHeight:0.#}、手数 {tree.LastScrollSteps}、" +
                              $"作られた器の高さ {string.Join(" ", Descendants<ListBoxItem>(tree).Select(i => i.ActualHeight.ToString("0.#")).Distinct())}");
            var host = Host(context);
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            Console.WriteLine($"  info パネルの見積もり: 同じ高さ {typeof(VirtualizingStackPanel).GetProperty("AreContainersUniformlySized", flags)?.GetValue(host)}、" +
                              $"平均 {typeof(VirtualizingStackPanel).GetProperty("UniformOrAverageContainerSize", flags)?.GetValue(host)}、画素 {typeof(VirtualizingStackPanel).GetProperty("UniformOrAverageContainerPixelSize", flags)?.GetValue(host)}");
        }
        // 平らな一覧 (feedback-3 H09): 縦は行の番号から計算して 1 回で着く (手数 0 = もう見えていた / 1 = 1 回動かした)
        // (配置の前に行が入った場面では、計算し直した分だけ手数が増える: maxSteps)
        Isolation.Check(ok && tree.LastScrollSteps >= 0 && tree.LastScrollSteps <= maxSteps,
            $"追従が終わった (選んだ項目が移動先、縦の手数 {tree.LastScrollSteps} は 0〜{maxSteps}、横の位置合わせ {(tree.LastFollowHorizontal is null ? "なし" : "あり")})");
        if (ok && main.Tree.Selected is { } selected)
        {
            CheckRowInView(context, selected, "追従で選んだ行");
            CheckRowsConsistent(context, "追従のあと");
        }
        return ok ? main.Tree.Selected : null;
    }

    /// <summary>行の器があり、縦に表示域の中に全部入っている (表示域の上端から下端まで)。</summary>
    public static void CheckRowInView(SceneContext context, TreeNodeViewModel node, string label)
    {
        var sv = TreeView(context).Scroller!;
        var item = TreeView(context).ContainerFor(node);
        var y = item is null ? double.NaN : ViewportY(context, item);
        Isolation.Check(item is not null && y >= -0.01 && y + item.ActualHeight <= sv.ViewportHeight + 0.01,
            $"{label}: 行は表示域の中 (上端 {y:0.##}、高さ {item?.ActualHeight:0.##}、表示域 {sv.ViewportHeight:0.##}、縦の位置 {sv.VerticalOffset:0.##})");
    }

    /// <summary>行の器 (平らな一覧の ListBoxItem。feedback-3 H09 の前は TreeViewItem)。</summary>
    public static ListBoxItem Container(SceneContext context, TreeNodeViewModel node) =>
        TreeView(context).ContainerFor(node) ?? throw new InvalidOperationException("no container");

    public static T Part<T>(ListBoxItem item, string name) where T : FrameworkElement => (T)item.Template.FindName(name, item);

    public static TextBlock Label(ListBoxItem item) => Part<TextBlock>(item, "Label");

    /// <summary>ツリーの一覧 (ListBox)。</summary>
    public static ListBox List(SceneContext context) => (ListBox)TreeView(context).FindName("Tree")!;

    /// <summary>行を並べるパネル (表示域の原点)。</summary>
    public static Panel Host(SceneContext context) =>
        Descendants<VirtualizingStackPanel>(TreeView(context)).First(p => ReferenceEquals(ItemsControl.GetItemsOwner(p), List(context)));

    /// <summary>
    /// 行の列が木と食い違っていない (根から作り直した列と同じ。ハーネスでは行の列を直すたびに製品の検査 <c>TreeViewModel.VerifyRows</c> も走り、食い違えば数える)。
    /// </summary>
    public static void CheckRowsConsistent(SceneContext context, string label)
    {
        var vm = context.Main.Tree;
        var at = FlatTree.FirstMismatch(vm.Rows, vm.Roots);
        Isolation.Check(at < 0 && vm.RowsMismatches == 0,
            $"{label}: 行の列 {vm.Rows.Count} 行が木と同じ (最初の食い違い {at}、製品の検査が見つけた食い違い {vm.RowsMismatches})");
        // 選択の印は木全体で 1 つ以下 (設定で隠れている節も数える。0.2.4 Task 8)
        var marked = 0;
        var stack = new Stack<TreeNodeViewModel>(vm.Roots);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (n.IsSelected)
            {
                marked++;
            }
            foreach (var c in n.AllChildren)
            {
                stack.Push(c);
            }
        }
        Isolation.Check(marked <= 1, $"{label}: 選択の印は木全体で 1 つ以下 ({marked})");
        // 見積もりが無い: 中身の高さ = 行の数 × 行の高さ (どの行も同じ高さ。仮想化のパネルが作っていない行を平均で見積もっていない)
        var tree = TreeView(context);
        if (tree.IsVisible)
        {
            Ui.Pump();
            var sv = tree.Scroller!;
            Isolation.Check(Math.Abs(sv.ExtentHeight - vm.Rows.Count * tree.RowHeight) < 0.5,
                $"{label}: 中身の高さ {sv.ExtentHeight:0.##} = 行の数 {vm.Rows.Count} × 行の高さ {tree.RowHeight}");
        }
    }

    /// <summary>行の器の、表示域 (パネル) の中の縦の位置 (上端)。</summary>
    public static double ViewportY(SceneContext context, FrameworkElement e) => e.TransformToAncestor(Host(context)).Transform(new Point(0, 0)).Y;

    /// <summary>要素の左端の、表示域 (1 段目のパネル) の座標の X。</summary>
    public static double ViewportX(SceneContext context, FrameworkElement e) => e.TransformToAncestor(Host(context)).Transform(new Point(0, 0)).X;

    /// <summary>
    /// 追従の横の位置の主張: 横の位置は式の値で、式に渡した縦棒の左端・名前の右端は今の横の位置に依らない
    /// (横の位置を 2 つの値にして測り直しても同じ)。縦棒は表示域の中 (左端から 0 以上 16 以下、または行の全体が収まる)。
    /// </summary>
    public static void CheckFollowHorizontal(SceneContext context, TreeNodeViewModel node, string label, bool expectZero)
    {
        var tree = TreeView(context);
        var sv = tree.Scroller!;
        var item = Container(context, node);
        var last = tree.LastFollowHorizontal!.Value;
        var expected = TreeFollowMath.HorizontalOffset(last.BarX, last.RowRight, last.ViewportWidth);
        Isolation.Check(Math.Abs(sv.HorizontalOffset - last.Target) < 0.01 && Math.Abs(last.Target - expected) < 0.0001,
            $"{label}: 横の位置 {sv.HorizontalOffset:0.##} = HorizontalOffset(縦棒 {last.BarX:0.##}, 名前の右端 {last.RowRight:0.##}, 表示域 {last.ViewportWidth:0.##}) = {expected:0.##}");
        if (expectZero)
        {
            Isolation.Check(sv.HorizontalOffset == 0 && last.RowRight <= last.ViewportWidth,
                $"{label}: 浅い階層では横に動かない (横の位置 {sv.HorizontalOffset}、行の右端 {last.RowRight:0.##} ≤ 表示域 {last.ViewportWidth:0.##})");
        }
        var bar = Part<Border>(item, "Bar");
        var barViewX = ViewportX(context, bar);
        var fits = last.RowRight - sv.HorizontalOffset <= last.ViewportWidth + 0.01 && barViewX >= 0;
        Isolation.Check(bar.Visibility == Visibility.Visible && ((barViewX >= 0 && barViewX <= 16) || fits),
            $"{label}: 縦棒は表示域の中 (左端から {barViewX:0.##}。0〜16 か、行の全体が収まる: {fits})");

        // 測る値は今の横の位置に依らない
        var keep = sv.HorizontalOffset;
        var measured = new List<(double BarX, double RowRight)>();
        foreach (var offset in new[] { 0.0, Math.Min(40, sv.ScrollableWidth) })
        {
            sv.ScrollToHorizontalOffset(offset);
            Ui.Pump();
            measured.Add(tree.MeasureRow(item)!.Value);
        }
        var targets = measured.Select(m => TreeFollowMath.HorizontalOffset(m.BarX, m.RowRight, sv.ViewportWidth)).ToList();
        Isolation.Check(measured.All(m => Math.Abs(m.BarX - last.BarX) < 0.01 && Math.Abs(m.RowRight - last.RowRight) < 0.01)
                && targets.All(t => Math.Abs(t - last.Target) < 0.01),
            $"{label}: 測る値は横の位置に依らない (横 0 と {Math.Min(40, sv.ScrollableWidth):0.##} で 縦棒 {string.Join(" / ", measured.Select(m => m.BarX.ToString("0.##")))}、" +
            $"名前の右端 {string.Join(" / ", measured.Select(m => m.RowRight.ToString("0.##")))}、式の値 {string.Join(" / ", targets.Select(t => t.ToString("0.##")))})");
        sv.ScrollToHorizontalOffset(keep);
        Ui.Pump();
    }

    /// <summary>
    /// マウスで押した行の BringIntoView は横の位置を動かさない (<see cref="FolderTree.BringIntoViewAsPointer"/>)。比べるために、
    /// 印を立てない BringIntoView (キーボードで動かしたときと同じ、WPF のまま) でどこへ動くかも出す。終わったら横の位置を戻す。
    /// </summary>
    public static void CheckPointerKeepsHorizontal(SceneContext context, TreeNodeViewModel node, string label)
    {
        var tree = TreeView(context);
        var sv = tree.Scroller!;
        var item = Container(context, node);
        var keep = sv.HorizontalOffset;
        var probe = sv.ScrollableWidth > 0 ? Math.Round(sv.ScrollableWidth / 3) : 0;
        sv.ScrollToHorizontalOffset(probe);
        Ui.Pump();
        var before = sv.HorizontalOffset;
        tree.BringIntoViewAsPointer(item);
        Ui.Pump();
        var afterPointer = sv.HorizontalOffset;
        Isolation.Check(Math.Abs(afterPointer - before) < 0.01, $"{label}: マウスで押した行の BringIntoView では横に動かない ({before:0.##} → {afterPointer:0.##})");
        item.BringIntoView();
        Ui.Pump();
        Console.WriteLine($"  info {label}: 印なしの BringIntoView (WPF のまま、キーボードの選択と同じ) では横の位置 {before:0.##} → {sv.HorizontalOffset:0.##}");
        sv.ScrollToHorizontalOffset(keep);
        Ui.Pump();
    }

    /// <summary>
    /// 追従をやり直す (製品の経路: 「アクティブなタブに追従」を切ってから入れる = TreeViewModel.FollowNow。今のタブの場所へ)。
    /// 先に横の位置を <paramref name="probe"/> にしておき、横の位置合わせが走ったか (LastFollowHorizontal) を返す。
    /// </summary>
    private static bool Refollow(SceneContext context, double probe)
    {
        var tree = TreeView(context);
        tree.Scroller!.ScrollToHorizontalOffset(probe);
        Ui.Pump();
        context.Main.Tree.FollowActiveTab = false;
        context.Main.Tree.FollowActiveTab = true;
        var ran = Ui.WaitUntil(() => tree.LastFollowHorizontal is not null, 5_000);
        Ui.WaitFor(100);
        return ran;
    }

    /// <summary>
    /// 残りの経路 (fix round 1): (1) ツリーで押してツリーの外で離した (PreviewMouseUp が来ない) あとも「押している扱い」が残らない:
    /// 印なしの BringIntoView (キーボードの選択と同じ) は WPF のまま横に動き、追従の横の位置合わせも走る。
    /// (2) クリックの印は、そのクリックの移動で追従が起きなくても次のアイドルで消え、あとの同じ項目への追従の横の位置合わせを止めない。
    /// </summary>
    public static void CheckStaleMarks(SceneContext context, TreeNodeViewModel node, string label)
    {
        var tree = TreeView(context);
        var sv = tree.Scroller!;
        var item = Container(context, node);
        var probe = Math.Round(sv.ScrollableWidth / 3);
        try
        {
            // (1) 押した印を立て、ボタンはもう離れている (ツリーの外で離した) と答えさせる
            tree.MouseButtonsPressedOverride = () => false;
            tree.PressPointerForHarness();
            Isolation.Check(!tree.IsPointerHeld, $"{label}: ツリーの外で離したあと、押している扱いが残らない (IsPointerHeld {tree.IsPointerHeld})");
            sv.ScrollToHorizontalOffset(probe);
            Ui.Pump();
            var before = sv.HorizontalOffset;
            item.BringIntoView();
            Ui.Pump();
            Isolation.Check(Math.Abs(sv.HorizontalOffset - before) > 0.5,
                $"{label}: そのあとの印なしの BringIntoView は WPF のまま横に動く (縦だけにされない: {before:0.##} → {sv.HorizontalOffset:0.##})");
            var ran = Refollow(context, probe);
            var last = tree.LastFollowHorizontal;
            Isolation.Check(ran && last is { } l && Math.Abs(sv.HorizontalOffset - l.Target) < 0.01,
                $"{label}: そのあとの追従で横の位置合わせが走る (走った {ran}、横 {sv.HorizontalOffset:0.##}、式 {(last is { } l2 ? l2.Target.ToString("0.##") : "なし")})");
        }
        finally
        {
            tree.MouseButtonsPressedOverride = null;
        }

        // (2) クリックの印だけを付け (移動しない = 追従は起きない)、アイドルを過ぎてから同じ項目へ追従させる
        tree.NoteClickedForHarness(node);
        Ui.WaitFor(100);
        Isolation.Check(tree.ClickedNode is null, $"{label}: 追従の起きなかったクリックの印は次のアイドルで消える ({(tree.ClickedNode is null ? "消えた" : "残っている")})");
        var ran2 = Refollow(context, probe);
        var last2 = tree.LastFollowHorizontal;
        var barX = ran2 ? ViewportX(context, Part<Border>(Container(context, node), "Bar")) : double.NaN;
        Isolation.Check(ran2 && last2 is { } m && Math.Abs(sv.HorizontalOffset - m.Target) < 0.01 && barX >= 0 && barX <= 16,
            $"{label}: あとの同じ項目への追従で横の位置合わせが走り、縦棒は表示域の中 (走った {ran2}、横 {sv.HorizontalOffset:0.##}、縦棒の左端 {barX:0.##})");
    }

    /// <summary>行の部位: 高さ、帯 (角丸 5、字下げの位置から右の端まで)、縦棒 (3 × 14・角丸 2・Accent・帯の 2 内側・縦の中央)、山形 (10・Text3・向き)。</summary>
    public static void CheckRowParts(SceneContext context, ListBoxItem item, string label, bool selected, double rowHeight = 28)
    {
        var header = Part<Grid>(item, "Header");
        var strip = Part<Border>(item, "Strip");
        var bar = Part<Border>(item, "Bar");
        var stripAt = strip.TransformToAncestor(item).Transform(new Point(0, 0));
        // 平らな一覧: 行の器は一覧の左端から右の端まで。帯は行の字下げ (深さ × 14) から右の端まで
        var indent = ((TreeNodeViewModel)item.DataContext).Depth * 14.0;
        Isolation.Check(Math.Abs(header.ActualHeight - rowHeight) < 0.01 && Math.Abs(strip.ActualHeight - rowHeight) < 0.01 && strip.CornerRadius == new CornerRadius(5)
                && Math.Abs(stripAt.X - indent) < 0.01 && Math.Abs(stripAt.X + strip.ActualWidth - item.ActualWidth) < 0.01,
            $"{label}: 行の高さ {rowHeight} ({header.ActualHeight:0.##})・帯は角丸 5 ({strip.CornerRadius.TopLeft})・字下げの位置 {indent} から右の端まで (x {stripAt.X:0.##}、右端 {stripAt.X + strip.ActualWidth:0.##} / 行 {item.ActualWidth:0.##})");
        // 行の器の高さ = 行の高さ (どの行も同じ高さ = 行の位置は番号 × 高さ。final F6 の「見出しの高さ = 行の高さ」の代わり)。名前は縦の中央
        var labelBlock = Label(item);
        var labelMid = labelBlock.TransformToAncestor(header).Transform(new Point(0, labelBlock.ActualHeight / 2)).Y;
        Isolation.Check(Math.Abs(item.ActualHeight - rowHeight) < 0.01 && Math.Abs(labelMid - rowHeight / 2) < 0.51,
            $"{label}: 行の器の高さは行の高さ {rowHeight} ({item.ActualHeight:0.##})、名前は縦の中央 (中心 {labelMid:0.##})");
        if (selected)
        {
            var b = bar.TransformToAncestor(header).Transform(new Point(0, 0));
            Isolation.Check(bar.Visibility == Visibility.Visible && Math.Abs(bar.ActualWidth - 3) < 0.01 && Math.Abs(bar.ActualHeight - 14) < 0.01
                    && bar.CornerRadius == new CornerRadius(2) && Is(bar.Background, "Tnd.Accent") && Math.Abs(b.X - 2) < 0.01 && Math.Abs(b.Y + 7 - rowHeight / 2) < 0.01,
                $"{label}: 縦棒 3 × 14 ({bar.ActualWidth:0.##} × {bar.ActualHeight:0.##})・角丸 2・Accent・帯の左から 2 ({b.X:0.##})・縦の中央 (上 {b.Y:0.##})");
        }
        else
        {
            Isolation.Check(bar.Visibility != Visibility.Visible, $"{label}: 縦棒なし ({bar.Visibility})");
        }
    }

    /// <summary>山形 (展開の印): ToggleButton、10・Text3、開いていれば 90 度、閉じていれば 0 度、子が無ければ隠れる。</summary>
    public static void CheckChevron(ListBoxItem item, string label, bool? expanded)
    {
        var toggle = Part<ToggleButton>(item, "Expander");
        if (expanded is null)
        {
            Isolation.Check(toggle.Visibility != Visibility.Visible, $"{label}: 子の無い項目は山形を出さない ({toggle.Visibility})");
            return;
        }
        var chevron = (TextBlock)toggle.Template.FindName("Chevron", toggle);
        var angle = chevron.RenderTransform is RotateTransform r ? r.Angle : double.NaN;
        Isolation.Check(toggle.Visibility == Visibility.Visible && toggle.IsChecked == expanded && chevron.FontSize == 10 && Is(chevron.Foreground, "Tnd.Text3")
                && Math.Abs(angle - (expanded.Value ? 90 : 0)) < 0.01 && chevron.Text == char.ConvertFromUtf32(0xE76C),
            $"{label}: 山形は ToggleButton・10・Text3・{(expanded.Value ? "開いて 90 度" : "閉じて 0 度")} (大きさ {chevron.FontSize}、{Describe(chevron.Foreground)}、角度 {angle})");
    }

    /// <summary>子の行は親の行より 14 右から始まる (帯の左端どうし)。</summary>
    public static void CheckIndent(SceneContext context, ListBoxItem parent, ListBoxItem child, string label)
    {
        var px = ViewportX(context, Part<Border>(parent, "Strip"));
        var cx = ViewportX(context, Part<Border>(child, "Strip"));
        Isolation.Check(Math.Abs(cx - px - 14) < 0.01, $"{label}: 字下げ 14 (親の帯 {px:0.##}、子の帯 {cx:0.##})");
    }

    public static void CheckLabel(ListBoxItem item, string key, string label)
    {
        var text = Label(item);
        Isolation.Check(Is(text.Foreground, key), $"{label}: 名前は {key} ({Describe(text.Foreground)})");
    }

    /// <summary>切り替え: 高さ 26 の 2 分割、選んだ側だけ Surface (もう一方は地のまま)。</summary>
    public static void CheckSwitch(SceneContext context, bool treeSelected)
    {
        var w = context.Window;
        var sw = (Border)w.FindName("SideSwitch")!;
        var tree = (RadioButton)w.FindName("TreeSegment")!;
        var fav = (RadioButton)w.FindName("FavoritesSegment")!;
        Border Seg(RadioButton r) => (Border)r.Template.FindName("Seg", r);
        var on = treeSelected ? tree : fav;
        var off = treeSelected ? fav : tree;
        Isolation.Check(Math.Abs(sw.ActualHeight - 26) < 0.01 && Math.Abs(tree.ActualWidth - fav.ActualWidth) < 0.01
                && on.IsChecked == true && Is(Seg(on).Background, "Tnd.Surface") && IsTransparent(Seg(off).Background) && IsTransparent(sw.Background),
            $"切り替え: 高さ 26 ({sw.ActualHeight:0.##})・2 分割 ({tree.ActualWidth:0.##} / {fav.ActualWidth:0.##})・選んだ側 ({on.Content}) だけ Surface " +
            $"({Describe(Seg(on).Background)} / {Describe(Seg(off).Background)}、地 {Describe(sw.Background)})");
        var root = Root(context);
        var at = Offset(sw, root);
        var side = (FrameworkElement)w.FindName("SidePane")!;
        var sideAt = Offset(side, root);
        Isolation.Check(Math.Abs(at.X - sideAt.X - 8) < 0.01 && Math.Abs(at.Y - sideAt.Y - 8) < 0.01 && Math.Abs(side.ActualWidth - 256) < 0.01
                && Is(((Panel)side).Background, "Tnd.Base"),
            $"サイドバー: 幅 256 ({side.ActualWidth:0.##})・地 Base・内側の余白 8 (切り替えの位置 {at.X - sideAt.X:0.##}, {at.Y - sideAt.Y:0.##})");
    }

    public static BitmapSource Render(SceneContext context) =>
        Ui.RenderWindowContent(context.Window, VisualTreeHelper.GetDpi(context.Window).DpiScaleX);

    /// <summary>サイドバーの上 (切り替えを含む 120) と下 (ツリーの追従は選んだ行を下端に出す。300) を 2 倍で書く。</summary>
    public static void ShootSidebar(SceneContext context)
    {
        var side = (FrameworkElement)context.Window.FindName("SidePane")!;
        var at = Offset(side, Root(context));
        context.ShootRegion(new Rect(at.X, at.Y, side.ActualWidth + 8, 120), 2, "side-top");
        context.ShootRegion(new Rect(at.X, at.Y + side.ActualHeight - 300, side.ActualWidth + 8, 300), 2, "side-bottom");
    }

    /// <summary>場面の終わり: 左ペインをお気に入りに戻し、アクティブなタブを確認用のフォルダーへ戻す。</summary>
    public static void Restore(SceneContext context)
    {
        var main = context.Main;
        context.Window.SetSideMode("Favorites");
        if (main.ActivePane?.ActiveTab is { } tab && !string.Equals(tab.IntendedPath, context.Fixture.Root, StringComparison.OrdinalIgnoreCase))
        {
            main.Service.Navigate(tab.Model, context.Fixture.Root);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
        }
        Ui.WaitFor(200);
    }
}
