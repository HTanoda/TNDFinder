using TndFinder.Core.Model;

namespace TndFinder.Core.Workspaces;

/// <summary>
/// 保持・間引き (設計書 §6.5 / §6.23) で残すものを決める純粋な関数。間引きそのもの (SQLite・ファイルの削除) は App がワーカーで行う。
/// </summary>
public static class WorkspaceRetention
{
    /// <summary>ログ (app-*.log / perf-*.csv) を残す日数。</summary>
    public const int LogKeepDays = 14;

    /// <summary>フォルダーごとの表示設定の記憶を残す件数 (最近使った順)。</summary>
    public const int ViewMemoryKeep = 2000;

    /// <summary>
    /// 一覧キャッシュを残すタブの ID: 全グループ・全ペイン (非表示のペインを含む) の開いているタブと、閉じたタブの一覧 (最大 200 件) のタブ。
    /// 閉じたタブを戻すと同じ ID のタブが戻るので、そのキャッシュは消さない。それ以外 (消えたタブ・200 件から押し出されたタブ) の行は消してよい。
    /// UI スレッドで呼ぶ (作業場のモデルは UI スレッドのもの)。
    /// </summary>
    public static HashSet<Guid> LiveTabIds(Workspace workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        var ids = new HashSet<Guid>();
        foreach (var tab in workspace.Groups.SelectMany(g => g.AllPanes()).SelectMany(p => p.Tabs))
        {
            ids.Add(tab.Id);
        }
        foreach (var closed in workspace.ClosedTabs)
        {
            if (closed.Tab is { } tab)
            {
                ids.Add(tab.Id);
            }
        }
        return ids;
    }
}
