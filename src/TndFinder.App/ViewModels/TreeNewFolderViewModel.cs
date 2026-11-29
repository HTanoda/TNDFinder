using CommunityToolkit.Mvvm.ComponentModel;
using TndFinder.Core.Paths;
using TndFinder.Shell;

namespace TndFinder.App.ViewModels;

/// <summary>
/// ツリーの右クリックの「新しいフォルダー…」の名前の欄 (0.2.4 設計 5.2、K02)。開くたびに FolderTree が 1 つ作り、閉じたら捨てる。
/// 名前の規則と文は、アドレスの行の「＋」(<see cref="NewItemViewModel"/>) と同じ物を使う (<see cref="ItemNameRules"/> と、その定数)。
/// 作るのは <see cref="TreeViewModel.CreateFolderAsync"/> (右クリックした行のフォルダーの中。タブとツリーの選択は動かさない)。
/// </summary>
public sealed partial class TreeNewFolderViewModel : ObservableObject
{
    private readonly TreeViewModel _tree;

    [ObservableProperty]
    private string _name = NewItemViewModel.DefaultFolderName;

    /// <summary>入力欄の下の赤字 (使えない名前の理由・作れなかった)。null なら出さない。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    /// <summary>作成中 (「OK」は押せない。Enter は無視)。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool _isBusy;

    public TreeNewFolderViewModel(TreeViewModel tree, TreeNodeViewModel node)
    {
        _tree = tree;
        Node = node;
    }

    /// <summary>右クリックした行 (作る先のフォルダー)。</summary>
    public TreeNodeViewModel Node { get; }

    /// <summary>閉じた (どの経路でも 1 回だけ)。FolderTree が重ね層から外す。</summary>
    public event EventHandler? Closed;

    /// <summary>まだ閉じていない。</summary>
    public bool IsOpen { get; private set; } = true;

    /// <summary>確定で閉じた (作れた・シェルの確認で取りやめた)。FolderTree はこのときだけツリーへフォーカスを戻す (Esc・キャンセルと同じ)。</summary>
    public bool Finished { get; private set; }

    public bool HasError => Error is not null;

    /// <summary>作成中でない (「OK」を押せる)。</summary>
    public bool IsIdle => !IsBusy;

    /// <summary>入力欄で最初に選ぶ長さ (フォルダーなので名前の全体)。</summary>
    public int SelectionLength => Name.Length;

    partial void OnNameChanged(string value) => Error = ItemNameRules.Validate(value);

    /// <summary>Esc・「キャンセル」・フォーカスが外れた・重ね層が閉じた。</summary>
    public void Close()
    {
        if (!IsOpen)
        {
            return;
        }
        IsOpen = false;
        Closed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Enter・「OK」。使えない名前・作成中は何もしない (false。理由は欄の下)。作れない行 (切断・特別な場所) は「このフォルダーでは作成できません」。
    /// 作れたら閉じて true。シェルの確認で取りやめたら、アドレスの行の「＋」と同じく赤字なしで閉じる (false)。結果を確かめられなかったときは
    /// 「作成の結果を確認できませんでした。…」、失敗は「作成できませんでした。…」を出して開いたまま (false)。
    /// </summary>
    public async Task<bool> CommitAsync()
    {
        if (IsBusy || !IsOpen)
        {
            return false;
        }
        if (ItemNameRules.Validate(Name) is { } reason)
        {
            Error = reason;
            return false;
        }
        if (!_tree.CanCreateFolderIn(Node))
        {
            Error = NewItemViewModel.CannotCreateMessage;
            return false;
        }
        IsBusy = true;
        ShellOpOutcome outcome;
        try
        {
            outcome = await _tree.CreateFolderAsync(Node, Name).ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;
        }
        switch (outcome)
        {
            case ShellOpOutcome.Done:
                Finished = true;
                Close();
                return true;
            case ShellOpOutcome.Cancelled:
                // 失敗ではないので赤字は出さない (「＋」と同じ)
                Finished = true;
                Close();
                return false;
            case ShellOpOutcome.Unconfirmed:
                // できたかどうかは分からない: 失敗とは別の文 (ツリーと一覧の読み直しは CreateFolderAsync が始めてある。待たない)
                Error = NewItemViewModel.UnconfirmedMessage;
                return false;
            default:
                Error = NewItemViewModel.FailedMessage;
                return false;
        }
    }
}
