using System.Windows;
using System.Windows.Media;

namespace TndFinder.App.Controls;

/// <summary>
/// 一覧の行の見た目 (ui-refresh 設計 5.8) を行のテンプレートとセルのテンプレートの間で受け渡す、受け継がれる添付プロパティ。
/// <para>
/// 行のテンプレート (<c>RowTemplate</c> / <c>TileItemTemplate</c>) が状態 (選択・ペインがアクティブか) に応じて 3 つの文字の色
/// (<see cref="NameBrushProperty"/> = 名前、<see cref="DetailBrushProperty"/> = 日時・種類・サイズ、<see cref="FadedBrushProperty"/> = 沈める項目の名前) を
/// 行の根に置き、セルの TextBlock は自分に受け継がれた値を引く。ハイコントラストの選択行では 3 つとも HighlightText になる
/// (<see cref="Services.ThemeService.SelectedRowTextKey"/>)。
/// </para>
/// </summary>
public static class ListRow
{
    /// <summary>
    /// この一覧のペインがアクティブか (<see cref="ViewModels.PaneViewModel.IsActive"/>。PaneView が FileListView に束縛する)。
    /// 行に受け継がれ、選択行の見た目 (アクティブ: AccentTint + 縦棒 / 非アクティブ: Subtle) を分ける。
    /// </summary>
    public static readonly DependencyProperty IsPaneActiveProperty = DependencyProperty.RegisterAttached(
        "IsPaneActive", typeof(bool), typeof(ListRow), new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.Inherits));

    /// <summary>
    /// ホバーの見た目を立てる (確認用ハーネス専用。製品では立てない)。本物のマウスを使わずにホバーの行を画像にするため。
    /// </summary>
    public static readonly DependencyProperty ShowHoverProperty = DependencyProperty.RegisterAttached(
        "ShowHover", typeof(bool), typeof(ListRow), new FrameworkPropertyMetadata(false));

    public static readonly DependencyProperty NameBrushProperty = DependencyProperty.RegisterAttached(
        "NameBrush", typeof(Brush), typeof(ListRow), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));

    public static readonly DependencyProperty DetailBrushProperty = DependencyProperty.RegisterAttached(
        "DetailBrush", typeof(Brush), typeof(ListRow), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));

    public static readonly DependencyProperty FadedBrushProperty = DependencyProperty.RegisterAttached(
        "FadedBrush", typeof(Brush), typeof(ListRow), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetIsPaneActive(DependencyObject d) => (bool)d.GetValue(IsPaneActiveProperty);

    public static void SetIsPaneActive(DependencyObject d, bool value) => d.SetValue(IsPaneActiveProperty, value);

    public static bool GetShowHover(DependencyObject d) => (bool)d.GetValue(ShowHoverProperty);

    public static void SetShowHover(DependencyObject d, bool value) => d.SetValue(ShowHoverProperty, value);

    public static Brush? GetNameBrush(DependencyObject d) => (Brush?)d.GetValue(NameBrushProperty);

    public static void SetNameBrush(DependencyObject d, Brush? value) => d.SetValue(NameBrushProperty, value);

    public static Brush? GetDetailBrush(DependencyObject d) => (Brush?)d.GetValue(DetailBrushProperty);

    public static void SetDetailBrush(DependencyObject d, Brush? value) => d.SetValue(DetailBrushProperty, value);

    public static Brush? GetFadedBrush(DependencyObject d) => (Brush?)d.GetValue(FadedBrushProperty);

    public static void SetFadedBrush(DependencyObject d, Brush? value) => d.SetValue(FadedBrushProperty, value);
}
