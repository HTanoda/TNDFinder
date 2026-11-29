using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace TndFinder.App.Controls;

/// <summary>ツリーの行の深さ → 行の左の字下げ (深さ × <see cref="Step"/>。ui-refresh 設計 5.3 の 14 / 階層)。</summary>
public sealed class TreeIndentConverter : IValueConverter
{
    /// <summary>1 階層の字下げ。</summary>
    public const double Step = 14;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        new Thickness(value is int depth && depth > 0 ? depth * Step : 0, 0, 0, 0);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
