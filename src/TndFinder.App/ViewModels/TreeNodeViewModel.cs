using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using TndFinder.Core.Listing;
using TndFinder.Core.Paths;
using TndFinder.Core.Tree;

namespace TndFinder.App.ViewModels;

/// <summary>ツリーの項目の種類。</summary>
public enum TreeNodeKind
{
    /// <summary>PC (ドライブの一覧。シェルで列挙する)。</summary>
    Pc,

    /// <summary>デスクトップ (特別な名前。列挙の前にワーカーで実パスへ解決する)。</summary>
    Desktop,

    /// <summary>お気に入り (仮想の項目。子は作業場のお気に入りで、ディスクには触れない)。</summary>
    Favorites,

    /// <summary>お気に入りの 1 件 (それより下へは展開しない)。</summary>
    Favorite,

    /// <summary>ドライブ (最上位)。</summary>
    Drive,

    /// <summary>普通のフォルダー。</summary>
    Folder,

    /// <summary>「…さらに N 件」(上限を超えた分。何もしない)。</summary>
    More,

    /// <summary>展開の印を出すための仮の子 (初めて展開するまで)。</summary>
    Dummy,
}

/// <summary>
/// ツリーの項目 1 つ。子は初めて展開したときに <see cref="TreeViewModel"/> がワーカーで読む (フォルダーだけ)。
/// それまでは仮の子 (<see cref="HasDummyChild"/>) を 1 つ持ち、展開の印を出す。UI スレッドだけが触る。
/// <para>
/// 画面は木を平らにした行の列 (<see cref="TreeViewModel.Rows"/>) を描く (feedback-3 H09)。開閉 (<see cref="IsExpanded"/>)・子の変化 (<see cref="Children"/>)・
/// 選択 (<see cref="IsSelected"/>) はそのたびに <see cref="TreeViewModel"/> へ知らせ、行の列を直させる。
/// </para>
/// <para>
/// 子は 2 つの列で持つ (0.2.4 K05): 読んだ子の全部 (<see cref="AllChildren"/>。「…さらに N 件」を含む) と、その中の見える子 (<see cref="Children"/>。平らな一覧が読む)。
/// 見えるかは <see cref="TreeChildVisibility.IsVisible"/> (設定 <c>list.showHidden</c>、隠す項目か、タブの道筋で出したか <see cref="ForcedVisible"/>)。
/// 子を変えるのはこの型の中だけ: まとめて替える <see cref="SetAllChildren"/> (知らせ 1 回)、1 つ足す <see cref="InsertChild"/>、
/// 見える子を合わせ直す <see cref="ApplyVisibility"/>。見える子は常に読んだ子の全部の部分列 (並びの順) で、外から書けない。
/// </para>
/// </summary>
public sealed partial class TreeNodeViewModel : ObservableObject, IFlatTreeNode<TreeNodeViewModel>
{
    private readonly TreeViewModel? _tree;
    private bool _isExpanded;
    private bool _replacing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFaded))]
    [NotifyPropertyChangedFor(nameof(AutomationName))]
    private string _name;

    [ObservableProperty]
    private bool _isSelected;

    /// <summary>root が切断中で展開を断った (灰色、ツールチップ「切断中」)。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToolTipText))]
    private bool _isDown;

    [ObservableProperty]
    private ImageSource? _icon;

    /// <summary>ツールチップの元 (ネットワーク ドライブの UNC など)。切断中は「切断中」が先に立つ。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToolTipText))]
    private string? _detail;

    internal TreeNodeViewModel(TreeViewModel? tree, TreeNodeKind kind, string name, string parsingName, bool expandable, TreeNodeViewModel? parent = null)
    {
        _tree = tree;
        Kind = kind;
        _name = name;
        ParsingName = parsingName;
        Parent = parent;
        Depth = parent is null ? 0 : parent.Depth + 1;
        RootPath = PathNormalizer.RootOf(parsingName);
        Children = new ReadOnlyObservableCollection<TreeNodeViewModel>(_children);
        if (expandable)
        {
            var dummy = NewDummy();
            _all.Add(dummy);
            _children.Add(dummy);
        }
        // 最初の仮の子はまだ木に入る前なので知らせない。ここからの変化は知らせる
        _children.CollectionChanged += OnChildrenChanged;
    }

    public TreeNodeKind Kind { get; }

    /// <summary>移動先 (タブに渡すパス)。PC は "PC"、デスクトップは "デスクトップ"、フォルダーはフルパス、ドライブは "C:\"。</summary>
    public string ParsingName { get; }

    /// <summary>root (<c>K:\</c> / <c>\\s\share</c>)。特別な場所は null。</summary>
    public string? RootPath { get; }

    public TreeNodeViewModel? Parent { get; }

    /// <summary>深さ (最上位が 0)。行の字下げ (深さ × 14) に使う。作るときに決まる。</summary>
    public int Depth { get; }

    /// <summary>読んだ子の全部 (並びの順。隠す項目・「…さらに N 件」・仮の子を含む)。</summary>
    private readonly List<TreeNodeViewModel> _all = new();

    /// <summary>見える子 (<see cref="_all"/> の部分列。<see cref="Children"/> の中身)。</summary>
    private readonly ObservableCollection<TreeNodeViewModel> _children = new();

    /// <summary>見える子 (平らな一覧 <see cref="FlatTree"/> が読む。「子の番号 = 兄弟の行の順」)。書き換えはこの型の中だけ。</summary>
    public ReadOnlyObservableCollection<TreeNodeViewModel> Children { get; }

    IReadOnlyList<TreeNodeViewModel> IFlatTreeNode<TreeNodeViewModel>.Children => Children;

    /// <summary>
    /// 読んだ子の全部 (並びの順。「…さらに N 件」の節を含む)。子の数の上限 (2000) と「さらに」は、こちらで数える (隠すフォルダーも数に入る。0.2.4 設計 4.3)。
    /// 設定の切り替え (<see cref="ApplyVisibility"/>) は、ここから見える子を作り直す (フォルダーは読み直さない)。
    /// </summary>
    internal IReadOnlyList<TreeNodeViewModel> AllChildren => _all;

    /// <summary>
    /// アクティブなタブの場所までの道筋にあるので、設定が非表示でも出す (隠しフォルダーの中のタブを追従が選べるように。0.2.4 設計 4.3)。
    /// 立てる・倒すのは <see cref="TreeViewModel"/> の追従。変えたら親の <see cref="ApplyVisibility"/> で見える子に反映する。
    /// </summary>
    internal bool ForcedVisible { get; set; }

    /// <summary>隠す項目か (<see cref="ItemFade.IsHiddenItem"/>。属性が分からない項目 = 列挙を通らない項目は隠さない)。</summary>
    internal bool IsHiddenItem => _attributes is { } a && ItemFade.IsHiddenItem(Name, a);

    /// <summary>見える子がある (仮の子・「さらに」を含む)。展開の印を出すか。</summary>
    public bool HasChildren => _children.Count > 0;

    /// <summary>まだ子を読んでいない (仮の子だけを持つ)。</summary>
    public bool HasDummyChild => _all.Count == 1 && _all[0].Kind == TreeNodeKind.Dummy;

    /// <summary>子を読み終えた (読んだ結果が 0 件でも true)。</summary>
    public bool IsLoaded { get; internal set; }

    /// <summary>
    /// 読み込みの世代 (右クリックの「更新」で 1 つ進む。読んでいる間に更新されたら、古い読み込みの結果を捨てる)。
    /// 項目そのものに持たせる (外れた項目を表に残さない。Task 4 のレビュー C5)。
    /// </summary>
    internal int LoadGeneration { get; set; }

    /// <summary>子を読んでいる最中。</summary>
    public bool IsLoading { get; internal set; }

    /// <summary>
    /// タブの一覧との突き合わせの状態 (0.2.5 設計 3.3、Task 6 修正 2)。いちばん新しい一覧の側の集まり・歯止め・失敗の数・操作の読み直しの頼みを持ち、
    /// 決めるのは <see cref="TreeRowSync.Decide"/> だけ。<see cref="TreeViewModel"/> がつなぐ。
    /// </summary>
    internal TreeRowSync Sync { get; } = new();

    /// <summary>ネットワークの root の下 (ドライブの種類、または UNC)。</summary>
    public bool IsNetwork { get; internal set; }

    /// <summary>クリックで移動できるか (お気に入りの見出し・「さらに」・仮の子は移動しない)。</summary>
    public bool IsNavigable => Kind is not (TreeNodeKind.Favorites or TreeNodeKind.More or TreeNodeKind.Dummy) && ParsingName.Length > 0;

    public string? ToolTipText => IsDown ? "切断中" : Detail;

    /// <summary>
    /// 読み上げ用の名前 (行の AutomationProperties.Name)。一覧には木の情報が無いので、「名前、レベル N、開いている / 閉じている」の形で入れる
    /// (レベルは 1 から。子の無い項目は開閉を言わない)。
    /// </summary>
    public string AutomationName => HasChildren
        ? $"{Name}、レベル {Depth + 1}、{(IsExpanded ? "開いている" : "閉じている")}"
        : $"{Name}、レベル {Depth + 1}";

    /// <summary>
    /// 列挙の結果の属性 (Win32 の FILE_ATTRIBUTE_*)。列挙を通らない項目 (最上位、お気に入り、追従の途中で足した項目) は null = 分からない。
    /// </summary>
    public uint? Attributes
    {
        get => _attributes;
        internal set
        {
            if (_attributes != value)
            {
                _attributes = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsFaded));
            }
        }
    }

    private uint? _attributes;

    /// <summary>
    /// 沈める項目か (隠しフォルダーなど。<see cref="ItemFade.IsFaded"/>)。名前を Text3 (ホバー中は Text2、選択中は Text1。<see cref="TndFinder.Core.Theme.RowText.Faded"/>) で描く。
    /// 属性が分からない項目は沈めない (追従の途中で足した項目は、親が列挙されたときに正しい状態になる)。
    /// </summary>
    public bool IsFaded => _attributes is { } a && ItemFade.IsFaded(Name, a);

    /// <summary>
    /// 展開。初めて開くときは <see cref="TreeViewModel"/> が子を読む (root が切断中なら断り、閉じたままにする)。
    /// 変わったら <see cref="TreeViewModel"/> が行の列を直す (開いた子孫を入れる / 抜く)。
    /// </summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value)
            {
                return;
            }
            if (value && _tree is not null && !_tree.OnExpanding(this))
            {
                // 断った: 押した展開の印 (ToggleButton) の更新の最中なので、通知はあとで出して閉じた状態へ戻す
                _tree.Defer(() => OnPropertyChanged(nameof(IsExpanded)));
                return;
            }
            _isExpanded = value;
            OnExpandedChanged();
        }
    }

    /// <summary>子を読まずに展開の状態だけを変える (読み込み・失敗の後始末)。</summary>
    internal void SetExpandedSilently(bool value)
    {
        if (_isExpanded != value)
        {
            _isExpanded = value;
            OnExpandedChanged();
        }
    }

    private void OnExpandedChanged()
    {
        OnPropertyChanged(nameof(IsExpanded));
        OnPropertyChanged(nameof(AutomationName));
        _tree?.OnNodeExpandedChanged(this);
    }

    partial void OnIsSelectedChanged(bool value) => _tree?.OnNodeSelectionChanged(this, value);

    /// <summary>仮の子に戻す (更新・失敗のあと。次の展開で読み直す)。</summary>
    internal void ResetToDummy()
    {
        IsLoaded = false;
        // 仮の子は隠す項目ではない (属性が無い) ので、設定に依らず見える
        SetAllChildren(new[] { NewDummy() }, showHidden: true);
    }

    /// <summary>
    /// 子を全部入れ替える (読み込みの結果・お気に入りの作り直し・仮の子に戻す)。読んだ子の全部を <paramref name="all"/> にし、見える子をそこから作る。
    /// 行の列への知らせは 1 回 (入れ替えた、としてまとめる)。節の子を入れ替える所はここだけ。
    /// <para>
    /// <paramref name="keepRows"/> = true (突き合わせの読み直し。<paramref name="all"/> は今の子のインスタンスを含む): 残る子の並びが変わらず、変わる子が
    /// <see cref="FlatTree.ResetThreshold"/> 以下なら、見える子を 1 件ずつ足し引きする (残る子の行・開いた子孫・選択の行は一度も抜けない)。
    /// そうでなければ、ふだんどおり入れ替えの知らせ 1 回にする。
    /// </para>
    /// </summary>
    internal void SetAllChildren(IReadOnlyList<TreeNodeViewModel> all, bool showHidden, bool keepRows = false)
    {
        if (DeferIfChanging(() => SetAllChildren(all, showHidden, keepRows)))
        {
            return;
        }
        Change(() =>
        {
            if (keepRows && TryReplaceInPlace(all, showHidden))
            {
                return;
            }
            _all.Clear();
            _all.AddRange(all);
            ReplaceVisible(VisibleOf(showHidden));
        });
    }

    // ---- 子を変えている最中の入れ子の変更 (0.2.4 Task 9 修正 1 回目、F4) ----
    //
    // 見える子 (_children) を 1 件ずつ変えると、その知らせのたびに次の受け手が同期で走る:
    //   - ReadOnlyObservableCollection (Children) の中継と、この型の OnChildrenChanged (HasChildren・AutomationName の知らせ → 行の器の DataTrigger)。
    //   - TreeViewModel.OnNodeChildrenChanged → FlatTreeRows.ChildrenChanged (行の列 Rows を直す → ListBox の器、FolderTree の OnRowsSplicing / OnRowsSpliced = 位置合わせだけ)。
    //     抜けた子の下に選択があれば親の IsSelected → TreeViewModel.OnNodeSelectionChanged → SelectedRow の知らせ → FolderTree.SyncListSelection
    //     (ListBox の SelectedItem。利用者の選択として IsSelected を立てるだけ)。
    // 2026-11-18 に確かめた範囲では、どれも同じ節の SetAllChildren / InsertChild / ApplyVisibility / TreeViewModel.Refresh / 突き合わせの当て (Dispatcher.InvokeAsync で、知らせの中では走らない) を呼ばない。
    // それでも、あとで受け手が足されたときに、_all と _children の部分列の関係が黙って崩れないよう、変えている最中の入れ子の変更は、外側が終わってから今の状態で行う。
    private bool _changing;
    private readonly Queue<Action> _deferredChanges = new();

    /// <summary>この節の子を変えている最中なら、<paramref name="again"/> を外側の変更が終わったあとへ回して true。</summary>
    private bool DeferIfChanging(Action again)
    {
        if (!_changing)
        {
            return false;
        }
        _deferredChanges.Enqueue(again);
        DeferredChangesForHarness++;
        return true;
    }

    /// <summary>子を変える (<paramref name="body"/>)。終わったら、その間に頼まれた入れ子の変更を順に行う (それぞれ、その時の状態から計算し直す)。</summary>
    private void Change(Action body)
    {
        _changing = true;
        try
        {
            body();
        }
        finally
        {
            _changing = false;
        }
        while (_deferredChanges.Count > 0)
        {
            _deferredChanges.Dequeue()();
        }
    }

    /// <summary>確認用: 子を変えている最中に頼まれて、あとへ回した変更の数 (累計)。</summary>
    internal int DeferredChangesForHarness { get; private set; }

    /// <summary>
    /// <see cref="SetAllChildren"/> の <c>keepRows</c>: 見える子を 1 件ずつ直して入れ替える。できない (残る子の並びが変わる・変わる子が多い) なら何もせず false。
    /// </summary>
    private bool TryReplaceInPlace(IReadOnlyList<TreeNodeViewModel> all, bool showHidden)
    {
        var desired = all.Where(c => IsShown(c, showHidden)).ToList();
        var wanted = new HashSet<TreeNodeViewModel>(desired, ReferenceEqualityComparer.Instance);
        var stay = _children.Where(wanted.Contains).ToList();
        // 残る子が、新しい見える子の中で同じ順に並ぶ (部分列) か
        var k = 0;
        foreach (var c in desired)
        {
            if (k < stay.Count && ReferenceEquals(stay[k], c))
            {
                k++;
            }
        }
        if (k != stay.Count)
        {
            return false;
        }
        var changes = (_children.Count - stay.Count) + (desired.Count - stay.Count);
        if (changes > FlatTree.ResetThreshold)
        {
            return false;
        }
        _all.Clear();
        _all.AddRange(all);
        for (var i = _children.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(_children[i]))
            {
                _children.RemoveAt(i);
            }
        }
        // 今の見える子 = 残る子 (新しい見える子の部分列)。足りない子を並びの位置へ入れる
        var at = 0;
        foreach (var c in desired)
        {
            if (at < _children.Count && ReferenceEquals(_children[at], c))
            {
                at++;
            }
            else
            {
                _children.Insert(at++, c);
            }
        }
        return true;
    }

    /// <summary>
    /// 子を 1 つ、読んだ子の全部の <paramref name="index"/> 番目に足す (追従が上限の外のフォルダーを「…さらに」の前に足す)。
    /// 見える子なら、見える子の列の同じ並びの位置へ入れる (行の列への知らせは 1 件の追加)。
    /// </summary>
    internal void InsertChild(int index, TreeNodeViewModel child, bool showHidden)
    {
        if (DeferIfChanging(() => InsertChild(Math.Min(index, _all.Count), child, showHidden)))
        {
            return;
        }
        Change(() => InsertChildCore(index, child, showHidden));
    }

    private void InsertChildCore(int index, TreeNodeViewModel child, bool showHidden)
    {
        _all.Insert(index, child);
        if (!IsShown(child, showHidden))
        {
            return;
        }
        // 見える子は読んだ子の全部の部分列: index より前にある見える子の数が、入れる位置
        var at = 0;
        for (var i = 0; i < index && at < _children.Count; i++)
        {
            if (ReferenceEquals(_all[i], _children[at]))
            {
                at++;
            }
        }
        _children.Insert(at, child);
    }

    /// <summary>
    /// 見える子を、読んだ子の全部と今の条件 (設定・<see cref="ForcedVisible"/>) に合わせ直す (読み直さない)。見える子の並びが変わらなければ何もしない。
    /// 変わる子が少なければ 1 件ずつ足し引きし (行の列もその分だけ直る。開いた子孫・選択の行はそのまま)、多ければ入れ替えの知らせ 1 回にする。
    /// </summary>
    internal void ApplyVisibility(bool showHidden)
    {
        if (DeferIfChanging(() => ApplyVisibility(showHidden)))
        {
            return;
        }
        Change(() => ApplyVisibilityCore(showHidden));
    }

    private void ApplyVisibilityCore(bool showHidden)
    {
        var desired = VisibleOf(showHidden);
        // 変わる子の数 (今の見える子は読んだ子の全部の部分列なので、並びを 1 回なめれば数えられる)
        var changes = 0;
        var at = 0;
        foreach (var c in _all)
        {
            var had = at < _children.Count && ReferenceEquals(_children[at], c);
            if (had)
            {
                at++;
            }
            if (had != IsShown(c, showHidden))
            {
                changes++;
            }
        }
        changes += _children.Count - at;
        if (changes == 0)
        {
            return;
        }
        if (changes > FlatTree.ResetThreshold)
        {
            ReplaceVisible(desired);
            return;
        }
        at = 0;
        foreach (var c in _all)
        {
            var had = at < _children.Count && ReferenceEquals(_children[at], c);
            var want = IsShown(c, showHidden);
            if (want && !had)
            {
                _children.Insert(at++, c);
            }
            else if (!want && had)
            {
                _children.RemoveAt(at);
            }
            else if (had)
            {
                at++;
            }
        }
        while (_children.Count > at)
        {
            _children.RemoveAt(_children.Count - 1);
        }
    }

    private static bool IsShown(TreeNodeViewModel child, bool showHidden) =>
        TreeChildVisibility.IsVisible(showHidden, child.IsHiddenItem, child.ForcedVisible);

    private List<TreeNodeViewModel> VisibleOf(bool showHidden) => _all.Where(c => IsShown(c, showHidden)).ToList();

    /// <summary>見える子をまとめて入れ替える。行の列への知らせは 1 回。</summary>
    private void ReplaceVisible(IReadOnlyList<TreeNodeViewModel> visible)
    {
        _replacing = true;
        try
        {
            _children.Clear();
            foreach (var c in visible)
            {
                _children.Add(c);
            }
        }
        finally
        {
            _replacing = false;
        }
        OnPropertyChanged(nameof(HasChildren));
        OnPropertyChanged(nameof(AutomationName));
        _tree?.OnNodeChildrenChanged(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    private void OnChildrenChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_replacing)
        {
            return;
        }
        OnPropertyChanged(nameof(HasChildren));
        OnPropertyChanged(nameof(AutomationName));
        _tree?.OnNodeChildrenChanged(this, e);
    }

    private TreeNodeViewModel NewDummy() => new(_tree, TreeNodeKind.Dummy, "読み込み中…", "", expandable: false, this);

    public override string ToString() => Name;
}
