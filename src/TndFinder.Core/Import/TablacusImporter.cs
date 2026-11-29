using TndFinder.Core.Layout;
using TndFinder.Core.Model;
using TndFinder.Core.Paths;
using TndFinder.Core.Time;
using TndFinder.Core.Workspaces;

namespace TndFinder.Core.Import;

/// <summary>
/// Tablacus Explorer の設定フォルダー (config\ を含むルート) から Workspace を作る。
/// 読むファイル: config\window1.xml (必須。無ければ FileNotFoundException)、window2.xml 以降 (連番で続く限り)、
/// menus.xml、closedtabs.xml、remember.xml、addons.xml (無ければ空の結果)。
/// </summary>
public sealed class TablacusImporter
{
    private const string AboutBlank = "about:blank";
    private static readonly string[] SearchPrefixes = { "search:", "search-ms:" };

    private readonly DriveMap _map;
    private readonly IClock _clock;

    public TablacusImporter(DriveMap map, IClock clock)
    {
        _map = map ?? throw new ArgumentNullException(nameof(map));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <summary>Import と同じ処理で件数と警告を数える (パスの寄せ方は件数に影響しないので KeepAsIs)。</summary>
    public ImportPreview Preview(string tablacusDir)
    {
        var warnings = new List<string>();
        var ws = Build(tablacusDir, UncPolicy.KeepAsIs, warnings);
        return new ImportPreview
        {
            GroupCount = ws.Groups.Count,
            PaneCount = ws.Groups.Sum(g => g.Panes.Count),
            TabCount = ws.Groups.Sum(g => g.Panes.Sum(p => p.Tabs.Count)),
            FavoriteCount = ws.Favorites.Count,
            ClosedTabCount = ws.ClosedTabs.Count,
            Warnings = warnings,
        };
    }

    public Workspace Import(string tablacusDir, UncPolicy policy) => Build(tablacusDir, policy, new List<string>());

    /// <summary>remember.xml。パスは対応表で UNC をドライブ文字に寄せた正規形。</summary>
    public IReadOnlyList<FolderViewMemory> ImportFolderMemory(string tablacusDir)
    {
        using var s = OpenOptional(tablacusDir, "remember.xml");
        if (s is null) return Array.Empty<FolderViewMemory>();
        return TablacusRememberParser.Parse(s)
            .Select(m => m with { NormalizedPath = PathNormalizer.Normalize(m.NormalizedPath, _map) })
            .ToList();
    }

    /// <summary>addons.xml のアドオン名 → 有効かどうか (未加工)。</summary>
    public IReadOnlyDictionary<string, bool> ImportFeatureFlags(string tablacusDir)
    {
        using var s = OpenOptional(tablacusDir, "addons.xml");
        return s is null ? new Dictionary<string, bool>() : TablacusAddonsParser.ParseEnabled(s);
    }

    private Workspace Build(string tablacusDir, UncPolicy policy, List<string> warnings)
    {
        ArgumentNullException.ThrowIfNull(tablacusDir);
        var ctx = new Context(policy, warnings, _clock.UtcNow);
        var ws = new Workspace();

        // window1.xml: Group="N" ごとに 1 グループ。Group/Item の並び順 = N。
        var window = ParseWindow1(tablacusDir);
        var groupCount = Math.Max(window.Groups.Count, window.Panes.Count == 0 ? 0 : window.Panes.Max(p => EffectiveGroup(p)));
        for (var n = 1; n <= groupCount; n++)
        {
            var info = n <= window.Groups.Count ? window.Groups[n - 1] : new TablacusGroupInfo("親タブ " + n, null, false);
            var panes = window.Panes.Where(p => EffectiveGroup(p) == n).ToList();
            ws.Groups.Add(BuildGroup(info, panes, ctx));
        }
        if (ws.Groups.Count == 0)
        {
            ws.Groups.Add(BuildGroup(new TablacusGroupInfo("親タブ 1", null, false), new List<TablacusPane>(), ctx));
        }
        ws.ActiveGroupIndex = ResolveActiveGroup(window, ws.Groups.Count);

        // window2.xml 以降: about:blank 以外のタブを持つウィンドウだけ、1 ウィンドウ = 1 グループで末尾に足す。
        for (var k = 2; ; k++)
        {
            using var s = OpenOptional(tablacusDir, "window" + k + ".xml");
            if (s is null) break;
            var extra = TablacusWindowParser.Parse(s);
            var hasRealTab = extra.Panes.SelectMany(p => p.Tabs)
                .Any(t => !t.Path.Trim().Equals(AboutBlank, StringComparison.OrdinalIgnoreCase));
            if (!hasRealTab) continue;
            ws.Groups.Add(BuildGroup(new TablacusGroupInfo("ウィンドウ " + k, null, false), extra.Panes, ctx));
        }

        using (var s = OpenOptional(tablacusDir, "menus.xml"))
        {
            if (s != null)
            {
                foreach (var f in TablacusMenusParser.ParseFavorites(s))
                {
                    ws.Favorites.Add(new Favorite { Name = f.Name, Path = ApplyPolicy(f.Path, policy) });
                }
            }
        }

        // 閉じたタブ: 先頭が最近。開いていた search: のタブを先に、closedtabs.xml の順で後ろに。
        ws.ClosedTabs.AddRange(ctx.SearchTabs);
        using (var s = OpenOptional(tablacusDir, "closedtabs.xml"))
        {
            if (s != null)
            {
                foreach (var (path, history) in TablacusClosedTabsParser.Parse(s))
                {
                    var log = new List<string> { path };
                    log.AddRange(history);
                    var tab = ConvertTab(new TablacusTab(path, false, log, 0, ViewMode.Details, ""), ctx, warnInvalidPath: false);
                    ws.ClosedTabs.Add(new ClosedTab { ClosedAt = ctx.Now, Tab = tab });
                }
            }
        }
        if (ws.ClosedTabs.Count > WorkspaceService.MaxClosedTabs)
        {
            ws.ClosedTabs.RemoveRange(WorkspaceService.MaxClosedTabs, ws.ClosedTabs.Count - WorkspaceService.MaxClosedTabs);
        }

        return ws;
    }

    private static TablacusWindow ParseWindow1(string tablacusDir)
    {
        var path = Path.Combine(tablacusDir, "config", "window1.xml");
        FileStream s;
        try
        {
            s = File.OpenRead(path);
        }
        catch (DirectoryNotFoundException ex)
        {
            throw new FileNotFoundException("Tablacus の window1.xml が見つかりません。", path, ex);
        }
        using (s)
        {
            return TablacusWindowParser.Parse(s);
        }
    }

    /// <summary>無いときだけ null。開けない (権限・共有違反など) ときは例外をそのまま上げる。</summary>
    private static FileStream? OpenOptional(string tablacusDir, string name)
    {
        try
        {
            return File.OpenRead(Path.Combine(tablacusDir, "config", name));
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Group が 0 以下 (グループ機能なしで保存された場合) は 1 番目のグループに入れる。</summary>
    private static int EffectiveGroup(TablacusPane p) => p.Group <= 0 ? 1 : p.Group;

    /// <summary>Group/@Index (1 始まり) を優先し、無効なら Visible="1" のペインのグループ、それも無ければ 0。</summary>
    private static int ResolveActiveGroup(TablacusWindow window, int groupCount)
    {
        if (window.ActiveGroup >= 1 && window.ActiveGroup <= groupCount)
        {
            return window.ActiveGroup - 1;
        }
        var visible = window.Panes.FirstOrDefault(p => p.Visible);
        if (visible != null)
        {
            var g = EffectiveGroup(visible) - 1;
            if (g >= 0 && g < groupCount) return g;
        }
        return 0;
    }

    private GroupModel BuildGroup(TablacusGroupInfo info, IReadOnlyList<TablacusPane> panes, Context ctx)
    {
        var group = new GroupModel
        {
            Id = Guid.NewGuid(),
            Name = info.Name,
            Color = info.Color,
            Locked = info.Locked,
            ActivePaneIndex = 0,
        };

        if (panes.Count == 0)
        {
            group.Layout = PaneLayout.Default(SplitKind.Single);
            group.Panes.Add(BuildPane(Array.Empty<TablacusPane>(), group.Id, ctx));
            return group;
        }

        var rects = panes.Select(p => p.Rect).ToList();
        var parseable = rects.All(r => double.IsFinite(r.Left) && double.IsFinite(r.Top)
                                       && double.IsFinite(r.Width) && double.IsFinite(r.Height));
        var (layout, order) = PaneLayoutInference.Infer(rects);
        var merge = !parseable || (panes.Count > 1 && layout.Kind == SplitKind.Single);
        if (merge)
        {
            ctx.Warnings.Add("推定できないペイン配置のため 1 ペインにまとめました: 親タブ「" + info.Name + "」");
            group.Layout = PaneLayout.Default(SplitKind.Single);
            group.Panes.Add(BuildPane(panes, group.Id, ctx));
            return group;
        }

        group.Layout = layout;
        foreach (var i in order)
        {
            group.Panes.Add(BuildPane(new[] { panes[i] }, group.Id, ctx));
        }
        return group;
    }

    /// <summary>
    /// 1 つ以上の Tablacus ペインのタブを文書順に 1 ペインへ入れる。search: / search-ms: のタブは閉じたタブへ回す。
    /// ActiveTabIndex は先頭の Tablacus ペインの SelectedIndex が指すタブ (残っていなければ / 範囲外なら 0)。
    /// 空になったら PC タブを 1 つ置く。
    /// </summary>
    private PaneModel BuildPane(IReadOnlyList<TablacusPane> sources, Guid groupId, Context ctx)
    {
        var pane = new PaneModel { Id = Guid.NewGuid() };
        var active = -1;
        for (var s = 0; s < sources.Count; s++)
        {
            var src = sources[s];
            for (var i = 0; i < src.Tabs.Count; i++)
            {
                var t = src.Tabs[i];
                var tab = ConvertTab(t, ctx, warnInvalidPath: true);
                if (IsSearch(t.Path))
                {
                    ctx.SearchTabs.Add(new ClosedTab
                    {
                        ClosedAt = ctx.Now,
                        GroupId = groupId,
                        PaneId = pane.Id,
                        Index = pane.Tabs.Count,
                        Tab = tab,
                    });
                    continue;
                }
                if (s == 0 && i == src.SelectedIndex)
                {
                    active = pane.Tabs.Count;
                }
                pane.Tabs.Add(tab);
            }
        }

        if (pane.Tabs.Count == 0)
        {
            pane.Tabs.Add(NewTab(WorkspaceService.PcPath, false, new List<string> { WorkspaceService.PcPath }, 0, new ViewSettings(), ctx));
        }
        pane.ActiveTabIndex = active >= 0 ? active : 0;
        return pane;
    }

    /// <summary>
    /// about:blank は PC。Invalid なパスは IntendedPath にそのまま残して警告 (warnInvalidPath のとき)。
    /// Log のうち Invalid なものは捨てて警告し、LogIndex を残った並びに合わせる。Log が空なら [パス]。
    /// 取り込み後は常に History[HistoryIndex] == IntendedPath (LogIndex の位置には Log の値ではなく IntendedPath を置く)。
    /// </summary>
    private TabModel ConvertTab(TablacusTab t, Context ctx, bool warnInvalidPath)
    {
        string intended;
        if (IsAboutBlank(t.Path))
        {
            intended = WorkspaceService.PcPath;
        }
        else if (PathNormalizer.Classify(t.Path) == PathKind.Invalid)
        {
            if (warnInvalidPath)
            {
                ctx.Warnings.Add("タブのパスが絶対パスではありません: " + t.Path);
            }
            intended = t.Path;
        }
        else
        {
            intended = ApplyPolicy(t.Path, ctx.Policy);
        }

        var history = new List<string>();
        var historyIndex = 0;
        var logIndex = Math.Clamp(t.LogIndex, 0, Math.Max(0, t.Log.Count - 1));
        for (var i = 0; i < t.Log.Count; i++)
        {
            var entry = t.Log[i];
            if (i == logIndex)
            {
                // 現在位置は必ず IntendedPath にする (WorkspaceService は History[HistoryIndex] == IntendedPath を前提に戻る/進むを行う)。
                // 現在位置の値が Invalid で捨てられる場合も、別のフォルダーを指さないようここに IntendedPath を置く。
                historyIndex = history.Count;
                if (!IsAboutBlank(entry) && PathNormalizer.Classify(entry) == PathKind.Invalid
                    && !string.Equals(entry.Trim(), intended, StringComparison.OrdinalIgnoreCase))
                {
                    ctx.Warnings.Add("履歴の値を捨てました: " + entry);
                }
                history.Add(intended);
                continue;
            }
            if (IsAboutBlank(entry))
            {
                history.Add(WorkspaceService.PcPath);
            }
            else if (PathNormalizer.Classify(entry) == PathKind.Invalid)
            {
                ctx.Warnings.Add("履歴の値を捨てました: " + entry);
            }
            else
            {
                history.Add(ApplyPolicy(entry, ctx.Policy));
            }
        }
        if (history.Count == 0)
        {
            history.Add(intended);
            historyIndex = 0;
        }
        historyIndex = Math.Clamp(historyIndex, 0, history.Count - 1);

        var view = new ViewSettings
        {
            Mode = t.ViewMode,
            Filter = string.IsNullOrEmpty(t.Filter) ? null : t.Filter,
        };
        return NewTab(intended, t.Locked, history, historyIndex, view, ctx);
    }

    private static TabModel NewTab(string path, bool locked, List<string> history, int historyIndex, ViewSettings view, Context ctx) => new()
    {
        Id = Guid.NewGuid(),
        IntendedPath = path,
        Locked = locked,
        Pinned = false,
        History = history,
        HistoryIndex = historyIndex,
        View = view,
        LastActivated = ctx.Now,
    };

    /// <summary>検索結果のタブ (search: / search-ms:)。フォルダーではないので閉じたタブへ回す。</summary>
    private static bool IsSearch(string path)
    {
        var p = path.Trim();
        return SearchPrefixes.Any(prefix => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsAboutBlank(string path) => path.Trim().Equals(AboutBlank, StringComparison.OrdinalIgnoreCase);

    /// <summary>絶対パスと UNC だけ正規化して寄せ方を適用する。特殊パス・Invalid は前後の空白を除くだけ。</summary>
    private string ApplyPolicy(string path, UncPolicy policy)
    {
        var kind = PathNormalizer.Classify(path);
        if (kind is not (PathKind.Absolute or PathKind.Unc))
        {
            return path.Trim();
        }
        return policy switch
        {
            UncPolicy.PreferLetter => PathNormalizer.Normalize(path, _map),
            UncPolicy.PreferUnc => PathNormalizer.Normalize(_map.ToUnc(PathNormalizer.Normalize(path, null)), null),
            _ => PathNormalizer.Normalize(path, null),
        };
    }

    private sealed class Context
    {
        public Context(UncPolicy policy, List<string> warnings, DateTimeOffset now)
        {
            Policy = policy;
            Warnings = warnings;
            Now = now;
        }

        public UncPolicy Policy { get; }
        public List<string> Warnings { get; }
        public DateTimeOffset Now { get; }
        public List<ClosedTab> SearchTabs { get; } = new();
    }
}
