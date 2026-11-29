using TndFinder.Core.Model;
using TndFinder.Core.Settings;
using TndFinder.Core.Workspaces;

namespace TndFinder.Core.Import;

/// <summary>取り込みを今の作業場・設定に当てるときの決まり (Task 23)。</summary>
public static class ImportPlan
{
    /// <summary>
    /// 作業場が「まだ何もしていない」形か: グループが 1 つで、各ペイン (非表示のペインを含む) のタブが PC の 1 つだけ、お気に入りも閉じたタブも無い
    /// (初回起動の既定の作業場)。false なら、取り込みで上書きする前に復元ポイントを撮る。
    /// </summary>
    public static bool IsBlank(Workspace w)
    {
        ArgumentNullException.ThrowIfNull(w);
        if (w.Favorites.Count > 0 || w.ClosedTabs.Count > 0 || w.Groups.Count > 1)
        {
            return false;
        }
        return w.Groups.SelectMany(g => g.AllPanes()).All(p =>
            p.Tabs.Count == 1 && string.Equals(p.Tabs[0].IntendedPath, WorkspaceService.PcPath, StringComparison.Ordinal));
    }

    /// <summary>
    /// Tablacus のアドオン名 → <see cref="FeatureSettings"/> の項目。ここに無いアドオン (split6、inactivepane など) は対応する設定が無い
    /// (inactivepane は ui-refresh Task 5 で外した。非アクティブなペインを薄くする設定はもう無い)。
    /// </summary>
    private static readonly (string Addon, Action<FeatureSettings, bool> Set)[] FeatureMap =
    {
        ("treeview", (f, v) => f.Tree = v),
        ("drivebar", (f, v) => f.DriveBar = v),
        ("favoritesbar", (f, v) => f.FavoritesBar = v),
        ("statusbar", (f, v) => f.StatusBar = v),
        ("filterbar", (f, v) => f.FilterBar = v),
        ("undoclosetab", (f, v) => f.UndoCloseTab = v),
    };

    /// <summary>
    /// addons.xml の有効・無効 (<see cref="TablacusImporter.ImportFeatureFlags"/>) のうち、対応のあるアドオンだけを features に写す。
    /// addons.xml に書かれていないアドオンの項目は今の値のまま。写した項目の数を返す。
    /// </summary>
    public static int ApplyFeatureFlags(FeatureSettings features, IReadOnlyDictionary<string, bool> flags)
    {
        ArgumentNullException.ThrowIfNull(features);
        ArgumentNullException.ThrowIfNull(flags);
        var applied = 0;
        foreach (var (addon, set) in FeatureMap)
        {
            if (flags.TryGetValue(addon, out var enabled))
            {
                set(features, enabled);
                applied++;
            }
        }
        return applied;
    }

    /// <summary>
    /// 取り込みでの設定の写し (Task 20d): <see cref="ApplyFeatureFlags"/> に加えて、Tablacus の左ペインをリスト表示で使っていた
    /// (treeview が有効で List="1") なら、favoritesbar が有効でもお気に入りバーは出さない (上部を 2 段に)。それ以外のときお気に入りバーは favoritesbar の有効状態どおり。
    /// そのうえで左ペインの中身は常にバーの有無から決める: バーを出すならツリー、出さないならお気に入り
    /// (取り込みのあと、お気に入りが 2 か所に出ないように)。写した機能の項目の数を返す。
    /// </summary>
    public static int ApplyImportedLayout(AppSettings settings, IReadOnlyDictionary<string, bool> flags)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(flags);
        var applied = ApplyFeatureFlags(settings.Features, flags);
        var treeviewOn = flags.TryGetValue("treeview", out var t) && t;
        var asList = flags.TryGetValue(TablacusAddonsParser.TreeviewListKey, out var l) && l;
        if (treeviewOn && asList)
        {
            settings.Features.FavoritesBar = false;
        }
        settings.Tree.SideMode = settings.Features.FavoritesBar ? TreeSettings.SideModeTree : TreeSettings.SideModeFavorites;
        return applied;
    }
}
