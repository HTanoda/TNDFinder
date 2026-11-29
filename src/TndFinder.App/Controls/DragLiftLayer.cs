using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using TndFinder.Core.Theme;

namespace TndFinder.App.Controls;

/// <summary>
/// タブのドラッグの「持ち上げる」表示の重ね層 (0.2.3 Task 11、設計書 5.3)。主窓の <c>RootGrid</c> の全体に重なる (OverlayLayer の直前)。
/// Popup や別の窓は使わない (H08・H10 の再発の種)。層も写しもヒット テストを取らないので、落ちる先の判定 (窓へのヒット テスト) は写しを素通りする。
/// 写しは、つかんだ要素の今の見た目を絵 (ビットマップ) に写した物で、元の要素とは切り離されている (元のタブを「枠だけ」にしても写しは変わらない)。
/// 動かすのは写しの <see cref="TranslateTransform"/> / <see cref="ScaleTransform"/> だけで、配置の計算 (Measure / Arrange) をやり直さない。
/// 子タブ (<see cref="TabStrip"/>) と親タブ (<see cref="Views.GroupBar"/>、Task 13) が使う。
/// </summary>
internal sealed class DragLiftLayer : Canvas
{
    private LiftCopy? _copy;
    private FrameworkElement? _source;
    private TranslateTransform? _move;
    private ScaleTransform? _scale;
    private Point _grab;
    private Point _start;
    // 離したあと、写しが消えるときに 1 回だけ呼ぶもの (Land・Settle・Return が預ける。途中で次の Begin・Clear が来たら、そこで呼ぶ)
    private Action? _pendingDone;
    // 離した (Land 以降): ポインターに付けない
    private bool _released;
    // 動きの時計が進まないときの保険のタイマー
    private System.Windows.Threading.DispatcherTimer? _safety;
    private int _generation;

    /// <summary>落ち着く動きの時間を過ぎても終わりが来ないときに、写しを消すまでの余裕 (ms)。</summary>
    private const int SafetySlackMs = 500;

    // 挿入位置の線 (0.2.3 最終の直し F1): 写しより後 (上) に描く。帯の線は帯の中にあり写しの下になるので、帯が線を出す・動かす・消すたびに、同じ所からこの層の線も出す・消す。
    // 層の子 (Children) ではなく、子の後ろに足した描画だけの物 (配置の計算に加わらず、当たりも取らず、動きも付けない)
    private readonly DropLineVisual _line = new();
    private object? _lineOwner;

    public DragLiftLayer()
    {
        IsHitTestVisible = false;
        Focusable = false;
        AddVisualChild(_line);
        // 窓を閉じた・層が外れた: 写しを消し、預かっている終わりを呼ぶ (つかんだタブを枠だけのまま残さない)
        Unloaded += (_, _) => Clear();
    }

    // 線は子 (写し) の後ろ: 描く順も当たりの順も写しより後
    protected override int VisualChildrenCount => base.VisualChildrenCount + 1;

    protected override Visual GetVisualChild(int index) => index == base.VisualChildrenCount ? _line : base.GetVisualChild(index);

    /// <summary>
    /// 挿入位置の線を、窓の左上基準の <paramref name="inWindow"/> に出す (動いたときも同じ入口)。<paramref name="owner"/> は線を出した帯 (<see cref="TabStrip"/> / <see cref="Views.GroupBar"/>)。
    /// 帯は自分の線を出す・動かす所からだけこれを呼ぶ。色は帯の線と同じ <c>Tnd.Accent</c> (いま当てている配色。ハイコントラストを含む)。
    /// </summary>
    internal void ShowDropLine(object owner, Rect inWindow)
    {
        if (Window.GetWindow(this) is not { } window || inWindow.IsEmpty || inWindow.Width <= 0 || inWindow.Height <= 0)
        {
            HideDropLine(owner);
            return;
        }
        _lineOwner = owner;
        var at = window.TranslatePoint(inWindow.TopLeft, this);
        using var dc = _line.RenderOpen();
        dc.DrawRectangle(TryFindResource(Services.ThemeService.AccentKey) as Brush, null, new Rect(at, inWindow.Size));
    }

    /// <summary>挿入位置の線を消す (<paramref name="owner"/> が出した線のときだけ。別の帯の線は消さない)。帯は自分の線を消す所からだけこれを呼ぶ。何度呼んでもよい。</summary>
    internal void HideDropLine(object owner)
    {
        if (ReferenceEquals(owner, _lineOwner))
        {
            HideDropLineNow();
        }
    }

    private void HideDropLineNow()
    {
        _lineOwner = null;
        // 中身を空にする (配置の計算は起きない)
        _line.RenderOpen().Close();
    }

    /// <summary>挿入位置の線が出ているか。確認用。</summary>
    internal bool IsDropLineShown => _lineOwner is not null && !_line.ContentBounds.IsEmpty;

    /// <summary>描いている線の枠 (窓の左上基準)。出ていなければ <see cref="Rect.Empty"/>。確認用。</summary>
    internal Rect DropLineBounds =>
        _line.ContentBounds is { IsEmpty: false } b && Window.GetWindow(this) is { } window
            ? new Rect(TranslatePoint(b.TopLeft, window), b.Size)
            : Rect.Empty;

    /// <summary>線の描画 (層の見た目の子の最後)。確認用 (描く順・当たりの主張)。</summary>
    internal Visual DropLine => _line;

    /// <summary>
    /// 動き (拡大と、離したあとに写しが動くこと) を出すか。既定は Windows の「アニメーション効果」(<see cref="SystemParameters.ClientAreaAnimation"/>)。
    /// オフなら拡大せず、<see cref="Settle"/> / <see cref="Return"/> は同期で写しを消して終わる (写しがポインターに付くのは操作そのものなので残す。設計書 5.3 の 6)。
    /// 確認用ハーネスが差し替える。
    /// </summary>
    internal static Func<bool> MotionEnabled { get; set; } = () => SystemParameters.ClientAreaAnimation;

    /// <summary>要素を含む窓の持ち上げの層 (無ければ null)。</summary>
    internal static DragLiftLayer? Find(DependencyObject inWindow) =>
        (inWindow as Window ?? Window.GetWindow(inWindow))?.FindName("LiftLayer") as DragLiftLayer;

    /// <summary>写しが出ている (つかんでいる間と、離したあとの動きの途中)。</summary>
    internal bool IsActive => _copy is not null;

    /// <summary>今の写し (確認用)。</summary>
    internal FrameworkElement? Copy => _copy;

    /// <summary>今の写しの元の要素 (確認用)。</summary>
    internal FrameworkElement? SourceElement => _copy is null ? null : _source;

    /// <summary>写しの見た目の枠 (拡大を含む。この層の座標)。写しが無ければ <see cref="Rect.Empty"/>。確認用。</summary>
    internal Rect CopyBounds
    {
        get
        {
            if (_copy is not { } copy || _move is null || _scale is null)
            {
                return Rect.Empty;
            }
            // 写しは (0, 0) に置き、拡大 (つかんだ点が中心) → 移動 の順に変形している (配置を待たずに今の変形の値から求める)
            var bounds = new Rect(0, 0, copy.Width, copy.Height);
            bounds.Transform(_scale.Value);
            bounds.Transform(_move.Value);
            return bounds;
        }
    }

    /// <summary>
    /// 写しを出す: <paramref name="source"/> の今の見た目を、同じ位置・同じ大きさで (動きありなら <see cref="DesignTokens.DragLiftScale"/> 倍、つかんだ点を中心に) 出す。
    /// <paramref name="grabInSource"/> は source の中のつかんだ点 (以後この点がポインターの下に来る)。前の写しが動いている途中なら、それを消して終わりを先に呼ぶ。
    /// </summary>
    internal void Begin(FrameworkElement source, Point grabInSource)
    {
        Clear();
        if (!IsAncestorOfSameWindow(source) || source.ActualWidth <= 0 || source.ActualHeight <= 0)
        {
            return;
        }
        var w = source.ActualWidth;
        var h = source.ActualHeight;
        _source = source;
        _grab = grabInSource;
        _start = source.TranslatePoint(new Point(0, 0), this);
        _generation++;

        // 写しの地はペインの面 (タブの地は半透明なので、一覧やほかの帯の上でも元と同じに見えるように)
        var copy = new LiftCopy(Snapshot(source, w, h), TryFindResource(Services.ThemeService.SurfaceKey) as Brush)
        {
            Width = w,
            Height = h,
            IsHitTestVisible = false,
        };
        RenderOptions.SetBitmapScalingMode(copy, BitmapScalingMode.HighQuality);
        // ハイコントラストでは影を付けない (いま当てている配色で決める。確認用ハーネスの切り替えにも従う)
        if (!Services.ThemeService.HighContrastInEffect)
        {
            // 影の色は DropShadowEffect の既定のまま: XAML・C# に色を書かず、トークンも足さない (設計書 5.3「新しい色は足さない」。Fluent の Popup の影と同じ)。
            // 効果は小さい写しだけに付ける (層や窓に付けると、大きな中間の面を描くことになる)
            copy.Effect = new DropShadowEffect
            {
                BlurRadius = DesignTokens.DragShadowBlur,
                ShadowDepth = DesignTokens.DragShadowDepth,
                Opacity = DesignTokens.DragShadowOpacity,
                Direction = DesignTokens.DragShadowDirection,
            };
        }
        var lift = MotionEnabled() ? DesignTokens.DragLiftScale : 1.0;
        _scale = new ScaleTransform(lift, lift, grabInSource.X, grabInSource.Y);
        _move = new TranslateTransform(_start.X, _start.Y);
        var transforms = new TransformGroup();
        transforms.Children.Add(_scale);
        transforms.Children.Add(_move);
        copy.RenderTransform = transforms;
        SetLeft(copy, 0);
        SetTop(copy, 0);
        _copy = copy;
        Children.Add(copy);
        // 線を付け直して、描画の木でも写しの後ろに置く (後から足した写しが線の手前に入ることがないように。写しを出すたびに 1 回)
        RemoveVisualChild(_line);
        AddVisualChild(_line);
    }

    /// <summary>写しをポインターに付ける (<paramref name="pointerInWindow"/> は窓の左上基準。つかんだ点のずれを保つ)。離したあと (<see cref="Land"/> 以降) は動かさない。</summary>
    internal void MoveTo(Point pointerInWindow)
    {
        if (_copy is null || _move is null || _released || Window.GetWindow(this) is not { } window)
        {
            return;
        }
        var p = window.TranslatePoint(pointerInWindow, this);
        _move.X = p.X - _grab.X;
        _move.Y = p.Y - _grab.Y;
    }

    /// <summary>
    /// 離した (落ちる先へ動かすのは後から <see cref="Settle"/>): 写しの終わりに呼ぶ <paramref name="done"/> を今すぐ預ける。以後ポインターには付かない。
    /// 預けた <paramref name="done"/> は、写しが消えるとき (落ち着いた・<see cref="Clear"/>・次の <see cref="Begin"/>・層が外れた) にちょうど 1 回呼ばれる。
    /// 写しが無ければすぐ呼ぶ。
    /// </summary>
    internal void Land(Action done)
    {
        if (_copy is null)
        {
            done();
            return;
        }
        _released = true;
        _pendingDone = _pendingDone is null ? done : _pendingDone + done;
    }

    /// <summary>
    /// 落ち着かせる: 写しを落ちる先 (<paramref name="topLeftInWindow"/>、窓の左上基準の、本物のタブの左上) へ動かし、拡大を戻して消してから <paramref name="done"/>
    /// (と、先に <see cref="Land"/> で預けた物)。動きなしなら同期で消して呼ぶ。写しが無ければすぐ <paramref name="done"/>。
    /// </summary>
    internal void Settle(Point topLeftInWindow, Action done)
    {
        if (_copy is null)
        {
            done();
            return;
        }
        Land(done);
        if (Window.GetWindow(this) is not { } window || !MotionEnabled())
        {
            Clear();
            return;
        }
        Animate(window.TranslatePoint(topLeftInWindow, this));
    }

    /// <summary>取りやめ: 写しを始めの位置へ戻して消してから <paramref name="done"/> (動きなしなら同期)。写しが無ければすぐ <paramref name="done"/>。</summary>
    internal void Return(Action done)
    {
        if (_copy is null)
        {
            done();
            return;
        }
        Land(done);
        if (!MotionEnabled())
        {
            Clear();
            return;
        }
        Animate(_start);
    }

    /// <summary>
    /// 取りやめ (戻る先を呼び出し側が決める。親タブの帯は流れるので、元の場所の今の位置か帯の端。0.2.3 Task 13): 写しを <paramref name="topLeftInWindow"/>
    /// (窓の左上基準) へ戻して消してから <paramref name="done"/>。ほかは <see cref="Return(Action)"/> と同じ。
    /// </summary>
    internal void Return(Point topLeftInWindow, Action done)
    {
        if (_copy is null)
        {
            done();
            return;
        }
        Land(done);
        if (Window.GetWindow(this) is not { } window || !MotionEnabled())
        {
            Clear();
            return;
        }
        Animate(window.TranslatePoint(topLeftInWindow, this));
    }

    /// <summary>写しをすぐ消し、預かっている終わり (<see cref="Land"/>・<see cref="Settle"/>・<see cref="Return"/> の done) を 1 回だけ呼ぶ。何度呼んでもよい。</summary>
    internal void Clear()
    {
        var pending = _pendingDone;
        _pendingDone = null;
        _released = false;
        _safety?.Stop();
        _safety = null;
        if (_lineOwner is not null)
        {
            HideDropLineNow();
        }
        if (_copy is not null)
        {
            StopAnimations();
            Children.Remove(_copy);
        }
        _copy = null;
        _target = null;
        _source = null;
        _move = null;
        _scale = null;
        pending?.Invoke();
    }

    /// <summary>今の写しの世代 (<see cref="Begin"/> のたびに増える。遅れて動きを始める呼び出し側が、写しが入れ替わっていないかを見る)。</summary>
    internal int Generation => _generation;

    /// <summary>今の写しが動いて向かっている左上 (この層の座標)。動いていなければ null。確認用 (落ち着く先・戻る先を場面が主張する)。</summary>
    internal Point? AnimationTarget => _copy is null ? null : _target;

    private Point? _target;

    private void Animate(Point to)
    {
        _target = to;
        if (_move is null || _scale is null)
        {
            Clear();
            return;
        }
        var generation = _generation;
        void Finish()
        {
            // 途中で次の Begin・Clear が来ていれば、終わりはもう呼んである
            if (generation == _generation && _copy is not null)
            {
                Clear();
            }
        }
        var duration = new Duration(TimeSpan.FromMilliseconds(DesignTokens.DragSettleMs));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        DoubleAnimation To(double from, double value) => new(from, value, duration) { EasingFunction = ease, FillBehavior = FillBehavior.HoldEnd };
        var x = To(_move.X, to.X);
        x.Completed += (_, _) => Finish();
        _move.BeginAnimation(TranslateTransform.XProperty, x);
        _move.BeginAnimation(TranslateTransform.YProperty, To(_move.Y, to.Y));
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, To(_scale.ScaleX, 1));
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, To(_scale.ScaleY, 1));
        // 保険: 描画が止まっていて (最小化など) 動きの時計が進まなくても、終わり (つかんだタブを枠だけから戻す) が来ないままにしない
        _safety?.Stop();
        _safety = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(DesignTokens.DragSettleMs + SafetySlackMs),
            System.Windows.Threading.DispatcherPriority.Background, (s, _) =>
            {
                ((System.Windows.Threading.DispatcherTimer)s!).Stop();
                Finish();
            }, Dispatcher);
    }

    private void StopAnimations()
    {
        _move?.BeginAnimation(TranslateTransform.XProperty, null);
        _move?.BeginAnimation(TranslateTransform.YProperty, null);
        _scale?.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _scale?.BeginAnimation(ScaleTransform.ScaleYProperty, null);
    }

    private bool IsAncestorOfSameWindow(FrameworkElement source) =>
        Window.GetWindow(source) is { } w && ReferenceEquals(w, Window.GetWindow(this)) && PresentationSource.FromVisual(source) is not null;

    /// <summary>
    /// 写し 1 つ: 角丸 6 の地 (ペインの面) の上に、写した絵を描くだけの要素。子を持たず、ヒット テストに決して当たらない
    /// (<see cref="VisualTreeHelper.HitTest(Visual, Point)"/> は IsHitTestVisible を見ない要素 (Image など) に当たるので、当たりの関数そのものを空にする)。
    /// </summary>
    private sealed class LiftCopy(BitmapSource picture, Brush? ground) : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc)
        {
            var box = new Rect(0, 0, Width, Height);
            if (ground is not null)
            {
                dc.DrawRoundedRectangle(ground, null, box, 6, 6);
            }
            dc.DrawImage(picture, box);
        }

        protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) => null;

        protected override GeometryHitTestResult? HitTestCore(GeometryHitTestParameters hitTestParameters) => null;
    }

    /// <summary>挿入位置の線の描画。当たりの関数を空にして、ヒット テストに決して当たらない (写しと同じ)。</summary>
    private sealed class DropLineVisual : DrawingVisual
    {
        protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) => null;

        protected override GeometryHitTestResult? HitTestCore(GeometryHitTestParameters hitTestParameters) => null;
    }

    /// <summary>要素の今の見た目を、窓の DPI のビットマップに写す (元の位置に依らず、要素の左上を原点に)。</summary>
    private static BitmapSource Snapshot(FrameworkElement source, double w, double h)
    {
        var dpi = VisualTreeHelper.GetDpi(source);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new VisualBrush(source) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, w, h));
        }
        var bmp = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(w * dpi.DpiScaleX)), Math.Max(1, (int)Math.Ceiling(h * dpi.DpiScaleY)),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }
}
