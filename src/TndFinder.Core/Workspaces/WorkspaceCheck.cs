using System.Text.Json;
using System.Text.Json.Serialization;
using TndFinder.Core.Layout;
using TndFinder.Core.Model;

namespace TndFinder.Core.Workspaces;

/// <summary>
/// <see cref="WorkspaceCheck.Prepare"/> の結果。<see cref="Workspace"/> は検査して直した写し (入ってきた物とは別のインスタンス)、
/// 使えないときは null で <see cref="Problem"/> に理由 (利用者に見せてよい文。パスは入らない)。<see cref="Repairs"/> は直した箇所の数。
/// </summary>
public sealed record WorkspaceCheckResult(Workspace? Workspace, string? Problem, int Repairs)
{
    public bool IsUsable => Workspace is not null;
}

/// <summary>作業場の形が壊れていて使えない (<see cref="WorkspaceService.Replace"/> は今の状態を変えずにこれを投げる)。</summary>
public sealed class InvalidWorkspaceException(string problem) : InvalidOperationException(problem);

/// <summary>
/// 入ってきた作業場 (復元ポイント・取り込み・保存済みの行) を、今の状態に触る前に、別の写しの上で検査して直す (Task 6 A5)。
/// JSON の文法は正しいが形が壊れた物 (<c>"Groups":[{"Panes":null}]</c> など) を、今の状態を捨てたあとで <c>Repair</c> が例外にするのを防ぐ。
/// </summary>
public static class WorkspaceCheck
{
    /// <summary>
    /// 写しを作って検査し、直せるものは直す。使えない (null、新しい版) なら <see cref="WorkspaceCheckResult.Problem"/>。
    /// 直すもの: 一覧の null と null の要素 (グループ・ペイン・タブ・閉じたタブ・お気に入り・履歴)、タブの行き先の null (PC にする)、
    /// 履歴の位置の範囲外、表示設定の null、分割の null・未知の種類・比率の数と範囲、空や重なった ID (新しい ID)。
    /// 非表示のペイン (0.2.3 J08) にも見えるペインと同じ検査をし (ID の重なりは見えるペインと通して見る)、タブが 0 個の物は落とす。
    /// 種類ごとの比は、null を空に、定義に無い種類・数と範囲の合わない比の項目を落とす。
    /// 空のグループの一覧・空のペイン・範囲外のアクティブな位置・閉じたタブの上限は、前の読み込みと同じく <see cref="WorkspaceService"/> の修復に任せる
    /// (Task 6 D6: 前の読み込みが受け入れていた形を拒まない)。入ってきた物には触らない。
    /// </summary>
    public static WorkspaceCheckResult Prepare(Workspace? incoming)
    {
        if (incoming is null)
        {
            return Reject("作業場が空でした");
        }
        if (incoming.SchemaVersion > Workspace.CurrentSchemaVersion)
        {
            return Reject("この作業場は、より新しい版の TND Finder で作られています");
        }
        // 写しの上で直す (入ってきた物・今の状態には触らない)。写しは null を書き出す書式で作る (null をそのまま残して数える)。
        // グループが 0 個 (null の一覧・null の要素だけを含む) でも拒まない: 前の読み込みと同じく WorkspaceService の Repair が
        // 既定のグループを 1 つ作り、お気に入り・閉じたタブは残る (Task 6 D6)
        var w = JsonSerializer.Deserialize<Workspace>(JsonSerializer.Serialize(incoming, CloneOptions), CloneOptions)!;
        var fix = new Fixer();
        fix.Workspace(w);
        return new WorkspaceCheckResult(w, null, fix.Count);
    }

    private static readonly JsonSerializerOptions CloneOptions = new(WorkspaceJson.Options)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private static WorkspaceCheckResult Reject(string problem) => new(null, problem, 0);

    private sealed class Fixer
    {
        private readonly HashSet<Guid> _groupIds = new();
        private readonly HashSet<Guid> _paneIds = new();
        private readonly HashSet<Guid> _tabIds = new();

        public int Count { get; set; }

        public void Workspace(Workspace w)
        {
            w.Groups = DropNulls(w.Groups);
            foreach (var g in w.Groups)
            {
                Group(g);
            }
            // 非表示のペインは、全部の親タブの見えるペインのあとに見る (0.2.3 J08): Id が重なれば、見えるペイン・そのタブが Id を保ち、
            // 非表示の側に新しい Id が付く (親タブの順にかかわらず)
            foreach (var g in w.Groups)
            {
                HiddenPanes(g);
            }
            w.ClosedTabs = DropNulls(w.ClosedTabs);
            var withTab = w.ClosedTabs.Where(c => c.Tab is not null).ToList();
            Count += w.ClosedTabs.Count - withTab.Count;
            w.ClosedTabs = withTab;
            foreach (var c in w.ClosedTabs)
            {
                // 閉じたタブは ID の重なりを見ない (戻すときに新しい ID を付ける側の仕事ではないが、開いているタブと同じ ID でも害が無い)
                TabContent(c.Tab);
            }
            // 閉じたタブの上限は検査では切らない (上限は WorkspaceService が持ち、読み込みの修復で切る。Task 6 D6)。
            // ただし切られる数は直した数に入れる (Task 6 N12 の裁定: 読み込みで消える分があるので、上書きの前に写しを残す。N7)
            if (w.ClosedTabs.Count > WorkspaceService.MaxClosedTabs)
            {
                Count += w.ClosedTabs.Count - WorkspaceService.MaxClosedTabs;
            }
            w.Favorites = DropNulls(w.Favorites);
            var usable = w.Favorites.Where(f => !string.IsNullOrWhiteSpace(f.Path)).ToList();
            Count += w.Favorites.Count - usable.Count;
            w.Favorites = usable;
            foreach (var f in w.Favorites.Where(f => f.Name is null))
            {
                Count++;
                f.Name = "";
            }
        }

        private void Group(GroupModel g)
        {
            g.Id = UniqueId(g.Id, _groupIds);
            if (g.Name is null)
            {
                Count++;
                g.Name = "";
            }
            g.Panes = DropNulls(g.Panes);
            foreach (var p in g.Panes)
            {
                Pane(p);
            }
            Layout(g);
            RatiosByKind(g);
        }

        private void Pane(PaneModel p)
        {
            p.Id = UniqueId(p.Id, _paneIds);
            p.Tabs = DropNulls(p.Tabs);
            foreach (var t in p.Tabs)
            {
                t.Id = UniqueId(t.Id, _tabIds);
                TabContent(t);
            }
        }

        // 非表示のペイン: 見えるペインと同じ検査。ただしタブが 0 個になったペインは落とす (見えるペインのように PC を足さない。1 つと数える)。
        // ActiveTabIndex の範囲は、見えるペインと同じく WorkspaceService の修復が収める (数えない)
        private void HiddenPanes(GroupModel g)
        {
            var kept = new List<PaneModel>();
            foreach (var p in DropNulls(g.HiddenPanes))
            {
                p.Tabs = DropNulls(p.Tabs);
                if (p.Tabs.Count == 0)
                {
                    Count++;
                    continue;
                }
                Pane(p);
                kept.Add(p);
            }
            g.HiddenPanes = kept;
        }

        private void Layout(GroupModel g)
        {
            var l = g.Layout;
            if (l is null || !Enum.IsDefined(l.Kind))
            {
                // 種類が分からない: ペインの数から決める (数に合う種類が無ければ 1 つ)
                Count++;
                g.Layout = PaneLayout.Default(KindFor(g.Panes.Count));
                return;
            }
            if (!RatiosFit(l.Kind, l.Ratios))
            {
                Count++;
                l.Ratios = PaneLayout.Default(l.Kind).Ratios;
            }
        }

        // 種類ごとの比: null は空に (1 つと数える)。定義に無い種類・個数の合わない比・範囲の外か NaN の値の項目は落とす (1 項目ずつ数える)。
        // 知らない種類の名前のキーは、読み込み (RatiosByKindJsonConverter) が先に読み飛ばしていて、ここでは数えられない
        private void RatiosByKind(GroupModel g)
        {
            if (g.RatiosByKind is null)
            {
                Count++;
                g.RatiosByKind = new Dictionary<SplitKind, double[]>();
                return;
            }
            foreach (var (kind, ratios) in g.RatiosByKind.ToList())
            {
                if (!Enum.IsDefined(kind) || !RatiosFit(kind, ratios))
                {
                    Count++;
                    g.RatiosByKind.Remove(kind);
                }
            }
        }

        private static bool RatiosFit(SplitKind kind, double[]? ratios) =>
            ratios is not null
            && ratios.Length == PaneLayout.Default(kind).Ratios.Length
            && !ratios.Any(r => double.IsNaN(r) || r <= 0 || r >= 1);

        private static SplitKind KindFor(int panes) => panes switch
        {
            2 => SplitKind.Cols2,
            3 => SplitKind.Cols3,
            4 => SplitKind.Grid2x2,
            6 => SplitKind.Grid2x3,
            _ => SplitKind.Single,
        };

        private void TabContent(TabModel t)
        {
            if (string.IsNullOrEmpty(t.IntendedPath))
            {
                Count++;
                t.IntendedPath = WorkspaceService.PcPath;
            }
            var history = DropNulls(t.History);
            if (history.Count == 0)
            {
                Count++;
                history.Add(t.IntendedPath);
            }
            t.History = history;
            var index = Math.Clamp(t.HistoryIndex, 0, history.Count - 1);
            if (index != t.HistoryIndex)
            {
                Count++;
                t.HistoryIndex = index;
            }
            if (t.View is null)
            {
                Count++;
                t.View = new ViewSettings();
            }
            // 列: 画面 (FileListViewModel.ApplyView) は要素が null でないと決めてかかる。null・キーの無い物・知らないキー・幅が 0 以下は落とす
            // (ApplyView も知らないキーと幅 0 以下は使わないので、表示は変わらない。Task 6 D3)
            var columns = DropNulls(t.View.Columns);
            var usableColumns = columns.Where(c => TndFinder.Core.Listing.ListingColumns.IsKnown(c.PropertyKey) && c.Width > 0).ToList();
            Count += columns.Count - usableColumns.Count;
            t.View.Columns = usableColumns;
            // グループ化: 知らない列の名前は「なし」に戻す (0.2.4 K03)
            if (t.GroupBy is not null && !TndFinder.Core.Listing.ListingColumns.IsKnown(t.GroupBy))
            {
                Count++;
                t.GroupBy = null;
            }
            // 畳んだグループ (0.2.5): null・空の文字と重なり (大文字・小文字を区別する) を落とし、200 を超えたら先頭から捨てて後ろの 200 を残す。
            // グループ化が無いタブには持たせない。空の一覧は「畳んだ物なし」と同じなので、数えずに null へ
            if (t.CollapsedGroups is { } collapsed)
            {
                if (t.GroupBy is null)
                {
                    if (collapsed.Count > 0)
                    {
                        Count++;
                    }
                    t.CollapsedGroups = null;
                }
                else
                {
                    // 入力が大きくても、初めの大きさは上限まで (残る一覧が大きな配列を引き継がない)
                    var kept = new List<string>(Math.Min(collapsed.Count, WorkspaceService.MaxCollapsedGroups));
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var key in collapsed)
                    {
                        if (string.IsNullOrEmpty(key) || !seen.Add(key))
                        {
                            Count++;
                            continue;
                        }
                        kept.Add(key);
                    }
                    if (kept.Count > WorkspaceService.MaxCollapsedGroups)
                    {
                        Count++;
                        kept.RemoveRange(0, kept.Count - WorkspaceService.MaxCollapsedGroups);
                    }
                    // 中身ぴったりの大きさの一覧にして付ける (重なりだらけの入力の大きな配列を残さない)
                    t.CollapsedGroups = kept.Count == 0 ? null : new List<string>(kept);
                }
            }
        }

        private Guid UniqueId(Guid id, HashSet<Guid> seen)
        {
            if (id != Guid.Empty && seen.Add(id))
            {
                return id;
            }
            Count++;
            var fresh = Guid.NewGuid();
            seen.Add(fresh);
            return fresh;
        }

        // 一覧が null なら空の一覧に (1 箇所と数える)、null の要素は落とす (1 つずつ数える)
        private List<T> DropNulls<T>(IEnumerable<T?>? list) where T : class
        {
            var kept = new List<T>();
            if (list is null)
            {
                Count++;
                return kept;
            }
            foreach (var x in list)
            {
                if (x is null)
                {
                    Count++;
                    continue;
                }
                kept.Add(x);
            }
            return kept;
        }
    }
}
