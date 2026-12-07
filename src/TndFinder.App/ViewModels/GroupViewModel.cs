using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TndFinder.App.Services;
using TndFinder.Core.Layout;
using TndFinder.Core.Model;
using TndFinder.Core.Workspaces;
using TndFinder.Shell;

namespace TndFinder.App.ViewModels;

/// <summary>グループ 1 つ (最上部のグループバーの 1 項目と、その分割・ペイン)。</summary>
public sealed partial class GroupViewModel : ObservableObject
{
    private readonly MainViewModel _main;

    [ObservableProperty]
    private string _name = "";

    [ObservableProperty]
    private string? _color;

    [ObservableProperty]
    private bool _isActive;

    [ObservableProperty]
    private PaneLayout _layout = PaneLayout.Default(SplitKind.Single);

    [ObservableProperty]
    private PaneViewModel? _activePane;

    /// <summary>名前をその場で編集しているとき true。</summary>
    [ObservableProperty]
    private bool _isEditing;

    [ObservableProperty]
    private string _editName = "";

    /// <summary>
    /// この親タブを並べ替えのドラッグでつかんでいる (0.2.3 Task 13、設計書 5.3 の 1): 元の場所は幅を保ったまま薄い枠だけにする (写しが窓の重ね層でポインターに付く)。
    /// <c>GroupBar</c> だけが立て・下ろす。離したあとは、写しが落ち着く (戻る) まで立ったまま。
    /// </summary>
    [ObservableProperty]
    private bool _isDragSource;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    private bool _canRemove;

    public GroupViewModel(MainViewModel main, GroupModel model)
    {
        _main = main;
        Model = model;
        Id = model.Id;
        LayoutChoices = Enum.GetValues<SplitKind>()
            .Select(k => new LayoutChoice(k, LabelFor(k), new RelayCommand(() => ChangeLayout(k))))
            .ToArray();
    }

    public Guid Id { get; }

    public GroupModel Model { get; private set; }

    public WorkspaceService Service => _main.Service;

    public ObservableCollection<PaneViewModel> Panes { get; } = new();

    /// <summary>右クリックメニューの「分割」に並べる 12 種類。</summary>
    public IReadOnlyList<LayoutChoice> LayoutChoices { get; }

    /// <summary>
    /// 分割を減らして隠れたペインの ViewModel (<see cref="GroupModel.HiddenPanes"/> の順。0.2.3 J08、設計書 3.5)。表示していない親タブのペインと同じ扱いで、
    /// ViewModel は残し (戻したとき同じ物が出る)、<see cref="Panes"/> には入れない (だから表示・一覧の読み込み・見張りは始まらない)。番号は 0。
    /// </summary>
    public ObservableCollection<PaneViewModel> HiddenPanes { get; } = new();

    /// <summary>全部のペイン (<see cref="Panes"/> のあとに <see cref="HiddenPanes"/>)。「全部のタブ」を対象にする処理はここを通す。</summary>
    public IEnumerable<PaneViewModel> AllPanes => Panes.Concat(HiddenPanes);

    /// <summary>
    /// 右クリックの「分割(_S)」の項目: 12 種類 (<see cref="LayoutChoices"/>) のあとに <see cref="BuildHiddenPaneRows"/> の行。
    /// 行の中身が変わったときだけ新しい並びにする (GroupBar.xaml が束縛し、SplitMenuItemsConverter が行を WPF の項目に写す)。
    /// </summary>
    [ObservableProperty]
    private IReadOnlyList<object> _splitMenuItems = Array.Empty<object>();

    // SplitMenuItems を作ったときの (非表示のペインの数、そのタブの数、集めたタブを戻せるか)
    private (int Panes, int Tabs, bool CanUndo)? _splitMenuState;

    /// <summary>
    /// 分割のメニュー (ツールバーと親タブの右クリック) の末尾に足す行 (設計書 3.6)。中身を決めるのはここだけで、2 つのメニューはこれを写す。
    /// 非表示のペインがあるとき: 区切り線・押せない知らせの行・「集める」。集めたタブを戻せるとき: 区切り線・「戻す」。どちらでもなければ空。
    /// </summary>
    public IReadOnlyList<CustomMenuItem> BuildHiddenPaneRows()
    {
        var (panes, tabs) = Model.HiddenCounts();
        if (panes > 0)
        {
            return new[]
            {
                CustomMenuItem.Separator,
                new CustomMenuItem($"非表示のペイン: {panes} (タブ {tabs} 個)", () => { }) { Enabled = false },
                new CustomMenuItem("非表示のタブを現在のペインへ集める", GatherHiddenTabs),
            };
        }
        if (Service.CanUndoGather(Model))
        {
            return new[] { CustomMenuItem.Separator, new CustomMenuItem("集めたタブを元のペインへ戻す", UndoGather) };
        }
        return Array.Empty<CustomMenuItem>();
    }

    /// <summary>非表示のペインのタブを、この親タブのアクティブなペインへ集める (表示していない親タブでも、その親タブのアクティブなペイン)。</summary>
    public void GatherHiddenTabs()
    {
        _main.Guard(() =>
        {
            var count = Service.GatherHiddenTabs(Model);
            if (count > 0)
            {
                _main.StatusBar.ShowTransient($"タブ {count} 個を集めました。分割のメニューから元に戻せます", 5);
            }
        });
        UpdateSplitMenu();
    }

    /// <summary>
    /// 集めたタブを元のペインへ戻す。戻った物が 0 個 (集めたタブを全部閉じた・移した) なら知らせを出さない。
    /// そのとき作業場は変わらず (Changed が来ない) 控えだけが使い切られるので、メニューの行はここで合わせ直す。
    /// </summary>
    public void UndoGather()
    {
        _main.Guard(() =>
        {
            var count = Service.UndoGather(Model);
            if (count > 0)
            {
                _main.StatusBar.ShowTransient($"タブ {count} 個を元のペインへ戻しました", 5);
            }
        });
        UpdateSplitMenu();
    }

    private void UpdateSplitMenu()
    {
        var (panes, tabs) = Model.HiddenCounts();
        var state = (panes, tabs, panes == 0 && Service.CanUndoGather(Model));
        if (_splitMenuState == state)
        {
            return;
        }
        _splitMenuState = state;
        SplitMenuItems = LayoutChoices.Cast<object>().Concat(BuildHiddenPaneRows()).ToList();
    }

    [RelayCommand]
    private void Activate() => _main.Guard(() => Service.ActivateGroup(Model));

    [RelayCommand]
    private void BeginRename()
    {
        EditName = Name;
        IsEditing = true;
    }

    [RelayCommand]
    private void CommitRename()
    {
        if (!IsEditing)
        {
            return;
        }
        IsEditing = false;
        var name = EditName.Trim();
        if (name.Length > 0)
        {
            _main.Guard(() => Service.RenameGroup(Model, name));
        }
    }

    [RelayCommand]
    private void CancelRename() => IsEditing = false;

    [RelayCommand(CanExecute = nameof(CanRemove))]
    private void Remove()
    {
        // 非表示のペインのタブも「閉じたタブ」に入る (設計書 3.4)。含むときはそう書く
        var tabs = Model.AllPanes().Sum(p => p.Tabs.Count);
        var (hiddenPanes, hiddenTabs) = Model.HiddenCounts();
        var what = hiddenPanes > 0
            ? $"タブ {tabs} 個 (非表示のペインの {hiddenTabs} 個を含む) は「閉じたタブ」に入ります。"
            : $"タブ {tabs} 個は「閉じたタブ」に入ります。";
        if (!Dialogs.Current.Confirm(new ConfirmRequest($"親タブ「{Name}」を削除しますか?\n{what}") { ActionLabel = "削除", Owner = Dialogs.MainOwner }))
        {
            return;
        }
        _main.Guard(() =>
        {
            if (Service.Workspace.Groups.Count > 1)
            {
                Service.RemoveGroup(Model);
            }
        });
    }

    /// <summary>分割を変える。非表示のペインが増えたら (減らした)、その数とタブの数をステータスバーに出す (設計書 3.6)。</summary>
    public void ChangeLayout(SplitKind kind) => _main.Guard(() =>
    {
        var model = Model;
        var before = model.HiddenCounts();
        Service.ChangeLayout(model, kind);
        var after = model.HiddenCounts();
        if (after.Panes > before.Panes)
        {
            _main.StatusBar.ShowTransient(
                $"ペイン {after.Panes - before.Panes} つを非表示にしました (タブ {after.Tabs - before.Tabs} 個)。分割を戻すと元の位置に出ます", 5);
        }
    });

    /// <summary>分割線のドラッグで決まった比率を保存する。</summary>
    public void SetRatios(double[] ratios) => _main.Guard(() =>
    {
        if (ratios.Length == Model.Layout.Ratios.Length)
        {
            Service.SetLayoutRatios(Model, ratios);
        }
    });

    internal void Sync(GroupModel model, bool isActive, bool canRemove)
    {
        Model = model;
        Name = model.Name;
        Color = string.IsNullOrWhiteSpace(model.Color) ? null : model.Color;
        IsActive = isActive;
        CanRemove = canRemove;
        Layout = model.Layout;

        var desired = new List<PaneViewModel>(model.Panes.Count);
        for (var i = 0; i < model.Panes.Count; i++)
        {
            var vm = _main.PaneFor(model.Panes[i]);
            vm.Sync(model.Panes[i], isActive && i == model.ActivePaneIndex, i + 1);
            // つかむ印 (R06 のドラッグ): 見えているペインが 2 つ以上で、スポットライトでないとき (スポットライトの入り切りも Sync を通る)
            vm.ShowsSwapGrip = model.Panes.Count > 1 && !_main.IsSpotlight;
            desired.Add(vm);
        }
        CollectionSync.Apply(Panes, desired);
        ActivePane = desired.Count == 0 ? null : desired[Math.Clamp(model.ActivePaneIndex, 0, desired.Count - 1)];

        // 非表示のペインも引く (引かないと MainViewModel の Prune が ViewModel を捨てる)。アクティブにしない・番号 0
        var hiddenModels = model.HiddenPanes ?? new List<PaneModel>();
        var hidden = new List<PaneViewModel>(hiddenModels.Count);
        foreach (var pane in hiddenModels)
        {
            var vm = _main.PaneFor(pane);
            vm.Sync(pane, false, 0);
            vm.ShowsSwapGrip = false;
            hidden.Add(vm);
        }
        CollectionSync.Apply(HiddenPanes, hidden);

        foreach (var c in LayoutChoices)
        {
            c.IsChecked = c.Kind == model.Layout.Kind;
        }
        UpdateSplitMenu();
    }

    public static string LabelFor(SplitKind k) => k switch
    {
        SplitKind.Single => "1 ペイン",
        SplitKind.Cols2 => "左右に 2 分割",
        SplitKind.Rows2 => "上下に 2 分割",
        SplitKind.Grid2x2 => "2 × 2",
        SplitKind.Cols3 => "左右に 3 分割",
        SplitKind.Rows3 => "上下に 3 分割",
        SplitKind.Left1Right2 => "左 1 + 右 2",
        SplitKind.Left2Right1 => "左 2 + 右 1",
        SplitKind.Top1Bottom2 => "上 1 + 下 2",
        SplitKind.Top2Bottom1 => "上 2 + 下 1",
        SplitKind.Grid2x3 => "2 行 × 3 列",
        SplitKind.Grid3x2 => "3 行 × 2 列",
        _ => k.ToString(),
    };
}

/// <summary>「分割」メニューの 1 項目。</summary>
public sealed partial class LayoutChoice : ObservableObject
{
    [ObservableProperty]
    private bool _isChecked;

    public LayoutChoice(SplitKind kind, string label, IRelayCommand command)
    {
        Kind = kind;
        Label = label;
        Command = command;
    }

    public SplitKind Kind { get; }

    public string Label { get; }

    public IRelayCommand Command { get; }
}
