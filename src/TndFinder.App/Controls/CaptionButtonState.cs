using System.Windows;

namespace TndFinder.App.Controls;

/// <summary>
/// 自前のタイトルバーの操作ボタン (最小化・最大化・閉じる) の見た目の状態。ボタンの上ではマウスが非クライアント領域
/// (WM_NCHITTEST が HTMINBUTTON / HTMAXBUTTON / HTCLOSE) なので WPF の IsMouseOver / IsPressed が立たない。
/// 窓のメッセージの処理 (<c>MainWindow</c>) がこの 2 つを入れ、テンプレートのトリガーが背景を変える。
/// </summary>
public static class CaptionButtonState
{
    public static readonly DependencyProperty IsHotProperty = DependencyProperty.RegisterAttached(
        "IsHot", typeof(bool), typeof(CaptionButtonState), new FrameworkPropertyMetadata(false));

    public static readonly DependencyProperty IsPressedProperty = DependencyProperty.RegisterAttached(
        "IsPressed", typeof(bool), typeof(CaptionButtonState), new FrameworkPropertyMetadata(false));

    /// <summary>
    /// 窓がアクティブでない (<see cref="Window.IsActive"/> が false)。タイトルバーに置くと子へ受け継がれ、アプリの名前と操作ボタンの印が Text1 から Text2 になる (Task U-C。前は Text3)
    /// (親タブは変えない)。<c>MainWindow</c> が Activated / Deactivated で入れる。
    /// </summary>
    public static readonly DependencyProperty IsWindowInactiveProperty = DependencyProperty.RegisterAttached(
        "IsWindowInactive", typeof(bool), typeof(CaptionButtonState),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetIsWindowInactive(DependencyObject d) => (bool)d.GetValue(IsWindowInactiveProperty);

    public static void SetIsWindowInactive(DependencyObject d, bool value) => d.SetValue(IsWindowInactiveProperty, value);

    public static bool GetIsHot(DependencyObject d) => (bool)d.GetValue(IsHotProperty);

    public static void SetIsHot(DependencyObject d, bool value) => d.SetValue(IsHotProperty, value);

    public static bool GetIsPressed(DependencyObject d) => (bool)d.GetValue(IsPressedProperty);

    public static void SetIsPressed(DependencyObject d, bool value) => d.SetValue(IsPressedProperty, value);
}
