using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using TndFinder.App.ViewModels;

namespace TndFinder.App.Controls;

/// <summary>
/// 「ポイントして選択し、シングルクリックで開く」(設定 <c>list.singleClickOpens</c>。エクスプローラーのフォルダー オプションと同じ動き)。
/// オンのとき: 項目の上でマウスを止めると選ぶ (Ctrl で足す・外す、Shift で範囲)。修飾キーなしの 1 回の左クリックを離したときに開く。
/// 項目の上では、名前に下線を引いて手のカーソルにする。ゆっくり 2 回目のクリックでの名前の変更は効かない (1 回目で開くため)。
/// 「項目の上」は、矩形選択が始まらない所 (<see cref="StartsMarqueeAt"/> が偽) = ダブルクリックで上へ移る設定の「何も無い所」の裏。
/// </summary>
public partial class FileListView
{
    private DispatcherTimer _hoverTimer = null!;

    // マウスの下の項目 (設定がオンで、項目の上のときだけ)、下線を引いた文字、Shift の範囲の起点
    private FileItemViewModel? _hoverItem;
    private TextBlock? _hoverText;
    private FileItemViewModel? _hoverAnchor;

    // 離したときに開く項目 (設定がオンで、修飾キーなしの 1 回目の押下が項目の上だったときだけ)。_deferredSelect と同じ所で消す
    private FileItemViewModel? _openOnRelease;

    private bool SingleClickOpens => _vm?.Main.Settings.List.SingleClickOpens == true;

    /// <summary>コンストラクターから。止めてから選ぶまでの時間は Windows の値 (SPI_GETMOUSEHOVERTIME。既定 400 ms)。</summary>
    private void InitializeSingleClick()
    {
        _hoverTimer = new DispatcherTimer(SystemParameters.MouseHoverTime, DispatcherPriority.Input, OnHoverTimer, Dispatcher);
        _hoverTimer.Stop();
        List.MouseLeave += (_, _) => SetHover(null);
        Unloaded += (_, _) => SetHover(null);
    }

    /// <summary>押した項目を、離したときに開くか (PressLeft から、押した項目が決まったあとに)。</summary>
    private void ArmOpenOnRelease(DependencyObject? source, Point at, int clickCount, ModifierKeys mods) =>
        _openOnRelease = SingleClickOpens && clickCount == 1 && mods == ModifierKeys.None
            && _pressItem is { IsEditing: false } && !StartsMarqueeAt(source, at)
            ? _pressItem
            : null;

    /// <summary>離した (ReleaseLeft から)。押した項目の上で、動かさずに離したなら開く。</summary>
    private void OpenOnRelease(Point at)
    {
        var item = _openOnRelease;
        _openOnRelease = null;
        if (item is null || _dragging || _marquee is not null || _vm is not { } vm
            || !ReferenceEquals(ItemAt(List.InputHitTest(at) as DependencyObject), item))
        {
            return;
        }
        _ = vm.OpenAsync(item);
    }

    /// <summary>ボタンを押さずに一覧の上を動いた (PreviewMouseMove から。確認用ハーネスも呼ぶ)。マウスの下の項目を控え、替わったら止まるのを待ち直す。</summary>
    internal void HoverAt(DependencyObject? source, Point at)
    {
        var item = SingleClickOpens && _marquee is null && ItemAt(source) is { IsEditing: false } over && !StartsMarqueeAt(source, at) ? over : null;
        SetHover(item);
    }

    private void SetHover(FileItemViewModel? item)
    {
        if (ReferenceEquals(item, _hoverItem))
        {
            return;
        }
        _hoverItem = item;
        _hoverTimer.Stop();
        _hoverText?.ClearValue(TextBlock.TextDecorationsProperty);
        // 名前の文字は、表示形式ごとのテンプレートの中の、項目の名前を出している文字
        _hoverText = item is not null && ContainerOf(item) is { } row ? FindDescendant<TextBlock>(row, t => t.Text == item.Name) : null;
        if (_hoverText is not null)
        {
            _hoverText.TextDecorations = TextDecorations.Underline;
        }
        List.Cursor = item is null ? null : Cursors.Hand;
        if (item is not null)
        {
            _hoverTimer.Start();
        }
    }

    private void OnHoverTimer(object? sender, EventArgs e)
    {
        _hoverTimer.Stop();
        // 前面でない窓の上を通っただけ・ボタンを押している間は選ばない
        if (_hoverItem is { } item && Window.GetWindow(this) is { IsActive: true } && Mouse.LeftButton != MouseButtonState.Pressed
            && Mouse.RightButton != MouseButtonState.Pressed)
        {
            HoverSelect(item, Keyboard.Modifiers);
        }
    }

    /// <summary>
    /// 項目の上で止まった (タイマーから。確認用ハーネスも呼ぶ)。修飾キーなし: その項目だけを選ぶ。Ctrl: 選択に足す・外す。
    /// Shift: 起点 (最後にポイントで選んだ項目。無ければ今の選択の先頭) からその項目までを選ぶ (Ctrl+Shift なら今の選択に足す)。
    /// </summary>
    internal void HoverSelect(FileItemViewModel item, ModifierKeys mods)
    {
        if (!SingleClickOpens || _marquee is not null || _vm is not { } vm || !ReferenceEquals(List.ItemsSource, vm.Rows)
            || !List.Items.Contains(item) || vm.Items.Any(i => i.IsEditing))
        {
            return;
        }
        var ctrl = (mods & ModifierKeys.Control) != 0;
        if ((mods & ModifierKeys.Shift) != 0)
        {
            var anchor = _hoverAnchor is { } a && List.Items.Contains(a) ? a : List.SelectedItem as FileItemViewModel ?? item;
            var from = List.Items.IndexOf(anchor);
            var to = List.Items.IndexOf(item);
            var range = new List<FileItemViewModel>();
            for (var i = Math.Min(from, to); i <= Math.Max(from, to); i++)
            {
                if (List.Items[i] is FileItemViewModel f)
                {
                    range.Add(f);
                }
            }
            SelectItems(range, add: ctrl);
        }
        else if (ctrl)
        {
            if (List.SelectedItems.Contains(item))
            {
                List.SelectedItems.Remove(item);
            }
            else
            {
                List.SelectedItems.Add(item);
            }
            _hoverAnchor = item;
        }
        else
        {
            _hoverAnchor = item;
            if (List.SelectedItems.Count == 1 && ReferenceEquals(List.SelectedItems[0], item))
            {
                return;
            }
            List.SelectedItems.Clear();
            List.SelectedItem = item;
        }
        // 矢印キーが選んだ項目から続くように、一覧にフォーカスが在るときだけ、行へ移す (ほかの欄からは奪わない)
        if (List.IsKeyboardFocusWithin && ContainerOf(item) is { } row && !FocusSeam.Redirect("list-hover", row))
        {
            row.Focus();
        }
    }
}
