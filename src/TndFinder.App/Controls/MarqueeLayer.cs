using System.Windows;
using System.Windows.Media;

namespace TndFinder.App.Controls;

/// <summary>
/// ファイル一覧の矩形選択の矩形を描く層 (ui-refresh Task 10、設計書 5.10)。一覧の Grid に重ね、当たり判定を持たない
/// (<c>IsHitTestVisible="False"</c>。AllowDrop も立てない)。<see cref="BorderBrush"/> の 1 px の枠と、<see cref="Brush"/> を不透明度 0.2 で塗った中。
/// 描く範囲は一覧の表示域 (列見出しの下、スクロールバーの内側) に切る。座標はこの層の座標 (<see cref="FileListView"/> が渡す)。
/// 色は DynamicResource で引く: 塗りは <c>Tnd.Accent</c> (ハイコントラストでは Highlight)、枠は <c>Tnd.MarqueeBorder</c>
/// (ふだんは Accent、ハイコントラストでは HighlightText。選択行の Highlight の上でも見えるように)。
/// </summary>
public sealed class MarqueeLayer : FrameworkElement
{
    /// <summary>中の塗りの不透明度。</summary>
    internal const double FillOpacity = 0.2;

    public static readonly DependencyProperty BrushProperty = DependencyProperty.Register(
        nameof(Brush), typeof(Brush), typeof(MarqueeLayer), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BorderBrushProperty = DependencyProperty.Register(
        nameof(BorderBrush), typeof(Brush), typeof(MarqueeLayer), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private Rect? _rect;
    private Rect _clip;

    /// <summary>塗りの色 (XAML で <c>{DynamicResource Tnd.Accent}</c>)。</summary>
    public Brush? Brush
    {
        get => (Brush?)GetValue(BrushProperty);
        set => SetValue(BrushProperty, value);
    }

    /// <summary>枠の色 (XAML で <c>{DynamicResource Tnd.MarqueeBorder}</c>)。</summary>
    public Brush? BorderBrush
    {
        get => (Brush?)GetValue(BorderBrushProperty);
        set => SetValue(BorderBrushProperty, value);
    }

    /// <summary>今描いている矩形 (この層の座標。描いていなければ null)。確認用ハーネスが位置を主張する。</summary>
    internal Rect? Shown => _rect;

    /// <summary>今の切り取りの範囲 (この層の座標の表示域)。</summary>
    internal Rect ShownClip => _clip;

    /// <summary>矩形 <paramref name="rect"/> を、<paramref name="clip"/> (表示域) の中だけ描く。</summary>
    internal void Show(Rect rect, Rect clip)
    {
        if (_rect == rect && _clip == clip)
        {
            return;
        }
        _rect = rect;
        _clip = clip;
        InvalidateVisual();
    }

    internal void Hide()
    {
        if (_rect is null)
        {
            return;
        }
        _rect = null;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_rect is not { } r || Brush is not { } brush || _clip.IsEmpty || _clip.Width <= 0 || _clip.Height <= 0)
        {
            return;
        }
        dc.PushClip(new RectangleGeometry(_clip));
        dc.PushOpacity(FillOpacity);
        dc.DrawRectangle(brush, null, r);
        dc.Pop();
        // 1 px の枠を画素に合わせる (枠の線の中心を縁から 0.5 内側に置き、ガイドラインで画素の境目にそろえる)
        var pen = new Pen(BorderBrush ?? brush, 1);
        pen.Freeze();
        var inner = new Rect(r.X + 0.5, r.Y + 0.5, Math.Max(0, r.Width - 1), Math.Max(0, r.Height - 1));
        var guidelines = new GuidelineSet(new[] { r.Left, r.Right }, new[] { r.Top, r.Bottom });
        guidelines.Freeze();
        dc.PushGuidelineSet(guidelines);
        dc.DrawRectangle(null, pen, inner);
        dc.Pop();
        dc.Pop();
    }
}
