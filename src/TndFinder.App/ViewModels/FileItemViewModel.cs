using System.Globalization;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using TndFinder.Core.Listing;
using TndFinder.Core.Model;

namespace TndFinder.App.ViewModels;

/// <summary>
/// 一覧の 1 行。UI スレッドの外で作ってよい (DispatcherObject ではない)。読み直しで同じ項目が来たときは
/// <see cref="FileListViewModel"/> がインスタンスを使い回す (アイコンがちらつかないように)。
/// </summary>
public sealed partial class FileItemViewModel : ObservableObject
{
    [ObservableProperty]
    private ImageSource? _icon;

    /// <summary>名前をその場で編集しているとき true。</summary>
    [ObservableProperty]
    private bool _isEditing;

    [ObservableProperty]
    private string _editName = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SizeText))]
    private long _size;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModifiedText))]
    private DateTimeOffset _modified;

    [ObservableProperty]
    private string _typeText = "";

    public FileItemViewModel(ListingEntry entry, string parsingName, ImageSource? defaultIcon)
    {
        Name = entry.Name ?? "";
        IsDirectory = entry.IsDirectory;
        ParsingName = parsingName;
        Entry = entry;
        _size = entry.Size;
        _modified = entry.Modified;
        _typeText = entry.TypeText ?? "";
        Attributes = entry.Attributes;
        _icon = defaultIcon;
    }

    public string Name { get; }

    public bool IsDirectory { get; }

    /// <summary>開く・メニュー・ドラッグに渡す名前: ファイルシステムならフルパス、特別な場所の子なら <c>::{CLSID}</c> などの parsing name。</summary>
    public string ParsingName { get; }

    /// <summary>ファイルシステムの項目か (名前の変更・削除・新しいフォルダーの対象になる)。</summary>
    public bool IsFileSystem => ParsingName.Length >= 2 && (ParsingName[1] == ':' || ParsingName.StartsWith(@"\\", StringComparison.Ordinal));

    public uint Attributes { get; private set; }

    /// <summary>沈める項目か (名前が <c>~$</c> で始まる、または隠し属性。<see cref="ItemFade.IsFaded"/>)。名前は Text3、アイコンは不透明度 0.5 で描く。</summary>
    public bool IsFaded => ItemFade.IsFaded(Name, Attributes);

    private bool _isCut;

    /// <summary>
    /// 切り取りの印に入っているか (<see cref="Services.CutMarkService"/>。N01)。一覧が UI スレッドで当てる (<see cref="FileListViewModel"/>。<c>Build</c> では当てない)。
    /// </summary>
    public bool IsCut
    {
        get => _isCut;
        internal set
        {
            if (_isCut == value)
            {
                return;
            }
            var wasDimmed = IsDimmed;
            _isCut = value;
            OnPropertyChanged(nameof(IsCut));
            if (IsDimmed != wasDimmed)
            {
                OnPropertyChanged(nameof(IsDimmed));
            }
        }
    }

    /// <summary>薄く描くか (沈める項目か、切り取った項目)。一覧の 4 つの型紙が引く (アイコンを <see cref="Core.Theme.DesignTokens.FadedIconOpacity"/>、名前を <c>ListRow.FadedBrush</c>)。</summary>
    public bool IsDimmed => IsFaded || IsCut;

    /// <summary>最後に反映した一覧の項目 (絞り込み・並べ替えの元)。</summary>
    public ListingEntry Entry { get; private set; }

    /// <summary>本物のアイコンが入った (汎用のアイコンではない)。</summary>
    internal bool HasRealIcon { get; set; }

    /// <summary>サイズ: KB 単位 (エクスプローラーと同じく切り上げ)。フォルダーと特別な場所の項目は空。</summary>
    public string SizeText => FormatSize(IsDirectory, Size, Modified);

    public string ModifiedText => Modified == default ? "" : Modified.ToLocalTime().ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture);

    /// <summary>エクスプローラーと同じ: 0 バイトは「0 KB」、それ以外は 1024 で割って切り上げ、3 桁区切り。</summary>
    public static string FormatSize(bool isDirectory, long size, DateTimeOffset modified)
    {
        if (isDirectory || (size == 0 && modified == default))
        {
            return "";
        }
        var kb = size <= 0 ? 0 : (size + 1023) / 1024;
        return kb.ToString("N0", CultureInfo.InvariantCulture) + " KB";
    }

    /// <summary>名前の変更で最初に選ぶ範囲 (拡張子の前まで。フォルダーと「.」で始まる名前は全体)。</summary>
    public static int RenameSelectionLength(string name, bool isDirectory)
    {
        if (isDirectory)
        {
            return name.Length;
        }
        var dot = name.LastIndexOf('.');
        return dot > 0 ? dot : name.Length;
    }

    /// <summary>名前の編集の欄で選ぶ範囲の始まり (<see cref="FileListViewModel.BeginRename"/> が入れる。0 なら <see cref="RenameSelectionLength"/> の範囲)。通知しない。</summary>
    public int RenameSelectionStart { get; internal set; }

    /// <summary>読み直しで同じ項目が来た。変わった値だけ通知する。UI スレッドで呼ぶ。</summary>
    internal void Update(ListingEntry entry)
    {
        Entry = entry;
        var wasFaded = IsFaded;
        var wasDimmed = IsDimmed;
        Attributes = entry.Attributes;
        if (IsFaded != wasFaded)
        {
            OnPropertyChanged(nameof(IsFaded));
        }
        if (IsDimmed != wasDimmed)
        {
            OnPropertyChanged(nameof(IsDimmed));
        }
        Size = entry.Size;
        Modified = entry.Modified;
        TypeText = entry.TypeText ?? "";
    }
}
