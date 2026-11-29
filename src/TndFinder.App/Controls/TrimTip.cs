using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TndFinder.Core.Layout;
using TndFinder.Core.Logging;

namespace TndFinder.App.Controls;

/// <summary>
/// 添付プロパティ <see cref="EnabledProperty"/> (ui-refresh Task 11、設計書 5.11): TextBlock の文字が省略 (…) されているか切れているときだけ、
/// ホバーでその全文をツールチップに出す。収まっているときは何も出ない。
/// <para>
/// 一覧の行は再利用される (仮想化の Recycling) ので、「切れているか」は覚えずに、ツールチップが開く直前 (<c>ToolTipOpening</c>) の
/// 現在の <c>Text</c> と大きさから決める。ツールチップの中身もそのとき入れ直すので、前の項目の文字が出ることはない。
/// <c>ToolTipOpening</c> を受けるには要素の <c>ToolTip</c> が null でない必要があるため、有効にしたときに全要素で共有の 1 つの値
/// (<see cref="Placeholder"/>) を置いておき、開く回だけ中身に差し替える (要素ごとに ToolTip を作らない)。
/// </para>
/// <para>見た目と出るまでの時間は Fluent の既定のまま。長い名前でも画面より広くならないよう、文字は <see cref="MaxTipWidth"/> で折り返す。</para>
/// </summary>
public static class TrimTip
{
    public const double MaxTipWidth = 480;

    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(TrimTip), new PropertyMetadata(false, OnEnabledChanged));

    public static bool GetEnabled(DependencyObject d) => (bool)d.GetValue(EnabledProperty);

    public static void SetEnabled(DependencyObject d, bool value) => d.SetValue(EnabledProperty, value);

    private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock text)
        {
            return;
        }
        text.ToolTipOpening -= OnToolTipOpening;
        text.ToolTipClosing -= OnToolTipClosing;
        if ((bool)e.NewValue)
        {
            text.ToolTip ??= Placeholder;
            text.ToolTipOpening += OnToolTipOpening;
            text.ToolTipClosing += OnToolTipClosing;
        }
        else if (ReferenceEquals(text.ToolTip, Placeholder))
        {
            text.ClearValue(FrameworkElement.ToolTipProperty);
        }
    }

    /// <summary>
    /// 閉じている間の <c>ToolTip</c> の値: すべての要素で同じ 1 つ (final F7。要素ごとに ToolTip を作ると、仮想化しないアイコン表示の大きなフォルダーで
    /// 数万個になる)。null でなければ <c>ToolTipOpening</c> が来る。開く直前に、その回の中身 (今の全文) へ差し替え、閉じるときに戻す。
    /// 中身が見えることはない (切れていなければ開く前に止める)。
    /// </summary>
    internal static readonly object Placeholder = new ClosedTip();

    private static void OnToolTipOpening(object sender, ToolTipEventArgs e)
    {
        if (sender is not TextBlock text)
        {
            return;
        }
        if (!TryPrepare(text, out _))
        {
            e.Handled = true;
        }
    }

    private static void OnToolTipClosing(object sender, ToolTipEventArgs e)
    {
        if (sender is TextBlock text)
        {
            Restore(text);
        }
    }

    /// <summary>
    /// <c>ToolTipOpening</c> の中身そのもの。切れていれば、この回のツールチップの中身として今の全文 (<see cref="MaxTipWidth"/> で折り返す) を
    /// 要素の <c>ToolTip</c> に入れて true (WPF は開く出来事のあとで値を読み直す)。そうでなければ共有の <see cref="Placeholder"/> に戻して false
    /// (呼び出し側はツールチップを開かない)。
    /// </summary>
    internal static bool TryPrepare(TextBlock text, out string content)
    {
        using var scope = UiScope.Enter(UiScopes.TrimTip);
        content = string.Empty;
        if (string.IsNullOrEmpty(text.Text) || !IsClipped(text))
        {
            Restore(text);
            return false;
        }
        content = text.Text;
        text.ToolTip = new TextBlock { Text = content, TextWrapping = TextWrapping.Wrap, MaxWidth = MaxTipWidth };
        return true;
    }

    /// <summary><c>ToolTipClosing</c>: その回の中身を捨て、共有の <see cref="Placeholder"/> に戻す (有効なときだけ)。</summary>
    internal static void Restore(TextBlock text)
    {
        if (GetEnabled(text) && !ReferenceEquals(text.ToolTip, Placeholder))
        {
            text.ToolTip = Placeholder;
        }
    }

    /// <summary><see cref="Placeholder"/> の型 (文字にすると空。万一表示されても何も出ない)。</summary>
    private sealed class ClosedTip
    {
        public override string ToString() => string.Empty;
    }

    /// <summary>
    /// 文字が置き場所からはみ出しているか。折り返さない TextBlock は文字の幅 &gt; 実際の幅、折り返す TextBlock は同じ幅で高さを
    /// 制限せずに測った高さ &gt; 実際の高さ (どちらも 0.5 DIP の許容、<see cref="TextFit"/>)。
    /// </summary>
    internal static bool IsClipped(TextBlock text)
    {
        if (string.IsNullOrEmpty(text.Text))
        {
            return false;
        }
        if (text.TextWrapping == TextWrapping.NoWrap)
        {
            return TextFit.IsClipped(MeasureWidth(text), text.ActualWidth) || IsCutByParent(text);
        }
        if (text.ActualWidth <= 0)
        {
            return false;
        }
        var formatted = Format(text);
        formatted.MaxTextWidth = text.ActualWidth;
        return TextFit.IsClipped(formatted.Height, text.ActualHeight);
    }

    /// <summary>
    /// TextBlock 自身は文字の全幅で配置されているが、置き場所 (親) の外へはみ出して切られている。列の幅いっぱいに収まらない、省略の無い右寄せの
    /// セル (サイズの列) がこれになる: 親 (列の幅のセル) は狭いのに、子は必要な幅で配置されるので ActualWidth だけ見ても切れが分からない。
    /// </summary>
    private static bool IsCutByParent(TextBlock text)
    {
        if (VisualTreeHelper.GetParent(text) is not FrameworkElement parent || !text.IsDescendantOf(parent))
        {
            return false;
        }
        var left = text.TransformToAncestor(parent).Transform(new Point(0, 0)).X;
        return left < -0.5 || left + text.ActualWidth > parent.ActualWidth + 0.5;
    }

    /// <summary>折り返さずに 1 行で描いたときの文字の幅 (列の幅で切られる前の長さ)。名前の文字の判定 (FileListView.NameTextWidth) と共通。</summary>
    internal static double MeasureWidth(TextBlock text) =>
        string.IsNullOrEmpty(text.Text) ? 0 : Format(text).WidthIncludingTrailingWhitespace;

    private static FormattedText Format(TextBlock text) => new(
        text.Text,
        CultureInfo.CurrentUICulture,
        text.FlowDirection,
        new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch),
        text.FontSize,
        Brushes.Black,
        VisualTreeHelper.GetDpi(text).PixelsPerDip);
}
