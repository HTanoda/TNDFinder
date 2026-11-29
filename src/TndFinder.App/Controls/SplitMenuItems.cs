using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using TndFinder.App.ViewModels;
using TndFinder.Shell;

namespace TndFinder.App.Controls;

/// <summary>
/// 親タブの右クリックの「分割(_S)」の項目 (<see cref="GroupViewModel.SplitMenuItems"/>) を WPF のメニューに渡す形にする (0.2.3 J08、設計書 3.6)。
/// 12 種類の <see cref="LayoutChoice"/> はそのまま (GroupBar.xaml のスタイルで見出し・印・Command を束縛する)、末尾の行 (<see cref="CustomMenuItem"/>) は
/// ツールバーのメニューと同じ <see cref="MenuBuilder.ToMenuItem"/> で写す (行の中身を決めるのは <see cref="GroupViewModel.BuildHiddenPaneRows"/> の 1 か所)。
/// </summary>
public sealed class SplitMenuItemsConverter : IValueConverter
{
    public static IReadOnlyList<object> Build(IEnumerable<object>? items) =>
        items?.Select(i => i is CustomMenuItem c ? MenuBuilder.ToMenuItem(c) : i).ToList() ?? (IReadOnlyList<object>)Array.Empty<object>();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Build(value as IEnumerable<object>);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// 「分割(_S)」の項目の入れ物のスタイル: <see cref="LayoutChoice"/> の入れ物にだけ <see cref="ChoiceStyle"/> を当てる。
/// 写した行 (MenuItem・Separator) は自分が入れ物なので当てない (MenuItem 用のスタイルを Separator に当てると WPF が例外にする)。
/// </summary>
public sealed class LayoutChoiceStyleSelector : StyleSelector
{
    public Style? ChoiceStyle { get; set; }

    public override Style? SelectStyle(object item, DependencyObject container) => item is LayoutChoice ? ChoiceStyle : null;
}
