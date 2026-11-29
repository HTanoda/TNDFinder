using System.Windows;
using System.Windows.Controls;

namespace TndFinder.App.Controls;

/// <summary>
/// 親タブの並び (1 番目の子) と「+」(2 番目の子) を左から詰めて置き、右に <see cref="MinTrailingSpace"/> 以上の空きを必ず残す
/// (ui-refresh Task 3、設計書 5.1: タイトルバーでは、その空きが窓をつかむ所になる)。親タブの並びには「幅 − 「+」 − 空き」までしか渡さないので、
/// 入りきらないときは並びの側 (<see cref="TabRowPanel.SingleRow"/>) が名前を縮め、それでも入らなければ横に送る。
/// </summary>
public sealed class GroupBarLayout : Panel
{
    public static readonly DependencyProperty MinTrailingSpaceProperty = DependencyProperty.Register(
        nameof(MinTrailingSpace), typeof(double), typeof(GroupBarLayout),
        new FrameworkPropertyMetadata(96.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>「+」の右に必ず残す空き (DIP)。</summary>
    public double MinTrailingSpace
    {
        get => (double)GetValue(MinTrailingSpaceProperty);
        set => SetValue(MinTrailingSpaceProperty, value);
    }

    /// <summary>親タブの並びに渡す幅の上限 (最後の測定の値。確認用)。</summary>
    internal double TabsCap { get; private set; } = double.PositiveInfinity;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (InternalChildren.Count < 2)
        {
            return default;
        }
        UIElement tabs = InternalChildren[0], add = InternalChildren[1];
        add.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        TabsCap = double.IsPositiveInfinity(availableSize.Width)
            ? double.PositiveInfinity
            : Math.Max(0, availableSize.Width - add.DesiredSize.Width - MinTrailingSpace);
        tabs.Measure(new Size(TabsCap, availableSize.Height));
        var width = Math.Min(tabs.DesiredSize.Width, TabsCap) + add.DesiredSize.Width;
        return new Size(width, Math.Max(tabs.DesiredSize.Height, add.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (InternalChildren.Count < 2)
        {
            return finalSize;
        }
        UIElement tabs = InternalChildren[0], add = InternalChildren[1];
        var tabsWidth = Math.Min(tabs.DesiredSize.Width, TabsCap);
        tabs.Arrange(new Rect(0, 0, tabsWidth, finalSize.Height));
        add.Arrange(new Rect(tabsWidth, 0, add.DesiredSize.Width, finalSize.Height));
        return finalSize;
    }
}
