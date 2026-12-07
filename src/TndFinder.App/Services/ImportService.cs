using TndFinder.App.ViewModels;
using TndFinder.Core.Import;
using TndFinder.Core.Logging;
using TndFinder.Core.Model;
using TndFinder.Core.Paths;
using TndFinder.Core.Settings;
using TndFinder.Core.Time;
using TndFinder.Core.Workspaces;
using TndFinder.Shell;
using TndFinder.Storage;

namespace TndFinder.App.Services;

/// <summary>Tablacus のフォルダーを確かめた結果。</summary>
public enum TablacusFolderCheck
{
    /// <summary>config\window1.xml がある。</summary>
    Found,

    /// <summary>無いと分かった (FileNotFound / DirectoryNotFound)。</summary>
    NotFound,

    /// <summary>見に行けなかった (権限・切断・パスの形など)。無いとは限らない。</summary>
    Unknown,
}

/// <summary>
/// 取り込みを当てた結果 (件数だけ。ログ・知らせ用)。Caveats は置き換えのあとの手順でできなかったこと
/// (利用者に見せる文。置き換え自体は済んでいる)。
/// </summary>
public sealed record ImportOutcome(int Groups, int Panes, int Tabs, int Favorites, int ClosedTabs, int Memories, bool SnapshotTaken,
    IReadOnlyList<string> Caveats);

/// <summary>
/// 取り込みと持ち運び (Task 23)。Tablacus の読み込み・zip の読み書きは <see cref="Task.Run(Action)"/> のワーカー、
/// SQLite (フォルダーの記憶・設定の保存) は <see cref="AppServices.Post"/> のワーカー、作業場の置き換えは UI スレッド
/// (<see cref="AutosaveService.ReplaceAsync"/>)。公開メソッドは UI スレッドで呼ぶ。
/// <para>
/// 置き換えは読み込みが済んでから行う (読み込みの失敗で今の作業場を半分だけ変えることはない)。
/// ログには件数だけを書く (Warnings・パスは業務フォルダー名を含むので書かない)。
/// </para>
/// </summary>
public sealed class ImportService
{
    private const string Module = "import";

    private readonly MainViewModel _main;
    private readonly AutosaveService _autosave;
    private readonly AppServices _services;
    private readonly SettingsStore _store;
    private readonly Func<Keymap> _keymap;
    private readonly IClock _clock;
    private readonly AppLog _log;
    private readonly Func<Keymap, SettingsWriteResult> _saveKeymap;

    /// <param name="saveKeymap">キー割当の保存 (SQLite のワーカーで呼ぶ。省略時は store.SaveKeymap。確認用に差し替えられる)。</param>
    public ImportService(MainViewModel main, AutosaveService autosave, AppServices services, SettingsStore store,
        Func<Keymap> keymap, IClock clock, AppLog log, Action<Keymap>? saveKeymap = null)
    {
        _main = main;
        _autosave = autosave;
        _services = services;
        _store = store;
        _keymap = keymap;
        _clock = clock;
        _log = log;
        // 差し替え (確認用) は書いたものとして扱う
        _saveKeymap = saveKeymap is null ? store.SaveKeymap : k =>
        {
            saveKeymap(k);
            return SettingsWriteResult.Written;
        };
    }

    public const string MemoriesCaveat = "フォルダーごとの表示設定を取り込めませんでした。詳細はログを確認してください";
    public const string SettingsCaveat = "設定を保存できませんでした (次の保存で書き直します)。詳細はログを確認してください";
    public const string KeymapCaveat = "キー割当を保存できませんでした。詳細はログを確認してください";
    public const string SettingsSkippedCaveat = "設定は、起動のときに元の設定を読めなかったため保存していません (この起動の間だけ効きます)";
    public const string KeymapSkippedCaveat = "キー割当は、起動のときに元の割り当てを読めなかったため保存していません (この起動の間だけ効きます)";

    public AppLog Log => _log;

    /// <summary>
    /// 取り込んだ設定 (Features など) とキー割当を、再起動せずに動いている画面へ反映する (設定画面と同じ <see cref="SettingsApplier"/>。
    /// App が差し込む。null なら反映しない = 確認用)。
    /// </summary>
    public SettingsApplier? Applier { get; set; }

    /// <summary>今のネットワーク ドライブの割り当て (ワーカー。ローカルの接続表を引くだけ)。</summary>
    public Task<DriveMap> CurrentDriveMapAsync() => Task.Run(NetworkDrives.CurrentMap);

    /// <summary>
    /// config\window1.xml があるか (ワーカー。<see cref="File.GetAttributes(string)"/> の例外で見分ける。
    /// 「無い」と言われたときだけ NotFound、それ以外の失敗は Unknown)。
    /// </summary>
    public Task<TablacusFolderCheck> CheckTablacusFolderAsync(string dir) => Task.Run(() =>
    {
        if (string.IsNullOrWhiteSpace(dir))
        {
            return TablacusFolderCheck.NotFound;
        }
        try
        {
            var attrs = File.GetAttributes(Path.Combine(PathNormalizer.TrimPath(dir), "config", "window1.xml"));
            return (attrs & FileAttributes.Directory) == 0 ? TablacusFolderCheck.Found : TablacusFolderCheck.NotFound;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return TablacusFolderCheck.NotFound;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _log.Warn(Module, $"Tablacus のフォルダーを確認できませんでした ({ex.GetType().Name})");
            return TablacusFolderCheck.Unknown;
        }
    });

    /// <summary>取り込みの前に見せる件数と警告 (ワーカー)。警告はログに書かない。</summary>
    public async Task<ImportPreview> PreviewAsync(string dir, DriveMap map)
    {
        var preview = await Task.Run(() => new TablacusImporter(map, _clock).Preview(PathNormalizer.TrimPath(dir))).ConfigureAwait(true);
        _log.Info(Module, $"Tablacus の取り込みの下見: 親タブ {preview.GroupCount}、ペイン {preview.PaneCount}、タブ {preview.TabCount}、" +
                          $"お気に入り {preview.FavoriteCount}、閉じたタブ {preview.ClosedTabCount}、警告 {preview.Warnings.Count} 件");
        return preview;
    }

    /// <summary>
    /// Tablacus から取り込んで今の作業場を置き換える。順に: 読み込み (作業場・フォルダーの記憶・アドオン。ワーカー) →
    /// 今の作業場が既定のままでなければ「取り込み前」の復元ポイント → 置き換え・保存・「取り込み」の復元ポイント →
    /// フォルダーの記憶を全件入れる → アドオンの有効・無効を Features に写して settings.json を保存。
    /// 置き換えられなければ InvalidOperationException (今の作業場はそのまま)。
    /// </summary>
    public async Task<ImportOutcome> ImportTablacusAsync(string dir, DriveMap map, UncPolicy policy)
    {
        var path = PathNormalizer.TrimPath(dir);
        var (workspace, memories, flags) = await Task.Run(() =>
        {
            var importer = new TablacusImporter(map, _clock);
            return (importer.Import(path, policy), importer.ImportFolderMemory(path), importer.ImportFeatureFlags(path));
        }).ConfigureAwait(true);

        var before = ImportPlan.IsBlank(_main.Service.Workspace) ? null : AutosaveService.ReasonBeforeImport;
        if (!await _autosave.ReplaceAsync(workspace, _main, before, AutosaveService.ReasonImport).ConfigureAwait(true))
        {
            throw new InvalidOperationException("取り込んだ作業場で置き換えられませんでした。");
        }
        // ここから先は置き換え済み: どの手順の失敗も例外にせず、記録して Caveats に足す (失敗の案内と再取り込みを招かない)
        // 置き換えた作業場の保存・復元ポイントが失敗していれば、それも利用者に見せる (Task 6 B3)
        var caveats = SaveReports.ImportCaveats(_autosave.LastReplaceSave.WorkspaceSaved, _autosave.LastReplaceSave.SnapshotTaken).ToList();
        var stored = await UpsertMemoriesAsync(memories, caveats).ConfigureAwait(true);
        var features = ImportPlan.ApplyImportedLayout(_main.Settings, flags);
        Applier?.ApplyAll();
        await SaveSettingsAsync(caveats).ConfigureAwait(true);

        var outcome = Outcome(workspace, stored, before is not null, caveats);
        _log.Info(Module, $"Tablacus から取り込みました ({Describe(outcome)}、寄せ方 {policy}、機能の対応 {features} 件)");
        return outcome;
    }

    /// <summary>
    /// 設定とワークスペースを zip に書き出す。作業場と設定は UI スレッドで写しを作り、フォルダーの記憶は SQLite のワーカーで読み、
    /// zip はワーカーで書く。
    /// </summary>
    public async Task ExportAsync(string zipPath)
    {
        var json = WorkspaceJson.Serialize(_main.Service.Workspace);
        var settings = SettingsStore.Clone(_main.Settings);
        var keymap = _keymap();
        var memories = await PostAsync(() => _services.ViewMemory?.All() ?? Array.Empty<FolderViewMemory>()).ConfigureAwait(true);
        var version = typeof(ImportService).Assembly.GetName().Version?.ToString();
        await Task.Run(() => PortableBundle.Export(zipPath, WorkspaceJson.Deserialize(json), settings, keymap, memories, version))
            .ConfigureAwait(true);
        _log.Info(Module, $"設定とワークスペースを書き出しました (フォルダーの記憶 {memories.Count} 件)");
    }

    /// <summary>
    /// zip から読み込んで置き換える。順に: 読み込みとパスの置き換え (ワーカー。失敗は <see cref="PortableBundleException"/> など) →
    /// 「持ち運びの読み込み前」の復元ポイント → 置き換え・保存・「取り込み」の復元ポイント → フォルダーの記憶 →
    /// 設定 (ウインドウの位置と大きさはこの PC のまま) とキー割当を <see cref="Applier"/> で反映して保存
    /// (再起動が要るのは Diagnostics.UiWatchdog だけ)。
    /// </summary>
    public async Task<ImportOutcome> ImportBundleAsync(string zipPath, IReadOnlyList<(string From, string To)> rules)
    {
        var (workspace, settings, keymap, memories) = await Task.Run(() => PortableBundle.Import(zipPath, rules)).ConfigureAwait(true);

        if (!await _autosave.ReplaceAsync(workspace, _main, AutosaveService.ReasonBeforeImportBundle, AutosaveService.ReasonImport)
                .ConfigureAwait(true))
        {
            throw new InvalidOperationException("読み込んだ作業場で置き換えられませんでした。");
        }
        // ここから先は置き換え済み: どの手順の失敗も例外にせず、記録して Caveats に足す (失敗の案内と再取り込みを招かない)
        // 置き換えた作業場の保存・復元ポイントが失敗していれば、それも利用者に見せる (Task 6 B3)
        var caveats = SaveReports.ImportCaveats(_autosave.LastReplaceSave.WorkspaceSaved, _autosave.LastReplaceSave.SnapshotTaken).ToList();
        var stored = await UpsertMemoriesAsync(memories, caveats).ConfigureAwait(true);
        CopySettings(settings, _main.Settings);
        // 写した設定とキー割当は、保存の成否にかかわらず今から効かせる (UI スレッド。保存はこの後ワーカーで)
        Applier?.ApplyAll();
        Applier?.ReloadKeymap(keymap);
        await SaveSettingsAsync(caveats).ConfigureAwait(true);
        try
        {
            if (await PostAsync(() => _saveKeymap(keymap)).ConfigureAwait(true) == SettingsWriteResult.Skipped)
            {
                caveats.Add(KeymapSkippedCaveat);
            }
        }
        catch (Exception ex)
        {
            _log.Error(Module, "キー割当を保存できませんでした (作業場と設定の読み込みは済んでいます)", ex);
            caveats.Add(KeymapCaveat);
        }

        var outcome = Outcome(workspace, stored, true, caveats);
        _log.Info(Module, $"設定とワークスペースを読み込みました ({Describe(outcome)}、置き換えの規則 {rules.Count} 件)");
        return outcome;
    }

    /// <summary>
    /// 読み込んだ設定を、動いている設定のオブジェクトへ写す (ほかの部品が同じオブジェクトを持っているので差し替えない。
    /// 終了時の保存で読み込んだ設定が古い値に戻らないように)。ウインドウの位置と大きさはこの PC のものを残す。
    /// </summary>
    internal static void CopySettings(AppSettings from, AppSettings to)
    {
        to.Appearance = from.Appearance;
        to.Tabs = from.Tabs;
        to.List = from.List;
        to.Tree = from.Tree;
        to.Network = from.Network;
        to.Features = from.Features;
        to.Portability = from.Portability;
        to.Import = from.Import;
        to.Diagnostics = from.Diagnostics;
        to.Panes = from.Panes;
    }

    /// <summary>
    /// エクスプローラーのウィンドウを取り込む (コマンド import.explorerWindows。UI スレッド)。開いている全ウィンドウを、
    /// アクティブなペインに新しいタブとして開く (最初の 1 つをアクティブに)。設定 Import.CloseExplorerAfterImport が true なら、
    /// 閉じるのは、タブ (Windows 11 のエクスプローラーのタブ) がすべてこちらのタブに開けたウィンドウだけ
    /// (<see cref="ExplorerWindows.FramesToClose"/>。取り込めなかったタブを道連れに閉じない)。
    /// 0 件ならステータスバーに知らせる。ウィンドウのパスはログに書かない。
    /// 列挙はエクスプローラーへの COM 呼び出しだけ (ファイルに触れない)。scan・close は確認用の差し替え口。
    /// </summary>
    public static void ImportExplorerWindows(MainViewModel main, Func<ExplorerScan>? scan = null, Action<IntPtr>? close = null)
    {
        var result = (scan ?? ExplorerWindows.Scan)();
        var windows = result.Folders.ToList();
        if (windows.Count == 0)
        {
            main.StatusBar.ShowTransient("取り込むウィンドウがありません", 4);
            main.Log.Info(Module, "エクスプローラーのウィンドウはありませんでした");
            return;
        }
        var opened = new HashSet<int>();
        foreach (var (index, _, parsingName) in windows)
        {
            if (main.ActivePane is not { } pane)
            {
                break;
            }
            var path = string.Equals(parsingName, KnownPaths.ComputerClsid, StringComparison.OrdinalIgnoreCase)
                ? WorkspaceService.PcPath
                : PathNormalizer.Normalize(parsingName, null);
            var first = opened.Count == 0;
            var ok = false;
            main.Guard(() =>
            {
                main.Service.OpenTab(pane.Model, path, activate: first);
                ok = true;
            });
            if (ok)
            {
                opened.Add(index);
            }
        }
        var closeAfter = main.Settings.Import.CloseExplorerAfterImport;
        var closed = 0;
        if (closeAfter)
        {
            foreach (var frame in ExplorerWindows.FramesToClose(result, opened))
            {
                (close ?? ExplorerWindows.Close)(frame);
                closed++;
            }
        }
        main.Log.Info(Module, $"エクスプローラーのウィンドウを {opened.Count} / {windows.Count} 件タブに開きました" +
                              (closeAfter ? $" (閉じる要求 {closed} 枚、項目 {result.Entries.Count}" + (result.Truncated ? "、上限で打ち切り" : "") + ")" : ""));
        main.StatusBar.ShowTransient($"エクスプローラーのウィンドウを {opened.Count} 件取り込みました", 4);
    }

    private static ImportOutcome Outcome(Workspace w, int memories, bool snapshot, IReadOnlyList<string> caveats) => new(
        w.Groups.Count,
        // 非表示のペインとそのタブも数える (0.2.3 J08)
        w.Groups.Sum(g => g.AllPanes().Count()),
        w.Groups.Sum(g => g.AllPanes().Sum(p => p.Tabs.Count)),
        w.Favorites.Count,
        w.ClosedTabs.Count,
        memories,
        snapshot,
        caveats);

    private static string Describe(ImportOutcome o) =>
        $"親タブ {o.Groups}、ペイン {o.Panes}、タブ {o.Tabs}、お気に入り {o.Favorites}、閉じたタブ {o.ClosedTabs}、フォルダーの記憶 {o.Memories}" +
        (o.SnapshotTaken ? "、取り込み前の復元ポイントあり" : "") +
        (o.Caveats.Count > 0 ? $"、できなかった手順 {o.Caveats.Count} 件" : "");

    /// <summary>置き換えのあと: 記憶をまとめて入れる。失敗は記録して caveats に足し、0 を返す (例外にしない)。</summary>
    private async Task<int> UpsertMemoriesAsync(IReadOnlyList<FolderViewMemory> memories, List<string> caveats)
    {
        if (memories.Count == 0)
        {
            return 0;
        }
        try
        {
            return await PostAsync(() => _services.ViewMemory?.UpsertAll(memories) ?? 0).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // 作業場は置き換え済み。記憶が入らなくても取り込み自体は続ける (表示は既定になるだけ)
            _log.Error(Module, "フォルダーの表示設定の記憶を入れられませんでした (作業場の置き換えは済んでいます)", ex);
            caveats.Add(MemoriesCaveat);
            return 0;
        }
    }

    /// <summary>置き換えのあと: settings.json を保存する。失敗は記録して caveats に足す (例外にしない)。</summary>
    private async Task SaveSettingsAsync(List<string> caveats)
    {
        try
        {
            var copy = SettingsStore.Clone(_main.Settings);
            var result = await PostAsync(() => _store.SaveSettings(copy)).ConfigureAwait(true);
            if (result == SettingsWriteResult.Skipped)
            {
                // 起動のときに読めなかった設定を上書きしないため、わざと書いていない (Task 6 D9)
                caveats.Add(SettingsSkippedCaveat);
            }
        }
        catch (Exception ex)
        {
            // 動いている設定には写してあるので、終了時などの次の保存で書かれる
            _log.Error(Module, "settings.json を保存できませんでした (作業場の置き換えは済んでいます)", ex);
            caveats.Add(SettingsCaveat);
        }
    }

    /// <summary>SQLite のワーカー (<see cref="AppServices.Post"/>) で実行し、結果か例外を返す。</summary>
    private Task<T> PostAsync<T>(Func<T> work)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _services.Post(() =>
        {
            try
            {
                tcs.TrySetResult(work());
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }
}
