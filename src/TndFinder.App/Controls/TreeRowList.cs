using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TndFinder.Core.Settings;

namespace TndFinder.App.Controls;

/// <summary>
/// フォルダーツリーの行の一覧 (FolderTree の中の ListBox。feedback-3 H09)。どの行の器も同じ高さ <see cref="RowHeight"/> にする:
/// 器を用意するとき (測る前) に高さを入れる。テンプレートの中の結び付け (祖先をたどる Binding) で高さを決めると、作られた直後の 1 回目の測りで
/// まだ効いていないことがあり、仮想化のパネルがその行を低い高さで覚えて、まだ作っていない行の高さを平均で見積もるようになる
/// (見積もりが外れると、計算した位置へ動かしても行が出ない。開発機で 2183 行の平均が 26.15 になった)。
/// </summary>
public sealed class TreeRowList : ListBox
{
    public static readonly DependencyProperty RowHeightProperty = DependencyProperty.Register(
        nameof(RowHeight), typeof(double), typeof(TreeRowList), new FrameworkPropertyMetadata(ListSettings.NormalRowHeight, OnRowHeightChanged));

    /// <summary>行の高さ (標準 28、詰める 24)。</summary>
    public double RowHeight
    {
        get => (double)GetValue(RowHeightProperty);
        set => SetValue(RowHeightProperty, value);
    }

    /// <summary>
    /// 一覧 (ListBox) の Space / Enter での選択 (選ぶ・Ctrl で外す) は使わない (前の TreeView はこのキーで選択を変えなかった)。
    /// キーは処理済みにしないので、窓のほかの割り当てへそのまま流れる (Task 4 の 2 回目のレビュー L7)。ほかのキーは今までどおり。
    /// </summary>
    protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is System.Windows.Input.Key.Space or System.Windows.Input.Key.Enter)
        {
            return;
        }
        base.OnKeyDown(e);
    }

    protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
    {
        base.PrepareContainerForItemOverride(element, item);
        if (element is FrameworkElement row)
        {
            row.Height = RowHeight;
        }
    }

    /// <summary>
    /// 行の高さが変わった (「詰める」の切り替え): 作ってある器の高さを直し、一覧を作り直させる
    /// (パネルが覚えている前の高さの行を残さない。残ると、作っていない行の高さを前の高さで見積もる)。
    /// </summary>
    private static void OnRowHeightChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var list = (TreeRowList)d;
        var stack = new Stack<DependencyObject>();
        stack.Push(list);
        while (stack.Count > 0)
        {
            var o = stack.Pop();
            if (o is ListBoxItem row)
            {
                row.Height = list.RowHeight;
                continue;
            }
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
            {
                stack.Push(VisualTreeHelper.GetChild(o, i));
            }
        }
        list.Items.Refresh();
    }
}
