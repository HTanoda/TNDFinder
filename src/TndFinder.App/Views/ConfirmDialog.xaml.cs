using System.Globalization;
using System.Windows;
using System.Windows.Input;
using TndFinder.App.Services;

namespace TndFinder.App.Views;

/// <summary>
/// テーマに合った確認と知らせの小さなモーダル (設計 5.12)。中身は <see cref="ConfirmRequest"/> から作る。
/// Enter で実行 (<c>IsDefault</c>)、Esc でキャンセル (<c>IsCancel</c>)。最初のフォーカスは実行する側 (Delete → Enter の手の動きを変えない)。
/// 出すのは <see cref="WindowDialogs"/> だけ (ShowDialog)。確認用ハーネスは窓を出さずに中身だけを画像にする。
/// </summary>
public partial class ConfirmDialog : Window
{
    public ConfirmDialog(ConfirmRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        InitializeComponent();
        Title = request.Title;
        MessageText.Text = request.Message;
        WarningMark.Visibility = request.IsWarning ? Visibility.Visible : Visibility.Collapsed;
        if (request.Folder is { Length: > 0 } folder)
        {
            // 削除の確認だけ (Task 5 F2): 対象の入っているフォルダー。幅が決まったら、末尾が見える形に省く (OnFolderTextSizeChanged)
            _folder = folder;
            FolderText.Text = FolderPrefix + folder;
            FolderText.Visibility = Visibility.Visible;
        }

        if (request.Item is { } item)
        {
            ItemPanel.Visibility = Visibility.Visible;
            ItemIcon.Source = item.Icon;
            ItemIcon.Visibility = item.Icon is null ? Visibility.Collapsed : Visibility.Visible;
            ItemName.Text = item.Name;
            // 長い名前は末尾を「…」にして、全体はツールチップで見せる
            ItemName.ToolTip = item.Name;
            SetDetail(ItemType, item.TypeText);
            SetDetail(ItemSize, item.SizeText);
            SetDetail(ItemModified, item.ModifiedText);
        }
        else if (request.Names.Count > 0)
        {
            NamesPanel.Visibility = Visibility.Visible;
            NamesList.ItemsSource = request.Names;
            if (request.MoreCount > 0)
            {
                MoreText.Text = string.Create(CultureInfo.InvariantCulture, $"ほか {request.MoreCount} 個");
                MoreText.Visibility = Visibility.Visible;
            }
        }

        if (request.Note is { Length: > 0 } note)
        {
            NoteText.Text = note;
            NoteText.Visibility = Visibility.Visible;
        }

        ActionButton.Content = request.ActionLabel;
        if (request.CancelLabel is { } cancel)
        {
            CancelButton.Content = cancel;
        }
        else
        {
            // 知らせ: ボタンは 1 つ。押しても Esc でも閉じるだけ (DialogResult は使わない。IsCancel と組み合わせると結果が上書きされうる)
            _isNotice = true;
            CancelButton.Visibility = Visibility.Collapsed;
            PreviewKeyDown += OnNoticeKeyDown;
        }

        // 最初のフォーカスの宣言 (窓がアクティブになったときに WPF がここへキーボードのフォーカスを置く)。ここではキーボードのフォーカスは動かさない
        FocusManager.SetFocusedElement(this, ActionButton);
    }

    /// <summary>対象の入っているフォルダーの行の頭 (Task 5 F2)。</summary>
    internal const string FolderPrefix = "場所: ";

    private string? _folder;

    /// <summary>
    /// フォルダーの行の幅が決まった・変わった (修正 T8): 収まらなければ、頭を「…\」にして末尾の区切りの単位で残す (<see cref="TndFinder.Core.Layout.PathTail"/>)。
    /// 省いたときだけ全文をツールチップに出す。
    /// </summary>
    private void OnFolderTextSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_folder is not { } folder || FolderText.ActualWidth <= 0)
        {
            return;
        }
        var width = FolderText.ActualWidth;
        var typeface = new System.Windows.Media.Typeface(FolderText.FontFamily, FolderText.FontStyle, FolderText.FontWeight, FolderText.FontStretch);
        var dip = System.Windows.Media.VisualTreeHelper.GetDpi(FolderText).PixelsPerDip;
        bool Fits(string candidate) =>
            new System.Windows.Media.FormattedText(FolderPrefix + candidate, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface,
                FolderText.FontSize, FolderText.Foreground, dip).WidthIncludingTrailingWhitespace <= width;
        var shown = TndFinder.Core.Layout.PathTail.Fit(folder, Fits);
        FolderText.Text = FolderPrefix + shown;
        FolderText.ToolTip = ReferenceEquals(shown, folder) || shown == folder ? null : folder;
    }

    /// <summary>最初にフォーカスを置くと宣言した要素 (確認用)。</summary>
    internal IInputElement? InitialFocusTarget => FocusManager.GetFocusedElement(this);

    private static void SetDetail(System.Windows.Controls.TextBlock block, string text)
    {
        block.Text = text;
        block.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private readonly bool _isNotice;

    /// <summary>知らせの形 (ボタン 1 つ。確認用)。</summary>
    internal bool IsNotice => _isNotice;

    private void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (_isNotice)
        {
            Close();
            return;
        }
        DialogResult = true;
    }

    private void OnNoticeKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }
}
