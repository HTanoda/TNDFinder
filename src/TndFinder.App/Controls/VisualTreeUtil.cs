using System.Windows;
using System.Windows.Media;

namespace TndFinder.App.Controls;

/// <summary>見た目の木をたどる小さな道具 (一覧・ウインドウの当たり判定で共通に使う)。</summary>
internal static class VisualTreeUtil
{
    /// <summary>親 (Visual なら見た目の木、それ以外 (Run など) は論理の木)。</summary>
    public static DependencyObject? ParentOf(DependencyObject d) =>
        d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);

    /// <summary><paramref name="d"/> 自身かその祖先に <typeparamref name="T"/> があるか。</summary>
    public static bool IsInside<T>(DependencyObject d)
        where T : DependencyObject
    {
        for (var x = d; x is not null; x = ParentOf(x))
        {
            if (x is T)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>見た目の木で <paramref name="root"/> の下にある最初の <typeparamref name="T"/> (深さ優先)。無ければ null。</summary>
    public static T? FindDescendant<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if ((child as T ?? FindDescendant<T>(child)) is { } found)
            {
                return found;
            }
        }
        return null;
    }
}
