using System.Diagnostics;
using TndFinder.Core.Layout;
using TndFinder.Core.Model;
using TndFinder.Core.Paths;
using TndFinder.Core.Time;

namespace TndFinder.Core.Workspaces;

/// <summary>
/// タブ・ペイン・グループの操作。すべての変更はここを通し、実際に何かが変わった公開操作ごとに
/// <see cref="Changed"/> を 1 回だけ発火する。各 Active*Index は操作後も常に有効な範囲に保つ。
/// </summary>
public sealed class WorkspaceService
{
    /// <summary>空のタブ (コンピューター) を表す特殊パス。</summary>
    public const string PcPath = "PC";

    public const int MaxClosedTabs = 200;

    /// <summary>1 つのタブが持つ、畳んだグループのキーの上限。超えたら古い物 (先頭) から捨てる。</summary>
    public const int MaxCollapsedGroups = 200;

    private readonly IClock _clock;

    /// <summary>
    /// 集めたタブを戻すための控え (親タブの Id → 集めた時の非表示のペインごとの控え、ペインの順)。メモリの中だけ
    /// (<see cref="Workspace"/> から辿れないので保存されない)。親タブごとに 1 段だけ。
    /// </summary>
    private readonly Dictionary<Guid, List<GatheredPane>> _gatherMemos = new();

    /// <summary>集めた時の非表示のペイン 1 つ: ペイン (戻すとき同じインスタンスを使う)、タブの Id の並び、アクティブなタブの Id。</summary>
    private sealed record GatheredPane(PaneModel Pane, List<Guid> TabIds, Guid? ActiveTabId);

    public WorkspaceService(Workspace ws, IClock clock)
    {
        Workspace = ws ?? throw new ArgumentNullException(nameof(ws));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        Repair();
        _lastActiveTab = ActiveTab; // 起動のときは書かない (保存した時刻のまま)
    }

    /// <summary>最後に <see cref="Changed"/> を知らせたときにアクティブだったタブ。<see cref="Raise"/> が入れ替わりを見て時刻を書く。</summary>
    private TabModel? _lastActiveTab;

    public Workspace Workspace { get; }

    public event Action? Changed;

    public GroupModel ActiveGroup => Workspace.Groups[Workspace.ActiveGroupIndex];

    public PaneModel ActivePane => ActiveGroup.Panes[ActiveGroup.ActivePaneIndex];

    public TabModel? ActiveTab
    {
        get
        {
            var pane = ActivePane;
            return pane.Tabs.Count == 0 ? null : pane.Tabs[pane.ActiveTabIndex];
        }
    }

    // ---- タブ ----

    public TabModel OpenTab(PaneModel pane, string path, bool activate = true, int? index = null, string? groupBy = null, IReadOnlyCollection<string>? collapsedGroups = null)
    {
        FindPane(pane);
        var tab = OpenTabCore(pane, path, index, groupBy, collapsedGroups);
        if (activate)
        {
            ActivateCore(Find(tab));
        }
        Raise();
        return tab;
    }

    /// <summary>Locked なら何もしない。ペインの唯一のタブが PC なら閉じても同じ状態になるので何もしない。</summary>
    public void CloseTab(TabModel tab)
    {
        var l = Find(tab);
        if (tab.Locked)
        {
            return;
        }
        if (IsNoOpClose(l.Pane, tab))
        {
            return;
        }
        RemoveTabAt(l.Pane, l.TabIndex);
        PushClosed(l.Group, l.Pane, l.TabIndex, tab);
        if (l.Pane.Tabs.Count == 0)
        {
            OpenTabCore(l.Pane, PcPath, null);
        }
        Raise();
    }

    public TabModel? ReopenLastClosed()
    {
        var closed = Workspace.ClosedTabs;
        if (closed.Count == 0)
        {
            return null;
        }
        var entry = closed[0];
        closed.RemoveAt(0);

        var pane = Workspace.Groups.FirstOrDefault(g => g.Id == entry.GroupId)?
            .Panes.FirstOrDefault(p => p.Id == entry.PaneId);
        int at;
        if (pane is null)
        {
            pane = ActivePane;
            at = pane.Tabs.Count;
        }
        else
        {
            at = Math.Clamp(entry.Index, 0, pane.Tabs.Count);
        }

        var tab = entry.Tab;
        InsertTab(pane, at, tab);
        ActivateCore(Find(tab));
        Raise();
        return tab;
    }

    public void ActivateTab(TabModel tab)
    {
        if (ActivateCore(Find(tab)))
        {
            Raise();
        }
    }

    /// <summary>
    /// Locked なら同じペインの末尾に新しいタブを開いてそちらをアクティブにする。
    /// それ以外は HistoryIndex より後ろの履歴を捨てて末尾に追加する。同じパスなら何もしない。
    /// </summary>
    public void Navigate(TabModel tab, string path)
    {
        if (NavigateCore(Find(tab), PathNormalizer.Normalize(path, null)))
        {
            Raise();
        }
    }

    public bool CanGoBack(TabModel tab) => tab.HistoryIndex > 0 && tab.HistoryIndex < tab.History.Count;

    public bool CanGoForward(TabModel tab) => tab.HistoryIndex >= 0 && tab.HistoryIndex < tab.History.Count - 1;

    /// <summary>履歴の位置だけを動かす。Locked なら移動先を新しいタブで開く。</summary>
    public void GoBack(TabModel tab) => StepHistory(tab, -1);

    /// <summary>履歴の位置だけを動かす。Locked なら移動先を新しいタブで開く。</summary>
    public void GoForward(TabModel tab) => StepHistory(tab, +1);

    /// <summary>
    /// 履歴の任意の位置へ移る (戻るボタンの履歴メニュー)。今の位置・範囲外は何もしない。
    /// Locked なら移動先を新しいタブで開く (タブの履歴は変えない)。
    /// </summary>
    public void GoToHistory(TabModel tab, int index)
    {
        var l = Find(tab);
        if (index < 0 || index >= tab.History.Count || index == tab.HistoryIndex)
        {
            return;
        }
        var target = tab.History[index];
        if (tab.Locked)
        {
            OpenLockedTarget(l, target);
        }
        else
        {
            tab.HistoryIndex = index;
            tab.IntendedPath = target;
        }
        Raise();
    }

    /// <summary>
    /// 親フォルダーへ Navigate する (Locked なら同じペインの末尾に新しいタブを開く)。
    /// ドライブ・共有のルート、特殊パス、不正なパスでは何もしない。
    /// </summary>
    public void GoUp(TabModel tab)
    {
        var l = Find(tab);
        if (PathNormalizer.ParentOf(tab.IntendedPath) is not { } parent)
        {
            return;
        }
        if (NavigateCore(l, parent))
        {
            Raise();
        }
    }

    /// <summary>ピンの付け外しと同時に、タブをペイン内のピン済みタブの直後へ移す。非表示のペインのタブにも効く (そのペインの中で動く)。</summary>
    public void SetPinned(TabModel tab, bool pinned)
    {
        var l = Find(tab, includeHidden: true);
        if (tab.Pinned == pinned)
        {
            return;
        }
        var pane = l.Pane;
        var active = pane.Tabs[pane.ActiveTabIndex];
        pane.Tabs.RemoveAt(l.TabIndex);
        tab.Pinned = pinned;
        pane.Tabs.Insert(pane.Tabs.FindLastIndex(t => t.Pinned) + 1, tab);
        pane.ActiveTabIndex = pane.Tabs.IndexOf(active);
        Raise();
    }

    /// <summary>
    /// グループ化の列を変える (null = なし)。<see cref="TndFinder.Core.Listing.ListingColumns.IsKnown"/> でない値は null として扱う。
    /// 非表示のペインのタブにも効く。同じ値なら何もしない (畳んだキーも残す)。値が変わったら、そのタブの畳んだ見出しのキー
    /// (<see cref="TabModel.CollapsedGroups"/>) も空にする (列ごとのキーなので持ち越さない)。
    /// </summary>
    public void SetGroupBy(TabModel tab, string? groupBy)
    {
        Find(tab, includeHidden: true);
        var value = TndFinder.Core.Listing.ListingColumns.IsKnown(groupBy) ? groupBy : null;
        if (tab.GroupBy == value)
        {
            return;
        }
        tab.GroupBy = value;
        // 畳んだ見出しのキーは、グループ化の列ごとの物 (更新日時で畳んだ物を名前のグループへ持ち越さない。設計書 4.3)
        tab.CollapsedGroups = null;
        Raise();
    }

    /// <summary>
    /// 見出し 1 つを畳む (<paramref name="collapsed"/> が true、末尾に足す。200 を超えたら先頭から捨てる) か開く (外す。空になったら null)。
    /// グループ化の無いタブへの「畳む」は何もしない (false)。「開く」は、キーがあれば外す。
    /// 変わったら true で、そのときだけ <see cref="Changed"/> を 1 回発火する。非表示のペインのタブにも効く。
    /// </summary>
    public bool SetGroupCollapsed(TabModel tab, string key, bool collapsed)
    {
        ArgumentNullException.ThrowIfNull(key);
        Find(tab, includeHidden: true);
        if (key.Length == 0)
        {
            return false; // 空のキーは持たない (WorkspaceCheck も落とす)
        }
        var list = tab.CollapsedGroups;
        var index = list?.IndexOf(key) ?? -1;
        if (collapsed)
        {
            // グループ化の無いタブは畳んだキーを持たない (起動時の検査が捨てて直した数に入れるため)
            if (index >= 0 || tab.GroupBy is null)
            {
                return false;
            }
            var next = new List<string>(list ?? new List<string>()) { key };
            tab.CollapsedGroups = KeepLast(next);
        }
        else
        {
            if (index < 0)
            {
                return false;
            }
            var next = new List<string>(list!);
            next.RemoveAt(index);
            tab.CollapsedGroups = next.Count == 0 ? null : next;
        }
        Raise();
        return true;
    }

    /// <summary>
    /// 畳んだ見出しを全部置き換える (「すべて折りたたむ」「すべて展開」)。重なりを落とし、200 を超えたら先頭から捨て、空は null にする。
    /// 並びまで同じなら何もしない (false)。同じ集合でも並びが違えば変わったと数える (並びは古い物から捨てる順を決めるため)。
    /// グループ化の無いタブの置き換え先は null (キーを持っていれば消して true、無ければ false)。
    /// 渡した並びは写して持つ。変わったら true で、そのときだけ <see cref="Changed"/> を 1 回発火する。非表示のペインのタブにも効く。
    /// </summary>
    public bool SetCollapsedGroups(TabModel tab, IReadOnlyCollection<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        Find(tab, includeHidden: true);
        // グループ化の無いタブは畳んだキーを持たない (起動時の検査が捨てて直した数に入れるため。持っていれば消す)
        var next = tab.GroupBy is null ? null : NormalizeKeys(keys);
        var current = tab.CollapsedGroups;
        if ((current is null or { Count: 0 } && next is null) || (current is not null && next is not null && current.SequenceEqual(next, StringComparer.Ordinal)))
        {
            if (current is { Count: 0 })
            {
                tab.CollapsedGroups = null; // 空の一覧を残さない (保存で [] が書かれる)。変わった扱いにはしない
            }
            return false;
        }
        tab.CollapsedGroups = next;
        Raise();
        return true;
    }

    /// <summary>重なり (大文字・小文字を区別する) と null を落とし、上限で切った新しい一覧。空なら null。入ってきた一覧は書き換えない。</summary>
    private static List<string>? NormalizeKeys(IReadOnlyCollection<string> keys)
    {
        var distinct = new List<string>(Math.Min(keys.Count, MaxCollapsedGroups));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (!string.IsNullOrEmpty(key) && seen.Add(key))
            {
                distinct.Add(key);
            }
        }
        return distinct.Count == 0 ? null : KeepLast(distinct);
    }

    /// <summary>
    /// 上限 (<see cref="MaxCollapsedGroups"/>) を超えた分を先頭 (古い物) から捨てる。入ってきた一覧は書き換えない。
    /// 返す一覧は中身ぴったりの大きさ (入力が大きな配列を持っていても、それを引き継がない)。
    /// </summary>
    private static List<string> KeepLast(List<string> keys)
    {
        var start = Math.Max(0, keys.Count - MaxCollapsedGroups);
        return keys.GetRange(start, keys.Count - start);
    }

    /// <summary>非表示のペインのタブにも効く。</summary>
    public void SetLocked(TabModel tab, bool locked)
    {
        Find(tab, includeHidden: true);
        if (tab.Locked == locked)
        {
            return;
        }
        tab.Locked = locked;
        Raise();
    }

    /// <summary>
    /// index は移動前の <paramref name="to"/> の並びでの挿入位置 (この位置にあるタブの前に入る)。
    /// 同じペイン内では取り除いた分を詰めて解釈する。アクティブだったタブは移動先でもアクティブ。
    /// </summary>
    public void MoveTab(TabModel tab, PaneModel to, int index)
    {
        var from = Find(tab);
        var (toGroupIndex, toGroup, toPaneIndex) = FindPane(to);

        if (ReferenceEquals(from.Pane, to))
        {
            var at = Math.Clamp(index, 0, to.Tabs.Count);
            if (at > from.TabIndex)
            {
                at--;
            }
            if (at == from.TabIndex)
            {
                return;
            }
            var active = to.Tabs[to.ActiveTabIndex];
            to.Tabs.RemoveAt(from.TabIndex);
            to.Tabs.Insert(at, tab);
            to.ActiveTabIndex = to.Tabs.IndexOf(active);
            Raise();
            return;
        }

        var wasActiveInPane = from.Pane.ActiveTabIndex == from.TabIndex;
        var wasActivePane = ReferenceEquals(ActivePane, from.Pane);
        RemoveTabAt(from.Pane, from.TabIndex);
        if (from.Pane.Tabs.Count == 0)
        {
            OpenTabCore(from.Pane, PcPath, null);
        }
        var dest = Math.Clamp(index, 0, to.Tabs.Count);
        InsertTab(to, dest, tab);
        if (wasActiveInPane)
        {
            to.ActiveTabIndex = dest;
            if (wasActivePane)
            {
                Workspace.ActiveGroupIndex = toGroupIndex;
                toGroup.ActivePaneIndex = toPaneIndex;
            }
        }
        Raise();
    }

    /// <summary>
    /// 挿入位置 index を、移動先のピン留めの範囲 (左端から pinnedCount 個) を崩さない位置に収める。
    /// ピン留めのタブはピン留めの範囲の中 (0〜pinnedCount)、それ以外はその右 (pinnedCount〜count) だけに入る。
    /// index・count は移動前の移動先の並びで数える (<see cref="MoveTab"/> と同じ解釈)。
    /// 同じペインの中の並べ替えなら、pinnedCount と count は動かすタブ自身を含む。
    /// </summary>
    public static int ClampMoveIndex(bool pinned, int pinnedCount, int count, int index) =>
        pinned ? Math.Clamp(index, 0, pinnedCount) : Math.Clamp(index, pinnedCount, count);

    /// <summary><see cref="ClampMoveIndex(bool, int, int, int)"/> を、移動先 <paramref name="to"/> の今の並びで数えて呼ぶ。</summary>
    public static int ClampMoveIndex(TabModel tab, PaneModel to, int index) =>
        ClampMoveIndex(tab.Pinned, to.Tabs.Count(t => t.Pinned), to.Tabs.Count, index);

    /// <summary>
    /// タブを 1 つ閉じる操作 (× ・中クリック・右クリックの「閉じる」・tab.close) の前に何をするか。
    /// ロックしたタブは閉じない (確認もしない)。ピン留めのタブは確認してから閉じる。それ以外はそのまま閉じる。
    /// 「他を閉じる / 左を閉じる / 右を閉じる」はピン留めとロックを残すので、この規則は使わない。
    /// </summary>
    public static TabCloseKind CloseKindOf(TabModel tab) =>
        tab.Locked ? TabCloseKind.Never : tab.Pinned ? TabCloseKind.ConfirmFirst : TabCloseKind.Close;

    /// <summary>
    /// <see cref="CloseKindOf"/> に、閉じても何も変わらない場合 (ペインに PC のタブ 1 つだけ。<see cref="CloseTab"/> は何もしない) を
    /// <see cref="TabCloseKind.Never"/> として加えたもの。ピン留めでも確認しない (「はい」と答えても閉じないため)。タブが作業場に無ければ ArgumentException。
    /// </summary>
    public TabCloseKind CloseKindFor(TabModel tab)
    {
        var l = Find(tab);
        return IsNoOpClose(l.Pane, tab) ? TabCloseKind.Never : CloseKindOf(tab);
    }

    /// <summary>ペインの最後の PC のタブ: 閉じると PC のタブが 1 つ開き直されるだけなので、閉じない。</summary>
    private static bool IsNoOpClose(PaneModel pane, TabModel tab) => pane.Tabs.Count == 1 && IsPc(tab);

    /// <summary>keep 以外を閉じる。Locked と Pinned は残す。</summary>
    public void CloseOtherTabs(TabModel keep) => CloseWhere(keep, (i, k) => i != k);

    /// <summary>keep より左を閉じる。Locked と Pinned は残す。</summary>
    public void CloseTabsToLeft(TabModel keep) => CloseWhere(keep, (i, k) => i < k);

    /// <summary>keep より右を閉じる。Locked と Pinned は残す。</summary>
    public void CloseTabsToRight(TabModel keep) => CloseWhere(keep, (i, k) => i > k);

    // ---- ペイン・グループ ----

    /// <summary>
    /// 分割の種類を変える (設計書 0.2.3 の 3.4)。ペインとタブは作り直さず、同じインスタンスを動かす。
    /// 減らす (n → m): <see cref="GroupModel.Panes"/> の m 番目以降を、順番のまま <see cref="GroupModel.HiddenPanes"/> の先頭へ移す
    /// (タブは動かさない)。アクティブなペインが隠れるなら、残る最後のペインをアクティブにする (そのペインのアクティブなタブは変えない)。
    /// 増やす (m → k): HiddenPanes の先頭から、順番のまま Panes の末尾へ戻し、足りない分だけ PC のタブ 1 つのペインを作る。
    /// 離れる種類の比は写しを <see cref="GroupModel.RatiosByKind"/> に入れ、入る種類の比は、そこにあって個数が合えばその写し、無ければ既定。
    /// </summary>
    public void ChangeLayout(GroupModel g, SplitKind kind)
    {
        FindGroup(g);
        if (g.Layout.Kind == kind)
        {
            return;
        }
        // 壊れた状態 (null の一覧。読み込みの検査と Repair が直すので、ふつうは起きない) で例外になる物は、ペインを動かす前に確かめて読む
        // (途中で投げて、見える一覧からも非表示の一覧からも消えたペインを作らない)
        if (g.HiddenPanes is not { } hidden || g.RatiosByKind is not { } byKind)
        {
            throw new InvalidOperationException("The group's hidden panes or ratios by kind are missing.");
        }
        var count = PaneLayout.PaneCount(kind);
        var defaults = PaneLayout.Default(kind);
        var leaving = (g.Layout.Ratios ?? Array.Empty<double>()).ToArray();
        var ratios = byKind.TryGetValue(kind, out var stored) && stored is not null && stored.Length == defaults.Ratios.Length
            ? stored.ToArray()
            : defaults.Ratios;
        if (g.Panes.Count > count)
        {
            var hiding = g.Panes.GetRange(count, g.Panes.Count - count);
            g.Panes.RemoveRange(count, hiding.Count);
            hidden.InsertRange(0, hiding);
            if (g.ActivePaneIndex >= count)
            {
                g.ActivePaneIndex = count - 1;
            }
        }
        else if (g.Panes.Count < count)
        {
            var back = Math.Min(count - g.Panes.Count, hidden.Count);
            g.Panes.AddRange(hidden.GetRange(0, back));
            hidden.RemoveRange(0, back);
        }
        while (g.Panes.Count < count)
        {
            g.Panes.Add(NewPcPane());
        }
        byKind[g.Layout.Kind] = leaving;
        g.Layout = new PaneLayout { Kind = kind, Ratios = ratios };
        // 分割を変えたら、集めたタブは戻せない (戻す先のペインの並びが変わる)
        _gatherMemos.Remove(g.Id);
        Raise();
    }

    /// <summary>
    /// 見えているペイン 2 つ (<see cref="GroupModel.Panes"/> の a と b。0 から) の位置を入れ替える (R06)。同じインスタンスを動かす。
    /// 範囲の外か a == b なら何も変えず、知らせも上げない。アクティブなペインは同じペインのまま (添字を知らせの前に合わせる)。
    /// 分割の種類・比率・非表示のペイン・集めたタブの控えには触らない。
    /// </summary>
    public void SwapPanes(GroupModel g, int a, int b)
    {
        FindGroup(g);
        if (a == b || a < 0 || b < 0 || a >= g.Panes.Count || b >= g.Panes.Count)
        {
            return;
        }
        (g.Panes[a], g.Panes[b]) = (g.Panes[b], g.Panes[a]);
        if (g.ActivePaneIndex == a)
        {
            g.ActivePaneIndex = b;
        }
        else if (g.ActivePaneIndex == b)
        {
            g.ActivePaneIndex = a;
        }
        Raise();
    }

    /// <summary>
    /// 非表示のペインのタブを、その親タブのアクティブなペインへ集め、非表示のペインを無くす (設計書 0.2.3 の 3.4)。戻り値は集めたタブの数。
    /// 順はペインの順・その中のタブの順。入れる位置は <see cref="InsertIndexAtEnd"/> (ピン留めのタブはピン留めの範囲の末尾、それ以外は末尾)。
    /// 行き先のアクティブなタブは同じタブのまま。<see cref="UndoGather"/> 用の控えを作り、前の控えを捨てる (1 段だけ)。
    /// 非表示のペインが無ければ 0 で、何も変えず、知らせも上げず、控えも捨てない (集めていない)。
    /// </summary>
    public int GatherHiddenTabs(GroupModel g)
    {
        FindGroup(g);
        var hidden = g.HiddenPanes;
        if (hidden is not { Count: > 0 })
        {
            return 0;
        }
        var dest = g.Panes[g.ActivePaneIndex];
        var active = dest.Tabs[dest.ActiveTabIndex];
        var memo = new List<GatheredPane>(hidden.Count);
        var count = 0;
        foreach (var pane in hidden)
        {
            memo.Add(new GatheredPane(
                pane,
                pane.Tabs.Select(t => t.Id).ToList(),
                pane.Tabs.Count > 0 ? pane.Tabs[Math.Clamp(pane.ActiveTabIndex, 0, pane.Tabs.Count - 1)].Id : null));
            foreach (var tab in pane.Tabs)
            {
                dest.Tabs.Insert(InsertIndexAtEnd(dest, tab.Pinned), tab);
                count++;
            }
            // 外したペインはタブを持たない (同じタブを 2 か所に置かない)。インスタンスは控えが持ち、戻すときに使う
            pane.Tabs.Clear();
            pane.ActiveTabIndex = 0;
        }
        hidden.Clear();
        dest.ActiveTabIndex = dest.Tabs.IndexOf(active);
        _gatherMemos[g.Id] = memo;
        Raise();
        return count;
    }

    /// <summary>その親タブに、集めたタブを戻す控えがあるか (分割のメニューの「集めたタブを元のペインへ戻す」)。作業場に無い親タブは false。</summary>
    public bool CanUndoGather(GroupModel g)
    {
        ArgumentNullException.ThrowIfNull(g);
        return _gatherMemos.ContainsKey(g.Id);
    }

    /// <summary>
    /// 集めたタブを元のペインへ戻す (設計書 0.2.3 の 3.4)。戻り値は帰ったタブの数 (閉じた・ほかの親タブへ移したタブ、足した PC のタブは数えない)。
    /// 控えのタブのうち、今もこの親タブの見えるペインにある物だけを (Id で探す) 今いるペインから抜き、控えのペインを控えの順に
    /// <see cref="GroupModel.HiddenPanes"/> へ作り直す (同じ Id・同じインスタンス)。ペインの中は、ピン留めのタブを先に、それぞれの中は控えの順。
    /// アクティブなタブは控えのアクティブなタブが残っていればそれ、無ければ先頭。タブが 1 つも残らないペインは作らない。
    /// 抜いたペインのアクティブなタブは閉じる・移すときと同じ決まり (<see cref="RemoveTabAt"/>) で決め、空になれば PC のタブを 1 つ入れる。
    /// 控えは 1 回で使い切る。控えが無い・1 つも残っていなければ 0 で、何も変えず、知らせも上げない。
    /// </summary>
    public int UndoGather(GroupModel g)
    {
        FindGroup(g);
        if (!_gatherMemos.Remove(g.Id, out var memo))
        {
            return 0;
        }
        var where = new Dictionary<Guid, (PaneModel Pane, TabModel Tab)>();
        foreach (var pane in g.Panes)
        {
            foreach (var tab in pane.Tabs)
            {
                where.TryAdd(tab.Id, (pane, tab));
            }
        }
        var recreated = new List<PaneModel>();
        var count = 0;
        foreach (var gathered in memo)
        {
            var back = new List<TabModel>();
            foreach (var id in gathered.TabIds)
            {
                if (!where.Remove(id, out var at))
                {
                    continue; // 閉じた・ほかの親タブへ移した
                }
                RemoveTabAt(at.Pane, at.Pane.Tabs.IndexOf(at.Tab));
                if (at.Pane.Tabs.Count == 0)
                {
                    OpenTabCore(at.Pane, PcPath, null);
                }
                back.Add(at.Tab);
            }
            if (back.Count == 0)
            {
                continue;
            }
            var pane = gathered.Pane;
            pane.Tabs.Clear();
            pane.Tabs.AddRange(back.Where(t => t.Pinned));
            pane.Tabs.AddRange(back.Where(t => !t.Pinned));
            var ai = pane.Tabs.FindIndex(t => t.Id == gathered.ActiveTabId);
            pane.ActiveTabIndex = ai >= 0 ? ai : 0;
            recreated.Add(pane);
            count += back.Count;
        }
        if (count == 0)
        {
            return 0;
        }
        g.HiddenPanes.AddRange(recreated);
        Raise();
        return count;
    }

    /// <summary>
    /// ペインの「末尾」へタブを入れるときの位置: ピン留めのタブはピン留めの範囲の末尾、それ以外はペインの末尾
    /// (ピン留めのタブは左端にまとまる)。決まりはここだけにある: App の PaneViewModel.InsertIndexAtEnd はこれを呼ぶだけ。
    /// </summary>
    public static int InsertIndexAtEnd(PaneModel pane, bool pinned) =>
        pinned ? pane.Tabs.Count(t => t.Pinned) : pane.Tabs.Count;

    /// <summary>
    /// 分割線の位置だけを変える (分割線のドラッグ)。値は <see cref="SplitGridMath.MinRatio"/>〜
    /// <see cref="SplitGridMath.MaxRatio"/> に収めて複製を持つ。個数が種類と合わない・有限でない値は ArgumentException。
    /// 変化が無ければ何もしない。
    /// </summary>
    public void SetLayoutRatios(GroupModel g, double[] ratios)
    {
        FindGroup(g);
        ArgumentNullException.ThrowIfNull(ratios);
        var expected = PaneLayout.Default(g.Layout.Kind).Ratios.Length;
        if (ratios.Length != expected || ratios.Any(v => !double.IsFinite(v)))
        {
            throw new ArgumentException($"Expected {expected} finite ratios for {g.Layout.Kind}.", nameof(ratios));
        }
        var clamped = ratios.Select(v => Math.Clamp(v, SplitGridMath.MinRatio, SplitGridMath.MaxRatio)).ToArray();
        if (g.Layout.Ratios.SequenceEqual(clamped))
        {
            return;
        }
        g.Layout = new PaneLayout { Kind = g.Layout.Kind, Ratios = clamped };
        Raise();
    }

    /// <summary>
    /// タブの表示設定 (表示形式・列・並べ替え) を置き換える。複製を持つ (呼び出し側があとで書き換えても影響しない)。
    /// 中身が同じなら何もしない。変わったら <see cref="Changed"/> を 1 回。非表示のペインのタブにも効く
    /// (隠す前に始まった絞り込みの保存・終了前の保存が、隠したあとに届く)。
    /// </summary>
    public void SetView(TabModel tab, ViewSettings view)
    {
        Find(tab, includeHidden: true);
        ArgumentNullException.ThrowIfNull(view);
        var cur = tab.View;
        if (cur is not null
            && cur.Mode == view.Mode
            && string.Equals(cur.SortColumn, view.SortColumn, StringComparison.Ordinal)
            && cur.SortDescending == view.SortDescending
            && string.Equals(cur.Filter, view.Filter, StringComparison.Ordinal)
            && (cur.Columns ?? new()).SequenceEqual(view.Columns ?? new()))
        {
            return;
        }
        tab.View = new ViewSettings
        {
            Mode = view.Mode,
            Columns = (view.Columns ?? new()).ToList(),
            SortColumn = view.SortColumn,
            SortDescending = view.SortDescending,
            Filter = view.Filter,
        };
        Raise();
    }

    /// <summary>PC タブ 1 つの単一ペインのグループを末尾に追加する。アクティブなグループは変えない。</summary>
    public GroupModel AddGroup(string name)
    {
        var g = new GroupModel
        {
            Id = Guid.NewGuid(),
            Name = name,
            Layout = PaneLayout.Default(SplitKind.Single),
            Panes = new List<PaneModel> { NewPcPane() },
        };
        Workspace.Groups.Add(g);
        Raise();
        return g;
    }

    /// <summary>
    /// 中の全タブを、ペイン (<see cref="GroupModel.AllPanes"/> の順。非表示のペインは見えるペインのあと)・タブの順に
    /// ClosedTabs へ入れる (最後のタブが先頭)。最後の 1 グループは消せない。
    /// </summary>
    public void RemoveGroup(GroupModel g)
    {
        var gi = FindGroup(g);
        if (Workspace.Groups.Count <= 1)
        {
            throw new InvalidOperationException("The last group cannot be removed.");
        }
        foreach (var pane in g.AllPanes())
        {
            for (var i = 0; i < pane.Tabs.Count; i++)
            {
                PushClosed(g, pane, i, pane.Tabs[i]);
            }
        }
        Workspace.Groups.RemoveAt(gi);
        _gatherMemos.Remove(g.Id);
        var active = Workspace.ActiveGroupIndex;
        if (gi < active)
        {
            active--;
        }
        else if (gi == active)
        {
            active = Math.Max(0, gi - 1);
        }
        Workspace.ActiveGroupIndex = active;
        Raise();
    }

    public void RenameGroup(GroupModel g, string name)
    {
        FindGroup(g);
        if (string.Equals(g.Name, name, StringComparison.Ordinal))
        {
            return;
        }
        g.Name = name;
        Raise();
    }

    /// <summary>左ペインの表示をこの親タブで覚える (null で忘れる)。値が同じなら何もしない。</summary>
    public void SetSideVisible(GroupModel g, bool? visible)
    {
        FindGroup(g);
        if (g.SideVisible == visible)
        {
            return;
        }
        g.SideVisible = visible;
        Raise();
    }

    /// <summary>index は移動前の並びでの挿入位置 (MoveTab と同じ解釈)。</summary>
    public void MoveGroup(GroupModel g, int index)
    {
        var gi = FindGroup(g);
        var groups = Workspace.Groups;
        var at = Math.Clamp(index, 0, groups.Count);
        if (at > gi)
        {
            at--;
        }
        if (at == gi)
        {
            return;
        }
        var active = ActiveGroup;
        groups.RemoveAt(gi);
        groups.Insert(at, g);
        Workspace.ActiveGroupIndex = groups.IndexOf(active);
        Raise();
    }

    public void ActivateGroup(GroupModel g)
    {
        var gi = FindGroup(g);
        if (Workspace.ActiveGroupIndex == gi)
        {
            return;
        }
        Workspace.ActiveGroupIndex = gi;
        Raise();
    }

    public void ActivatePane(PaneModel pane)
    {
        var (gi, g, pi) = FindPane(pane);
        if (Workspace.ActiveGroupIndex == gi && g.ActivePaneIndex == pi)
        {
            return;
        }
        Workspace.ActiveGroupIndex = gi;
        g.ActivePaneIndex = pi;
        Raise();
    }

    // ---- 作業場ごと ----

    /// <summary>
    /// 復元ポイントから戻す: 中身 (グループ・閉じたタブ・お気に入り・アクティブな位置) を <paramref name="restored"/> のものに置き換える。
    /// <see cref="Workspace"/> のインスタンスは同じまま (参照を持っている側はそのまま使える)。空のグループ・ペインは
    /// 読み込み時と同じく埋め、範囲外の Active*Index は収める。<see cref="Changed"/> を 1 回発火する。
    /// ViewModel は古いモデルを指しているので、呼び出し側が作り直す (MainViewModel.ReloadWorkspace)。
    /// <para>
    /// 入ってきた物は、今の状態に触る前に <see cref="WorkspaceCheck.Prepare"/> で写しの上で検査して直し、その写しを使う (Task 6 A5)。
    /// 使えなければ (新しい版・使えるグループが無い) 今の状態を変えずに <see cref="InvalidWorkspaceException"/> (理由は Message)。
    /// </para>
    /// </summary>
    public void Replace(Workspace restored)
    {
        ArgumentNullException.ThrowIfNull(restored);
        if (ReferenceEquals(restored, Workspace))
        {
            throw new ArgumentException("Cannot replace the workspace with itself.", nameof(restored));
        }
        var check = WorkspaceCheck.Prepare(restored);
        if (check.Workspace is not { } clean)
        {
            throw new InvalidWorkspaceException(check.Problem ?? "作業場の形が正しくありません");
        }
        Workspace.SchemaVersion = clean.SchemaVersion;
        Workspace.Groups = clean.Groups;
        Workspace.ActiveGroupIndex = clean.ActiveGroupIndex;
        Workspace.ClosedTabs = clean.ClosedTabs;
        Workspace.Favorites = clean.Favorites;
        // 作業場を入れ替えたら (復元・取り込み)、集めたタブは戻せない。同じ Id の親タブが入ってきても使わない
        _gatherMemos.Clear();
        Repair();
        _lastActiveTab = ActiveTab; // 復元・取り込みでは書かない (保存した時刻のまま)
        Raise();
    }

    // ---- お気に入り ----

    /// <summary>
    /// 末尾に足す。パスは正規形、名前は前後の空白を除く (空なら表示側が場所の名前を出す)。
    /// 同じ場所 (正規形で大小無視) が既にあれば足さずに null (Changed なし)。パスが空なら ArgumentException。
    /// </summary>
    public Favorite? AddFavorite(string name, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("The favorite path is empty.", nameof(path));
        }
        var normalized = PathNormalizer.Normalize(path, null);
        if (Workspace.Favorites.Any(f => string.Equals(PathNormalizer.Normalize(f.Path, null), normalized, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }
        var favorite = new Favorite { Name = (name ?? "").Trim(), Path = normalized };
        Workspace.Favorites.Add(favorite);
        Raise();
        return favorite;
    }

    public void RemoveFavorite(Favorite favorite)
    {
        Workspace.Favorites.RemoveAt(FindFavorite(favorite));
        Raise();
    }

    /// <summary>前後の空白を除いた名前に変える。空白だけ・同じ名前なら何もしない。</summary>
    public void RenameFavorite(Favorite favorite, string name)
    {
        FindFavorite(favorite);
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0 || string.Equals(favorite.Name, trimmed, StringComparison.Ordinal))
        {
            return;
        }
        favorite.Name = trimmed;
        Raise();
    }

    /// <summary>index は移動前の並びでの挿入位置 (<see cref="MoveGroup"/> と同じ解釈)。</summary>
    public void MoveFavorite(Favorite favorite, int index)
    {
        var fi = FindFavorite(favorite);
        var list = Workspace.Favorites;
        var at = Math.Clamp(index, 0, list.Count);
        if (at > fi)
        {
            at--;
        }
        if (at == fi)
        {
            return;
        }
        list.RemoveAt(fi);
        list.Insert(at, favorite);
        Raise();
    }

    private int FindFavorite(Favorite favorite)
    {
        ArgumentNullException.ThrowIfNull(favorite);
        // 参照で探す (同じ名前・パスの別のインスタンスと取り違えない)
        for (var i = 0; i < Workspace.Favorites.Count; i++)
        {
            if (ReferenceEquals(Workspace.Favorites[i], favorite))
            {
                return i;
            }
        }
        throw new ArgumentException("The favorite is not in this workspace.", nameof(favorite));
    }

    // ---- 内部 ----

    private readonly record struct TabLocation(int GroupIndex, GroupModel Group, int PaneIndex, PaneModel Pane, int TabIndex, TabModel Tab);

    /// <summary>
    /// タブの場所。既定では見えるペインだけを探す (非表示のペインのタブは「この作業場に無い」として ArgumentException)。
    /// <paramref name="includeHidden"/> なら非表示のペインも探し、そこで見つけたときの PaneIndex は -1。
    /// 非表示も探すのは、隠れたあとに遅れて届いても効かせる SetView・SetPinned・SetLocked だけ (設計書 0.2.3 の 3.4)。
    /// </summary>
    private TabLocation Find(TabModel tab, bool includeHidden = false)
    {
        ArgumentNullException.ThrowIfNull(tab);
        var groups = Workspace.Groups;
        for (var gi = 0; gi < groups.Count; gi++)
        {
            var panes = groups[gi].Panes;
            for (var pi = 0; pi < panes.Count; pi++)
            {
                var ti = panes[pi].Tabs.IndexOf(tab);
                if (ti >= 0)
                {
                    return new TabLocation(gi, groups[gi], pi, panes[pi], ti, tab);
                }
            }
            if (includeHidden)
            {
                foreach (var hidden in groups[gi].HiddenPanes)
                {
                    var ti = hidden.Tabs.IndexOf(tab);
                    if (ti >= 0)
                    {
                        return new TabLocation(gi, groups[gi], -1, hidden, ti, tab);
                    }
                }
            }
        }
        throw new ArgumentException("The tab is not in this workspace.", nameof(tab));
    }

    private (int GroupIndex, GroupModel Group, int PaneIndex) FindPane(PaneModel pane)
    {
        ArgumentNullException.ThrowIfNull(pane);
        var groups = Workspace.Groups;
        for (var gi = 0; gi < groups.Count; gi++)
        {
            var pi = groups[gi].Panes.IndexOf(pane);
            if (pi >= 0)
            {
                return (gi, groups[gi], pi);
            }
        }
        throw new ArgumentException("The pane is not in this workspace.", nameof(pane));
    }

    private int FindGroup(GroupModel g)
    {
        ArgumentNullException.ThrowIfNull(g);
        var gi = Workspace.Groups.IndexOf(g);
        return gi >= 0 ? gi : throw new ArgumentException("The group is not in this workspace.", nameof(g));
    }

    private static bool IsPc(TabModel tab) =>
        string.Equals(tab.IntendedPath.Trim(), PcPath, StringComparison.OrdinalIgnoreCase);

    private TabModel OpenTabCore(PaneModel pane, string path, int? index, string? groupBy = null, IReadOnlyCollection<string>? collapsedGroups = null)
    {
        var normalized = PathNormalizer.Normalize(path, null);
        var knownGroupBy = TndFinder.Core.Listing.ListingColumns.IsKnown(groupBy) ? groupBy : null;
        var tab = new TabModel
        {
            Id = Guid.NewGuid(),
            IntendedPath = normalized,
            History = new List<string> { normalized },
            HistoryIndex = 0,
            View = new ViewSettings(),
            GroupBy = knownGroupBy,
            // 写しを持つ (元のタブと同じ並びのインスタンスを共有しない)。グループ化が無いタブには持たせない
            CollapsedGroups = knownGroupBy is null || collapsedGroups is null ? null : NormalizeKeys(collapsedGroups),
            // LastActivated は書かない (1 回も使っていない)。アクティブになるときに ActivateCore か Raise が書く (0.4.1。検索の窓で、背後に開いたタブを使ったタブの後ろに並べる)
        };
        InsertTab(pane, Math.Clamp(index ?? pane.Tabs.Count, 0, pane.Tabs.Count), tab);
        return tab;
    }

    private PaneModel NewPcPane()
    {
        var pane = new PaneModel { Id = Guid.NewGuid() };
        OpenTabCore(pane, PcPath, null);
        return pane;
    }

    /// <summary>挿入してもアクティブなタブが変わらないように ActiveTabIndex をずらす。</summary>
    private static void InsertTab(PaneModel pane, int at, TabModel tab)
    {
        var hadTabs = pane.Tabs.Count > 0;
        pane.Tabs.Insert(at, tab);
        if (!hadTabs)
        {
            pane.ActiveTabIndex = 0;
        }
        else if (at <= pane.ActiveTabIndex)
        {
            pane.ActiveTabIndex++;
        }
    }

    /// <summary>アクティブなタブを消したときは同じ位置 (右隣)、末尾なら左隣をアクティブにする。</summary>
    private static void RemoveTabAt(PaneModel pane, int index)
    {
        pane.Tabs.RemoveAt(index);
        if (index < pane.ActiveTabIndex)
        {
            pane.ActiveTabIndex--;
        }
        pane.ActiveTabIndex = Math.Clamp(pane.ActiveTabIndex, 0, Math.Max(0, pane.Tabs.Count - 1));
    }

    private void PushClosed(GroupModel g, PaneModel pane, int index, TabModel tab)
    {
        var closed = Workspace.ClosedTabs;
        closed.Insert(0, new ClosedTab
        {
            ClosedAt = _clock.UtcNow,
            GroupId = g.Id,
            PaneId = pane.Id,
            Index = index,
            Tab = tab,
        });
        if (closed.Count > MaxClosedTabs)
        {
            closed.RemoveRange(MaxClosedTabs, closed.Count - MaxClosedTabs);
        }
    }

    private bool ActivateCore(TabLocation l)
    {
        var changed = false;
        if (Workspace.ActiveGroupIndex != l.GroupIndex)
        {
            Workspace.ActiveGroupIndex = l.GroupIndex;
            changed = true;
        }
        if (l.Group.ActivePaneIndex != l.PaneIndex)
        {
            l.Group.ActivePaneIndex = l.PaneIndex;
            changed = true;
        }
        if (l.Pane.ActiveTabIndex != l.TabIndex)
        {
            l.Pane.ActiveTabIndex = l.TabIndex;
            changed = true;
        }
        return Stamp(l.Tab) || changed;
    }

    /// <summary>タブに「最後に使った時刻」を書く。変わったら true (検索の窓は、この時刻の新しい順に並べる)。</summary>
    private bool Stamp(TabModel tab)
    {
        var now = _clock.UtcNow;
        if (tab.LastActivated == now)
        {
            return false;
        }
        tab.LastActivated = now;
        return true;
    }

    private bool NavigateCore(TabLocation l, string normalized)
    {
        var tab = l.Tab;
        if (string.Equals(PathNormalizer.Normalize(tab.IntendedPath, null), normalized, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (tab.Locked)
        {
            OpenLockedTarget(l, normalized);
            return true;
        }
        var keep = Math.Clamp(tab.HistoryIndex + 1, 0, tab.History.Count);
        tab.History.RemoveRange(keep, tab.History.Count - keep);
        tab.History.Add(normalized);
        tab.HistoryIndex = tab.History.Count - 1;
        tab.IntendedPath = normalized;
        return true;
    }

    private void StepHistory(TabModel tab, int delta)
    {
        var l = Find(tab);
        if (delta < 0 ? !CanGoBack(tab) : !CanGoForward(tab))
        {
            return;
        }
        var target = tab.History[tab.HistoryIndex + delta];
        if (tab.Locked)
        {
            OpenLockedTarget(l, target);
        }
        else
        {
            tab.HistoryIndex += delta;
            tab.IntendedPath = target;
        }
        Raise();
    }

    /// <summary>Locked タブの代わりに、同じペインの末尾へ新しいタブを開いてアクティブにする。</summary>
    private void OpenLockedTarget(TabLocation l, string path)
    {
        var created = OpenTabCore(l.Pane, path, null);
        ActivateCore(Find(created));
    }

    private void CloseWhere(TabModel keep, Func<int, int, bool> select)
    {
        var l = Find(keep);
        var pane = l.Pane;
        var victims = pane.Tabs
            .Where((t, i) => select(i, l.TabIndex) && !t.Pinned && !t.Locked)
            .ToList();
        if (victims.Count == 0)
        {
            return;
        }
        var active = pane.Tabs[pane.ActiveTabIndex];
        foreach (var t in victims)
        {
            var i = pane.Tabs.IndexOf(t);
            pane.Tabs.RemoveAt(i);
            PushClosed(l.Group, pane, i, t);
        }
        var ai = pane.Tabs.IndexOf(active);
        pane.ActiveTabIndex = ai >= 0 ? ai : pane.Tabs.IndexOf(keep);
        Raise();
    }

    /// <summary>
    /// 読み込んだ Workspace の空のグループ・ペインを埋め、範囲外の Active*Index を収める。
    /// 非表示のペインは、null とタブの無い物を落とし (埋めない)、ActiveTabIndex を収める (0.2.3 J08)。
    /// </summary>
    private void Repair()
    {
        var groups = Workspace.Groups;
        if (groups.Count == 0)
        {
            groups.Add(new GroupModel
            {
                Id = Guid.NewGuid(),
                Name = "親タブ 1",
                Layout = PaneLayout.Default(SplitKind.Single),
            });
        }
        foreach (var g in groups)
        {
            if (g.Panes.Count == 0)
            {
                g.Panes.Add(NewPcPane());
            }
            foreach (var pane in g.Panes)
            {
                if (pane.Tabs.Count == 0)
                {
                    OpenTabCore(pane, PcPath, null);
                }
                pane.ActiveTabIndex = Math.Clamp(pane.ActiveTabIndex, 0, pane.Tabs.Count - 1);
            }
            g.ActivePaneIndex = Math.Clamp(g.ActivePaneIndex, 0, g.Panes.Count - 1);
            // 非表示のペイン (0.2.3 J08): null の一覧は空に、null・タブの無いペインは落とす (PC を足して見えない所に空のタブを作らない)。
            // 読み込みの検査を通った物はもう直っている。ここは検査を通らない入口 (コンストラクターに渡された作業場) のため
            g.HiddenPanes ??= new List<PaneModel>();
            g.HiddenPanes.RemoveAll(p => p?.Tabs is not { Count: > 0 });
            foreach (var pane in g.HiddenPanes)
            {
                pane.ActiveTabIndex = Math.Clamp(pane.ActiveTabIndex, 0, pane.Tabs.Count - 1);
            }
            g.RatiosByKind ??= new Dictionary<SplitKind, double[]>();
        }
        Workspace.ActiveGroupIndex = Math.Clamp(Workspace.ActiveGroupIndex, 0, groups.Count - 1);
        // 閉じたタブの上限 (先頭が最新: PushClosed と同じ切り方)。前は読み込みでは切らず、次に閉じたときに切っていた
        var closed = Workspace.ClosedTabs;
        if (closed.Count > MaxClosedTabs)
        {
            closed.RemoveRange(MaxClosedTabs, closed.Count - MaxClosedTabs);
        }
        AssertInvariants();
    }

    private void Raise()
    {
        AssertInvariants();
        // アクティブなタブが入れ替わったら、どの道 (閉じる・親タブを消す・分割を減らす…) でも、ここ 1 か所で時刻を書く
        var active = ActiveTab;
        if (!ReferenceEquals(active, _lastActiveTab))
        {
            _lastActiveTab = active;
            if (active is not null)
            {
                Stamp(active);
            }
        }
        Changed?.Invoke();
    }

    [Conditional("DEBUG")]
    private void AssertInvariants()
    {
        var groups = Workspace.Groups;
        Debug.Assert(groups.Count > 0, "At least one group.");
        Debug.Assert(Workspace.ActiveGroupIndex >= 0 && Workspace.ActiveGroupIndex < groups.Count, "ActiveGroupIndex in range.");
        Debug.Assert(Workspace.ClosedTabs.Count <= MaxClosedTabs, "ClosedTabs capped.");
        var seenPanes = new HashSet<PaneModel>(ReferenceEqualityComparer.Instance);
        var seenTabs = new HashSet<TabModel>(ReferenceEqualityComparer.Instance);
        foreach (var g in groups)
        {
            Debug.Assert(g.Panes.Count > 0, "Each group has a pane.");
            Debug.Assert(g.ActivePaneIndex >= 0 && g.ActivePaneIndex < g.Panes.Count, "ActivePaneIndex in range.");
            foreach (var pane in g.Panes)
            {
                Debug.Assert(pane.Tabs.Count > 0, "Each pane has a tab.");
                Debug.Assert(pane.ActiveTabIndex >= 0 && pane.ActiveTabIndex < pane.Tabs.Count, "ActiveTabIndex in range.");
            }
            foreach (var pane in g.HiddenPanes)
            {
                Debug.Assert(pane.Tabs.Count > 0, "Each hidden pane has a tab.");
                Debug.Assert(pane.ActiveTabIndex >= 0 && pane.ActiveTabIndex < pane.Tabs.Count, "Hidden pane ActiveTabIndex in range.");
            }
            // 1 つのペイン・1 つのタブは 1 か所だけ (見えるペインと非表示のペイン、全部の親タブを通して)
            foreach (var pane in g.AllPanes())
            {
                Debug.Assert(seenPanes.Add(pane), "A pane is in one place only.");
                foreach (var tab in pane.Tabs)
                {
                    Debug.Assert(seenTabs.Add(tab), "A tab is in one place only.");
                }
            }
        }
    }
}
