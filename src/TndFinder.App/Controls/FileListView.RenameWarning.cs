using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using TndFinder.App.ViewModels;
using TndFinder.Core.Paths;

namespace TndFinder.App.Controls;

/// <summary>
/// 名前の変更の欄で、ファイル名に使えない文字を止めて知らせる (0.2.5 の試用、2026-11-20。エクスプローラーと同じ動き)。
/// <list type="bullet">
/// <item>打った文字: 使えない 9 つの文字 (<see cref="ItemNameRules.IsForbiddenCharacter"/>) は欄に入れず、欄のそばに警告を出す。</item>
/// <item>貼り付け: 使えない文字を取り除いて貼り、取り除いたときは警告を出す (<see cref="ItemNameRules.CleanPasted"/>)。</item>
/// <item>Enter: それでも使えない名前が欄にあれば (<see cref="FileListViewModel.RenameProblem"/>)、確定せずに欄を開いたまま理由を出す
/// (<see cref="FileListView.HandleRenameKey"/>)。</item>
/// </list>
/// 決まりは <see cref="ItemNameRules"/> の 1 か所 (「＋」とツリーの「新しいフォルダー」の赤字、シェルへ渡す前の検査と同じ答え)。
/// <para>
/// 警告は一覧の中に描く (<c>RenameWarning</c>。Popup・ToolTip のような別の窓にしない)。当たり判定もフォーカスも持たない。
/// 消えるのは: 欄の文字が変わった、欄が見えなくなった (確定・取りやめ・行の使い回し)、一覧がスクロールした、表示が隠れた・つなぎ替わった、
/// <see cref="RenameWarningDuration"/> が過ぎた。
/// </para>
/// </summary>
public partial class FileListView
{
    /// <summary>警告を出しておく時間。</summary>
    internal static readonly TimeSpan RenameWarningDuration = TimeSpan.FromSeconds(6);

    /// <summary>欄と警告の間。</summary>
    internal const double RenameWarningGap = 2;

    private DispatcherTimer? _renameWarningTimer;

    // 警告を出している欄 (出していなければ null)。出している間だけ、欄の IsVisibleChanged を聞く
    private TextBox? _renameWarningBox;

    private void InitializeRenameWarning()
    {
        _renameWarningTimer = new DispatcherTimer(RenameWarningDuration, DispatcherPriority.Background, (_, _) => HideRenameWarning(), Dispatcher);
        _renameWarningTimer.Stop();
        // トンネルの出来事なので、欄 (TextBox) より先に一覧に届く。処理済みにすると、その文字は欄に入らない
        List.AddHandler(TextCompositionManager.PreviewTextInputEvent, new TextCompositionEventHandler(OnRenamePreviewTextInput));
        DataObject.AddPastingHandler(List, OnRenamePasting);
        List.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(OnRenameTextChanged), handledEventsToo: true);
        Unloaded += (_, _) => HideRenameWarning();
        // 一覧の大きさが変わった (窓・ペインの大きさの変更): 欄が動いても警告は付いて行かないので消す
        RenameWarningLayer.SizeChanged += (_, _) => HideRenameWarning();
    }

    /// <summary>名前の変更の欄に、使えない文字を打った: その文字 (日本語入力なら確定した文字列) を入れずに、警告を出す。</summary>
    private void OnRenamePreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (e.OriginalSource is TextBox { Name: "RenameBox" } box && ItemNameRules.ContainsForbiddenCharacter(e.Text))
        {
            e.Handled = true;
            ShowRenameWarning(box, ItemNameRules.ForbiddenCharacterMessage);
        }
    }

    /// <summary>
    /// 名前の変更の欄への貼り付け: 使えない文字を取り除いた文字に差し替える (残る文字が無ければ貼らない)。取り除いたときだけ警告を出す。
    /// 使えない文字が無い貼り付けには触れない (行の区切りの扱いは TextBox のまま)。
    /// </summary>
    private void OnRenamePasting(object sender, DataObjectPastingEventArgs e)
    {
        if (e.OriginalSource is not TextBox { Name: "RenameBox" } box
            || e.IsDragDrop
            || !e.SourceDataObject.GetDataPresent(DataFormats.UnicodeText, autoConvert: true)
            || e.SourceDataObject.GetData(DataFormats.UnicodeText, autoConvert: true) is not string pasted)
        {
            return;
        }
        var (text, removed) = ItemNameRules.CleanPasted(pasted);
        if (!removed)
        {
            return;
        }
        if (text.Length == 0)
        {
            e.CancelCommand();
        }
        else
        {
            e.DataObject = new DataObject(DataFormats.UnicodeText, text);
        }
        // 貼り付けそのものは、この出来事から戻ったあとに行われて欄の文字を変える (文字が変わると警告は消える: OnRenameTextChanged)。警告はそのあとに出す。
        // 待つ間に表示がつなぎ替わった・欄が別の項目に使い回された (どちらも編集中でありうる) ら出さない
        var item = box.DataContext as FileItemViewModel;
        var generation = _showGeneration;
        Dispatcher.InvokeAsync(() =>
        {
            if (generation == _showGeneration && box.IsVisible && item is { IsEditing: true } && ReferenceEquals(box.DataContext, item))
            {
                ShowRenameWarning(box, ItemNameRules.ForbiddenCharacterMessage);
            }
        }, DispatcherPriority.Input);
    }

    /// <summary>警告を出している欄の文字が変わった (続けて打った・消した): 警告を消す。</summary>
    private void OnRenameTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_renameWarningBox is not null && ReferenceEquals(e.OriginalSource, _renameWarningBox))
        {
            HideRenameWarning();
        }
    }

    /// <summary>
    /// <paramref name="box"/> (名前の変更の欄) のそばに <paramref name="message"/> を出す。欄の下、左端をそろえる。下に入らなければ欄の上
    /// (<see cref="PlaceRenameWarning"/>)。もう出ていれば、文と場所を入れ替えて時間を数え直す。
    /// </summary>
    private void ShowRenameWarning(TextBox box, string message)
    {
        var layer = RenameWarningLayer.RenderSize;
        if (!box.IsVisible || !box.IsDescendantOf(this) || !RenameWarningLayer.IsVisible || layer.Width <= 0 || layer.Height <= 0)
        {
            return;
        }
        if (!ReferenceEquals(_renameWarningBox, box))
        {
            HideRenameWarning();
            _renameWarningBox = box;
            box.IsVisibleChanged += OnRenameWarningBoxVisibleChanged;
        }
        RenameWarningText.Text = message;
        RenameWarning.Visibility = Visibility.Visible;
        // 幅は一覧の幅まで (狭いペインでは文を折り返す。MaxWidth の 320 より広くはならない)
        RenameWarning.Measure(new Size(layer.Width, double.PositiveInfinity));
        var spot = PlaceRenameWarning(
            new Rect(box.TranslatePoint(new Point(0, 0), RenameWarningLayer), box.RenderSize),
            RenameWarning.DesiredSize,
            layer);
        Canvas.SetLeft(RenameWarning, spot.X);
        Canvas.SetTop(RenameWarning, spot.Y);
        _renameWarningTimer?.Stop();
        _renameWarningTimer?.Start();
    }

    /// <summary>
    /// 警告の左上 (一覧の中の座標)。欄の下に <see cref="RenameWarningGap"/> だけ空けて、左端を欄にそろえる。下が一覧からはみ出すなら欄の上。
    /// 上にも入らなければ (とても低い一覧)、一覧の下端に合わせる (欄に重なっても、理由が見えるほうを選ぶ。それでも入らなければ上端から)。
    /// 左右は一覧の中に収める (収まらない幅なら左端から)。
    /// </summary>
    internal static Point PlaceRenameWarning(Rect box, Size warning, Size layer)
    {
        var top = box.Bottom + RenameWarningGap;
        if (top + warning.Height > layer.Height)
        {
            var above = box.Top - RenameWarningGap - warning.Height;
            top = above >= 0 ? above : Math.Max(0, layer.Height - warning.Height);
        }
        var left = Math.Max(0, Math.Min(box.Left, layer.Width - warning.Width));
        return new Point(left, top);
    }

    private void OnRenameWarningBoxVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false)
        {
            HideRenameWarning();
        }
    }

    /// <summary>警告を消す (出していなければ何もしない)。</summary>
    private void HideRenameWarning()
    {
        _renameWarningTimer?.Stop();
        if (_renameWarningBox is { } box)
        {
            box.IsVisibleChanged -= OnRenameWarningBoxVisibleChanged;
            _renameWarningBox = null;
        }
        RenameWarning.Visibility = Visibility.Collapsed;
    }
}
