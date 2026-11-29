using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TndFinder.Core.Logging;

namespace TndFinder.App.ViewModels;

/// <summary>タブの一覧 (<see cref="TabOverflowListViewModel"/>) の 1 行。<see cref="IsCursor"/> は ↑↓ で動かす行 (Enter で選ぶ)。</summary>
public sealed partial class TabOverflowRow : ObservableObject
{
    [ObservableProperty]
    private bool _isCursor;

    public TabOverflowRow(TabViewModel tab)
    {
        Tab = tab;
    }

    public TabViewModel Tab { get; }
}

/// <summary>
/// 「他 N ▾」で開く、ペインの全部のタブの一覧 (ui-refresh Task 13、設計書 8 章)。開いている間だけ行を持つ。
/// 絞り込みは名前の部分一致 (大文字と小文字を区別しない)。行を選ぶとそのタブをアクティブにして閉じる。行の中クリックはそのタブを閉じ
/// (<see cref="PaneViewModel.CloseTab"/>: ピン留めの確認・ロックの扱いはタブの列と同じ)、一覧は開いたまま。
/// 開く・閉じるは <see cref="IsOpen"/> だけで表す。本物の Popup は <see cref="Controls.TabStrip"/> がこれを見て開け閉めする。
/// </summary>
public sealed partial class TabOverflowListViewModel : ObservableObject
{
    private readonly PaneViewModel _pane;

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private string _filterText = "";

    public TabOverflowListViewModel(PaneViewModel pane)
    {
        _pane = pane;
    }

    /// <summary>絞り込みを通った行 (ペインのタブの並びの順)。閉じている間は空。</summary>
    public ObservableCollection<TabOverflowRow> Rows { get; } = new();

    /// <summary>↑↓ で動かす行 (無ければ null)。</summary>
    public TabOverflowRow? Cursor => Rows.FirstOrDefault(r => r.IsCursor);

    /// <summary>
    /// 利用者の操作 (行を選んだ・Esc・外側のクリック・「他 N ▾」をもう一度) で開いていた一覧が閉じた。タブバーがキーボードをペインの一覧へ戻す合図。
    /// ペインの付け替え・画面から外れたときの閉じ (<see cref="Dismiss"/>) では出さない。
    /// </summary>
    public event EventHandler? UserClosed;

    /// <summary>「他 N ▾」: 開いていれば閉じ (利用者の操作)、閉じていれば開く。</summary>
    [RelayCommand]
    private void Toggle()
    {
        if (IsOpen)
        {
            Close();
        }
        else
        {
            IsOpen = true;
        }
    }

    /// <summary>利用者の操作で閉じる (Esc・外側のクリック)。開いていたときだけ <see cref="UserClosed"/> を出す。</summary>
    public void Close()
    {
        if (!IsOpen)
        {
            return;
        }
        IsOpen = false;
        UserClosed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>利用者の操作でなく閉じる (タブバーが別のペインへ付け替わった・画面から外れた)。フォーカスは動かさない。</summary>
    public void Dismiss() => IsOpen = false;

    /// <summary>そのタブをアクティブにして閉じる。</summary>
    public void Choose(TabViewModel? tab)
    {
        if (tab is null)
        {
            return;
        }
        _pane.ActivateTab(tab);
        Close();
    }

    /// <summary>Enter: カーソルの行を選ぶ。</summary>
    public void ChooseCursor() => Choose(Cursor?.Tab);

    /// <summary>行の中クリック: そのタブを閉じる (一覧は開いたまま。行はタブの並びの変化で作り直す)。</summary>
    public void CloseRow(TabViewModel? tab) => _pane.CloseTab(tab);

    /// <summary>↑↓: カーソルを <paramref name="delta"/> 行動かす (端で止まる)。</summary>
    public void MoveCursor(int delta)
    {
        if (Rows.Count == 0)
        {
            return;
        }
        var at = Cursor is { } c ? Rows.IndexOf(c) : -1;
        var next = at < 0 ? (delta > 0 ? 0 : Rows.Count - 1) : Math.Clamp(at + delta, 0, Rows.Count - 1);
        SetCursor(Rows[next].Tab);
    }

    /// <summary>名前が絞り込みの文字を含むか (大文字と小文字を区別しない。空なら全部)。</summary>
    internal static bool Matches(string? title, string? filter) =>
        string.IsNullOrEmpty(filter) || (title ?? "").Contains(filter, StringComparison.OrdinalIgnoreCase);

    partial void OnIsOpenChanged(bool value)
    {
        if (value)
        {
            _pane.Tabs.CollectionChanged += OnTabsChanged;
            if (_filterText.Length > 0)
            {
                // 開くたびに絞り込みを空にする (OnFilterTextChanged が作り直す)
                FilterText = "";
            }
            Rebuild(_pane.ActiveTab);
        }
        else
        {
            _pane.Tabs.CollectionChanged -= OnTabsChanged;
            Rows.Clear();
        }
    }

    partial void OnFilterTextChanged(string value)
    {
        if (IsOpen)
        {
            Rebuild(Cursor?.Tab ?? _pane.ActiveTab);
        }
    }

    private void OnTabsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Rebuild(Cursor?.Tab ?? _pane.ActiveTab);

    /// <summary>行を作り直す。カーソルは <paramref name="cursor"/> の行 (絞り込みで外れたら先頭の行)。</summary>
    private void Rebuild(TabViewModel? cursor)
    {
        using var scope = UiScope.Enter(UiScopes.TabsOverflow);
        Rows.Clear();
        foreach (var tab in _pane.Tabs)
        {
            if (Matches(tab.Title, FilterText))
            {
                Rows.Add(new TabOverflowRow(tab));
            }
        }
        SetCursor(Rows.Any(r => ReferenceEquals(r.Tab, cursor)) ? cursor : Rows.FirstOrDefault()?.Tab);
    }

    private void SetCursor(TabViewModel? tab)
    {
        foreach (var row in Rows)
        {
            row.IsCursor = ReferenceEquals(row.Tab, tab);
        }
        OnPropertyChanged(nameof(Cursor));
    }
}
