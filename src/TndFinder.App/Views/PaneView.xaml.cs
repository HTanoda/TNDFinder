using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TndFinder.App.ViewModels;
using TndFinder.Core.Layout;

namespace TndFinder.App.Views;

/// <summary>
/// ペイン 1 つ。カード (角丸 8 px) の中に、上からタブの列 (TabStrip)・アドレス行 (BreadcrumbBar、アクティブなタブの Breadcrumb)・
/// 一覧 (FileListView、アクティブなタブの List)。アクティブかどうかはカードの縁の色だけで示す (薄くしない。ui-refresh Task 5)。
/// </summary>
public partial class PaneView : UserControl
{
    /// <summary>カードの外の角の半径 (PaneView.xaml の Card の CornerRadius と同じ)。</summary>
    private const double OuterRadius = 8;

    /// <summary>いまの DPI での縁 (外と内の輪の合計) の太さ (DIP)。</summary>
    private double _edge = 2;

    // 縁を合わせた DPI の倍率。まだなら NaN
    private double _appliedScale = double.NaN;

    public PaneView()
    {
        InitializeComponent();
        UpdateEdge();
        Loaded += (_, _) => UpdateEdge();
    }

    /// <summary>カードの縁 (輪 2 つ) が、いまの DPI で何 DIP になるか (確認用)。</summary>
    internal double EdgeThickness => _edge;

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        // 別の DPI のモニターへ移った: 縁の太さを新しい DPI で決め直す (BorderThickness の変更で縁は測り直される)
        UpdateEdge();
    }

    /// <summary>
    /// カードの縁 (外と内の輪) の太さを、いまの DPI のデバイス ピクセルの整数で決める (<see cref="CardEdgeMath.EdgePx"/>:
    /// 全体は 100 % 2、125 % 2、150 % 3、175 % 4 デバイス px。内の輪は 1 DIP を丸めた値)。非アクティブなペインでは外の輪が Base
    /// (見えない)・内の輪が Stroke、アクティブなペインでは両方が Accent。縁の太さは Border の丸めに任せず明示する。カードは
    /// UseLayoutRounding を使わず、位置は SnapsToDevicePixels で 1 回だけデバイス ピクセルにそろえる。
    /// 読み込み時と DPI の変更時に呼ぶ。同じ DPI では何もしない。
    /// </summary>
    private void UpdateEdge()
    {
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleY;
        if (scale == _appliedScale)
        {
            // Loaded は作ったときに来る (SplitGrid が表示を隠す・見せる・つなぎ替えるだけでは来ない)。同じ DPI なら何もしない (切り抜きを作り直さない)
            return;
        }
        _appliedScale = scale;
        var (outer, inner) = CardEdgeMath.EdgePx(scale);
        _edge = (outer + inner) / scale;
        Card.BorderThickness = new Thickness(outer / scale);
        CardEdge.BorderThickness = new Thickness(inner / scale);
        // WPF は Border の角の半径を線の中心で描く: 外の輪と内の輪の線の中心の間は (outer + inner) / 2 なので、内の輪の半径は
        // 外の半径からその分だけ小さくする (outer だけ引くと 150 % で角が約 0.2 デバイス px 重なる)
        CardEdge.CornerRadius = new CornerRadius(Math.Max(0, OuterRadius - (outer + inner) / (2 * scale)));
        if (CardContent.ActualWidth > 0)
        {
            ClipContent(new Size(CardContent.ActualWidth, CardContent.ActualHeight));
        }
    }

    /// <summary>
    /// 落ちる先の枠 (0.2.3 Task 12) が出た: 淡い地は、いま当てている配色がハイコントラストなら出さない (そこでは AccentTint が不透明の Window になり、一覧を覆うため。
    /// 枠の線 (Highlight) だけで示す)。出るたびに決めるので、配色の切り替えにも従う。
    /// </summary>
    private void OnDropTargetFrameVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            DropTargetWash.Visibility = Services.ThemeService.HighContrastInEffect ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    /// <summary>カードの中身 (四角い背景を描くパンくず・一覧) を角丸に切り抜く (角が縁の外へはみ出さないように)。</summary>
    private void OnCardContentSizeChanged(object sender, SizeChangedEventArgs e) => ClipContent(e.NewSize);

    private void ClipContent(Size size)
    {
        var inner = Math.Max(0, OuterRadius - _edge);
        var clip = new RectangleGeometry(new Rect(size), inner, inner);
        clip.Freeze();
        CardContent.Clip = clip;
    }

    /// <summary>アドレスの編集・絞り込み欄を抜けた: 一覧にフォーカスを戻す。</summary>
    private void OnBreadcrumbFocusListRequested(object? sender, EventArgs e) => FileList.FocusList();

    /// <summary>
    /// 「他 N ▾」の一覧を利用者が閉じた (行を選んだ・Esc・外側のクリック): キーボードを一覧へ戻す。選んだタブの選択とスクロールの位置は変えない
    /// (<see cref="FileListView.FocusForActivation"/>。<see cref="FileListView.FocusList"/> は選択が無いと先頭の行を選んで上端へ飛ぶ)。
    /// 一覧は選んだタブへ同期で切り替わっているが、そのタブの選択の戻しは Loaded で走るので、それより後 (同じ Loaded の後ろ) で行う。
    /// モーダルの確認 (ピン留めのタブを閉じる確認など) が開いている間は頼まない (確認の後ろの一覧へフォーカスを送らない)。
    /// </summary>
    private void OnTabStripFocusListRequested(object? sender, EventArgs e)
    {
        if (ComponentDispatcher.IsThreadModal)
        {
            return;
        }
        Dispatcher.InvokeAsync(() =>
        {
            if (!ComponentDispatcher.IsThreadModal)
            {
                FileList.FocusForActivation(null);
            }
        }, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// 窓が非アクティブの間に「他 N ▾」の一覧・「+」の小窓が閉じた (非アクティブ化・非アクティブの間の作成の知らせ。feedback-3 Task 2 の修正 S4):
    /// 窓の論理フォーカスだけを一覧へ (<see cref="FileListView.FocusForActivation"/> に窓を渡す。KeyBindingService.FocusActivePaneList と同じ形)。
    /// 本物のフォーカスは取らない (ほかのアプリの入力を奪わない)。戻ってきたときに、キーが一覧に効く。モーダルの確認の間は頼まない。
    /// </summary>
    private void OnFocusListLogicalRequested(object? sender, EventArgs e)
    {
        if (ComponentDispatcher.IsThreadModal || Window.GetWindow(this) is not { } window)
        {
            return;
        }
        FileList.FocusForActivation(window);
    }

    /// <summary>アドレス行の幅がこれ未満なら、絞り込み欄を短く (150) してプレースホルダーを「絞り込み」だけにする (設計書 5.7 の 520)。</summary>
    internal const double FilterNarrowBelow = 520;

    private void OnAddressRowSizeChanged(object sender, SizeChangedEventArgs e) => Filter.IsNarrow = e.NewSize.Width < FilterNarrowBelow;

    /// <summary>ペインのどこを押してもその瞬間にアクティブにする (中の操作は止めない)。</summary>
    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e) =>
        MouseDownCore(e.ChangedButton, e.OriginalSource as DependencyObject, e.GetPosition(TabBar.Surface));

    /// <summary>
    /// ペインの押下の中身 (<see cref="OnPreviewMouseDown"/>)。左ボタンでタブを切り替える押下 (<see cref="TabStrip.HitSwitchTab"/>) だけは、ここでペインをアクティブにしない:
    /// そのあとのタブバーの ActivateTab が親タブ・ペイン・タブをまとめて切り替える (ここで先にペインを切り替えると、行き先でない今のタブに「最後に使った時刻」が付く)。
    /// 確認用ハーネスは、マウスを動かさずに、ボタンと要素と点 (タブバーの Surface 基準) を渡してこれを呼ぶ。
    /// </summary>
    internal void MouseDownCore(MouseButton button, DependencyObject? source, Point inTabSurface)
    {
        if (DataContext is not PaneViewModel { IsActive: false } vm)
        {
            return;
        }
        if (button == MouseButton.Left && TabBar.HitSwitchTab(source, inTabSurface).Tab is not null)
        {
            return;
        }
        vm.ActivateCommand.Execute(null);
    }
}
