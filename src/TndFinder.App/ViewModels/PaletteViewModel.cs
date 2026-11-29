using CommunityToolkit.Mvvm.ComponentModel;
using TndFinder.App.Services;
using TndFinder.Core.Logging;
using TndFinder.Core.Palette;
using TndFinder.Core.Settings;

namespace TndFinder.App.ViewModels;

/// <summary>
/// 検索の窓の 1 行 (設計書 2026-11-23 の 5.3)。上の段が名前と場所、下の段が補足。<see cref="IsCursor"/> は ↑↓ で動かす行。
/// 行は、タブ (<see cref="Tab"/>。アイコン・ピン・ロックの印はタブの列と同じ物を引く)、コマンド (<see cref="CommandId"/>)、お気に入り (<see cref="Favorite"/>) のどれか 1 つを持つ。
/// </summary>
public sealed partial class PaletteRow : ObservableObject
{
    [ObservableProperty]
    private bool _isCursor;

    public PaletteRow(TabViewModel tab, string groupName, string place, bool isHiddenPane)
        : this(tab.Title, place, tab.IntendedPath, new[] { tab.IntendedPath, groupName })
    {
        Tab = tab;
        GroupName = groupName;
        IsHiddenPane = isHiddenPane;
    }

    private PaletteRow(string name, string place, string detail, IReadOnlyList<string> extra)
    {
        Name = name;
        Place = place;
        Detail = detail;
        Extra = extra;
    }

    /// <summary>コマンドの行: 名前は説明の文字、右はキーの文字 (無ければ空)、探す文字は ID。</summary>
    public static PaletteRow ForCommand(string commandId, string name, string gesture, bool canRun) =>
        new(name, gesture, "", new[] { commandId }) { CommandId = commandId, CanRun = canRun };

    /// <summary>お気に入りの行: 名前、補足と探す文字はパス。</summary>
    public static PaletteRow ForFavorite(FavoriteItemViewModel favorite) =>
        new(favorite.Name, "", favorite.Path, new[] { favorite.Path }) { Favorite = favorite };

    public TabViewModel? Tab { get; }

    /// <summary>コマンドの行のコマンド ID (ほかの行は null)。</summary>
    public string? CommandId { get; private init; }

    /// <summary>コマンドの行: 開いた時点の文脈で実行できるか (できなければ薄く出し、Enter とクリックは何もしない)。ほかの行は true。</summary>
    public bool CanRun { get; private init; } = true;

    /// <summary>お気に入りの行の項目 (ほかの行は null)。</summary>
    public FavoriteItemViewModel? Favorite { get; private init; }

    public bool IsFavorite => Favorite is not null;

    public string Name { get; }

    /// <summary>右の「場所」(タブは「業務 › ペイン 2」「共通 › 非表示」、コマンドはキーの文字)。</summary>
    public string Place { get; }

    /// <summary>下の段の補足 (タブとお気に入りはパス。コマンドは空)。</summary>
    public string Detail { get; }

    /// <summary>名前のほかに探す文字。</summary>
    public IReadOnlyList<string> Extra { get; }

    public string GroupName { get; } = "";

    /// <summary>非表示のペインのタブか (Enter は今のペインに開く。設計書 4.2)。</summary>
    public bool IsHiddenPane { get; }
}

/// <summary>
/// 検索の窓 (Ctrl+T / Ctrl+Shift+P。設計書 2026-11-23 の 5.2〜5.5)。主窓が 1 つ持つ。開いた時点でタブの行の元を 1 回作り、欄の文字を直すたびに
/// 相手 (<see cref="PaletteQuery"/>) と行 (<see cref="PaletteSearch"/>) を決め直す。選ぶと、先に閉じて (<see cref="UserClosed"/>: 主窓が層から外し、
/// キーボードを一覧へ戻す)、そのあとで動きを行う。開く・閉じるは <see cref="IsOpen"/> だけで表す (層に出すのは主窓)。
/// </summary>
public sealed partial class PaletteViewModel : ObservableObject
{
    public const string TabsHint = "Enter 移動   Shift+Enter 今のペインに開く   Esc 閉じる";
    public const string HiddenTabHint = "Enter 今のペインに開く   Esc 閉じる";
    public const string CommandsHint = "Enter 実行   Esc 閉じる";
    public const string FavoritesHint = "Enter 今のタブで開く   Shift+Enter 新しいタブで開く   Esc 閉じる";

    /// <summary>PageUp / PageDown で動かす行の数。</summary>
    public const int PageRows = 10;

    private readonly MainViewModel _main;
    private IReadOnlyList<PaletteRow> _tabRows = Array.Empty<PaletteRow>();
    private IReadOnlyList<PaletteRow> _commandRows = Array.Empty<PaletteRow>();
    private IReadOnlyList<PaletteRow> _favoriteRows = Array.Empty<PaletteRow>();
    private CommandRegistry? _registry;
    private Func<Keymap> _keymap = () => Keymap.Default;

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private string _text = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HintText), nameof(EmptyText))]
    private PaletteMode _mode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRows))]
    private IReadOnlyList<PaletteRow> _rows = Array.Empty<PaletteRow>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText))]
    private int _total;

    public PaletteViewModel(MainViewModel main)
    {
        _main = main;
    }

    /// <summary>コマンドの行の元: 実行する登録簿と、今のキー割当の読み口 (開くたびに引く。設定で変えたキーが次に開いたときに出る)。</summary>
    public void UseCommands(CommandRegistry registry, Func<Keymap> keymap)
    {
        _registry = registry;
        _keymap = keymap;
    }

    /// <summary>↑↓ で動かす行 (無ければ null)。</summary>
    public PaletteRow? Cursor => Rows.FirstOrDefault(r => r.IsCursor);

    public bool HasRows => Rows.Count > 0;

    /// <summary>下の行の左: 相手ごとの操作の案内 (カーソルが非表示のペインのタブなら、それ用の案内)。</summary>
    public string HintText => Mode switch
    {
        PaletteMode.Commands => CommandsHint,
        PaletteMode.Favorites => FavoritesHint,
        _ => Cursor is { IsHiddenPane: true } ? HiddenTabHint : TabsHint,
    };

    /// <summary>下の行の右: 件数 (100 を超えたら「100 / N 件を表示」)。</summary>
    public string CountText => Total > PaletteSearch.MaxShown ? $"{PaletteSearch.MaxShown} / {Total} 件を表示" : $"{Total} 件";

    /// <summary>残った行が無いときに、行の代わりに出す文字。</summary>
    public string EmptyText => Mode switch
    {
        PaletteMode.Commands => "一致するコマンドはありません",
        PaletteMode.Favorites => "一致するお気に入りはありません",
        _ => "一致するタブはありません",
    };

    /// <summary>利用者の操作 (選んだ・Esc) で閉じた。主窓が層から外し、キーボードをアクティブなペインの一覧へ戻す合図。<see cref="Dismiss"/> では出さない。</summary>
    public event EventHandler? UserClosed;

    /// <summary>開く: 行の元をここで 1 回作り、欄を <paramref name="initialText"/> にする (相手と行を決め、カーソルを実行できる最初の行へ)。</summary>
    public void Open(string initialText)
    {
        _tabRows = BuildTabRows();
        _commandRows = BuildCommandRows();
        _favoriteRows = _main.Favorites.Items.Select(PaletteRow.ForFavorite).ToArray();
        IsOpen = true;
        if (Text == initialText)
        {
            Requery();
        }
        else
        {
            Text = initialText;
        }
    }

    /// <summary>利用者の操作で閉じる (Esc)。開いていたときだけ <see cref="UserClosed"/> を出す。</summary>
    public void Close()
    {
        if (!IsOpen)
        {
            return;
        }
        Dismiss();
        UserClosed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>利用者の操作でなく閉じる (層の側の理由・フォーカスが外へ移った)。フォーカスは動かさない。</summary>
    public void Dismiss()
    {
        IsOpen = false;
        _tabRows = Array.Empty<PaletteRow>();
        _commandRows = Array.Empty<PaletteRow>();
        _favoriteRows = Array.Empty<PaletteRow>();
        Rows = Array.Empty<PaletteRow>();
        Total = 0;
        OnPropertyChanged(nameof(Cursor));
        OnPropertyChanged(nameof(HintText));
    }

    /// <summary>↑↓・PageUp/PageDown: カーソルを <paramref name="delta"/> 行動かす (端で止まる)。</summary>
    public void MoveCursor(int delta)
    {
        if (Rows.Count == 0)
        {
            return;
        }
        var at = Cursor is { } c ? IndexOf(c) : -1;
        var next = at < 0 ? (delta > 0 ? 0 : Rows.Count - 1) : Math.Clamp(at + delta, 0, Rows.Count - 1);
        SetCursor(Rows[next]);
    }

    /// <summary>Enter / Shift+Enter: カーソルの行を選ぶ。</summary>
    public void ChooseCursor(bool shift) => Choose(Cursor, shift);

    /// <summary>
    /// 行を選ぶ: (1)(2) 先に閉じて一覧へ戻し (<see cref="UserClosed"/>)、(3) 動きを行う。動きは、その直前の作業場で、タブがどこに在るかを引き直して決める
    /// (開いている間に、ペインが見える・見えないが入れ替わることがある): 無ければ何もしない。非表示のペインに在る、または Shift なら、今のペインに同じフォルダーを開く。
    /// 今いるタブは閉じるだけ。ほかは、そのタブへ移る。
    /// コマンドの行は、開いた時点で実行できなかった物なら何もしない (閉じない)。実行は、閉じて一覧へ戻したあとの文脈で (Shift も同じ)。
    /// お気に入りの行は、今のタブで開く (Shift なら新しいタブで開いてアクティブに)。
    /// </summary>
    public void Choose(PaletteRow? row, bool shift)
    {
        if (!IsOpen || row is null)
        {
            return;
        }
        if (row.CommandId is { } id)
        {
            if (!row.CanRun)
            {
                return;
            }
            Close();
            _registry?.Run(id, _main.ContextForActive());
            return;
        }
        if (row.Favorite is { } favorite)
        {
            Close();
            if (shift)
            {
                _main.Favorites.OpenInNewTab(favorite, activate: true);
            }
            else
            {
                _main.Favorites.Open(favorite);
            }
            return;
        }
        if (row.Tab is not { } tab)
        {
            return;
        }
        Close();
        var place = PlaceOf(tab);
        if (place == TabPlace.Gone)
        {
            return;
        }
        if (shift || place == TabPlace.Hidden)
        {
            _main.OpenCopyInActivePane(tab);
        }
        else if (!ReferenceEquals(tab, _main.ActivePane?.ActiveTab))
        {
            _main.Guard(() => _main.Service.ActivateTab(tab.Model));
        }
    }

    private enum TabPlace { Gone, Visible, Hidden }

    private TabPlace PlaceOf(TabViewModel tab)
    {
        foreach (var group in _main.Groups)
        {
            if (group.Panes.Any(p => p.Tabs.Contains(tab)))
            {
                return TabPlace.Visible;
            }
            if (group.HiddenPanes.Any(p => p.Tabs.Contains(tab)))
            {
                return TabPlace.Hidden;
            }
        }
        return TabPlace.Gone;
    }

    partial void OnTextChanged(string value)
    {
        if (IsOpen)
        {
            Requery();
        }
    }

    /// <summary>相手と行を決め直し、カーソルを、実行できる最初の行へ (無ければ先頭の行。タブとお気に入りの行は、いつも実行できるので、先頭の行)。</summary>
    private void Requery()
    {
        using var scope = UiScope.Enter(UiScopes.Palette);
        var query = PaletteQuery.Parse(Text);
        Mode = query.Mode;
        var source = query.Mode switch
        {
            PaletteMode.Commands => _commandRows,
            PaletteMode.Favorites => _favoriteRows,
            _ => _tabRows,
        };
        var result = PaletteSearch.Filter(source, query.Terms, r => r.Name, r => r.Extra);
        Rows = result.Shown;
        Total = result.Total;
        SetCursor(Rows.FirstOrDefault(r => r.CanRun) ?? Rows.FirstOrDefault());
    }

    /// <summary>全部の親タブの、見えるペインと非表示のペインのタブ (親タブ → ペイン → タブの順) を、最近使った順に。今いるタブは最後。</summary>
    private IReadOnlyList<PaletteRow> BuildTabRows()
    {
        using var scope = UiScope.Enter(UiScopes.Palette);
        var inOrder = new List<PaletteRow>();
        foreach (var group in _main.Groups)
        {
            for (var i = 0; i < group.Panes.Count; i++)
            {
                foreach (var tab in group.Panes[i].Tabs)
                {
                    inOrder.Add(new PaletteRow(tab, group.Name, $"{group.Name} › ペイン {i + 1}", isHiddenPane: false));
                }
            }
            foreach (var pane in group.HiddenPanes)
            {
                foreach (var tab in pane.Tabs)
                {
                    inOrder.Add(new PaletteRow(tab, group.Name, $"{group.Name} › 非表示", isHiddenPane: true));
                }
            }
        }
        var current = _main.ActivePane?.ActiveTab;
        return PaletteSearch.RecentFirst(inOrder, r => r.Tab!.Model.LastActivated, r => ReferenceEquals(r.Tab, current));
    }

    /// <summary>
    /// <see cref="CommandIds.All"/> から検索の窓を開く 2 つを除いた物を、その順で。右は今のキー割当の 1 つ目 (無ければ空)。
    /// 実行できるかは、ここ (開いた時点の文脈) で 1 回決める。
    /// </summary>
    private IReadOnlyList<PaletteRow> BuildCommandRows()
    {
        var keymap = _keymap();
        var ctx = _main.ContextForActive();
        return CommandIds.All
            .Where(id => id is not CommandIds.PaletteTabs and not CommandIds.PaletteCommands)
            .Select(id => PaletteRow.ForCommand(id, CommandDescriptions.For(id),
                keymap.FirstGesture(id) is { } g ? CommandDescriptions.GestureText(g) : "",
                _registry?.CanRun(id, ctx) ?? false))
            .ToArray();
    }

    private int IndexOf(PaletteRow row)
    {
        for (var i = 0; i < Rows.Count; i++)
        {
            if (ReferenceEquals(Rows[i], row))
            {
                return i;
            }
        }
        return -1;
    }

    private void SetCursor(PaletteRow? row)
    {
        foreach (var r in Rows)
        {
            r.IsCursor = ReferenceEquals(r, row);
        }
        OnPropertyChanged(nameof(Cursor));
        OnPropertyChanged(nameof(HintText));
    }
}
