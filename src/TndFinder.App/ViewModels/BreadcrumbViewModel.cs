using System.Collections.Concurrent;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using TndFinder.App.Services;
using TndFinder.Core.Layout;
using TndFinder.Core.Listing;
using TndFinder.Core.Network;
using TndFinder.Core.Paths;
using TndFinder.Core.Workspaces;
using TndFinder.Shell;

namespace TndFinder.App.ViewModels;

/// <summary>パンくずの 1 要素。Path はそこまでの接頭辞 (クリックでそこへ移る)。IsLast は今の場所 (クリックできない)。</summary>
public sealed record Crumb(string Label, string Path, bool IsLast)
{
    /// <summary>段の右の「›」の UI オートメーションの名前とツールチップ (「›」は、この段のフォルダーの中のフォルダーを出す)。</summary>
    public string ChevronName => Label + " の中のフォルダー";
}

/// <summary>兄弟フォルダーのメニューの 1 行。Path が null の行は押せない知らせ (読み込み中・失敗・ほか N 個など)。IsCurrent は今いる経路のフォルダー (印と太字)。</summary>
public sealed record SiblingRow(string Label, string? Path, bool IsCurrent);

/// <summary>戻るボタンの履歴メニューの 1 行。Index は <c>TabModel.History</c> の位置。</summary>
public sealed record HistoryEntry(int Index, string Label, string Path, bool IsCurrent);

/// <summary>
/// タブ 1 つのアドレスバー (パンくず・戻る / 進む・「+」の新しい項目・編集モードと入力候補・右クリックのコピー / エクスプローラー)。<see cref="TabViewModel.Breadcrumb"/> が
/// 初めて引かれたときに作る。移動はすべて <see cref="WorkspaceService"/> を通す (一覧はパスの変化で読み直される)。
/// <para>
/// UI スレッドはファイルにもネットワークにも触れない: 入力候補のフォルダーは、親のルートがローカルの固定ドライブのときだけ
/// ワーカーで <see cref="IFolderEnumerator"/> から引く (ドライブの種類もワーカーで、親ごとに 1 回)。ネットワーク・UNC・特殊な場所は
/// 履歴の候補だけ。
/// </para>
/// </summary>
public sealed partial class BreadcrumbViewModel : ObservableObject
{
    public const int MaxHistoryItems = 20;
    public const int MaxFolderSuggestions = 20;
    public const int MaxHistorySuggestions = 10;

    /// <summary>入力候補のために 1 つの親から覚えるフォルダー名の上限 (巨大なフォルダーでメモリを使いすぎない)。</summary>
    private const int MaxCachedFolderNames = 20000;

    private const string Module = "breadcrumb";

    private static readonly ConcurrentDictionary<string, string> DisplayNames = new(StringComparer.OrdinalIgnoreCase);

    private readonly TabViewModel _tab;
    private readonly MainViewModel? _main;
    /// <summary>編集 1 回分の列挙を止める (編集を抜けたら、まだ回っている列挙も止める)。</summary>
    private CancellationTokenSource? _editCts;

    /// <summary>編集 1 回のあいだ、親フォルダーごとのフォルダー名 (null = 候補を出さない親: ネットワーク・失敗)。</summary>
    private readonly Dictionary<string, Task<IReadOnlyList<string>?>> _folderCache = new(StringComparer.OrdinalIgnoreCase);

    private CancellationTokenSource? _suggestCts;
    private bool _suppressSuggest;
    private FileListViewModel? _hookedList;

    [ObservableProperty]
    private IReadOnlyList<Crumb> _crumbs = Array.Empty<Crumb>();

    [ObservableProperty]
    private bool _canGoBack;

    [ObservableProperty]
    private bool _canGoForward;

    /// <summary>「+」を押せるか (一覧の <see cref="FileListViewModel.CanModify"/> と同じ規則。作成中は押せない)。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewItemToolTip))]
    private bool _canCreate;

    [ObservableProperty]
    private bool _isEditing;

    [ObservableProperty]
    private string _editText = "";

    /// <summary>Enter で受け付けられないパス (PathKind.Invalid) を打ったとき true (赤枠)。次の入力で消える。</summary>
    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty]
    private IReadOnlyList<string> _suggestions = Array.Empty<string>();

    [ObservableProperty]
    private int _selectedSuggestionIndex = -1;

    [ObservableProperty]
    private bool _isSuggestionsOpen;

    /// <summary>ドライブ・共有に届かない (パンくずは IntendedPath のまま、右端に切断の印)。</summary>
    [ObservableProperty]
    private bool _isDisconnected;

    /// <summary>届いたうえで、このフォルダーは無いと言われた。</summary>
    [ObservableProperty]
    private bool _isNotFound;

    /// <param name="paneRow">ペインの中の行のための 2 つ目の ViewModel (<see cref="TabViewModel.PaneBreadcrumb"/>。R09)。窓の上の行の物は false。</param>
    public BreadcrumbViewModel(TabViewModel tab, MainViewModel? main, bool paneRow = false)
    {
        _tab = tab;
        _main = main;
        IsPaneRow = paneRow;
        NewItem = new NewItemViewModel(this);
        NewItem.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(NewItemViewModel.IsBusy))
            {
                RefreshCanCreate();
            }
        };
        _tab.PropertyChanged += OnTabPropertyChanged;
        HookList(_tab.List);
        Refresh();
    }

    public TabViewModel Tab => _tab;

    /// <summary>ペインの中の行の ViewModel か (窓の上の行の物は false。R09 設計書 7.1 の案 B)。</summary>
    public bool IsPaneRow { get; }

    /// <summary>「+」の Popup (新しいフォルダー / ファイル)。</summary>
    public NewItemViewModel NewItem { get; }

    /// <summary>「+」のツールチップ。押せないときは理由 (無効でも出す)。</summary>
    public string NewItemToolTip => CanCreate ? "新しいフォルダー / ファイル" : "このフォルダーでは作成できません";

    /// <summary>このタブの一覧 (まだ一度も表示していなければ null)。</summary>
    internal FileListViewModel? List => _tab.List;

    /// <summary>記録の書き先 (サービスをつないだあと。無ければ null)。</summary>
    internal TndFinder.Core.Logging.AppLog? Log => _main?.Services?.Log;

    /// <summary>不在の帯の「履歴から選ぶ」(FileListViewModel.HistoryMenuRequested) を受けた。View が戻るボタンに履歴メニューを開く。</summary>
    public event EventHandler? HistoryMenuRequested;

    /// <summary>編集モードに入った (View が入力欄にフォーカスを移して全選択する)。</summary>
    public event EventHandler? EditStarted;

    /// <summary>右端の状態の印のツールチップ。</summary>
    public string StateToolTip => IsDisconnected ? "切断中" : IsNotFound ? "見つかりません" : "";

    /// <summary>右端の状態の印 (Segoe Fluent): 切断 = プラグ E8CD、不在 = E783 (エラーの印)。どちらでもなければ空。</summary>
    public string StateGlyph => IsDisconnected ? DisconnectedGlyph : IsNotFound ? NotFoundGlyph : "";

    // 私用領域の文字はソースに直に書かない (編集の道具が壊しうるので、コードポイントから組み立てる。最終レビュー D の 4)
    private static readonly string DisconnectedGlyph = char.ConvertFromUtf32(0xE8CD);
    private static readonly string NotFoundGlyph = char.ConvertFromUtf32(0xE783);

    /// <summary>右端の印を出すか (切断・不在)。</summary>
    public bool HasStateGlyph => IsDisconnected || IsNotFound;

    // ---- 表示 ----

    /// <summary>モデルから表示を作り直す (<see cref="TabViewModel.Sync"/> と状態の変化で呼ぶ)。</summary>
    public void Refresh()
    {
        var model = _tab.Model;
        var path = model.IntendedPath ?? "";
        var crumbs = BuildCrumbs(path, LabelForSpecial);
        if (!SameCrumbs(Crumbs, crumbs))
        {
            Crumbs = crumbs;
        }
        var service = _tab.Service;
        CanGoBack = service.CanGoBack(model);
        CanGoForward = service.CanGoForward(model);
        RefreshState();
    }

    private void RefreshCanCreate() => CanCreate = _tab.List is { CanModify: true } && !NewItem.IsBusy;

    private void RefreshState()
    {
        RefreshCanCreate();
        var drive = _main?.Services?.Drives.StateOf(_tab.Model.IntendedPath ?? "");
        IsDisconnected = _tab.Status == ListingStatus.Disconnected || drive is DriveState.Disconnected or DriveState.Reconnecting;
        IsNotFound = !IsDisconnected && _tab.Status == ListingStatus.NotFound;
        OnPropertyChanged(nameof(StateToolTip));
        OnPropertyChanged(nameof(StateGlyph));
        OnPropertyChanged(nameof(HasStateGlyph));
    }

    /// <summary>
    /// パスをパンくずに分ける。ドライブ "K:\a\b" は [K:, a, b]、UNC "\\srv\share\x" は [\\srv\share, x]。
    /// 特殊な場所 (PC・CLSID など) は 1 要素で、名前は <paramref name="specialLabel"/> が決める。空なら 0 要素。
    /// </summary>
    public static IReadOnlyList<Crumb> BuildCrumbs(string path, Func<string, string> specialLabel)
    {
        var trimmed = PathNormalizer.TrimPath(path);
        if (trimmed.Length == 0)
        {
            return Array.Empty<Crumb>();
        }
        var kind = PathNormalizer.Classify(trimmed);
        if (kind is PathKind.Special)
        {
            return new[] { new Crumb(specialLabel(trimmed), trimmed, true) };
        }
        if (kind is PathKind.Invalid)
        {
            return new[] { new Crumb(trimmed, trimmed, true) };
        }

        var norm = PathNormalizer.Normalize(trimmed, null);
        if (PathNormalizer.RootOf(norm) is not { } root || !norm.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            // ルートが取れない (起きないはずだが) ときは、特殊な場所と同じく 1 要素で見せる
            return new[] { new Crumb(trimmed, trimmed, true) };
        }
        var parts = new List<(string Label, string Path)>();
        var rootLabel = kind == PathKind.Absolute ? root.TrimEnd('\\') : root;
        parts.Add((rootLabel, root));
        var rest = norm.Length > root.Length ? norm[root.Length..].Trim('\\') : "";
        var current = root;
        foreach (var seg in rest.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            current = current.EndsWith('\\') ? current + seg : current + "\\" + seg;
            parts.Add((seg, current));
        }
        var result = new Crumb[parts.Count];
        for (var i = 0; i < parts.Count; i++)
        {
            result[i] = new Crumb(parts[i].Label, parts[i].Path, i == parts.Count - 1);
        }
        return result;
    }

    /// <summary>
    /// 特殊な場所の名前。"PC" などアドレスバーに打つ名前はシェルの CLSID に解決して表示名を引く (結果は覚える)。
    /// 実パスに解決される名前 (デスクトップ・ダウンロード) と shell: / search: はそのまま。
    /// </summary>
    internal static string LabelForSpecial(string special)
    {
        return DisplayNames.GetOrAdd(special, static s =>
        {
            var target = s;
            if (KnownPaths.TryResolve(s, out var resolved))
            {
                if (!resolved.StartsWith("::{", StringComparison.Ordinal))
                {
                    return s;
                }
                target = resolved;
            }
            return target.StartsWith("::{", StringComparison.Ordinal) ? KnownPaths.DisplayName(target) : s;
        });
    }

    private static bool SameCrumbs(IReadOnlyList<Crumb> a, IReadOnlyList<Crumb> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }
        for (var i = 0; i < a.Count; i++)
        {
            if (a[i] != b[i])
            {
                return false;
            }
        }
        return true;
    }

    // ---- 移動 ----

    // 編集中にボタンで移ったら、入力中の文字は捨てる (移動先と食い違うアドレスを残さない)。同じタブのもう片方の行の分も (R09 Task 7b)

    /// <summary>
    /// 移動の操作の前に、同じタブのもう片方の行 (作られていれば) の打ちかけの編集を取りやめる。編集だけ (「＋」・メニュー・兄弟フォルダーの読み・フォーカスには触らない)。
    /// </summary>
    private void CancelOtherRowEdit() => _tab.OtherBreadcrumb(this)?.CancelEdit();

    public void GoBack()
    {
        CancelEdit();
        CancelOtherRowEdit();
        Guard(() => _tab.Service.GoBack(_tab.Model));
    }

    public void GoForward()
    {
        CancelEdit();
        CancelOtherRowEdit();
        Guard(() => _tab.Service.GoForward(_tab.Model));
    }

    /// <summary>パンくずの要素をクリックした。今の場所 (末尾) は何もしない。</summary>
    public void NavigateTo(Crumb crumb)
    {
        if (!crumb.IsLast)
        {
            CancelOtherRowEdit();
            Guard(() => _tab.Service.Navigate(_tab.Model, crumb.Path));
        }
    }

    public void GoToHistory(int index)
    {
        CancelOtherRowEdit();
        Guard(() => _tab.Service.GoToHistory(_tab.Model, index));
    }

    // ---- 兄弟フォルダーのメニュー (段の右の「›」。設計書 2026-11-28 の 5.5・5.6) ----

    /// <summary>メニューに出すフォルダーの行の上限 (知らせの行は、この外)。</summary>
    public const int MaxSiblingRows = 300;

    public const string SiblingLoadingText = "読み込み中…";
    public const string SiblingDisconnectedText = "接続していません";
    public const string SiblingFailedText = "読み込めませんでした";
    public const string SiblingEmptyText = "フォルダーはありません";

    /// <summary>上限で切った側の端に出す、押せない 1 行。</summary>
    public static string SiblingMoreText(int n) => $"ほか {n} 個 (フォルダーを開くと、全部が見えます)";

    /// <summary>開いているメニューの行 (閉じていれば空)。</summary>
    public IReadOnlyList<SiblingRow> SiblingRows { get; private set; } = Array.Empty<SiblingRow>();

    /// <summary>メニューを開いている「›」の段 (null = 閉じている)。</summary>
    public Crumb? SiblingCrumb { get; private set; }

    /// <summary>行が替わった (読み込みが済んだ)、または閉じた。</summary>
    public event EventHandler? SiblingsChanged;

    /// <summary>確認用: 兄弟フォルダーの読み込みを差し替える (null = 製品の読み込み。UI スレッドで呼ぶ)。製品のコードは設定しない。</summary>
    internal Func<string, CancellationToken, Task<FolderReadResult>>? SiblingReadForHarness { get; set; }

    private CancellationTokenSource? _siblingCts;

    /// <summary>
    /// メニューの行を作る (純粋)。隠しフォルダーは <paramref name="showHidden"/> が false なら落とす (今いる経路のフォルダーは必ず残し、印を付ける)。
    /// 0 個なら知らせの 1 行。上限を超えるときは今いる経路の前後を切り出し (<see cref="MenuWindow.Range"/>)、切った側の端に「ほか N 個」の行。並びは <paramref name="folders"/> のまま。
    /// </summary>
    public static IReadOnlyList<SiblingRow> BuildSiblingRows(IReadOnlyList<(string Name, string ParsingName, uint Attributes)> folders, string? currentPath,
        bool showHidden, int limit)
    {
        // 先に残す物の番号だけを決め、切ってから、切った範囲の行だけを作る (10 万個の親でも、行は上限の分だけ)
        var kept = new List<int>(folders.Count);
        var currentIndex = -1;
        for (var i = 0; i < folders.Count; i++)
        {
            var f = folders[i];
            var isCurrent = currentPath is not null && string.Equals(f.ParsingName, currentPath, StringComparison.OrdinalIgnoreCase);
            if (!isCurrent && !showHidden && ItemFade.IsHiddenItem(f.Name, f.Attributes))
            {
                continue;
            }
            if (isCurrent)
            {
                currentIndex = kept.Count;
            }
            kept.Add(i);
        }
        if (kept.Count == 0)
        {
            return new[] { new SiblingRow(SiblingEmptyText, null, false) };
        }
        var (start, length) = MenuWindow.Range(kept.Count, currentIndex, limit);
        var rows = new List<SiblingRow>(length + 2);
        if (start > 0)
        {
            rows.Add(new SiblingRow(SiblingMoreText(start), null, false));
        }
        for (var k = start; k < start + length; k++)
        {
            var f = folders[kept[k]];
            rows.Add(new SiblingRow(f.Name, f.ParsingName, k == currentIndex));
        }
        var after = kept.Count - start - length;
        if (after > 0)
        {
            rows.Add(new SiblingRow(SiblingMoreText(after), null, false));
        }
        return rows;
    }

    private static readonly IReadOnlyList<SiblingRow> FailedRows = new[] { new SiblingRow(SiblingFailedText, null, false) };

    /// <summary>読み込みの結果から行を作る。失敗なら警告 (型とコードだけ。パスは書かない) を書いて「読み込めませんでした」。製品の経路ではワーカーで呼ぶ。</summary>
    private static IReadOnlyList<SiblingRow> RowsOf(FolderReadResult result, string? currentPath, bool showHidden, TndFinder.Core.Logging.AppLog? log)
    {
        if (result.Ok)
        {
            return BuildSiblingRows(result.Folders, currentPath, showHidden, MaxSiblingRows);
        }
        if (result.ErrorType is { } type)
        {
            log?.Warn(Module, $"兄弟フォルダーを読めませんでした ({type}{(result.Win32Code is { } c ? $", コード {c}" : "")})");
        }
        return FailedRows;
    }

    /// <summary>
    /// 「›」を押した: 前の読み込みを取り消し、<paramref name="crumb"/> のフォルダーの中のフォルダーを読み始める (ワーカー)。行はまず知らせの 1 行
    /// (切断・サービスなし・読み込み中)。読み終わったら (取り消されず、同じ段を開いたままなら) 行を入れ替えて <see cref="SiblingsChanged"/>。
    /// </summary>
    public void OpenSiblings(Crumb crumb)
    {
        CancelSiblingRead();
        SiblingCrumb = crumb;
        var index = IndexOfCrumb(crumb);
        var currentPath = index >= 0 && index + 1 < Crumbs.Count ? Crumbs[index + 1].Path : null;
        var read = SiblingReadForHarness;
        var services = _main?.Services;
        if (IsDisconnected)
        {
            SiblingRows = new[] { new SiblingRow(SiblingDisconnectedText, null, false) };
            return;
        }
        if (read is null && services is null)
        {
            SiblingRows = FailedRows;
            return;
        }
        SiblingRows = new[] { new SiblingRow(SiblingLoadingText, null, false) };
        var cts = new CancellationTokenSource();
        _siblingCts = cts;
        // ワーカーへは値で渡す (ワーカーの中から設定や段を読まない)
        var showHidden = _main?.Settings.List.ShowHidden ?? false;
        _ = LoadSiblingsAsync(crumb, currentPath, showHidden, read, services, cts);
    }

    private int IndexOfCrumb(Crumb crumb)
    {
        var crumbs = Crumbs;
        for (var i = 0; i < crumbs.Count; i++)
        {
            if (crumbs[i] == crumb)
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>
    /// 読み込みと行づくり。製品の経路は、読み込み・行づくり・失敗の警告を、全部ワーカーで行い、UI スレッドへは出来上がった行 (上限の分と知らせ) だけを戻す。
    /// 確認用の差し替え口の経路は、行を UI スレッドで作る (小さい。警告は書かない)。続き (行の当てはめと知らせ) で例外が出たら「読み込めませんでした」に落とす。
    /// </summary>
    private async Task LoadSiblingsAsync(Crumb crumb, string? currentPath, bool showHidden, Func<string, CancellationToken, Task<FolderReadResult>>? read,
        AppServices? services, CancellationTokenSource cts)
    {
        var ct = cts.Token;
        var path = crumb.Path;
        var log = Log;
        IReadOnlyList<SiblingRow> rows;
        try
        {
            rows = read is not null
                ? RowsOf(await read(path, ct), currentPath, showHidden, null)
                : await Task.Run(async () =>
                {
                    // ドライブの種類を見るのもワーカーで (ネットワークに触れうる)
                    var root = PathNormalizer.RootOf(path);
                    var result = await FolderReader.ReadAsync(services!, path, root, root is not null && AppServices.IsNetworkRoot(root), services!.NameComparer, null, ct)
                        .ConfigureAwait(false);
                    return RowsOf(result, currentPath, showHidden, log);
                }, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            // 取り消しの印が立っていないのに投げた取り消しの例外も、ここ (読み込み中と印を残さない)
            WarnOffUi(log, ex.GetType().Name);
            rows = FailedRows;
        }
        // UI スレッドに戻っている (await の続き)。閉じた・別の段を開いた・取り消されたなら捨てる
        if (ct.IsCancellationRequested || !ReferenceEquals(_siblingCts, cts) || SiblingCrumb != crumb)
        {
            return;
        }
        _siblingCts = null;
        cts.Dispose();
        try
        {
            SiblingRows = rows;
            SiblingsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            WarnOffUi(log, ex.GetType().Name);
            if (!ReferenceEquals(SiblingRows, FailedRows) && SiblingCrumb == crumb)
            {
                SiblingRows = FailedRows;
                try
                {
                    SiblingsChanged?.Invoke(this, EventArgs.Empty);
                }
                catch (Exception again)
                {
                    WarnOffUi(log, again.GetType().Name);
                }
            }
        }
    }

    /// <summary>警告を UI スレッドの外で書く (ログの書き込みはファイルに触れる)。型の名前だけ。</summary>
    private static void WarnOffUi(TndFinder.Core.Logging.AppLog? log, string type)
    {
        if (log is not null)
        {
            _ = Task.Run(() => log.Warn(Module, $"兄弟フォルダーを読めませんでした ({type})"));
        }
    }

    private void CancelSiblingRead()
    {
        if (_siblingCts is { } cts)
        {
            _siblingCts = null;
            cts.Cancel();
            cts.Dispose();
        }
    }

    /// <summary>メニューを閉じた (段の並びが変わったときも): 読み込みを取り消し、行を空にする。閉じていれば何もしない (2 重に呼ばれても壊れない)。</summary>
    public void CloseSiblings()
    {
        if (SiblingCrumb is null && _siblingCts is null)
        {
            return;
        }
        CancelSiblingRead();
        SiblingCrumb = null;
        SiblingRows = Array.Empty<SiblingRow>();
        SiblingsChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnCrumbsChanged(IReadOnlyList<Crumb> value) => CloseSiblings();

    /// <summary>メニューの行を選んだ: そのフォルダーへ移る (今いるフォルダーそのものなら何もしない。ロックしたタブでは、既存の決まりで新しいタブ)。</summary>
    public void NavigateToSibling(string path)
    {
        if (Crumbs.Count > 0 && string.Equals(Crumbs[^1].Path, path, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        CancelOtherRowEdit();
        Guard(() => _tab.Service.Navigate(_tab.Model, path));
    }

    /// <summary>
    /// 祖先メニューの中身 (親のクラムの右クリック・今の場所以外のどのクラムの長押しでも同じ): 親からルートまでの祖先を近い順に。今の場所は含めない。
    /// 選ぶと <see cref="NavigateTo"/> で移る。
    /// </summary>
    public IReadOnlyList<Crumb> BuildAncestors()
    {
        var crumbs = Crumbs;
        var list = new List<Crumb>(Math.Max(0, crumbs.Count - 1));
        for (var i = crumbs.Count - 2; i >= 0; i--)
        {
            list.Add(crumbs[i]);
        }
        return list;
    }

    /// <summary>今の場所の 1 つ手前 (親) のクラムか (祖先メニューを出すクラム)。</summary>
    public bool IsParentCrumb(Crumb crumb) => Crumbs.Count >= 2 && Crumbs[^2] == crumb;

    // ---- パンくずの右クリックメニュー (どのクラムの上でも、今のフォルダーに対して働く) ----

    /// <summary>「パスをコピー」: 一覧の「パスのコピー」(選択なし) と同じ文字列 (<c>\\?\</c> 無しの表示用のパス、PC などは表示名)。</summary>
    public void CopyPath()
    {
        if (_tab.List is { } list)
        {
            list.CopyText(list.CurrentFolderCopyText());
        }
    }

    /// <summary>「エクスプローラーで開く」: タブの右クリックと同じ処理 (ワーカーで起動。PC はコンピューター)。</summary>
    public void OpenInExplorer()
    {
        CancelEdit();
        _main?.PaneOf(_tab)?.OpenInExplorer(_tab);
    }

    /// <summary>履歴メニューの中身: 新しい順に最大 <see cref="MaxHistoryItems"/> 件。今の位置と、その前後 (戻る先・進む先) を必ず含む。</summary>
    public IReadOnlyList<HistoryEntry> BuildHistory()
    {
        var model = _tab.Model;
        var list = new List<HistoryEntry>();
        // 今の位置を中心にした窓 (履歴に上限が無いので、末尾から取ると何十回も戻ったあとに今の位置が出なくなる)
        foreach (var i in HistoryMenu.Window(model.History, model.HistoryIndex, MaxHistoryItems))
        {
            var p = model.History[i];
            var crumbs = BuildCrumbs(p, LabelForSpecial);
            var label = crumbs.Count > 0 ? crumbs[^1].Label : p;
            list.Add(new HistoryEntry(i, label, p, i == model.HistoryIndex));
        }
        return list;
    }

    private void Guard(Action action)
    {
        if (_main is not null)
        {
            _main.Guard(action);
        }
        else
        {
            action();
        }
    }

    // ---- 編集モード ----

    /// <summary>余白のクリック・nav.editAddress (Alt+D)。フルパスを入れて全選択 (View が EditStarted で行う)。</summary>
    public void BeginEdit()
    {
        ResetEditSession();
        _editCts = new CancellationTokenSource();
        _suppressSuggest = true;
        EditText = _tab.Model.IntendedPath ?? "";
        _suppressSuggest = false;
        HasError = false;
        CloseSuggestions();
        IsEditing = true;
        EditStarted?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Esc・フォーカスが外れた。パンくずに戻す。</summary>
    public void CancelEdit()
    {
        if (!IsEditing)
        {
            return;
        }
        CancelSuggest();
        CloseSuggestions();
        HasError = false;
        IsEditing = false;
        ResetEditSession();
    }

    private void ResetEditSession()
    {
        _editCts?.Cancel();
        _editCts?.Dispose();
        _editCts = null;
        _folderCache.Clear();
    }

    /// <summary>
    /// Enter。候補を選んでいればそれを入れてから移動する。不正なパスなら赤枠にして編集を続ける (戻り値 false)。
    /// 存在の確認はしない (UI スレッドで I/O しない。無ければ一覧が NotFound の帯を出す)。
    /// </summary>
    public bool CommitEdit()
    {
        if (!IsEditing)
        {
            return false;
        }
        if (IsSuggestionsOpen && SelectedSuggestionIndex >= 0 && SelectedSuggestionIndex < Suggestions.Count)
        {
            SetTextQuietly(Suggestions[SelectedSuggestionIndex]);
        }
        // 末尾が全角スペースのフォルダーに居るとき、入力欄のパスをそのまま確定しても同じ場所へ行けるように、全角スペースは削らない
        var text = PathNormalizer.TrimPath(EditText);
        if (PathNormalizer.Classify(text) == PathKind.Invalid)
        {
            HasError = true;
            CloseSuggestions();
            return false;
        }
        CancelEdit();
        CancelOtherRowEdit();
        Guard(() => _tab.Service.Navigate(_tab.Model, text));
        return true;
    }

    /// <summary>Tab: 選んでいる候補 (無ければ先頭) を入力欄に入れる。入れたら true。</summary>
    public bool AcceptSuggestion()
    {
        if (!IsSuggestionsOpen || Suggestions.Count == 0)
        {
            return false;
        }
        var i = SelectedSuggestionIndex >= 0 && SelectedSuggestionIndex < Suggestions.Count ? SelectedSuggestionIndex : 0;
        SetTextQuietly(Suggestions[i]);
        CloseSuggestions();
        return true;
    }

    /// <summary>↑ / ↓。候補が無ければ false (入力欄の既定の動きに任せる)。</summary>
    public bool MoveSelection(int delta)
    {
        if (!IsSuggestionsOpen || Suggestions.Count == 0)
        {
            return false;
        }
        var n = Suggestions.Count;
        var i = SelectedSuggestionIndex < 0 ? (delta > 0 ? 0 : n - 1) : ((SelectedSuggestionIndex + delta) % n + n) % n;
        SelectedSuggestionIndex = i;
        return true;
    }

    /// <summary>候補をクリックした: 入れて移動する。</summary>
    public void ChooseSuggestion(string suggestion)
    {
        SetTextQuietly(suggestion);
        SelectedSuggestionIndex = -1;
        CloseSuggestions();
        CommitEdit();
    }

    private void SetTextQuietly(string text)
    {
        _suppressSuggest = true;
        EditText = text;
        _suppressSuggest = false;
    }

    /// <summary>候補の一覧だけを閉じる (Esc の 1 回目)。</summary>
    public void DismissSuggestions() => CloseSuggestions();

    private void CloseSuggestions()
    {
        IsSuggestionsOpen = false;
        SelectedSuggestionIndex = -1;
        Suggestions = Array.Empty<string>();
    }

    partial void OnEditTextChanged(string value)
    {
        HasError = false;
        if (_suppressSuggest || !IsEditing)
        {
            return;
        }
        UpdateSuggestions(value);
    }

    // ---- 入力候補 ----

    private void CancelSuggest()
    {
        _suggestCts?.Cancel();
        _suggestCts?.Dispose();
        _suggestCts = null;
    }

    private void UpdateSuggestions(string text)
    {
        CancelSuggest();
        var typed = text ?? "";
        if (typed.Trim().Length == 0)
        {
            CloseSuggestions();
            return;
        }
        var history = HistorySuggestions(typed);
        ShowSuggestions(Array.Empty<string>(), history);

        if (SplitForCompletion(typed) is not { } split || _main?.Services?.Enumerator is not { } enumerator || _editCts is null)
        {
            return;
        }
        if (!_folderCache.TryGetValue(split.Parent, out var names))
        {
            names = LoadFolderNamesAsync(enumerator, split.Parent, _main.Services.Log, _editCts.Token);
            _folderCache[split.Parent] = names;
        }
        var cts = new CancellationTokenSource();
        _suggestCts = cts;
        _ = ApplyFolderSuggestionsAsync(names, split, typed, history, cts.Token);
    }

    private async Task ApplyFolderSuggestionsAsync(Task<IReadOnlyList<string>?> names, (string Parent, string Prefix) split,
        string typed, IReadOnlyList<string> history, CancellationToken ct)
    {
        IReadOnlyList<string>? all;
        try
        {
            all = await names.ConfigureAwait(true);
        }
        catch (Exception)
        {
            return;
        }
        if (ct.IsCancellationRequested || !IsEditing || !string.Equals(EditText, typed, StringComparison.Ordinal) || all is null)
        {
            return;
        }
        var folders = new List<string>();
        foreach (var name in all)
        {
            if (name.StartsWith(split.Prefix, StringComparison.OrdinalIgnoreCase))
            {
                folders.Add(Combine(split.Parent, name));
                if (folders.Count >= MaxFolderSuggestions)
                {
                    break;
                }
            }
        }
        ShowSuggestions(folders, history);
    }

    private void ShowSuggestions(IReadOnlyList<string> folders, IReadOnlyList<string> history)
    {
        var typed = PathNormalizer.TrimPath(EditText);
        var merged = new List<string>(folders.Count + history.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in folders.Concat(history))
        {
            if (!string.Equals(s, typed, StringComparison.OrdinalIgnoreCase) && seen.Add(s))
            {
                merged.Add(s);
            }
        }
        var keep = SelectedSuggestionIndex >= 0 && SelectedSuggestionIndex < Suggestions.Count ? Suggestions[SelectedSuggestionIndex] : null;
        Suggestions = merged;
        SelectedSuggestionIndex = keep is null ? -1 : merged.FindIndex(m => string.Equals(m, keep, StringComparison.OrdinalIgnoreCase));
        IsSuggestionsOpen = merged.Count > 0;
    }

    /// <summary>
    /// 履歴からの候補: このタブの履歴 (新しい順) と、アクティブなグループのタブの IntendedPath のうち、打った文字で始まるもの
    /// (大小無視)。最大 <see cref="MaxHistorySuggestions"/> 件。
    /// </summary>
    private IReadOnlyList<string> HistorySuggestions(string typed)
    {
        var t = PathNormalizer.TrimPath(typed);
        var candidates = new List<string>();
        var hist = _tab.Model.History;
        for (var i = hist.Count - 1; i >= 0; i--)
        {
            candidates.Add(hist[i]);
        }
        if (_main?.ActiveGroup is { } g)
        {
            foreach (var pane in g.Panes)
            {
                foreach (var tab in pane.Tabs)
                {
                    candidates.Add(tab.IntendedPath);
                }
            }
        }
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in candidates)
        {
            if (!string.IsNullOrWhiteSpace(c) && c.StartsWith(t, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(c, t, StringComparison.OrdinalIgnoreCase) && seen.Add(c))
            {
                result.Add(c);
                if (result.Count >= MaxHistorySuggestions)
                {
                    break;
                }
            }
        }
        return result;
    }

    /// <summary>
    /// 打った文字を「親フォルダー」と「名前の頭」に分ける ("C:\Win" → ("C:\", "Win")、"C:\Windows\Sy" → ("C:\Windows", "Sy"))。
    /// 親がドライブのパスでなければ null (UNC・特殊な場所・不正なパスは候補にフォルダーを出さない)。
    /// </summary>
    internal static (string Parent, string Prefix)? SplitForCompletion(string typed)
    {
        var t = (typed ?? "").TrimStart();
        var cut = t.LastIndexOfAny(new[] { '\\', '/' });
        if (cut < 0)
        {
            return null;
        }
        var parentText = t[..(cut + 1)];
        if (PathNormalizer.Classify(parentText) != PathKind.Absolute)
        {
            return null;
        }
        var prefix = t[(cut + 1)..];
        if (prefix.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return null;
        }
        return (PathNormalizer.Normalize(parentText, null), prefix);
    }

    private static string Combine(string parent, string name) => parent.EndsWith('\\') ? parent + name : parent + "\\" + name;

    /// <summary>
    /// ワーカーで: 親のルートがローカルの固定ドライブなら、親の直下のフォルダー名を列挙する。それ以外 (ネットワーク・リムーバブル・
    /// 判定できない) は null。列挙の失敗も null (候補を出さないだけ。パスはログに出さない)。
    /// </summary>
    private static Task<IReadOnlyList<string>?> LoadFolderNamesAsync(IFolderEnumerator enumerator, string parent, TndFinder.Core.Logging.AppLog log,
        CancellationToken ct) =>
        Task.Run<IReadOnlyList<string>?>(async () =>
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                var root = PathNormalizer.RootOf(parent);
                if (root is null || root.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(root).DriveType != DriveType.Fixed)
                {
                    return null;
                }
                var names = new List<string>();
                await foreach (var e in enumerator.EnumerateAsync(parent, ct).ConfigureAwait(false))
                {
                    if (e.IsDirectory)
                    {
                        names.Add(e.Name);
                        if (names.Count >= MaxCachedFolderNames)
                        {
                            break;
                        }
                    }
                }
                return names;
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception ex)
            {
                log.Info(Module, $"入力候補のフォルダーを読めませんでした ({ex.GetType().Name})");
                return null;
            }
        });

    // ---- タブ・一覧の変化 ----

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(TabViewModel.Status):
                RefreshState();
                break;
            case nameof(TabViewModel.List):
                HookList(_tab.List);
                break;
        }
    }

    private void HookList(FileListViewModel? list)
    {
        if (ReferenceEquals(list, _hookedList))
        {
            return;
        }
        if (_hookedList is not null)
        {
            _hookedList.HistoryMenuRequested -= OnListHistoryMenuRequested;
            _hookedList.PropertyChanged -= OnListPropertyChanged;
        }
        _hookedList = list;
        if (list is not null)
        {
            list.HistoryMenuRequested += OnListHistoryMenuRequested;
            list.PropertyChanged += OnListPropertyChanged;
        }
        RefreshCanCreate();
    }

    private void OnListHistoryMenuRequested(object? sender, EventArgs e)
    {
        // 一覧からの頼みで開く履歴のメニューは、上の行の 1 つだけ (R09 設計書 5.3・7.1)
        if (IsPaneRow)
        {
            return;
        }
        HistoryMenuRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnListPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(FileListViewModel.CanModify) or nameof(FileListViewModel.Status) or nameof(FileListViewModel.FolderParsingName))
        {
            RefreshCanCreate();
        }
    }
}
