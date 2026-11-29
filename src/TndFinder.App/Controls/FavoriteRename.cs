using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using TndFinder.App.ViewModels;

namespace TndFinder.App.Controls;

/// <summary>
/// お気に入りのその場の名前の変更 (お気に入りバーと左ペインのリストで共通)。項目 (<see cref="FavoriteItemViewModel"/>) は
/// 両方の画面で同じインスタンスなので、名前の変更を始めた画面 (<see cref="FavoriteItemViewModel.RenameOwner"/>) だけが
/// 入力欄を出し、フォーカスを取り、フォーカスが外れたときに確定する。持ち主でない画面は名前を出したまま
/// (以前は両方が入力欄を出してフォーカスを奪い合い、先の画面の LostKeyboardFocus で打つ前に確定していた。Task 20d 修正ラウンド 1)。
/// </summary>
internal static class FavoriteRename
{
    /// <summary>この画面で名前を変えている最中か。</summary>
    public static bool IsEditingIn(FavoriteItemViewModel item, object owner) =>
        item.IsRenaming && ReferenceEquals(item.RenameOwner, owner);

    /// <summary>入力欄が出た: 表示が確定してからフォーカスし、全体を選ぶ (同じ描画パスでは Focus が効かない)。</summary>
    public static void OnBoxVisibleChanged(object sender)
    {
        if (sender is TextBox box && box.IsVisible)
        {
            box.Dispatcher.BeginInvoke(() =>
            {
                if (box.IsVisible)
                {
                    if (!FocusSeam.Redirect("favorite-rename", box))
                    {
                        box.Focus();
                    }
                    box.SelectAll();
                }
            });
        }
    }

    /// <summary>Enter = 確定、Esc = 取り消し。</summary>
    public static void OnBoxKeyDown(FavoritesViewModel? vm, object sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: FavoriteItemViewModel item } || vm is null)
        {
            return;
        }
        switch (e.Key)
        {
            case Key.Enter:
                vm.CommitRename(item);
                e.Handled = true;
                break;
            case Key.Escape:
                vm.CancelRename(item);
                e.Handled = true;
                break;
        }
    }

    /// <summary>フォーカスが外れた: この画面が持ち主のときだけ確定する。</summary>
    public static void OnBoxLostFocus(FavoritesViewModel? vm, object owner, object sender)
    {
        if (sender is TextBox { DataContext: FavoriteItemViewModel item } && vm is not null && IsEditingIn(item, owner))
        {
            vm.CommitRename(item);
        }
    }
}

/// <summary>
/// [IsRenaming, RenameOwner, この画面] → この画面で名前を変えているか。対象が Visibility なら Visible / Collapsed、それ以外は bool。
/// </summary>
public sealed class RenameOwnerConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        var editing = values.Length == 3 && values[0] is true && values[1] is not null && ReferenceEquals(values[1], values[2]);
        return targetType == typeof(Visibility) ? (editing ? Visibility.Visible : Visibility.Collapsed) : editing;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
