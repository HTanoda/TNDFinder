using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TndFinder.App.Services;
using TndFinder.Core.Model;
using TndFinder.Core.Settings;
using TndFinder.Core.Workspaces;
using TndFinder.Shell;

namespace TndFinder.App.ViewModels;

/// <summary>
/// ペイン 1 つ。Tabs はモデルのタブの並びと同じ順に差分で保つ。
/// タブバー (TabStrip) の操作はすべてここのメソッドを通す (View はモデルに触れない)。
/// 二重クリックなどで既に無いタブを渡されても <see cref="MainViewModel.Guard"/> が捨てる。
/// </summary>
public sealed partial class PaneViewModel : ObservableObject
{
    /// <summary>エクスプローラーで「PC」を開くときの名前 (PC の CLSID)。</summary>
    internal const string PcParsingName = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";

    private const string Module = "tabs";

    private readonly MainViewModel _main;

    [ObservableProperty]
    private TabViewModel? _activeTab;

    /// <summary>アクティブなペイン (カードの縁が Accent の 2 px、選択タブが AccentTint)。非アクティブなペインは薄くしない (ui-refresh Task 5)。</summary>
    [ObservableProperty]
    private bool _isActive;

    /// <summary>グループ内の 1 始まりの番号 (pane.N に対応)。</summary>
    [ObservableProperty]
    private int _number;

    /// <summary>
    /// 子タブのドラッグ中、このペインのタブの中身 (名前とアイコン) を薄くする (0.2.3 Task 11、設計書 5.3 の 2)。つかんだタブの親タブの見えるペインに、
    /// ドラッグの始めに <see cref="Controls.TabStrip"/> が立て、ドラッグの後始末で下ろす。ハイコントラストでは立てない。
    /// </summary>
    [ObservableProperty]
    private bool _tabDragDim;

    /// <summary>
    /// 子タブのドラッグ中、ポインターがこのペインの帯以外の所 (アドレスの行・一覧) にあり、離すとこのペインの末尾へ移る (0.2.3 Task 12、設計書 5.3 の 3)。
    /// <see cref="Views.PaneView"/> がカードの内側に枠と淡い地を重ねる。立てる・下ろすのはドラッグ元の <see cref="Controls.TabStrip"/> だけで、立つのはいつも 1 つのペインだけ
    /// (ドラッグの後始末で必ず下ろす)。
    /// </summary>
    [ObservableProperty]
    private bool _isTabDropTarget;

    /// <summary>
    /// タブの列の左端に、ペインをつかむ印を出すか (R06 のドラッグ、設計書 2026-12-02 の 6.5): 親タブの見えているペインが 2 つ以上で、スポットライトでないとき。
    /// 分割・ペインの数・スポットライトの入り切りは、どれも <see cref="GroupViewModel.Sync"/> を通るので、そこで合わせる。
    /// </summary>
    [ObservableProperty]
    private bool _showsSwapGrip;

    /// <summary>ペインのドラッグでつかまれている間だけ true (カードを薄くする)。立てて下ろすのは、ドラッグしている <see cref="Controls.TabStrip"/> だけ。</summary>
    [ObservableProperty]
    private bool _isSwapDragSource;

    public PaneViewModel(MainViewModel main, PaneModel model)
    {
        _main = main;
        Model = model;
        Id = model.Id;
    }

    public Guid Id { get; }

    public PaneModel Model { get; private set; }

    public WorkspaceService Service => _main.Service;

    public AppSettings Settings => _main.Settings;

    public ObservableCollection<TabViewModel> Tabs { get; } = new();

    private TabOverflowListViewModel? _tabList;

    /// <summary>「他 N ▾」で開くタブの一覧 (ui-refresh Task 13)。最初に引かれたときに作る。</summary>
    public TabOverflowListViewModel TabList => _tabList ??= new TabOverflowListViewModel(this);

    /// <summary>このペインを含むグループ (グループが消えた直後などは null)。</summary>
    public GroupViewModel? Group => _main.GroupOf(this);

    /// <summary>同じグループのほかのペイン (「別のペインへ移動」)。</summary>
    public IReadOnlyList<PaneViewModel> OtherPanes =>
        Group?.Panes.Where(p => !ReferenceEquals(p, this)).ToList() ?? (IReadOnlyList<PaneViewModel>)Array.Empty<PaneViewModel>();

    /// <summary>ほかのグループ (「別のグループへ移動」)。</summary>
    public IReadOnlyList<GroupViewModel> OtherGroups
    {
        get
        {
            var mine = Group;
            return _main.Groups.Where(g => !ReferenceEquals(g, mine)).ToList();
        }
    }

    [RelayCommand]
    private void Activate() => _main.Guard(() => Service.ActivatePane(Model));

    // ---- タブの操作 ----

    [RelayCommand]
    public void ActivateTab(TabViewModel? tab)
    {
        if (tab is not null)
        {
            _main.Guard(() => Service.ActivateTab(tab.Model));
        }
    }

    /// <summary>
    /// タブを 1 つ閉じる。× ・タブの中クリック・右クリックの「閉じる」・tab.close (Ctrl+W) はすべてここを通る。
    /// 扱いは <see cref="WorkspaceService.CloseKindFor"/> が決める: ロックしたタブと、閉じても何も変わらないタブ (ペインに PC のタブ 1 つだけ)
    /// は閉じず確認もしない、ピン留めのタブは <see cref="Dialogs.Current"/> で確かめてから閉じる (いいえなら何も変えない)。
    /// </summary>
    [RelayCommand]
    public void CloseTab(TabViewModel? tab)
    {
        if (tab is null)
        {
            return;
        }
        var kind = TabCloseKind.Never;
        _main.Guard(() => kind = Service.CloseKindFor(tab.Model));
        switch (kind)
        {
            case TabCloseKind.Never:
                return;
            case TabCloseKind.ConfirmFirst when !Dialogs.Current.Confirm(PinnedTabCloseRequest(tab.Title)):
                return;
        }
        _main.Guard(() => Service.CloseTab(tab.Model));
    }

    /// <summary>ピン留めのタブを閉じる確認 (確認用ハーネスも同じものを画像にする)。</summary>
    internal static ConfirmRequest PinnedTabCloseRequest(string title) =>
        new($"ピン留めしたタブ「{title}」を閉じますか?") { ActionLabel = "閉じる", Owner = Dialogs.MainOwner };

    public void ReopenClosed() => _main.ReopenClosed();

    /// <summary>
    /// 新しいタブを末尾に開いてアクティブにする。開く場所は <c>Tabs.NewTabPath</c>:
    /// "SameAsCurrent" はアクティブなタブと同じ場所、"PC" と "Empty" (空のタブ = PC) は PC。
    /// </summary>
    public void NewTab() => _main.Guard(() => Service.OpenTab(Model, NewTabTarget(), activate: true));

    internal string NewTabTarget()
    {
        var mode = Settings.Tabs.NewTabPath?.Trim();
        if (string.Equals(mode, "SameAsCurrent", StringComparison.OrdinalIgnoreCase) && ActiveTab is { } current
            && !string.IsNullOrWhiteSpace(current.IntendedPath))
        {
            return current.IntendedPath;
        }
        return WorkspaceService.PcPath;
    }

    /// <summary>次のタブへ (最後なら最初へ)。</summary>
    public void NextTab() => StepTab(+1);

    /// <summary>前のタブへ (最初なら最後へ)。</summary>
    public void PrevTab() => StepTab(-1);

    /// <summary>
    /// 同じペインの中で並べ替える。index は移動前の並びでの挿入位置 (この位置のタブの前に入る)。
    /// ピン留めは左に寄せたまま保つ: ピン留めのタブはピン留めの範囲の中だけ、それ以外はその右だけに入る。
    /// </summary>
    public void MoveTab(TabViewModel? tab, int index)
    {
        if (tab is null)
        {
            return;
        }
        _main.Guard(() => Service.MoveTab(tab.Model, Model, WorkspaceService.ClampMoveIndex(tab.Model, Model, index)));
    }

    /// <summary>タブの場所をお気に入りに足す (タブの右クリックの「お気に入りに追加」)。足したら true。</summary>
    public bool AddFavorite(TabViewModel tab) => _main.Favorites.AddCurrentFolder(tab);

    public void CloseOtherTabs(TabViewModel tab) => _main.Guard(() => Service.CloseOtherTabs(tab.Model));

    public void CloseTabsToLeft(TabViewModel tab) => _main.Guard(() => Service.CloseTabsToLeft(tab.Model));

    public void CloseTabsToRight(TabViewModel tab) => _main.Guard(() => Service.CloseTabsToRight(tab.Model));

    public void TogglePinned(TabViewModel tab) => _main.Guard(() => Service.SetPinned(tab.Model, !tab.Model.Pinned));

    public void ToggleLocked(TabViewModel tab) => _main.Guard(() => Service.SetLocked(tab.Model, !tab.Model.Locked));

    /// <summary>同じ場所を右隣に開いてアクティブにする (ピン留めの範囲には入れない)。</summary>
    public void DuplicateTab(TabViewModel tab) => _main.Guard(() =>
    {
        var tabs = Model.Tabs;
        var i = tabs.IndexOf(tab.Model);
        if (i < 0)
        {
            return;
        }
        var at = Math.Max(i + 1, tabs.Count(t => t.Pinned));
        Service.OpenTab(Model, tab.Model.IntendedPath, activate: true, index: at, groupBy: tab.Model.GroupBy, collapsedGroups: tab.Model.CollapsedGroups);
    });

    /// <summary>
    /// エクスプローラーで開く。PC はコンピューターを開く。ShellLaunch はフォルダーかどうかを属性で確かめる
    /// (切断中の共有だと SMB の待ちで止まりうる) ので、UI スレッドでは呼ばない。
    /// </summary>
    public void OpenInExplorer(TabViewModel tab)
    {
        var path = tab.IntendedPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }
        var target = string.Equals(path.Trim(), WorkspaceService.PcPath, StringComparison.OrdinalIgnoreCase) ? PcParsingName : path;
        var log = _main.Log;
        var launch = _main.LaunchExplorer;
        _ = Task.Run(() =>
        {
            try
            {
                if (!launch(target))
                {
                    log.Warn(Module, "エクスプローラーを起動できませんでした");
                }
            }
            catch (Exception ex)
            {
                log.Error(Module, "エクスプローラーを起動できませんでした", ex);
            }
        });
    }

    /// <summary>同じグループの別のペインの末尾へ移す (ピン留めはピン留めの範囲の末尾へ)。</summary>
    public void MoveTabToPane(TabViewModel tab, PaneViewModel target) => _main.Guard(() =>
        Service.MoveTab(tab.Model, target.Model, InsertIndexAtEnd(target.Model, tab.Model.Pinned)));

    /// <summary>このペインと <paramref name="other"/> を、今の位置で入れ替える (タブのメニュー)。</summary>
    public void SwapWith(PaneViewModel other) => _main.SwapPanes(this, other);

    /// <summary>
    /// tab をこのペインから target の index の位置へ移す。index は target のピン留めの範囲の規則で丸める
    /// (<see cref="WorkspaceService.ClampMoveIndex(TabModel, PaneModel, int)"/>)。タブバーのドラッグで別のペインへ落としたとき。
    /// ロックしたタブも移せる (右クリックの「別のペインへ移動」と同じ)。target がこのペインなら <see cref="MoveTab"/> と同じ。
    /// </summary>
    public void MoveTabToPane(TabViewModel tab, PaneViewModel target, int index) => _main.Guard(() =>
        Service.MoveTab(tab.Model, target.Model, WorkspaceService.ClampMoveIndex(tab.Model, target.Model, index)));

    /// <summary>別のグループのアクティブなペインの末尾へ移す。</summary>
    public void MoveTabToGroup(TabViewModel tab, GroupViewModel target) => _main.Guard(() =>
    {
        var g = target.Model;
        if (g.Panes.Count == 0)
        {
            return;
        }
        var pane = g.Panes[Math.Clamp(g.ActivePaneIndex, 0, g.Panes.Count - 1)];
        Service.MoveTab(tab.Model, pane, InsertIndexAtEnd(pane, tab.Model.Pinned));
    });

    // 決まりは Core の 1 か所 (集めるときも同じ位置に入れる。0.2.3 J08)
    private static int InsertIndexAtEnd(PaneModel pane, bool pinned) => WorkspaceService.InsertIndexAtEnd(pane, pinned);

    private void StepTab(int delta)
    {
        var tabs = Model.Tabs;
        if (tabs.Count < 2)
        {
            return;
        }
        var next = ((Model.ActiveTabIndex + delta) % tabs.Count + tabs.Count) % tabs.Count;
        _main.Guard(() => Service.ActivateTab(tabs[next]));
    }

    internal void Sync(PaneModel model, bool isActive, int number)
    {
        Model = model;
        var desired = new List<TabViewModel>(model.Tabs.Count);
        for (var i = 0; i < model.Tabs.Count; i++)
        {
            var vm = _main.TabFor(model.Tabs[i]);
            vm.Sync(model.Tabs[i], i == model.ActiveTabIndex);
            desired.Add(vm);
        }
        CollectionSync.Apply(Tabs, desired);
        ActiveTab = desired.Count == 0 ? null : desired[Math.Clamp(model.ActiveTabIndex, 0, desired.Count - 1)];
        IsActive = isActive;
        Number = number;
    }
}
