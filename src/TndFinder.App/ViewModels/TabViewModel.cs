using CommunityToolkit.Mvvm.ComponentModel;
using TndFinder.Core.Listing;
using TndFinder.Core.Model;
using TndFinder.Core.Workspaces;

namespace TndFinder.App.ViewModels;

/// <summary>
/// タブ 1 つ。<see cref="MainViewModel.Sync"/> がモデルの Id でインスタンスを使い回す
/// (ペイン間を移動しても同じインスタンス)。Status は Task 17 で一覧サービスがつなぐ。
/// </summary>
public sealed partial class TabViewModel : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToolTipText))]
    private string _title = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToolTipText))]
    [NotifyPropertyChangedFor(nameof(ShowIcon))]
    private string _intendedPath = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToolTipText))]
    private bool _isPinned;

    [ObservableProperty]
    private bool _isLocked;

    [ObservableProperty]
    private bool _isActive;

    /// <summary>絞り込みが効いている (R09 設計書 5.5)。タブの印 (FilterGlyph) が見る。</summary>
    [ObservableProperty]
    private bool _hasFilter;

    [ObservableProperty]
    private ListingStatus _status = ListingStatus.Empty;

    /// <summary>
    /// ドラッグでつかまれている (0.2.3 Task 11、設計書 5.3 の 1)。タブの見た目は、幅を保ったまま中身を見えなくして薄い枠だけにする (写しがポインターに付いて動く)。
    /// <see cref="Controls.TabStrip"/> がドラッグの始めに立て、後始末で下ろす。
    /// </summary>
    [ObservableProperty]
    private bool _isDragSource;

    /// <summary>このタブの一覧。最初に表示 (Activate) したときに作る。それまでは null。</summary>
    [ObservableProperty]
    private FileListViewModel? _list;

    /// <summary>
    /// タブのアイコン (Task 20d 修正ラウンド 1)。PC・ドライブ・共有のルート・検索・普通のフォルダーは在庫のアイコンをすぐに、
    /// 特別な場所 (デスクトップ・ダウンロード・shell: など) は本当のアイコンをアイコンの STA スレッドで引いてから入れる
    /// (それまでと、引けなかったときは null = アイコンを出さない。汎用のフォルダーアイコンは出さない)。
    /// 既知フォルダー (J06) は表の絵 (<see cref="Services.IconProvider.Resolve"/>)。
    /// </summary>
    [ObservableProperty]
    private System.Windows.Media.ImageSource? _icon;

    private readonly MainViewModel? _main;
    private BreadcrumbViewModel? _breadcrumb;
    private BreadcrumbViewModel? _paneBreadcrumb;

    // アイコンの入口: サービスがつながっていればその IconProvider (既知フォルダーの表を持つ物。製品では App.Icons と同じ)、無ければ代わりの 1 つ
    private Services.IconProvider Icons => _main?.Services?.Icons ?? Services.IconProvider.Current;

    partial void OnIntendedPathChanged(string value)
    {
        var icons = Icons;
        // 即時の絵 → 既知フォルダーの絵 → 後からの絵 (特別な名前・既知フォルダー)。待っている間に別の場所へ移っていたら捨てる。
        // 引けなかった特別な名前はアイコンを出さないまま (汎用のフォルダーにはしない)
        Icon = icons.Resolve(value, icons.ImmediateTabIcon(value),
            () => string.Equals(IntendedPath, value, StringComparison.Ordinal), image => Icon = image);
    }

    /// <summary>既知フォルダーの表が入った (<see cref="Services.IconProvider.KnownFoldersChanged"/>): アイコンとアイコンを出すかを引き直す。UI スレッド。</summary>
    internal void RefreshKnownFolderIcon()
    {
        var icons = Icons;
        var path = IntendedPath;
        Icon = icons.Relookup(path, Icon, () => icons.ImmediateTabIcon(path));
        OnPropertyChanged(nameof(ShowIcon));
    }

    public TabViewModel(TabModel model, WorkspaceService service, MainViewModel? main = null)
    {
        Model = model;
        Id = model.Id;
        Service = service;
        _main = main;
        Sync(model, false);
    }

    /// <summary>このタブのアドレスバー。最初に引かれたとき (ペインのアクティブなタブになったとき) に作る。</summary>
    public BreadcrumbViewModel Breadcrumb => _breadcrumb ??= new BreadcrumbViewModel(this, _main);

    /// <summary>
    /// ペインの中のアドレスの行のための、2 つ目のアドレスバー (R09 設計書 7.1 の案 B)。窓の上の行 (<see cref="Breadcrumb"/>) とは、編集・候補・「+」が別。
    /// 共有するのは、タブの場所と一覧の絞り込みだけ。最初に引かれたときに作る。
    /// </summary>
    public BreadcrumbViewModel PaneBreadcrumb => _paneBreadcrumb ??= new BreadcrumbViewModel(this, _main, paneRow: true);

    /// <summary>2 つ目のアドレスバーを作ったか (確認用)。</summary>
    internal bool HasPaneBreadcrumb => _paneBreadcrumb is not null;

    /// <summary>同じタブのもう片方のアドレスバー (作られていなければ null。引いて作らない)。</summary>
    internal BreadcrumbViewModel? OtherBreadcrumb(BreadcrumbViewModel self) => ReferenceEquals(self, _breadcrumb) ? _paneBreadcrumb : _breadcrumb;

    public Guid Id { get; }

    public TabModel Model { get; private set; }

    public WorkspaceService Service { get; }

    /// <summary>タブのツールチップ: フルパス。ピン留めのときは名前とフルパス (Task 16 からの表示のまま)。</summary>
    public string ToolTipText => IsPinned && !string.Equals(Title, IntendedPath, StringComparison.Ordinal)
        ? $"{Title}\n{IntendedPath}"
        : IntendedPath;

    /// <summary>
    /// タブにアイコンを出すか (Task 20d): 情報を持つアイコン (ドライブのルート・特別な場所・検索・既知フォルダー。<see cref="Services.IconProvider.IsInformative"/>) は常に出す。
    /// 普通のフォルダーは <c>Tabs.ShowIcons</c> が true のときだけ。ピン留めのタブも同じ決まり (feedback-1 Task 7: 名前を出すようになったので、
    /// アイコンだけで見分ける必要が無くなった。ピン留めの印はテンプレートが名前の前に出す)。
    /// 設定を変えたら <see cref="RefreshShowIcon"/> で知らせる (TabStrip.ApplyDisplaySettings)。
    /// </summary>
    public bool ShowIcon => Icons.IsInformative(IntendedPath) || _main?.Settings.Tabs.ShowIcons == true;

    /// <summary>Tabs.ShowIcons を変えたあとに <see cref="ShowIcon"/> を出し直す。</summary>
    internal void RefreshShowIcon() => OnPropertyChanged(nameof(ShowIcon));

    /// <summary>タブの右クリックの「更新」・F5 (nav.refresh)。一覧が購読して読み直す (表示していなければ何もしない)。</summary>
    public event EventHandler? RefreshRequested;

    public void RequestRefresh() => RefreshRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// 表示していない間に、このタブのフォルダーが自分の操作で変わった (<see cref="MainViewModel.RefreshFoldersAfterOperation"/> が付ける)。
    /// 次の Activate がキャッシュを使わずに読み直し、印を下ろす。UI スレッドだけが触る。
    /// </summary>
    internal bool NeedsRefresh { get; set; }

    /// <summary>一覧を作る (無ければ)。UI スレッドで呼ぶ。</summary>
    internal FileListViewModel EnsureList(MainViewModel main, Services.AppServices services)
    {
        if (List is { } existing)
        {
            return existing;
        }
        var list = new FileListViewModel(main, this, services);
        RefreshRequested += (_, _) => list.Refresh();
        // 一覧はタブと同じ寿命 (一覧もタブを持つ)。購読を外す場面は無い
        list.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FileListViewModel.FilterText))
            {
                HasFilter = ComputeHasFilter();
            }
        };
        List = list;
        HasFilter = ComputeHasFilter();
        return list;
    }

    /// <summary>絞り込みが効いているか (R09 設計書 5.5): 一覧が在れば今の文字、無ければ (まだ 1 回も表示していないタブ) 保存して在る文字。</summary>
    private bool ComputeHasFilter() => ListingFilter.IsEffective(List is { } list ? list.FilterText : Model.View?.Filter);

    internal void Sync(TabModel model, bool isActive)
    {
        Model = model;
        IntendedPath = model.IntendedPath;
        Title = string.IsNullOrWhiteSpace(model.Alias) ? TitleFor(model.IntendedPath) : model.Alias!;
        IsPinned = model.Pinned;
        IsLocked = model.Locked;
        IsActive = isActive;
        HasFilter = ComputeHasFilter();
        // 履歴の位置だけが変わる移動 (同じパスが履歴に 2 回ある) でも戻る / 進むの可否を合わせ直す
        _breadcrumb?.Refresh();
        _paneBreadcrumb?.Refresh();
    }

    /// <summary>
    /// タブに出す名前: 末尾のフォルダー名。ドライブのルート "K:\" は "K:"、"PC" はそのまま、
    /// UNC の共有のルート "\\server\share" は "share"。
    /// </summary>
    public static string TitleFor(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "";
        }
        var trimmed = TndFinder.Core.Paths.PathNormalizer.TrimPath(path).TrimEnd('\\', '/');
        if (trimmed.Length == 0)
        {
            return TndFinder.Core.Paths.PathNormalizer.TrimPath(path);
        }
        var name = Path.GetFileName(trimmed);
        if (!string.IsNullOrEmpty(name))
        {
            return name;
        }
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var parts = trimmed.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length > 0 ? parts[^1] : trimmed;
        }
        return trimmed;
    }
}
