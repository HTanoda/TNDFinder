using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using TndFinder.Shell;

namespace TndFinder.App.Controls;

/// <summary><see cref="CustomMenuItem"/> の並びから WPF の <see cref="ContextMenu"/> を作る (ツールバーのメニュー・お気に入りの右クリック)。</summary>
internal static class MenuBuilder
{
    /// <summary><paramref name="target"/> の下 (左端をそろえる) に開くメニュー。</summary>
    public static ContextMenu Below(UIElement target, IReadOnlyList<CustomMenuItem> items) =>
        Build(target, items, PlacementMode.Bottom);

    /// <summary>マウスの位置に開くメニュー。</summary>
    public static ContextMenu AtMouse(UIElement target, IReadOnlyList<CustomMenuItem> items) =>
        Build(target, items, PlacementMode.MousePoint);

    private static ContextMenu Build(UIElement target, IReadOnlyList<CustomMenuItem> items, PlacementMode placement)
    {
        var menu = new ContextMenu { PlacementTarget = target, Placement = placement };
        foreach (var i in items)
        {
            menu.Items.Add(ToMenuItem(i));
        }
        return menu;
    }

    public static object ToMenuItem(CustomMenuItem item)
    {
        if (item.IsSeparator)
        {
            return new Separator();
        }
        // アクセスキー扱いを避ける (_ を表示する)
        // Enabled = false は灰色で出し、選べない (分割のメニューの「非表示のペイン: …」の知らせの行。0.2.3 J08)
        var mi = new MenuItem { Header = item.Text.Replace("_", "__", StringComparison.Ordinal), IsChecked = item.Checked, IsEnabled = item.Enabled };
        if (item.Children is { } children)
        {
            foreach (var c in children)
            {
                mi.Items.Add(ToMenuItem(c));
            }
        }
        else
        {
            mi.Click += (_, _) => item.Invoke();
        }
        return mi;
    }
}
