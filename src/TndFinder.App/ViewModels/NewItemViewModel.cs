using CommunityToolkit.Mvvm.ComponentModel;
using TndFinder.Core.Paths;
using TndFinder.Shell;

namespace TndFinder.App.ViewModels;

/// <summary>
/// ペイン行の「+」の Popup (新しいフォルダー / ファイル)。<see cref="BreadcrumbViewModel"/> が 1 つ持つ (タブごと)。
/// 名前の規則は <see cref="ItemNameRules"/> (打つたびに理由を出し、使えない名前では作らない)。作るのは一覧の
/// <see cref="FileListViewModel.CreateItemAsync"/> (STA ワーカー)。UI スレッドはファイルに触れない。
/// </summary>
public sealed partial class NewItemViewModel : ObservableObject
{
    public const string DefaultFolderName = "新しいフォルダー";
    public const string DefaultFileName = "新しいテキスト ドキュメント.txt";
    public const string CannotCreateMessage = "このフォルダーでは作成できません";
    public const string FailedMessage = "作成できませんでした。詳細はログを確認してください";

    /// <summary>シェルは成功を返したが、できた項目を受け取れなかった (Task 5 F8)。失敗とは言わない (できているかもしれない。もう一度押すと 2 つできうる)。</summary>
    public const string UnconfirmedMessage = "作成の結果を確認できませんでした。一覧を更新して確かめてください";

    private readonly BreadcrumbViewModel _owner;

    /// <summary>開いたときの一覧のフォルダー (確定のときに比べる。feedback-3 Task 2 の修正 S3)。</summary>
    private string? _openedIn;

    [ObservableProperty]
    private bool _isOpen;

    /// <summary>フォルダーを作るか (既定)。false はファイル。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFile))]
    private bool _isFolder = true;

    [ObservableProperty]
    private string _name = DefaultFolderName;

    /// <summary>入力欄の下の赤字 (使えない名前の理由・作れなかった)。null なら出さない。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    /// <summary>作成中 (「+」と「OK」は押せない。Enter は無視)。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool _isBusy;

    public NewItemViewModel(BreadcrumbViewModel owner)
    {
        _owner = owner;
    }

    /// <summary>開いた・種類を変えて既定の名前に戻した: View が入力欄にフォーカスし、名前の部分 (拡張子の手前) を選ぶ。</summary>
    public event EventHandler? NameReset;

    /// <summary>作れて閉じた (View が一覧にフォーカスを戻す。新しい項目の選択は一覧の読み直しが行う)。</summary>
    public event EventHandler? Created;

    /// <summary>シェルの確認で利用者が取りやめて閉じた (Esc と同じ扱い。View が一覧にフォーカスを戻す。赤字は出さない)。</summary>
    public event EventHandler? Cancelled;

    public bool IsFile
    {
        get => !IsFolder;
        set => IsFolder = !value;
    }

    public bool HasError => Error is not null;

    /// <summary>作成中でない (Popup の「OK」を押せる)。</summary>
    public bool IsIdle => !IsBusy;

    /// <summary>入力欄で最初に選ぶ長さ: フォルダーは全体、ファイルは拡張子の手前まで。</summary>
    public int SelectionLength => IsFolder ? Name.Length : ItemNameRules.NamePartLength(Name);

    /// <summary>「+」を押した。フォルダー・既定の名前で開く。</summary>
    public void Open()
    {
        if (!_owner.CanCreate)
        {
            return;
        }
        IsFolder = true;
        SetName(DefaultFolderName);
        Error = null;
        _openedIn = _owner.List?.FolderParsingName;
        IsOpen = true;
        NameReset?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Esc・「キャンセル」・フォーカスが外れた。</summary>
    public void Close()
    {
        IsOpen = false;
        Error = null;
    }

    partial void OnIsFolderChanged(bool value)
    {
        // 既定の名前のまま (打っていない) なら、種類に合わせた既定の名前に替える。打った名前は残す
        var other = value ? DefaultFileName : DefaultFolderName;
        if (string.Equals(Name, other, StringComparison.Ordinal) || Name.Length == 0)
        {
            SetName(value ? DefaultFolderName : DefaultFileName);
        }
        if (IsOpen)
        {
            NameReset?.Invoke(this, EventArgs.Empty);
        }
    }

    partial void OnNameChanged(string value) => Error = ItemNameRules.Validate(value);

    private void SetName(string name)
    {
        Name = name;
        Error = ItemNameRules.Validate(name);
    }

    /// <summary>
    /// Enter・「OK」。使えない名前・作成中は何もしない (false)。作れない状態 (切断・PC など) は理由を出す。作れたら閉じて true、
    /// シェルの確認で取りやめたら Esc と同じく閉じる (赤字なし、false)、失敗は Popup に「作成できませんでした」を出して開いたまま (false)。
    /// 結果を確かめられなかった (Unconfirmed) ときは「作成の結果を確認できませんでした。…」を出して開いたまま (false。一覧は読み直してある。Task 5 F8)。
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
        if (_owner.List is not { CanModify: true } list)
        {
            Error = CannotCreateMessage;
            return false;
        }
        if (!TndFinder.Core.Paths.NewItemTarget.SameFolder(_openedIn, list.FolderParsingName))
        {
            // 開いたあとにタブが別のフォルダーへ移った (命令の前に閉じる経路から漏れた移動・見張りの知らせなど): 利用者が見ていない場所へは作らない。
            // 小窓を閉じて (何も作られなかったことが分かる)、取りやめと同じく一覧へ戻る
            _owner.Log?.Info("newitem", "「＋」を開いたあとにタブが別のフォルダーへ移ったため、作りませんでした");
            Close();
            Cancelled?.Invoke(this, EventArgs.Empty);
            return false;
        }
        IsBusy = true;
        ShellOpOutcome outcome;
        try
        {
            outcome = await list.CreateItemAsync(Name, IsFolder).ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;
        }
        switch (outcome)
        {
            case ShellOpOutcome.Done:
                Close();
                Created?.Invoke(this, EventArgs.Empty);
                return true;
            case ShellOpOutcome.Cancelled:
                // シェルの確認で利用者が取りやめた: 失敗ではないので赤字は出さない。Esc と同じく閉じて一覧へ戻る
                Close();
                Cancelled?.Invoke(this, EventArgs.Empty);
                return false;
            case ShellOpOutcome.Unconfirmed:
                // できたかどうかは分からない: 失敗とは別の文で、一覧で確かめてもらう (一覧の読み直しは CreateItemAsync が頼んである)
                Error = UnconfirmedMessage;
                return false;
            default:
                Error = FailedMessage;
                return false;
        }
    }
}
