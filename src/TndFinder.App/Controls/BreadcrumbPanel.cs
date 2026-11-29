using System.Windows;
using System.Windows.Controls;
using TndFinder.Core.Layout;

namespace TndFinder.App.Controls;

/// <summary>
/// パンくずの並び。畳み方は <see cref="CrumbFold.Compute"/> が決める: 入らない先頭 (ルート) 側を隠し (<see cref="HiddenCount"/>)、
/// 末尾 3 個 (今の場所とその親 2 つ) は置く。3 個でも入らないときは、左端から (今の場所の手前まで) 割り当てた幅で測り直して
/// 省略記号で詰める (<see cref="ShrunkCount"/>。今の場所は詰めない)。親を詰めても今の場所が押し出されるほど狭いときは、親を畳んで今の場所を見せる
/// (今の場所だけで入らないときは今の場所を並べる幅で切り詰める)。
/// 隠したときは左に <see cref="OverflowWidth"/> の場所を空ける (そこに「…」ボタンが重なる。ボタンはこのパネルの外の同じセルにあるので、
/// ボタンの表示がこのパネルの幅を変えず、測り直しが往復しない)。
/// </summary>
public sealed class BreadcrumbPanel : Panel
{
    public static readonly DependencyProperty OverflowWidthProperty = DependencyProperty.Register(
        nameof(OverflowWidth), typeof(double), typeof(BreadcrumbPanel),
        new FrameworkPropertyMetadata(24.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    private CrumbFold? _fold;

    public BreadcrumbPanel()
    {
        ClipToBounds = true;
    }

    public double OverflowWidth
    {
        get => (double)GetValue(OverflowWidthProperty);
        set => SetValue(OverflowWidthProperty, value);
    }

    /// <summary>隠した先頭側の要素の数 (0 = すべて見えている)。</summary>
    public int HiddenCount { get; private set; }

    /// <summary>詰めた (省略記号で切り詰めた) 要素の数 (確認用。今の場所は数えない)。</summary>
    internal int ShrunkCount { get; private set; }

    /// <summary>HiddenCount が変わった (測ったあと)。</summary>
    public event EventHandler? HiddenCountChanged;

    protected override Size MeasureOverride(Size availableSize)
    {
        var widths = new double[InternalChildren.Count];
        var height = 0.0;
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var c = InternalChildren[i];
            c.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            widths[i] = c.DesiredSize.Width;
            height = Math.Max(height, c.DesiredSize.Height);
        }
        var available = double.IsInfinity(availableSize.Width) ? double.MaxValue : availableSize.Width;
        _fold = CrumbFold.Compute(widths, available, OverflowWidth);
        var hidden = _fold.HiddenCount;
        ShrunkCount = 0;
        for (var i = hidden; i < widths.Length; i++)
        {
            if (WidthOf(i, widths[i]) < widths[i])
            {
                ShrunkCount++;
                // 詰める要素は割り当てた幅で測り直す (テンプレートの TextTrimming が「…」で詰める)
                InternalChildren[i].Measure(new Size(WidthOf(i, widths[i]), availableSize.Height));
            }
        }
        if (hidden != HiddenCount)
        {
            HiddenCount = hidden;
            // 測っている最中に周りの表示 (« ボタン) を変えると入れ子の測り直しになるので、測り終えてから知らせる
            Dispatcher.BeginInvoke(() => HiddenCountChanged?.Invoke(this, EventArgs.Empty));
        }
        var used = hidden > 0 ? OverflowWidth : 0.0;
        for (var i = hidden; i < widths.Length; i++)
        {
            used += WidthOf(i, widths[i]);
        }
        return new Size(Math.Min(used, available), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var x = HiddenCount > 0 ? OverflowWidth : 0.0;
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var c = InternalChildren[i];
            if (i < HiddenCount)
            {
                // 隠す要素は見えない場所へ (ClipToBounds で描かれない)
                c.Arrange(new Rect(-100000, 0, c.DesiredSize.Width, finalSize.Height));
                continue;
            }
            var w = WidthOf(i, c.DesiredSize.Width);
            if (i == InternalChildren.Count - 1)
            {
                w = Math.Max(0, Math.Min(w, finalSize.Width - x));
            }
            c.Arrange(new Rect(x, 0, w, finalSize.Height));
            x += w;
        }
        return finalSize;
    }

    /// <summary>畳み方が割り当てた幅 (詰めた要素は希望の幅より狭い)。割り当ての外 (隠した要素・測り直しの途中) は希望の幅。</summary>
    private double WidthOf(int index, double desired)
    {
        var v = index - (_fold?.HiddenCount ?? 0);
        return _fold is { } f && v >= 0 && v < f.VisibleWidths.Count ? Math.Min(desired, f.VisibleWidths[v]) : desired;
    }
}
