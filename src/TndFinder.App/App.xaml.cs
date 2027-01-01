using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.Core.Interop;
using TndFinder.Core.Layout;
using TndFinder.Core.Listing;
using TndFinder.Core.Logging;
using TndFinder.Core.Model;
using TndFinder.Core.Settings;
using TndFinder.Core.Startup;
using TndFinder.Core.Time;
using TndFinder.Core.Workspaces;
using TndFinder.Storage;

namespace TndFinder.App;

/// <summary>
/// 起動順: 起動引数 (<see cref="StartupOptions"/>。--data-dir があれば AppPaths を差し替える) → AppPaths → AppLog → 単一起動 (ミューテックス。ほかの起動があればパスをパイプで渡して終了。最初の起動ならパイプの受け口を開く)
/// → SettingsStore (設定・キー割当) → テーマ → WorkspaceDb.Open
/// (作り直したときは snapshots.db の最新から) → WorkspaceService → MainViewModel → AppServices (プローブ → ドライブの監視 →
/// 一覧サービス。どれもまだ何も読まない) → MainWindow.Show() (SourceInitialized でファイル操作・ドロップ受けを HWND につなぐ) →
/// MainViewModel.AttachServices (ここで初めて、アクティブなグループの見えているペインのアクティブなタブだけを Activate する。
/// 列挙はワーカー) → ネットワークの変化の通知 → 自動保存のタイマーを開始 (1 秒ごとに保存の判定とドライブの監視。Task 22)
/// → UI スレッドの停止の診断 (見張りと Dispatcher の処理の印。いつも動かす) → 引数のパスをアクティブなペインに開く
/// (2 つ目の起動からのパスは、起動の処理を終えてから受け取る。Q6・最終レビュー A の FA3)。
/// snapshots.db は、workspace.db を作り直した・読めなかったとき (ウィンドウの前に復元ポイントから戻す) だけ workspace.db の次に開き、
/// それ以外はウィンドウを描いた後 (ContentRendered) にワーカーで開く。続けて 1 回だけ保持・間引き (ログ・一覧キャッシュ・表示設定の記憶)。
/// どちらも終了まで開いておく。終了時 (MainWindow.Closing) は見張りを止めてから
/// 作業場の保存と「終了時」の復元ポイントを最大 3 秒待つ (<see cref="AutosaveService.FlushOnExit"/>)。
/// キー・マウスの割当 (<see cref="KeyBindingService"/>) はウィンドウを出す前につなぐ。
/// UI スレッドはデータフォルダー・設定・SQLite (作業場) 以外のファイルにもネットワークにも触れない。
/// </summary>
public partial class App : Application
{
    private const string Module = "app";
    private static readonly TimeSpan RecurringErrorWindow = TimeSpan.FromSeconds(1);

    private readonly IClock _clock = SystemClock.Instance;
    private AppLog? _log;
    private PerfLog? _perf;
    private ThemeService? _theme;
    private WorkspaceDb? _db;
    private SnapshotAccess _snapshots = null!;
    private AutosaveService? _autosave;
    private UiDiagnostics? _diagnostics;
    private IconProvider? _icons;
    private AppServices? _services;
    private DateTime? _lastUnhandledUtc;
    // 窓を出した (画面のスレッドの例外の扱いを分ける。受け渡しの受け取りは _readyForHandOff を見る)
    private volatile bool _mainWindowShown;
    private SingleInstance? _instance;
    private SingleInstance.Server? _instanceServer;
    private TabListServer? _tabListServer;

    // 終了を始めた時刻 (Stopwatch のタイムスタンプ。メインウィンドウの Closing で記録)
    private long? _exitStarted;

    private MainViewModel? _main;
    private MainWindow? _window;

    // workspace.db に作業場の行が無かった (初回起動)。取り込みのウィザードを出すかの判断に使う (Task 23)
    private bool _isFirstRun;

    /// <summary>
    /// シェルのドロップ受け (Task 14) は、WPF のどの要素も AllowDrop=false であることを前提にする
    /// (WPF の OLE ドロップ登録が HWND に入ると、シェルの登録と衝突する)。テキスト入力系は既定が true なので、
    /// 読み込まれたすべての TextBox で false をローカル値として設定する。
    /// 実測で分かった制約: (1) App.xaml の暗黙の Style は BasedOn が解決されず Fluent の見た目が失われる。
    /// (2) 依存関係プロパティのメタデータの上書きは、Fluent の TextBox スタイルの Setter (AllowDrop=True) に負ける。
    /// ローカル値は Style の Setter より強いので、テーマを切り替えても効く。PasswordBox は既定で false。
    /// RichTextBox はこの方法では false にならなかった (実測) ので、使うときは個別に対処して確かめること。
    /// </summary>
    static App()
    {
        EventManager.RegisterClassHandler(typeof(TextBox), FrameworkElement.LoadedEvent, new RoutedEventHandler(ForceNoDrop));
    }

    private static void ForceNoDrop(object sender, RoutedEventArgs e)
    {
        if (sender is UIElement { AllowDrop: true } element)
        {
            element.AllowDrop = false;
        }
    }

    public AppSettings Settings { get; private set; } = new();

    public Keymap Keymap { get; private set; } = Keymap.Default;

    public CommandRegistry Commands { get; } = new();

    public IconProvider Icons => _icons ??= new IconProvider();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // 起動引数はいちばん最初に解釈する。--data-dir は AppPaths.DataDir を誰かが読む前に差し替える (FailStartup も読む)
        var options = StartupOptions.Parse(e.Args);
        if (!ApplyStartupOptions(options))
        {
            return;
        }
        try
        {
            StartupCore(options);
        }
        catch (NewerFormatException ex)
        {
            // 新しい版の TND Finder が書いたデータ (Task 6 A7): 退避も作り直しも上書きもせずにやめる
            _log?.Warn(Module, "データが新しい版の形式のため、起動をやめます", ex);
            MessageBox.Show(ex.UserText, "TND Finder", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(2);
        }
        catch (Exception ex)
        {
            // ウィンドウを出せないまま動き続けると workspace.db を握ったままになり、次の起動も失敗する。
            FailStartup(ex);
        }
    }

    private void FailStartup(Exception ex)
    {
        _log?.Error(Module, "起動に失敗しました", ex);
        MessageBox.Show(
            $"起動に失敗しました。詳細はログ ({AppPaths.LogDir}) を確認してください",
            "TND Finder", MessageBoxButton.OK, MessageBoxImage.Error);
        Shutdown(1);
    }

    /// <summary>
    /// 起動引数の誤り (<see cref="StartupOptions.Error"/>) と <c>--data-dir</c> の差し替え。誤りがあれば、データフォルダーに触らずに
    /// 知らせを出して終了コード 2 で終わる (false)。<c>--data-dir</c> のフォルダーを作れないときも同じ (ログはまだ書けないので標準エラーへ)。
    /// </summary>
    private bool ApplyStartupOptions(StartupOptions options)
    {
        if (options.Error is { } error)
        {
            RejectStartup(error);
            return false;
        }
        if (options.DataDir is not { } dir)
        {
            return true;
        }
        try
        {
            AppPaths.UseDataDir(dir);
            AppPaths.EnsureDirectories();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // パスは書かない (例外の種類だけ)
            Console.Error.WriteLine($"TND Finder: --data-dir のフォルダーを用意できませんでした ({ex.GetType().Name})");
            RejectStartup("起動に失敗しました。--data-dir で指定したフォルダーを作れませんでした。パスと書き込みの権限を確認してください。");
            return false;
        }
    }

    private void RejectStartup(string message)
    {
        MessageBox.Show(message, "TND Finder", MessageBoxButton.OK, MessageBoxImage.Error);
        Shutdown(2);
    }

    private void StartupCore(StartupOptions options)
    {
        AppPaths.EnsureDirectories();
        _log = new AppLog(AppPaths.LogDir, _clock);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        _perf = new PerfLog(AppPaths.LogDir, _clock, options.Perf);
        _log.Info(Module, $"起動します (版 {typeof(App).Assembly.GetName().Version})");
        if (AppPaths.IsOverridden)
        {
            // パスは書かない
            _log.Info(Module, "データの置き場所は起動引数 --data-dir で指定されたフォルダーです");
        }

        // 単一起動: workspace.db を開く前に決める (2 つ目の起動は DB にも設定にも触れずに終わる)。
        // 送る・開くのは StartupOptions.Paths だけ (--data-dir の値は入っていない)
        if (!AcquireSingleInstance(options.Paths))
        {
            return;
        }

        var store = new SettingsStore(AppPaths.SettingsDir, _clock, _log);
        Settings = store.LoadSettings();
        Keymap = store.LoadKeymap();
        // 設定・キー割当を読めなかった (既定値で起動した) ときの知らせ。保存してよいかは SettingsStore が決める (feedback-3 H12)
        var settingsNotice = store.StartupNotice;

        _theme = new ThemeService(_log);
        _theme.Apply(Settings.Appearance.Theme, Settings.Appearance.Background);
        // 確認と知らせ (ピン留めのタブ・グループの削除・取り込みの上書き・ファイルの削除) をテーマに合った窓で出す。窓を作る前に入れる
        // モーダルを開いていた時間の時計は、ここで作って AppServices に渡す (確認は AppServices より先に出うる。J12)
        var modalClock = new ModalClock();
        Dialogs.Current = new WindowDialogs(modalClock, _perf);

        try
        {
            // 復元ポイントの版を先に見る: 新しい版なら、壊れた workspace.db を退避する前に止める (退避してから止まらない。Task 6 N1 / M7)
            if (WorkspaceDb.PeekUserVersion(AppPaths.SnapshotsDbPath) is { } snapshotsVersion && snapshotsVersion > WorkspaceDb.SchemaVersion)
            {
                _snapshotsNewerError = new NewerFormatException("snapshots.db", snapshotsVersion, WorkspaceDb.SchemaVersion);
            }
            _db = WorkspaceDb.Open(AppPaths.DbPath, _clock, () => _snapshotsNewerError);
        }
        catch (Exception ex) when (ex is not NewerFormatException)
        {
            // 退避もできなかった (使用中・権限・容量など)。元のファイルには手を付けていない。
            _log.Error(Module, "workspace.db を開けませんでした", ex);
            MessageBox.Show(
                $"作業場のデータベースを開けませんでした。ほかに TND Finder が動いていないか確認してください。\n詳細はログ ({AppPaths.LogDir}) を確認してください。",
                "TND Finder", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(2);
            return;
        }

        // snapshots.db は初めて要るときに開く: workspace.db を作り直した・読めなかったとき (復元ポイントから戻す) だけここ (UI スレッド)、
        // それ以外はウィンドウを描いた後にワーカーで (OnFirstContentRendered)。quick_check が全ページを読むのでウィンドウの前に置かない
        _snapshots = new SnapshotAccess(OpenSnapshots, _clock);
        if (LoadWorkspace(_db) is not { } loaded)
        {
            // 壊れた行を、写しを残せないまま上書きしない (Task 6 A3)。知らせは出してある
            Shutdown(2);
            return;
        }
        var (workspace, notice, pruneHeld, holdNoticeGiven) = loaded;
        var service = new WorkspaceService(workspace, _clock);
        var main = new MainViewModel(service, Settings, _log, Commands);
        RegisterSkeletonCommands(Commands);
        RegisterListCommands(Commands);
        RegisterViewCommands(Commands);
        RegisterImportCommands(Commands);

        // 一覧まわり (どれもまだファイル・ネットワークに触れない。読み込みは AttachServices でタブを Activate してから)
        var services = new AppServices(_log, _perf, Settings, _db, Icons, _clock, modalClock);
        _services = services;

        // 自動保存 (Task 22): 変更の印は今から付ける。タイマー (保存の判定 + ドライブの監視) はウィンドウを出してから始める
        var autosave = new AutosaveService(service, services, new WorkspaceRepository(_db, _clock), _snapshots, _clock, _log)
        {
            SnapshotPruneHeld = pruneHeld != PruneHoldState.Off,
            PruneHold = new SnapshotPruneHold(Path.Combine(AppPaths.DataDir, SnapshotPruneHold.FileName)),
        };
        _autosave = autosave;

        // settings.json の保存の窓口 (Task 24): 500 ms まとめて、ワーカー (services.Post) で書く。終了時は下の Closing で書く
        var saver = new SettingsSaver(Settings, store, services.Post, _log);
        var window = new MainWindow(main, Settings, saver, _log);
        if (autosave.HasSnapshots)
        {
            // まだ開いていない間も項目は出す (一覧はワーカーで開くのを待ってから読む)。開けなかったら OnFirstContentRendered で外す
            main.Toolbar.OpenRestorePoints = () => window.ShowRestorePoints(autosave);
        }
        // 取り込みと持ち運び (Task 23)。設定画面 (Task 24) からも同じ画面を開く
        var import = new ImportService(main, autosave, services, store, () => Keymap, _clock, _log);
        main.Toolbar.OpenImportExport = () => window.ShowImportWizard(import, ImportWizardMode.Manage);

        // 設定の反映 (Task 24): 設定画面と取り込みが同じ道を通る。キー割当の差し替えは KeyBindingService と Keymap の両方
        var keys = new KeyBindingService(Keymap, Commands);
        keys.KeyTrace = message => _log?.Info("keys", message);
        keys.FocusKept =type => _log?.Info("keys", $"タブが替わったあと、フォーカスは {type} に在るので、一覧へは移しませんでした");
        var applier = new SettingsApplier(Settings, main, window, _theme, services.Drives, k =>
        {
            Keymap = k;
            keys.Reload(k);
            // ツールバーの検索のボタンのツールチップに、新しいキーを付け直す
            main.Toolbar.Refresh();
        });
        import.Applier = applier;
        var actions = new SettingsActions
        {
            OpenImportWizard = () => window.ShowImportWizard(import, ImportWizardMode.Manage),
            OpenKeymapFile = () => OpenKeymapFile(services, store),
            OpenLogFolder = () => LaunchOrLog(AppPaths.LogDir, "ログフォルダー"),
        };
        Func<Views.SettingsWindow> createSettings = () => new Views.SettingsWindow(
            new SettingsViewModel(Settings, applier, saver, main, () => Keymap, autosave, actions), saver);
        RegisterSettingsCommand(Commands, window, createSettings);
        // ヘルプ (設計書 2026-11-22 の 5.1・5.2): 「使い方」の窓は開くたびに今のキー割当で文を作る。「バージョン情報…」は設定画面の「情報」の頁
        RegisterHelpCommand(Commands, () => window.ShowHelp(() => new Views.HelpWindow(new HelpViewModel(Keymap))));
        RegisterPaletteCommands(Commands, window.ShowPalette);
        window.ConfigurePalette = palette => palette.UseCommands(Commands, () => Keymap);
        main.Toolbar.Keymap = () => Keymap;
        main.Toolbar.Refresh();
        main.Toolbar.OpenAbout = () =>
        {
            var vm = window.ShowSettings(createSettings).ViewModel;
            vm.SelectedCategory = vm.Category("情報");
        };
        window.ContentRendered += OnFirstContentRendered;
        var snapshotAccess = _snapshots;
        EventHandler? afterRender = null;
        afterRender = (_, _) =>
        {
            window.ContentRendered -= afterRender;
            AfterFirstRender(services, snapshotAccess, main, autosave);
        };
        window.ContentRendered += afterRender;
        window.SourceInitialized += (_, _) =>
            services.AttachWindow(new System.Windows.Interop.WindowInteropHelper(window).Handle, window.FolderAtPoint,
                window.IsOverFavoritesSink, paths => _ = main.Favorites.AddDroppedAsync(paths), main.RefreshAfterDrop);
        window.Closing += (_, e) =>
        {
            if (!e.Cancel)
            {
                // 段の順番は ExitSequence.Closing (Task 6 N13。順番の決まりは ExitSequenceTests)。
                // 段が投げても ERROR に書いて次の段へ進む (最終レビュー A の FA4: 設定と作業場の保存を、前の段の失敗で飛ばさない)
                ExitSequence.RunContinuing(ExitSequence.Closing, step => step switch
                {
                    ClosingStep.MarkClosing => () =>
                    {
                        // 終了を始めた時刻 (書き込みの列を待つ合計 10 秒の起点。Task 6 B2)
                        _exitStarted ??= Stopwatch.GetTimestamp();
                        // この時点で受け口が読んでいる最中の受け取りには「処理できない」と返す (N4: 送った側は長く待ち、この終了のあとにふつうに起動する)
                        _closing = true;
                        // 転送用のスレッドの門を、ここで閉じる (積んであるだけの戻す操作は取り消し、新しい戻す操作は受け付けない。走っている物は止めない。
                        // 設計書 5.5、8.3。Codex 2 回目 N2)。作業用スレッドは閉じない (次の段の名前の変更の確定を通すため。取り消しは FinishFileOperations)
                        services.TransferWorker?.CancelQueued();
                    },
                    // 打ちかけの名前の変更を、欄を離れたときと同じく確定する (作業用スレッドに積むだけ。完了は OnExit の FinishFileOperations が待つ。Task 5 F7)
                    ClosingStep.CommitRenames => main.CommitRenamesOnClose,
                    // 受け渡しの口を、終了時の保存の前に閉じる (D8: 閉じている途中に来た起動を、処理しないまま受け取って黙って消さない。
                    // そのあとに来た起動はつながらず、ミューテックスが空くのを待ってからふつうに起動する)。
                    // 閉じる合図だけを出して待たない (N10: ここで UI スレッドを最大 1 秒止めない)。片付けは OnExit の Dispose
                    // タブの一覧を渡す口も同じときに閉じる
                    ClosingStep.StopHandOff => () =>
                    {
                        _instanceServer?.Stop();
                        _tabListServer?.Stop();
                    },
                    // 見張りを先に止める (終了時の保存で UI スレッドを最大 3 秒止めるのは意図したもの)
                    ClosingStep.StopWatchdog => _diagnostics is { } diagnostics ? diagnostics.StopWatchdog : null,
                    // 設定 (ウインドウの位置・設定画面の変更) を書く。MainWindow 自身の Closing (先に走る) で位置を控えてある
                    ClosingStep.SaveSettings => saver.FlushOnExit,
                    // 絞り込みの保存の待ち (400 ms) を先に作業場へ書いてから、作業場を保存する (同じ終了時の保存に乗る)
                    ClosingStep.FlushViewSaves => main.FlushPendingViewSaves,
                    ClosingStep.SaveWorkspace => () => autosave.FlushOnExit(),
                    // 保存はドロップ先・見張りを外す前に済ませる
                    ClosingStep.DetachWatchers => services.Watcher.DetachAll,
                    ClosingStep.DetachWindow => services.DetachWindow,
                    _ => throw new ArgumentOutOfRangeException(nameof(step), step, null),
                }, (step, ex) => _log?.Error(Module, $"終了の途中の段 {step} で失敗しました。次の段へ進みます", ex));
            }
        };
        keys.Attach(window, main);
        keys.TopAddressRow = window.TopAddressRow;
        MainWindow = window;
        window.Show();
        _mainWindowShown = true;

        main.AttachServices(services);
        services.StartMonitoring();
        autosave.Start();
        // UI スレッドの停止の診断 (feedback-3 H09): いつも動かす。設定 Diagnostics.UiWatchdog は短い停止 (50 ms 超) もアプリのログに書くかだけ
        var verbose = UiThreadWatchdog.IsVerbose(Settings);
        _diagnostics = UiDiagnostics.Start(Dispatcher, _log, _perf, verbose, services.Modal);
        _log.Info(Module, verbose ? "UI スレッドの見張りを始めました (50 ms を超える停止を記録)" : "UI スレッドの見張りを始めました (合計 1 秒以上の停止を記録)");

        // 自分の引数のパス (TndFinder.exe C:\Windows) を、アクティブなペインに開く (起動の途中の 2 つ目の起動からは受け取らない: Q6・FA3)
        _main = main;
        _window = window;
        var argPaths = SingleInstance.PathArguments(options.Paths);
        var openingPaths = argPaths.Count > 0;
        OpenPaths(argPaths);

        if (notice is not null)
        {
            // 作り直した workspace.db に、戻した (または既定の) 作業場をすぐ書く (2 秒後の自動保存)
            autosave.MarkDirty();
        }
        // 復元ポイントの削除を止める印 (Task 6 A3 の裁定、N3): 立てたこの起動は notice (a) が言っている。前の起動で立てた印が残っていれば、
        // 止めていることと期限だけを、最初の 3 回の起動だけ知らせる (b)。今の作業場については何も言わない
        var holdNotice = pruneHeld == PruneHoldState.On && !holdNoticeGiven ? HoldReminderNow() : null;
        var startupNotice = string.Join("\n", new[] { notice, holdNotice, _repairedNotCopiedNotice }.Where(s => s is not null));
        if (startupNotice.Length == 0)
        {
            startupNotice = null;
        }
        if (startupNotice is not null)
        {
            // 作業場を作り直した・復元ポイントから戻した・削除を止めている知らせ: ステータスバーに 10 秒出す (隠しているときだけテーマに合った知らせ)
            if (Settings.Features.StatusBar)
            {
                main.StatusBar.ShowTransient(startupNotice, 10);
            }
            else
            {
                // 知らせの窓 (モーダル) は起動の処理を終えたあとに出す (最終レビュー A の FA2: ここで出すと、閉じるまで受け口が「起動の途中」と答え続け、
                // 2 つ目の起動が 20 秒待って「確認できませんでした」になる)。設定の知らせと同じ出し方で、こちらを先に積む (順番は前と同じ)
                Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
                {
                    if (window.IsLoaded)
                    {
                        Dialogs.Current.Notify(startupNotice);
                    }
                });
            }
        }

        if (settingsNotice is not null)
        {
            // 設定を読めなかった知らせは、ステータスバーの 10 秒では見落としうる (保存しない起動もある) ので、ウィンドウを描いてから知らせの窓で出す
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                if (window.IsLoaded)
                {
                    Dialogs.Current.Notify(settingsNotice);
                }
            });
        }

        // 初回起動 (作業場の行が無い。作り直し・復元ではない) で、パスを開く起動でもなければ、取り込みのウィザードを
        // メインウィンドウの上にモーダルで出す (ウィンドウを描いてから。アプリがウィンドウ無しになる時間を作らない)。
        // 閉じ方にかかわらず、既定または取り込んだ作業場をすぐ保存して、次の起動を初回扱いにしない。
        if (_isFirstRun && !_db.WasRecovered && !openingPaths)
        {
            _log.Info(Module, "初回起動のため取り込みのウィザードを出します");
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                if (!window.IsLoaded)
                {
                    return;
                }
                window.ShowImportWizard(import, ImportWizardMode.FirstRun);
                autosave.MarkDirty();
            });
        }
        // ここから受け渡しを受け取る (Task 6 Q6: それまでは「起動の途中」と返す。窓を出したあとの残りの起動の処理で
        // 画面のスレッドが埋まっている間に積んで、「画面が受けられない」と答えないため)
        _readyForHandOff = true;
    }

    // 起動の処理を終えて、受け渡しを受け取れる (受け口のスレッドから読む。Q6)
    private volatile bool _readyForHandOff;

    protected override void OnExit(ExitEventArgs e)
    {
        _log?.Info(Module, $"終了します (終了コード {e.ApplicationExitCode})");
        var drained = true;
        // 段の順番は ExitSequence.Exit (Task 6 N13。データベースを閉じてミューテックスを放すのがいちばん最後)
        ExitSequence.Run(ExitSequence.Exit, step => step switch
        {
            // 受け口は窓を閉じ始めたときに止めてある (D8・N10)。ここではループの終わりを待って片付ける (窓を出さずに終わる起動はここで止まる)
            ExitStep.DisposeHandOff => () =>
            {
                _instanceServer?.Dispose();
                _tabListServer?.Dispose();
            },
            ExitStep.DisposeTheme => _theme is { } theme ? theme.Dispose : null,
            ExitStep.DisposeDiagnostics => _diagnostics is { } diagnostics ? diagnostics.Dispose : null,
            ExitStep.StopAutosave => _autosave is { } autosave ? autosave.Dispose : null,
            ExitStep.DrainQueue => _services is { } services ? () =>
            {
                // 書き込みの列が空になるのを、終了を始めてから合計 10 秒まで待つ (Task 6 B2)
                var elapsed = _exitStarted is { } started ? Stopwatch.GetElapsedTime(started) : TimeSpan.Zero;
                services.DrainWait = ExitDrain.RemainingWait(elapsed);
                // シェルの作業用スレッドは次の段で終える (列を待つ間も操作は進む。Task 5 F7)
                services.KeepFileOpsWorkerOnDispose = true;
                services.Dispose();
                drained = services.WorkerDrained;
            } : null,
            ExitStep.FinishFileOperations => _services is { } fileServices ? () => FinishFileOperations(fileServices) : null,
            // 計測ログの書き手の残りを書く (最大 1 秒。--perf のときだけ動いている)
            ExitStep.FlushPerfLog => _perf is { } perf ? perf.Dispose : null,
            ExitStep.DisposeIcons => _icons is { } icons ? icons.Dispose : null,
            ExitStep.CloseDatabasesThenReleaseMutex => () => CloseDatabasesThenReleaseMutex(drained),
            _ => throw new ArgumentOutOfRangeException(nameof(step), step, null),
        });
        base.OnExit(e);
    }

    /// <summary>
    /// シェルの作業用スレッドを終える (<see cref="FileOpsExit"/>。Task 5 F7)。窓はもう閉じていて、UI スレッドの見張りも止めてある (待っても固まって見える窓は無い)。
    /// 閉じたときに確定した名前の変更の完了を、閉じ始めてから 5 秒まで待ち、始まっていない操作を取り消し、走っている操作を待つ
    /// (ファイルを変える操作が走っていれば閉じ始めから 10 秒まで、ただし 3 秒より短くしない)。終わらなかった・取り消した操作は WARN (種類と個数だけ)。
    /// </summary>
    private void FinishFileOperations(AppServices services)
    {
        var worker = services.FileOpsWorker;
        var ops = services.FileOps;
        var transfer = services.TransferWorker;
        var undo = services.Undo;
        var pasteMoves = services.Transfer;
        var menus = services.Menus;
        TimeSpan Elapsed() => _exitStarted is { } started ? Stopwatch.GetElapsedTime(started) : TimeSpan.Zero;
        if (ops is not null && !ops.WaitUntilIdle(FileOpKind.Rename, FileOpsExit.RenameWait(Elapsed())))
        {
            _log?.Info(Module, "終了時: 閉じ始めから 5 秒の時点で、名前の変更がまだ終わっていませんでした");
        }
        // 先に、両方のスレッドの始まっていない仕事を取り消す (待っている間に、積んであった戻す操作や操作が始まらないように。設計書 8.3)。
        // 走っている物は止めない。名前の変更の待ちのあとに行う (閉じたときに確定した名前の変更は、取り消さずに待つ)
        worker?.CancelQueued();
        transfer?.CancelQueued();
        // 帳簿の門を閉じる (R08。設計書 2026-12-03 の 5.7): 帳簿で待っていた操作は取り消し (種類ごとの数えに 1 回)、操作ごとのスレッドの列も取り消す。
        // ここで閉じる (ClosingStep.MarkClosing では閉じない: 閉じたときに確定した名前の変更を通すため)
        services.FileOpGate.Close();
        // 作業用スレッドの操作、転送用のスレッドの戻す操作と自前の貼り付け (設計書 8.3)、verb のスレッドの貼り付け (Task 5 修正 T3) を、同じ上限の中で待つ
        var budget = FileOpsExit.JoinWait(Elapsed(),
            (ops?.AnyRunning ?? false) || (undo?.Running ?? false) || (pasteMoves?.Running ?? false) || menus.PastesInFlight);
        var watch = Stopwatch.StartNew();
        while (menus.PastesInFlight && watch.Elapsed < budget)
        {
            Thread.Sleep(50);
        }
        // 経過は 1 回だけ読む: 2 回読むと、間に 0 をまたいで、負の値を Thread.Join に渡しうる (投げる。外部の点検 (実装) の B9)
        TimeSpan Rest()
        {
            var rest = budget - watch.Elapsed;
            return rest > TimeSpan.Zero ? rest : TimeSpan.Zero;
        }
        // 走っている物を、残りの上限まで待つ (取り消しは済んでいる。cancelQueued は、そのあとに積まれた物のための念押し)
        var finished = worker?.Shutdown(Rest(), cancelQueued: true) ?? true;
        finished &= transfer?.Shutdown(Rest(), cancelQueued: true) ?? true;
        // 走っている名前の変更・新規作成の、操作ごとのスレッド (全部で 1 つの締め切り。走っているかは ops.AnyRunning が数えている)
        finished &= services.FileOpGate.JoinWorkers(Rest());
        // verb のスレッドを止める (積まれたままの貼り付けは取り消し。クリップボードの書き出しと OleUninitialize、最大 1 秒)
        menus.Dispose();
        SpinWait.SpinUntil(() => menus.PastesQueued == 0, FileOpsExit.PasteCountSettle);
        // 作業用スレッドの数えの「元に戻す」「移動」の行は 0 のまま (その 2 つは転送用のスレッドの ShellUndo・ShellTransfer が数える)
        var counts = (ops?.Counts() ?? Array.Empty<FileOpCount>())
            .Where(c => c.Kind is not (FileOpKind.Undo or FileOpKind.Move))
            .Concat(undo?.Counts() ?? Array.Empty<FileOpCount>())
            .Concat(pasteMoves?.Counts() ?? Array.Empty<FileOpCount>())
            .Append(new FileOpCount(FileOpKind.Paste, menus.PastesRunning, menus.PastesCancelled))
            .ToArray();
        if (FileOpsExit.Warning(counts) is { } warning)
        {
            // 「起きていない」「終わった」とは言わない (貼り付けは、verb が戻っても転送が続いていることがある)
            _log?.Warn(Module, warning);
        }
        else if (!finished)
        {
            _log?.Warn(Module, "終了時にシェルの作業用スレッドか転送用のスレッドが終わりませんでした");
        }
    }

    /// <summary>
    /// 終了のいちばん最後 (<see cref="ExitDrain.Finish"/>)。ミューテックスは DB を閉じた後に放す。
    /// この間に来た起動はパイプにつながらず、ミューテックスを待つ (AcquireSingleInstance、最大 SingleInstanceGate.MutexWait)。
    /// 待って取れた起動は、この workspace.db が閉じた後に開く。終了がそれより長くかかったときは、待った起動はデータに触らずに
    /// 「確認できませんでした」(OK = もう一度確かめる / キャンセル = 終了) を出す (Task 6 A1・D8)。
    /// 列が空にならない・接続を閉じられないときは、ミューテックスを放さない (Task 6 N2: 放すと、待っていた次の起動が
    /// まだ書いている途中のこの起動より古い行を読む)。プロセスが終わると放棄され、次の起動は AbandonedMutexException で取る。
    /// </summary>
    private void CloseDatabasesThenReleaseMutex(bool drained)
    {
        var finish = ExitDrain.Finish(drained,
            () =>
            {
                // 2 つとも試す (片方を閉じられなくても、もう片方は閉じる)
                var workspaceClosed = _db?.TryDispose(ExitDrain.DatabaseCloseWait) ?? true;
                var snapshotsClosed = _snapshots?.TryDispose(ExitDrain.DatabaseCloseWait) ?? true;
                return workspaceClosed && snapshotsClosed;
            },
            () => _instance?.Dispose());
        if (finish == ExitFinish.QueueStillRunning)
        {
            // 使っている最中の接続を閉じない (SQLite のトランザクションが途中の書き込みを守る。プロセスの終了で閉じられる)
            _log?.Warn(Module, "終了時に保存が終わっていませんでした。データベースを閉じず、単一起動の印も放さずに終了します (プロセスの終了で放されます)");
        }
        else if (finish == ExitFinish.DatabaseInUse)
        {
            _log?.Warn(Module, "終了時にデータベースをほかの書き込みが使っていたため閉じられませんでした。単一起動の印を放さずに終了します (プロセスの終了で放されます)");
        }
    }

    // ---- 単一起動 (Task 21) ----

    /// <summary>
    /// ミューテックスを取る。ほかの起動が持っていれば、引数のパスをパイプで渡し、受け取った側が<b>画面のスレッドで処理した</b>という返事が来たら
    /// 終了コード 0 で終わる (false を返す。Task 6 E1)。
    /// 渡せなかったときは、ミューテックスが放されるのを待つ (前の起動は workspace.db を閉じてから放す)。取れたら最初の起動として続ける。
    /// 待ち方は <see cref="SingleInstanceGate.Decide"/> (Task 6 N4): 2 秒以内につながらない (閉じている途中で受け口を閉じた後・もういない・
    /// 受け口を作れなかった)・「閉じている」と返された・返事が来ずに切れた なら、合計 20 秒まで
    /// 1 秒ずつ待ち、区切りごとに渡し直す (先に取った別の起動が動き出していれば、そちらへ渡して終わる)。
    /// 「画面が受けられない」(閉じ始めていないのに画面が 2 秒以内に受けられなかった) なら、2 秒待って 1 回だけ渡し直し、また駄目なら知らせる
    /// (画面だけ固まった先の起動に、合計約 6 秒で「応答がありません」。Task 6 Q1)。
    /// つながったまま 3 秒以内に返事が来ない (受け口のスレッドまで止まっている) なら短く (2 秒。合計約 5 秒で知らせ)。
    /// 時間切れなら、データに触らずに「応答がありません」か「確認できませんでした」を出し、「OK」(既定) でもう一度確かめ、
    /// 「キャンセル」で終了コード 2 で終わる (Task 6 A1: ミューテックスを持たないまま、同じデータを書く 2 つ目のプロセスにならない)。
    /// 判定は <see cref="SingleInstanceGate"/>。最初の起動として続けるときは、すぐにパイプの受け口を開く (ウィンドウを出す前に届いた分はためておく)。
    /// </summary>
    private bool AcquireSingleInstance(IReadOnlyList<string> args)
    {
        var log = _log!;
        // --data-dir の起動は置き場所ごとの名前 (ふだんの起動とも、ほかの置き場所の起動とも互いに見えない)。既定のフォルダーを指したときはふだんの名前
        var names = SingleInstance.NamesFor(AppPaths.IsOverridden ? AppPaths.DataDir : null);
        _instance = SingleInstance.Acquire(names.Mutex);
        var paths = SingleInstance.PathArguments(args);
        // 「起動の途中」の INFO は、渡し直しが続くあいだ最初の 1 回だけ (最終レビュー A の FA6)
        var startingLog = new OncePerEpisode<bool>();
        while (true)
        {
            var instance = _instance;
            var started = Stopwatch.GetTimestamp();
            var outcome = SingleInstanceGate.Decide(instance.IsFirst,
                () => SingleInstance.TrySend(paths, TimeSpan.FromSeconds(2), SingleInstanceGate.ReplyWait, log, names.Pipe, startingLog),
                // 待つ長さは受け渡しの結果で決まる (つながらない・処理できない・切れた = 合計 20 秒を 1 秒ずつ、区切りごとに渡し直す。
                // つながったまま返事が無い = 2 秒。SingleInstanceGate.Decide)
                wait => instance.WaitForOwnership(wait),
                () => Stopwatch.GetElapsedTime(started));
            if (outcome == SingleInstanceOutcome.HandedOver)
            {
                log.Info(Module, $"既に起動している TND Finder にパスを {paths.Count} 件渡しました。この起動は終了します");
                _instance.Dispose();
                _instance = null;
                Shutdown(0);
                return false;
            }
            if (outcome == SingleInstanceOutcome.PreviousEnded)
            {
                log.Info(Module, "前の TND Finder の終了を待ちました。この起動を最初の起動として続けます");
            }
            if (SingleInstanceGate.MayOpenData(outcome))
            {
                break;
            }
            log.Warn(Module, outcome == SingleInstanceOutcome.Unresponsive
                ? "既に起動している TND Finder の画面が応答しません。データに触らずに知らせます"
                : "既に起動している TND Finder を確認できませんでした。データに触らずに知らせます");
            // 既定のボタンは「OK」= もう一度確かめる (Enter で終了しない。E1)
            var answer = MessageBox.Show(SingleInstanceGate.MessageFor(outcome), "TND Finder",
                MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.OK);
            if (answer != MessageBoxResult.OK)
            {
                // 「確認できませんでした」(先の起動は正常かもしれない) と「応答がありません」で文を分ける (最終レビュー A の FA6)
                log.Info(Module, outcome == SingleInstanceOutcome.Unresponsive
                    ? "応答しない TND Finder があるため、この起動を終了します"
                    : "既に起動している TND Finder を確認できないまま、利用者が取りやめたため、この起動を終了します");
                _instance.Dispose();
                _instance = null;
                Shutdown(2);
                return false;
            }
            log.Info(Module, "もう一度確かめます");
        }
        _instanceServer = SingleInstance.Server.Start(HandleOnUiThread, log, names.Pipe);
        var tabsPipe = TabListServer.PipeNameFor(names.Pipe);
        _tabListServer = TabListServer.Start(() => SingleInstance.Server.Create(tabsPipe), CollectTabs, log);
        return true;
    }

    // タブの一覧を集めるのに、画面のスレッドを待つ上限 (頼んだ側は検索の窓を開いたところなので、長く待たせるより「無し」と返す)
    private static readonly TimeSpan CollectTabsWait = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// 開いているタブの全部 (非表示のペインも含む) を集める。受け口のスレッドから呼ぶ。作業場は画面のスレッドの物なので、写すところだけを画面のスレッドで行う
    /// (ファイルには触れない)。起動の途中・閉じている途中・時間内に画面が受けられないときは null (何も返さずに閉じる)。
    /// </summary>
    private IReadOnlyCollection<TabListRow>? CollectTabs()
    {
        if (_closing || !_readyForHandOff)
        {
            return null;
        }
        var op = Dispatcher.BeginInvoke(new Func<IReadOnlyCollection<TabListRow>?>(() =>
            _closing || _main is not { } main
                ? null
                : (from g in main.Groups
                   from p in g.AllPanes
                   from t in p.Tabs
                   select new TabListRow(t.Title, t.IntendedPath, g.Name, t.Model.LastActivated)).ToList()));
        if (op.Wait(CollectTabsWait) != DispatcherOperationStatus.Completed)
        {
            // まだ走っていなければ取りやめる (あとから無駄に集めない)
            op.Abort();
            return null;
        }
        return (IReadOnlyCollection<TabListRow>?)op.Result;
    }

    // 窓を閉じ始めた (受け口のスレッドからも読む。Task 6 N4: 閉じ始めたら、受け取りを画面に積まずに「処理できない」と返す)
    private volatile bool _closing;

    /// <summary>
    /// 受け口のスレッドから呼ぶ。返事は <see cref="SingleInstanceGate.ReceiverReply"/> が決める (Task 6 E1・N4): 閉じ始めていたら「処理できない」。
    /// 起動の処理を終えていない (窓は出ていることがある) なら積まずに「起動の途中」(Q6: 送った側は 1 秒ごとに渡し直し、起動の処理を終えたあとの 1 回だけが積まれる)。
    /// そうでなければ画面のスレッドで <see cref="OnPathsReceived"/> を
    /// 最大 <see cref="SingleInstanceGate.ReceiverUiWait"/> 待ち、返事は処理の終わりの状態から決める (受け取ったときだけ「処理した」。Q4)。
    /// </summary>
    private HandOffReply HandleOnUiThread(IReadOnlyList<string> paths) =>
        SingleInstanceGate.ReceiverReply(() => _closing, _readyForHandOff,
            () => new PendingDispatch(Dispatcher.BeginInvoke(new Func<bool>(() => OnPathsReceived(paths)))));

    /// <summary>
    /// 画面のスレッドへ積んだ受け取りの処理 (<see cref="IPendingHandOff"/> を Dispatcher の操作で)。状態をそのまま運ぶ (Q4: 走っている・
    /// 取りやめられた・終わって受け取った・終わって断った、を分ける。走っているだけでは「処理した」にしない)。
    /// </summary>
    private sealed class PendingDispatch(DispatcherOperation op) : IPendingHandOff
    {
        public HandOffRunState Wait(TimeSpan timeout) => StateOf(op.Wait(timeout));

        public bool Abort() => op.Abort();

        public HandOffRunState WaitToEnd() => StateOf(op.Wait());

        private HandOffRunState StateOf(DispatcherOperationStatus status) => status switch
        {
            DispatcherOperationStatus.Completed => op.Result is true ? HandOffRunState.TookIt : HandOffRunState.DeclinedClosing,
            DispatcherOperationStatus.Aborted => HandOffRunState.Aborted,
            DispatcherOperationStatus.Executing => HandOffRunState.Running,
            _ => HandOffRunState.Pending,
        };
    }

    /// <summary>
    /// 2 つ目の起動から受け取ったパス (UI スレッド)。開いてから前面に出す。パスが無ければ前面に出すだけ。
    /// 走った時点で閉じ始めていれば、何も開かずに false (断った。送った側は長く待ってからふつうに起動する。Q4)。受け取ったら true。
    /// </summary>
    private bool OnPathsReceived(IReadOnlyList<string> paths)
    {
        // 窓がまだ無いときは積まずに断る (最終レビュー A の FA3。受け渡しは起動の処理を終えてから受け取る (Q6) ので、ふつうはここに来ない)
        var window = _window;
        var windowReady = _main is not null && window is not null;
        var took = SingleInstanceGate.RunOnUi(_closing, windowReady, () =>
        {
            _log?.Info(Module, $"2 つ目の起動からパスを {paths.Count} 件受け取りました");
            OpenPaths(paths);
            BringToFront(window!);
        });
        if (!took)
        {
            _log?.Info(Module, windowReady
                ? "2 つ目の起動から受け取りましたが、閉じ始めていたため開きません (閉じていると返します)"
                : "2 つ目の起動から受け取りましたが、窓がまだ無いため開きません (閉じていると返します)");
        }
        return took;
    }

    /// <summary>
    /// パスをアクティブなペインに新しいタブとして開く (開いたタブをアクティブにする)。
    /// OpenTab はタブの行き先を決めるだけで、フォルダーの列挙は一覧のサービスがワーカーで行う (UI スレッドはファイルに触れない)。
    /// </summary>
    private void OpenPaths(IReadOnlyList<string> paths)
    {
        if (_main is not { } main || paths.Count == 0)
        {
            return;
        }
        foreach (var path in paths)
        {
            if (main.ActivePane is not { } pane)
            {
                return;
            }
            var normalized = TndFinder.Core.Paths.PathNormalizer.Normalize(path, null);
            main.Guard(() => main.Service.OpenTab(pane.Model, normalized, activate: true));
        }
    }

    /// <summary>ウィンドウを前面に出す (最小化していれば元の大きさに戻す)。2 つ目の起動が AllowSetForegroundWindow で許可している。</summary>
    private static void BringToFront(Window window)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        if (window.WindowState == WindowState.Minimized)
        {
            // SW_RESTORE は最小化の前の状態 (最大化を含む) に戻す
            ShowWindow(hwnd, SwRestore);
        }
        window.Activate();
        if (!window.IsActive && hwnd != IntPtr.Zero)
        {
            SetForegroundWindow(hwnd);
        }
        if (!window.Topmost)
        {
            // 前面化が拒まれても、ほかのウィンドウの上には出す
            window.Topmost = true;
            window.Topmost = false;
        }
    }

    private const int SwRestore = 9;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private void OnFirstContentRendered(object? sender, EventArgs e)
    {
        if (sender is Window w)
        {
            w.ContentRendered -= OnFirstContentRendered;
        }
        _perf?.Record(PerfOps.StartupWindow, null, StartupClock.ElapsedMs());
    }

    /// <summary>
    /// 最初に描いた後に回すもの (どれも UI スレッドで待たない): snapshots.db を開き (ワーカー。開けなければ「復元ポイントから戻す…」を外す)、
    /// そのあと 1 回だけ保持・間引き (ログ・一覧キャッシュ・表示設定の記憶。<see cref="AutosaveService.RequestRetention"/>)。
    /// 既知フォルダーの場所もワーカーで 1 回読み、UI スレッドでアイコンの表に入れる (<see cref="IconProvider.SetKnownFolders"/>)。
    /// </summary>
    private void AfterFirstRender(AppServices services, SnapshotAccess snapshots, MainViewModel main, AutosaveService autosave)
    {
        services.Post(() =>
        {
            if (snapshots.Get() is null)
            {
                var newer = _snapshotsNewerError is not null;
                Dispatcher.BeginInvoke(() =>
                {
                    main.Toolbar.OpenRestorePoints = null;
                    if (newer)
                    {
                        // 作業場は正常に読めたが、復元ポイントは新しい版の形式 (Task 6 D5)
                        const string text = "復元ポイントは、より新しい版の TND Finder で作られているため使えません (この版では作らず、削除もしません)。";
                        if (main.Settings.Features.StatusBar)
                        {
                            main.StatusBar.ShowTransient(text, 10);
                        }
                        else
                        {
                            Dialogs.Current.Notify(text);
                        }
                    }
                });
            }
        });
        // 既知フォルダー 6 つの場所 (J06)。場所を確かめに行かない指定で聞く (向け替え先が届かない共有でも待たない)。UI スレッドの外で 1 回だけ
        services.Post(() =>
        {
            var found = TndFinder.Shell.KnownPaths.ReadKnownFolders();
            var table = new TndFinder.Core.Paths.KnownFolderTable(found);
            Dispatcher.BeginInvoke(() =>
            {
                // 職場の PC で既知フォルダーの絵が出ないとき、「場所が見つからない」と「絵を取れない」を見分けるため、数だけを 1 回ずつ書く (パスも名前も書かない)
                _log?.Info(Module, $"既知フォルダーの場所 {found.Count} / 6");
                void OnLoaded()
                {
                    services.Icons.KnownFoldersChanged -= OnLoaded;
                    _log?.Info(Module, $"既知フォルダーの絵 {services.Icons.KnownIconCount} / 6");
                }
                services.Icons.KnownFoldersChanged += OnLoaded;
                services.Icons.SetKnownFolders(table);
            });
        });
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, autosave.RequestRetention);
    }

    /// <summary>
    /// 保存済みの作業場を読む (Task 6 A3・A4。どこから読むかは <see cref="StartupRecovery.Plan"/>)。
    /// <list type="bullet">
    /// <item>行が読めて形が正しい (<see cref="WorkspaceCheck.Prepare"/> を通る): その写しを使い、復元ポイントの削除を止める印を外す。</item>
    /// <item>行が無く、復元ポイントも退避したデータベースも無い: 初めての起動 (既定の作業場と取り込みのウィザード)。</item>
    /// <item>それ以外 (DB を作り直した・行が壊れていた・行が無いのに復元ポイントか退避がある = 立て直しの途中で落ちた):
    /// 行が壊れていたら、上書きの前にデータベースの写しを別名で残し (残せなければ知らせて null = 起動をやめる)、
    /// 復元ポイントを新しい順に試して、読めて形が正しい最初の 1 つから戻す。どれも駄目なら既定の作業場で、削除を止める印を付ける。</item>
    /// </list>
    /// notice は利用者に知らせる文 (無ければ null)、PruneHold は復元ポイントの削除を止めているか (印を書けたか: E3)。
    /// </summary>
    private (Workspace Workspace, string? Notice, PruneHoldState PruneHold, bool HoldNoticeGiven)? LoadWorkspace(WorkspaceDb db)
    {
        var log = _log!;
        var hold = new SnapshotPruneHold(Path.Combine(AppPaths.DataDir, SnapshotPruneHold.FileName));
        Workspace? row = null;
        var rowState = WorkspaceRowState.Absent;
        var repairs = 0;
        if (db.WasRecovered)
        {
            // RecoveryReason は SQLite の生のメッセージ: AppLog の秘匿を通す
            log.Warn(Module, "workspace.db を作り直しました", db.RecoveryReason);
        }
        else
        {
            try
            {
                var raw = new WorkspaceRepository(db, _clock).Load();
                if (raw is not null)
                {
                    rowState = WorkspaceRowState.Broken;
                    var check = WorkspaceCheck.Prepare(raw);
                    if (check.Workspace is { } usable)
                    {
                        row = usable;
                        rowState = WorkspaceRowState.Usable;
                        repairs = check.Repairs;
                        if (check.Repairs > 0)
                        {
                            log.Warn(Module, $"保存済みの作業場の形を {check.Repairs} か所直して読み込みました");
                        }
                    }
                    else
                    {
                        log.Error(Module, $"保存済みの作業場の形が正しくありません ({check.Problem})。復元ポイントを使います");
                    }
                }
            }
            catch (System.Text.Json.JsonException ex)
            {
                rowState = WorkspaceRowState.Broken;
                log.Error(Module, "保存済みの作業場を読めませんでした。復元ポイントを使います", ex);
            }
            // NewerFormatException (新しい版の作業場) は上へ: OnStartup が知らせて、何も書かずにやめる
        }

        // 行が無いときだけ、初めての起動かどうかを確かめる (復元ポイントの置き場所の状態・退避したデータベースがあるか)。
        // 置き場所を確かめられなかったら「無い」とは読まない (Task 6 D1)
        // 立て直しが要りうるとき (行が無い・壊れた・DB を作り直した) は、復元ポイントが新しい版でないかも確かめる (D5)
        var store = RestorePointStore.Missing;
        var hasQuarantine = false;
        if (rowState != WorkspaceRowState.Usable || db.WasRecovered)
        {
            hasQuarantine = rowState == WorkspaceRowState.Absent && !db.WasRecovered && HasQuarantinedWorkspaceDb();
            store = RestorePointStoreNow();
        }

        var plan = StartupRecovery.Plan(db.WasRecovered, rowState, store, hasQuarantine);
        if (plan == StartupLoadKind.RefuseNewer)
        {
            // 新しい版の復元ポイントで立て直さない (何も書かずに OnStartup が知らせてやめる)
            throw _snapshotsNewerError ?? new NewerFormatException("snapshots.db", WorkspaceDb.SchemaVersion + 1, WorkspaceDb.SchemaVersion);
        }
        if (plan == StartupLoadKind.Saved)
        {
            // 直して読んだ (閉じたタブの切り詰めを含む): 最初の保存で元の行を上書きする前に、データベースを別名で残す (Task 6 N7・N12)。
            // 写せなくても起動は続け、その起動で 1 回知らせる (Q2: 読めた行の 2 つ目の安全網で、利用者を締め出さない)
            if (StartupRecovery.NeedsBackupCopy(db.WasRecovered, rowState, repairs))
            {
                var outcome = StartupRecovery.AfterBackupCopy(rowState, repairs, TryBackupCopy(db, repaired: true));
                if (outcome == BackupCopyOutcome.Stop)
                {
                    return null;
                }
                if (outcome == BackupCopyOutcome.ContinueWithNotice)
                {
                    // すぐの保存は頼まない (知らせだけ。StartupCore が足す)
                    _repairedNotCopiedNotice = StartupRecovery.RepairedNotCopiedNotice;
                }
            }
            return (row!, null, ApplyHold(hold, StartupRecovery.HoldAfter(plan, false)), false);
        }
        if (plan == StartupLoadKind.FirstRun)
        {
            // 初回起動 = 作業場の行がまだ無く、立て直しの跡も無い
            _isFirstRun = true;
            return (DefaultWorkspace(), null, ApplyHold(hold, StartupRecovery.HoldAfter(plan, false)), false);
        }

        if (rowState == WorkspaceRowState.Absent && !db.WasRecovered)
        {
            log.Warn(Module, store == RestorePointStore.Unreadable
                ? "作業場の行がなく、復元ポイントの置き場所を確かめられません。初めての起動としては扱わず、守る側で始めます"
                : "作業場の行がありませんが、復元ポイントか退避したデータベースがあります。初めての起動としては扱わず、復元ポイントから戻します");
        }
        if (StartupRecovery.NeedsBackupCopy(db.WasRecovered, rowState)
            && StartupRecovery.AfterBackupCopy(rowState, 0, TryBackupCopy(db, repaired: false)) == BackupCopyOutcome.Stop)
        {
            // 壊れた行は、写しを残せないまま上書きしない (知らせは TryBackupCopy が出した)
            return null;
        }

        var (restored, newerPoints) = TryRestorePoints();
        // 中身が新しい版の復元ポイントが 1 つでもあれば、古い物から戻せても削除を止める (Task 6 N6)
        var held = ApplyHold(hold, StartupRecovery.HoldAfter(plan, restored is not null, newerPoints));
        var newerNotice = StartupRecovery.NewerPointsNotice(newerPoints);
        if (restored is { } r)
        {
            var restoredNotice = RestoredNotice(r.TakenAt);
            // 新しい版の物で止めたときは、その知らせが止めたことを言う (前の起動の印の知らせは重ねない)
            return (r.Workspace, newerNotice is null ? restoredNotice : restoredNotice + "\n" + newerNotice, held, newerNotice is not null);
        }
        // (a) 立て直しに失敗したこの起動の知らせ (Task 6 N3): 何が起きたか・既定で始めていること・止めたこと。
        // 「復元ポイントから戻す…」は、項目が出ていて (開けた)、確かめる物がある (置き場所に行がある) ときだけ案内する (M5)
        var canOpenRestorePoints = !_snapshots.Failed && store == RestorePointStore.HasPoints;
        var fallback = StartupRecovery.FallbackNotice(db.WasRecovered, store, held, _clock.UtcNow, canOpenRestorePoints, TimeZoneInfo.Local);
        return (DefaultWorkspace(), newerNotice is null ? fallback : fallback + "\n" + newerNotice, held, true);
    }

    /// <summary>
    /// (b) 前の起動で立てた印が残っている起動の知らせ (Task 6 N3)。止めていることと期限だけを、最初の
    /// <see cref="StartupRecovery.ReminderStarts"/> 回の起動だけ出す (回数は印のファイルに持つ)。出さないときは null。
    /// </summary>
    private string? HoldReminderNow()
    {
        var log = _log!;
        var hold = new SnapshotPruneHold(Path.Combine(AppPaths.DataDir, SnapshotPruneHold.FileName));
        var now = _clock.UtcNow;
        var shownBefore = hold.RemindersShown();
        if (!StartupRecovery.ShouldRemind(shownBefore))
        {
            return null;
        }
        var since = hold.HeldSince(now);
        var recorded = false;
        try
        {
            hold.RecordReminderShown(since ?? now);
            recorded = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 数えられなかった: この起動では出さない (Task 6 Q5: 出すと、次の起動も同じ回数を読んで 3 回を超えて出続ける)。削除の止めには関わらない
            log.Warn(Module, "復元ポイントの削除を止める印に、知らせを出した回数を書けませんでした。この起動では知らせを出しません", ex);
        }
        return StartupRecovery.ShowReminder(shownBefore, recorded) ? StartupRecovery.HoldReminder(since, TimeZoneInfo.Local) : null;
    }

    /// <summary>
    /// 復元ポイントの削除を止める印を変える (書けなければ WARN)。止めているかを返す (印を確かめられないときは止めている側)。
    /// 印が立っていれば、立ててから 30 日たったかを <see cref="StartupRecovery.ShouldReleaseHold"/> で見て、たっていれば外す。
    /// 利用者が復元ポイントから戻したときの外し方は <see cref="AutosaveService.RestoreAsync"/>。
    /// </summary>
    private PruneHoldState ApplyHold(SnapshotPruneHold hold, PruneHoldChange change)
    {
        var log = _log!;
        var now = _clock.UtcNow;
        if (change == PruneHoldChange.TurnOn)
        {
            try
            {
                hold.TurnOn(now);
                log.Warn(Module, "作業場を立て直せなかったため、復元ポイントの削除を止めます (復元ポイントから戻すか、30 日たつまで)");
                return PruneHoldState.On;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 印を書けなかった: この起動の間だけ止める (次の起動では保証できない。Task 6 E3)
                log.Warn(Module, "復元ポイントの削除を止める印を書けませんでした。この起動の間だけ削除を止めます (次の起動では保証できません)", ex);
                return PruneHoldState.OnThisRunOnly;
            }
        }
        try
        {
            if (!hold.IsOn())
            {
                return PruneHoldState.Off;
            }
            // 中身の日時を読めなければファイルの更新日時から (それも駄目なら今で書き直す。Task 6 N3: 外れなくならない)
            if (StartupRecovery.ShouldReleaseHold(hold.HeldSince(now), now, userRestored: false))
            {
                hold.TurnOff();
                log.Info(Module, "復元ポイントの削除を止めてから 30 日たったため、削除を再開します");
                return PruneHoldState.Off;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 消せなかった: 印が残るので止めたまま (消さない側)
            log.Warn(Module, "復元ポイントの削除を止める印を外せませんでした。止めたままにします", ex);
            return PruneHoldState.On;
        }
        log.Info(Module, "前の起動で作業場を立て直せなかったため、復元ポイントの削除を止めたままにします");
        return PruneHoldState.On;
    }

    /// <summary>
    /// 上書きの前に、データベースを別名 (workspace.broken-日時.db) で残す (Task 6 A3・N7)。壊れた行 (<paramref name="repaired"/> が false) は
    /// 立て直しの保存 (2 秒後) で、直して読んだ行は最初の保存で上書きされる (手で直せるかもしれない・切り詰めた閉じたタブが残る)。
    /// 写せたら true。写せなければ false: 壊れた行はやめる知らせを出し (上書きしない)、直して読んだ行は WARN だけ
    /// (起動は続け、StartupCore が知らせる。どうするかは <see cref="StartupRecovery.AfterBackupCopy"/>。Task 6 Q2)。
    /// </summary>
    private bool TryBackupCopy(WorkspaceDb db, bool repaired)
    {
        var log = _log!;
        try
        {
            var copy = db.BackupCopy(_clock);
            log.Info(Module, repaired
                ? $"読み込みで作業場を直したため、上書きの前にデータベースを {copy} に写しました"
                : $"壊れた作業場の行を残すため、データベースを {copy} に写しました");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            // ex は最初の失敗 (BackupCopy がやり直しのあとで投げる。N8)
            if (repaired)
            {
                log.Warn(Module, "直して読んだ作業場の元を残すための、データベースの写しを作れませんでした。直した作業場で起動を続けます", ex);
                return false;
            }
            log.Error(Module, "壊れた作業場の行を残すための、データベースの写しを作れませんでした。上書きしないため起動をやめます", ex);
            MessageBox.Show(
                $"前回の作業場を読み込めず、データベースの写しも残せなかったため、起動をやめます (上書きしないため。データには何も書いていません)。少し待ってからもう一度起動してください。続くときは、ディスクの空きと権限を確認してください。\n詳細はログ ({AppPaths.LogDir}) を確認してください。",
                "TND Finder", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    // 直して読んだ作業場の写しを残せなかった起動の知らせ (Task 6 Q2。StartupCore が起動の知らせに足す)
    private string? _repairedNotCopiedNotice;

    /// <summary>workspace.broken-*.db (退避したデータベース) があるか。一覧を取れなければ「ある」側 (初めての起動として扱わない)。</summary>
    private bool HasQuarantinedWorkspaceDb()
    {
        try
        {
            var stem = Path.GetFileNameWithoutExtension(AppPaths.DbPath);
            return Directory.EnumerateFiles(AppPaths.DataDir, $"{stem}.broken-*{Path.GetExtension(AppPaths.DbPath)}").Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log!.Warn(Module, "退避したデータベースがあるかを確かめられませんでした", ex);
            return true;
        }
    }

    /// <summary>
    /// 復元ポイントの置き場所の状態 (UI スレッドで snapshots.db を開く。作業場の行が無いときだけ呼ぶ。Task 6 D1)。
    /// 「無い」と言われたときだけ Missing (開かない: 開くと空の DB を作ってしまう)。確かめられない・開けない・一覧が失敗は Unreadable。
    /// </summary>
    private RestorePointStore RestorePointStoreNow()
    {
        bool? exists;
        try
        {
            File.GetAttributes(AppPaths.SnapshotsDbPath);
            exists = true;
        }
        catch (FileNotFoundException)
        {
            exists = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log!.Warn(Module, "snapshots.db があるかを確かめられませんでした", ex);
            exists = null;
        }
        if (exists != true)
        {
            return StartupRecovery.StoreOf(exists, false, null);
        }
        var repo = _snapshots.Get();
        long? count = null;
        if (repo is not null)
        {
            try
            {
                // 物理的な行の数 (日時の壊れた行も数える。Task 6 N1)
                count = repo.RowCount();
            }
            catch (Exception ex)
            {
                _log!.Error(Module, "復元ポイントの一覧を読めませんでした", ex);
            }
        }
        return StartupRecovery.StoreOf(true, repo is not null, count, newer: _snapshotsNewerError is not null, recreated: _snapshotsRecreated);
    }

    // snapshots.db がより新しい版の形式だった (開くときに記録。開くのは UI スレッドかワーカーのどちらか 1 回)
    private volatile NewerFormatException? _snapshotsNewerError;

    // snapshots.db を開くときに壊れていて、退避して作り直した
    private volatile bool _snapshotsRecreated;

    /// <summary>起動時に復元ポイントから戻したときの知らせ (日時は端末の時刻で yyyy/MM/dd HH:mm。日時の壊れた復元ポイントなら「日時の分からない」)。</summary>
    internal static string RestoredNotice(DateTimeOffset? takenAt) => takenAt is { } t
        ? $"作業場を読み込めなかったため、{t.ToLocalTime().ToString("yyyy/MM/dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)} の復元ポイントから戻しました"
        : "作業場を読み込めなかったため、日時の分からない復元ポイント (いちばん最近に作られたもの) から戻しました";

    /// <summary>
    /// snapshots.db を開く (<see cref="SnapshotAccess"/> が初めて要るときに 1 回呼ぶ。以後アプリの間ずっと開いておく。
    /// 自動保存・終了時・復元ポイントの画面が使う)。開けなければ ERROR を残して null (作業場の保存だけ続ける。復元ポイントの項目は外す)。
    /// </summary>
    private WorkspaceDb? OpenSnapshots()
    {
        var log = _log!;
        if (_snapshotsNewerError is { } peeked)
        {
            // 起動の最初に版を覗いて、新しい版と分かっている: 開かない (中身が壊れていても退避・作り直しをしない。Task 6 Q3)
            log.Warn(Module, "snapshots.db が新しい版の形式のため、復元ポイントは使いません", peeked);
            return null;
        }
        try
        {
            var db = WorkspaceDb.Open(AppPaths.SnapshotsDbPath, _clock);
            if (db.WasRecovered)
            {
                // RecoveryReason は SQLite の生のメッセージ: AppLog の秘匿を通す
                log.Warn(Module, "snapshots.db を作り直しました", db.RecoveryReason);
                // 退避した中身 (snapshots.broken-*) がある: 行が無い起動でも初回起動にしない (N1 / M7)
                _snapshotsRecreated = true;
            }
            return db;
        }
        catch (NewerFormatException ex)
        {
            // 触らない (退避も作り直しもしない)。復元ポイントは作らず、削除もしない (Get が null なので自動保存は書かない。Task 6 D5)
            _snapshotsNewerError = ex;
            log.Warn(Module, "snapshots.db が新しい版の形式のため、復元ポイントは使いません", ex);
            return null;
        }
        catch (Exception ex)
        {
            log.Error(Module, "snapshots.db を開けませんでした。復元ポイントは使えません", ex);
            return null;
        }
    }

    /// <summary>
    /// 復元ポイントを新しい順に試し、読めて形が正しい最初の 1 つを返す (<see cref="StartupRecovery.FirstUsable"/>。Task 6 A3)。
    /// 試した数と使った物の日時を INFO に残す。どれも駄目・snapshots.db を開けないなら null。
    /// </summary>
    private ((Workspace Workspace, DateTimeOffset? TakenAt)? Restored, int Newer) TryRestorePoints()
    {
        var log = _log!;
        // ウィンドウの前に戻す経路 (workspace.db を作り直した・読めなかった) だけ、ここで snapshots.db を開く (UI スレッド)
        if (_snapshots.Get() is not { } repo)
        {
            return (null, 0);
        }
        IReadOnlyList<(long Id, DateTimeOffset? TakenAt, string Reason)> newestFirst;
        try
        {
            // 作った順 (行の ID) の新しい順に試す: 時計が直されたあとでも、いちばん最近作った物から (Task 6 の B の裁定)。
            // 日時の壊れた行も試す (中身が良ければ使う。Task 6 N1)
            newestFirst = repo.RecoveryCandidates();
            var noDate = newestFirst.Count(c => c.TakenAt is null);
            if (noDate > 0)
            {
                log.Warn(Module, $"日時の壊れた復元ポイントが {noDate} 件あります (中身が使えれば使います)");
            }
        }
        catch (Exception ex)
        {
            log.Error(Module, "復元ポイントの一覧を読めませんでした", ex);
            return (null, 0);
        }
        if (newestFirst.Count == 0)
        {
            log.Info(Module, "復元ポイントがありません。新しい作業場で始めます");
            return (null, 0);
        }
        var (workspace, chosen, tried, newer) = StartupRecovery.FirstUsable(newestFirst, p => repo.Load(p.Id));
        if (newer > 0)
        {
            // 壊れた物とは別 (Task 6 N6): 使わないが、削除を止めて残す
            log.Warn(Module, $"より新しい版で作られた復元ポイントが {newer} 件ありました。この版では使わず、削除を止めて残します");
        }
        if (workspace is null)
        {
            log.Error(Module, $"復元ポイントを {tried} 件試しましたが、どれも読めないか形が正しくありませんでした。新しい作業場で始めます");
            return (null, newer);
        }
        var when = chosen.TakenAt is { } t ? t.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) : "日時不明";
        log.Info(Module, $"復元ポイントを {tried} 件試し、{chosen.Id} ({when}, {chosen.Reason}) から戻します");
        return ((workspace, chosen.TakenAt), newer);
    }

    /// <summary>グループ 1 つ (Grid2x2)、各ペインに PC タブ 1 つ。</summary>
    private Workspace DefaultWorkspace()
    {
        var now = _clock.UtcNow;
        PaneModel PcPane() => new()
        {
            Id = Guid.NewGuid(),
            Tabs = new List<TabModel>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    IntendedPath = WorkspaceService.PcPath,
                    History = new List<string> { WorkspaceService.PcPath },
                    HistoryIndex = 0,
                    LastActivated = now,
                },
            },
        };
        return new Workspace
        {
            Groups = new List<GroupModel>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    Name = "親タブ 1",
                    Layout = PaneLayout.Default(SplitKind.Grid2x2),
                    Panes = Enumerable.Range(0, 4).Select(_ => PcPane()).ToList(),
                },
            },
        };
    }

    /// <summary>グループ・ペイン・タブの操作。app.settings はメインウインドウを作ってから登録する (<see cref="RegisterSettingsCommand"/>)。</summary>
    private static void RegisterSkeletonCommands(CommandRegistry r)
    {
        r.Register(CommandIds.GroupNext, c => c.Main.NextGroup());
        r.Register(CommandIds.GroupPrev, c => c.Main.PrevGroup());
        for (var n = 1; n <= 6; n++)
        {
            var number = n;
            r.Register(CommandIds.Pane(number), c => c.Main.ActivatePaneNumber(number));
        }
        r.Register(CommandIds.PaneCycle, c => c.Main.CyclePane());
        RegisterPaneSwapCommands(r);
        RegisterTabCommands(r);
    }

    /// <summary>pane.swapNext / pane.swapPrev (Ctrl+F6 / Ctrl+Shift+F6): アクティブなペインを次・前の位置と入れ替える。確認用ハーネスも同じ入口で登録する。</summary>
    public static void RegisterPaneSwapCommands(CommandRegistry r)
    {
        r.Register(CommandIds.PaneSwapNext, c => c.Main.SwapActivePane(+1), c => c.Main.CanSwapPanes);
        r.Register(CommandIds.PaneSwapPrev, c => c.Main.SwapActivePane(-1), c => c.Main.CanSwapPanes);
    }

    /// <summary>
    /// app.settings (Ctrl+, とツールバーの「設定…」): 設定画面を開く (開いていれば前に出す)。
    /// 確認用ハーネスも同じ入口で登録する。<paramref name="create"/> は画面を 1 つ作る。
    /// </summary>
    public static void RegisterSettingsCommand(CommandRegistry r, MainWindow window, Func<Views.SettingsWindow> create)
    {
        r.Register(CommandIds.AppSettings, _ => window.ShowSettings(create));
    }

    /// <summary>
    /// app.help (F1 とツールバーの「?」▾ の「使い方…」): 「使い方」の窓を開く (開いていれば前に出す)。
    /// 確認用ハーネスは、<paramref name="open"/> に数えるだけの口を渡す。
    /// </summary>
    public static void RegisterHelpCommand(CommandRegistry r, Action open)
    {
        r.Register(CommandIds.AppHelp, _ => open());
    }

    /// <summary>
    /// palette.tabs (Ctrl+T) と palette.commands (Ctrl+Shift+P): 検索の窓を、欄を空にして・欄に <c>&gt;</c> を入れて開く (設計書 2026-11-23 の 5.1)。
    /// <paramref name="open"/> は同期で重ね層に出し終える (KeyBindingService.Run が、戻った時点の重ね層を見て一覧へのフォーカスの頼みを決める)。
    /// </summary>
    public static void RegisterPaletteCommands(CommandRegistry r, Action<string> open)
    {
        r.Register(CommandIds.PaletteTabs, _ => open(""));
        r.Register(CommandIds.PaletteCommands, _ => open(">"));
    }

    /// <summary>
    /// 設定画面の「keymap.json を開く」: ワーカーでファイルがあるかを確かめ (<see cref="File.GetAttributes"/>。
    /// 「無い」と言われたときだけ今の割当を書いて作る)、UI スレッド (ShellLaunch の契約) で既定のアプリで開く。パスはログに書かない。
    /// </summary>
    private void OpenKeymapFile(AppServices services, SettingsStore store)
    {
        var log = _log!;
        var path = Path.Combine(AppPaths.SettingsDir, "keymap.json");
        var keymap = Keymap;
        services.Post(() =>
        {
            try
            {
                File.GetAttributes(path);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                store.SaveKeymap(keymap);
                log.Info(Module, "keymap.json が無かったため、今のキー割当で作りました");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.Warn(Module, $"keymap.json を確認できませんでした ({ex.GetType().Name})");
                return;
            }
            Dispatcher.BeginInvoke(() => LaunchOrLog(path, "keymap.json"));
        });
    }

    private void LaunchOrLog(string path, string what)
    {
        try
        {
            if (!TndFinder.Shell.ShellLaunch.Open(path))
            {
                _log?.Warn(Module, $"{what} を開けませんでした");
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or ArgumentException or InvalidOperationException)
        {
            _log?.Warn(Module, $"{what} を開けませんでした ({ex.GetType().Name})");
        }
    }

    /// <summary>タブの操作 (Task 16)。キー割当は Task 21 の KeyBindingService がここを引く。</summary>
    public static void RegisterTabCommands(CommandRegistry r)
    {
        r.Register(CommandIds.TabNew, c => c.Pane?.NewTab(), c => c.Pane is not null);
        r.Register(CommandIds.TabClose, c => c.Pane!.CloseTab(c.Tab), c => c.Pane is not null && c.Tab is not null);
        r.Register(CommandIds.TabReopenClosed, c => c.Main.ReopenClosed(), c => c.Main.Settings.Features.UndoCloseTab);
        r.Register(CommandIds.TabNext, c => c.Pane?.NextTab(), c => c.Pane is not null);
        r.Register(CommandIds.TabPrev, c => c.Pane?.PrevTab(), c => c.Pane is not null);
        r.Register(CommandIds.TabPin, c => c.Pane!.TogglePinned(c.Tab!), c => c.Pane is not null && c.Tab is not null);
        r.Register(CommandIds.TabLock, c => c.Pane!.ToggleLocked(c.Tab!), c => c.Pane is not null && c.Tab is not null);
    }

    /// <summary>
    /// 一覧とナビゲーションの操作 (Task 17)。一覧 (FileListView) のキーはここを引く。キー割当は Task 21 の KeyBindingService が引き継ぐ。
    /// 対象は文脈のタブ (<see cref="MainViewModel.ContextFor"/>) の一覧。一覧がまだ無いタブでは何もしない。
    /// </summary>
    public static void RegisterListCommands(CommandRegistry r)
    {
        r.Register(CommandIds.NavBack, c => c.Tab!.Breadcrumb.GoBack(), c => c.Tab is not null && c.Main.Service.CanGoBack(c.Tab.Model));
        r.Register(CommandIds.NavForward, c => c.Tab!.Breadcrumb.GoForward(), c => c.Tab is not null && c.Main.Service.CanGoForward(c.Tab.Model));
        r.Register(CommandIds.NavUp, c => c.Main.Guard(() => c.Main.Service.GoUp(c.Tab!.Model)), c => c.Tab is not null);
        r.Register(CommandIds.NavRefresh, c => c.Tab?.RequestRefresh(), c => c.Tab is not null);
        r.Register(CommandIds.NavEditAddress, c => c.Tab!.Breadcrumb.BeginEdit(), c => c.Tab is not null);
        r.Register(CommandIds.ListFilter, c => c.Tab?.List?.FocusFilter(), c => c.Tab?.List is not null);
        r.Register(CommandIds.ListRename, c => c.Tab?.List?.BeginRename(), c => c.Tab?.List is not null);
        r.Register(CommandIds.ListNewFolder, c => _ = c.Tab!.List!.NewFolderAsync(), c => c.Tab?.List is not null);
        r.Register(CommandIds.ListNewDatedFolder, c => _ = c.Tab!.List!.NewDatedFolderAsync(), c => c.Tab?.List is not null);
        r.Register(CommandIds.ListCopyPath, c => c.Tab?.List?.CopyPath(), c => c.Tab?.List is not null);
        r.Register(CommandIds.ListCopy, c => _ = c.Tab!.List!.CopyToClipboardAsync(cut: false), c => c.Tab?.List is not null);
        r.Register(CommandIds.ListCut, c => _ = c.Tab!.List!.CopyToClipboardAsync(cut: true), c => c.Tab?.List is not null);
        r.Register(CommandIds.ListPaste, c => _ = c.Tab!.List!.PasteAsync(link: false), c => c.Tab?.List is not null);
        r.Register(CommandIds.ListDelete, c => _ = c.Tab!.List!.DeleteAsync(permanent: false), c => c.Tab?.List is not null);
        r.Register(CommandIds.ListProperties, c => _ = c.Tab!.List!.PropertiesAsync(),c => c.Tab?.List is not null);
        // グループ化 (0.2.4 K03)。値ごとに 1 つ。既定のキーは無い (CommandIds.NoDefaultKey。keymap.json で割り当てられる)
        r.Register(CommandIds.ListGroupByNone, c => c.Tab!.List!.SetGroupBy(null), c => c.Tab?.List is not null);
        r.Register(CommandIds.ListGroupByName, c => c.Tab!.List!.SetGroupBy(ListingColumns.Name), c => c.Tab?.List is not null);
        r.Register(CommandIds.ListGroupByModified, c => c.Tab!.List!.SetGroupBy(ListingColumns.Modified), c => c.Tab?.List is not null);
        r.Register(CommandIds.ListGroupByType, c => c.Tab!.List!.SetGroupBy(ListingColumns.Type), c => c.Tab?.List is not null);
        r.Register(CommandIds.ListGroupBySize, c => c.Tab!.List!.SetGroupBy(ListingColumns.Size), c => c.Tab?.List is not null);
        // 見出しの折りたたみ (0.2.5 設計 4.3)。既定のキーは無い。グループ化が「なし」・特別な場所・絞り込み中は実行できない
        r.Register(CommandIds.ListGroupsCollapseAll, c => c.Tab!.List!.CollapseAllGroups(), c => c.Tab?.List is { CanCollapseGroups: true });
        r.Register(CommandIds.ListGroupsExpandAll, c => c.Tab!.List!.ExpandAllGroups(), c => c.Tab?.List is { CanCollapseGroups: true });
        RegisterEditCommands(r);
    }

    /// <summary>
    /// 元に戻す (0.3.0、設計書 2026-11-18 の 9.1。Ctrl+Z)。アプリに 1 つの履歴 (<see cref="UndoService"/>) の先頭を戻す。
    /// フォーカスの決まり (一覧かツリーのときだけ) とキーの繰り返しの扱いは <see cref="KeyBindingService"/>。確認用ハーネスも同じ入口で登録する。
    /// </summary>
    public static void RegisterEditCommands(CommandRegistry r)
    {
        r.Register(CommandIds.EditUndo, c => _ = c.Main.Services!.UndoService.UndoAsync(), c => c.Main.Services is not null);
    }

    /// <summary>
    /// 取り込み (Task 23): import.explorerWindows は開いているエクスプローラーのウィンドウをアクティブなペインのタブにする
    /// (<see cref="ImportService.ImportExplorerWindows"/>。列挙は UI スレッドの COM 呼び出しだけ)。
    /// </summary>
    public static void RegisterImportCommands(CommandRegistry r)
    {
        r.Register(CommandIds.ImportExplorerWindows, c => ImportService.ImportExplorerWindows(c.Main), c => c.Main.ActivePane is not null);
    }

    /// <summary>表示の切り替え (Task 19)。view.toggleTree は Features.Tree が false なら実行しない (MainWindow が切り替えて保存する)。</summary>
    public static void RegisterViewCommands(CommandRegistry r)
    {
        r.Register(CommandIds.ViewToggleTree, c => c.Main.Tree.RequestToggle(), c => c.Main.Settings.Features.Tree);
        // 隠しファイルの表示の切り替え (0.2.4 K05)。既定のキーは無い (CommandIds.NoDefaultKey。keymap.json で割り当てられる)
        r.Register(CommandIds.ViewToggleHidden, c => c.Main.ToggleShowHidden());
        // スポットライト (0.5.0)。既定のキーは Ctrl+Shift+Enter
        r.Register(CommandIds.ViewSpotlight, c => c.Main.ToggleSpotlight());
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        if (!_mainWindowShown)
        {
            // ウィンドウを出す前の失敗は続行しても使えない (workspace.db を握ったまま残る)
            FailStartup(e.Exception);
            return;
        }

        // 前回のメッセージボックスを閉じてから 1 秒以内の再発は、同じ原因の繰り返しとみなして終了する。
        // (時刻を箱を閉じた後で記録する: 箱を読んでいる時間を「間隔」に数えない)
        var recurring = _lastUnhandledUtc is { } last && DateTime.UtcNow - last < RecurringErrorWindow;
        _log?.Error(Module, recurring ? "予期しない例外 (1 秒以内に再発したため終了します)" : "予期しない例外", e.Exception);
        MessageBox.Show(
            $"予期しないエラーが発生しました。詳細はログ ({AppPaths.LogDir}) を確認してください",
            "TND Finder", MessageBoxButton.OK, MessageBoxImage.Error);
        _lastUnhandledUtc = DateTime.UtcNow;
        if (recurring)
        {
            Shutdown(1);
        }
    }
}
