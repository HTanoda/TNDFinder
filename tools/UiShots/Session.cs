using System.Windows;
using System.Windows.Interop;
using TndFinder.App;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.Core.Listing;
using TndFinder.Core.Logging;
using TndFinder.Core.Settings;
using TndFinder.Core.Time;
using TndFinder.Core.Workspaces;
using TndFinder.Storage;

namespace UiShots;

/// <summary>
/// 1 つのテーマで本物の <see cref="MainWindow"/> を画面外に作る (App の起動の順のうち、画面に要る所だけ)。
/// <see cref="App"/> は new しない (OnStartup が本物の起動をする)。データは <see cref="AppPaths"/> (差し替え済みの一時フォルダー) だけに置く。
/// 窓は作業領域へ戻す処理 (<see cref="MainWindow.KeepOffScreenForHarness"/>) を外してあり、アクティブにせず、タスクバーにも出さない。
/// 出すのは <see cref="HarnessWindow.Show"/> だけ (WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW を付けてから)。
/// </summary>
internal sealed class Session : IDisposable
{
    /// <summary>画像にする中身 (クライアント領域) の大きさ。</summary>
    public const int ContentWidth = 1280;
    public const int ContentHeight = 800;

    private readonly WorkspaceDb _db;
    private readonly AppServices _services;
    private bool _disposed;

    private readonly int _confirmCallsAtOpen;

    private Session(MainWindow window, MainViewModel main, WorkspaceDb db, AppServices services)
    {
        Window = window;
        Main = main;
        _db = db;
        _services = services;
        _confirmCallsAtOpen = HarnessDialogs.Instance.ConfirmCalls;
    }

    public MainWindow Window { get; }

    public MainViewModel Main { get; }

    /// <summary>この窓を開いてからの確認の問い合わせの回数 (ハーネスの差し替え <see cref="HarnessDialogs"/> が数える。すべて「いいえ」)。</summary>
    public int ConfirmCalls => HarnessDialogs.Instance.ConfirmCalls - _confirmCallsAtOpen;

    /// <summary>この窓の記録の書き先 (場面がもう 1 つ窓を開くときに使う)。</summary>
    public AppLog Log { get; private init; } = null!;

    /// <summary>この窓の設定の保存の口 (書き込みは何もしない差し替え)。</summary>
    public SettingsSaver Saver { get; private init; } = null!;

    /// <summary>この窓の設定の保存の口が、最後に書くはずだった設定の写し (ワーカーで入る。まだ無ければ null)。</summary>
    public SavedBox Saved { get; private init; } = new();

    internal sealed class SavedBox
    {
        private AppSettings? _last;

        public AppSettings? Last
        {
            get => Volatile.Read(ref _last);
            set => Volatile.Write(ref _last, value);
        }
    }

    /// <summary>この窓の計測ログ (<c>perfEnabled</c> で開いたときだけ書く。書き先は今回の一時フォルダーの logs)。</summary>
    public PerfLog Perf { get; private init; } = null!;

    /// <summary>
    /// 窓を作って画面外に出し、一覧が読み終わるまで待つ。隔離の主張 (c)(d) が落ちたら null (窓は閉じてある)。
    /// <paramref name="customTitleBar"/>: <c>appearance.customTitleBar</c> (窓を作るときに読まれるので、変えるには窓を作り直す)。
    /// 計測の走り (<see cref="Measure.GroupSwitchMeasure"/>) だけが使う引数: <paramref name="workspace"/> (確認用のフォルダーの作業場の代わり)、
    /// <paramref name="perfEnabled"/> (製品の計測ログ <c>--perf</c> と同じ)、<paramref name="configure"/> (窓を作る前に設定を変える)。
    /// </summary>
    public static Session? Open(Fixture fixture, AppLog log, string theme, bool customTitleBar = true,
        Func<DateTimeOffset, TndFinder.Core.Model.Workspace>? workspace = null, bool perfEnabled = false, Action<AppSettings>? configure = null)
    {
        var clock = SystemClock.Instance;
        var perf = new PerfLog(AppPaths.LogDir, clock, enabled: perfEnabled);
        var settings = new AppSettings();
        settings.Appearance.Theme = theme;
        settings.Appearance.CustomTitleBar = customTitleBar;
        // 0.2.4 Task 2: 既定 (false) は隠し項目を一覧から外す。今ある場面は「隠し項目を薄く描く」「項目の数」を主張しているので、
        // ハーネスの共通の準備は「表示する」にする (既定の動きは list-hidden が自分で false にして確かめ、finally で戻す)
        settings.List.ShowHidden = true;
        configure?.Invoke(settings);
        var db = WorkspaceDb.Open(AppPaths.DbPath, clock);
        AppServices? services = null;
        MainWindow? window = null;
        try
        {
            var model = workspace?.Invoke(clock.UtcNow) ?? fixture.Workspace(clock.UtcNow);
            return OpenCore(model, log, settings, clock, perf, db, ref services, ref window);
        }
        catch
        {
            // 途中で失敗しても窓を残さない・DB を握ったままにしない
            window?.Close();
            services?.Dispose();
            db.Dispose();
            perf.Dispose();
            throw;
        }
    }

    private static Session? OpenCore(TndFinder.Core.Model.Workspace model, AppLog log, AppSettings settings, IClock clock, PerfLog perf, WorkspaceDb db,
        ref AppServices? servicesOut, ref MainWindow? windowOut)
    {
        var service = new WorkspaceService(model, clock);
        var commands = new CommandRegistry();
        App.RegisterTabCommands(commands);
        App.RegisterListCommands(commands);
        App.RegisterViewCommands(commands);
        App.RegisterImportCommands(commands);
        var main = new MainViewModel(service, settings, log, commands);
        var services = new AppServices(log, perf, settings, db, new IconProvider(), clock);
        servicesOut = services;
        // ドライブの一覧は架空の 1 つだけ (利用者の PC のドライブ名を画像に写さない。ネットワーク ドライブを見に行かない)
        services.DriveCatalog.Source = () => new List<DriveEntry> { new(@"C:\", DriveType.Fixed, "ローカル ディスク") };
        // 設定の保存は書かない (一時フォルダーの中でも、画像の確認に要らない)
        // 書く代わりに、書くはずだった写しを控える (場面が「保存された値」を読む。spotlight の主張 10)
        var saved = new SavedBox();
        var saver = new SettingsSaver(settings, new SettingsStore(AppPaths.SettingsDir, clock, log), services.Post, log, s => saved.Last = s);

        // (d) 確認と知らせの口 (Dialogs.Current) は Program が窓を作る前に差し替えてある。窓のコンストラクターがそれを入れ直さないことも確かめる
        if (!Isolation.Check(HarnessDialogs.IsInstalled, "(d) Dialogs.Current はハーネスの差し替え (窓を作る前。確認は常に「いいえ」)"))
        {
            services.Dispose();
            db.Dispose();
            perf.Dispose();
            return null;
        }
        // (e) マウスの取り込みは記録だけ (0.2.3 Task 11)。Program が窓を作る前に入れてある。本物のままなら窓を作らずに終わる (場面がドラッグに届く前に止める)
        if (!Isolation.Check(!MouseCaptureSeam.IsReal, $"(e) マウスの取り込みの差し込み口はハーネスの記録だけ (窓を作る前。{HarnessCapture.Describe()})"))
        {
            services.Dispose();
            db.Dispose();
            perf.Dispose();
            return null;
        }
        var window = new MainWindow(main, settings, saver, log);
        windowOut = window;
        // コンストラクターの後で置き直す (RestoreWindowBounds が既定の位置・最大化を入れている)
        window.WindowState = WindowState.Normal;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        // アクティブにしない・タスクバーに出さない・HWND ができたら WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW (HarnessWindow)
        HarnessWindow.Prepare(window);
        window.Width = ContentWidth;
        window.Height = ContentHeight;
        var origin = Isolation.OffScreenOrigin(window.Width, window.Height);
        window.Left = origin.X;
        window.Top = origin.Y;

        var session = new Session(window, main, db, services) { Log = log, Perf = perf, Saver = saver, Saved = saved };

        var ok = Isolation.Check(HarnessDialogs.IsInstalled, "(d) 窓を作ったあとも Dialogs.Current はハーネスの差し替え");
        // HWND だけを先に作って位置を確かめる (まだ表示しない)
        new WindowInteropHelper(window).EnsureHandle();
        // 最初の主張: 利用者の前面の窓にならない拡張スタイルが付いている (付いていなければ何もせずに終わる)
        ok &= Isolation.CheckNoActivate(window, "表示の前");
        ok &= Isolation.CheckOffScreen(window, "表示の前");
        if (!ok || !HarnessWindow.Show(window))
        {
            session.Dispose();
            return null;
        }
        Ui.Pump();
        // 中身 (クライアント領域) が 1280×800 になるように、OS の枠の分だけ窓を大きくする
        var content = (FrameworkElement)window.Content;
        window.Width += ContentWidth - content.ActualWidth;
        window.Height += ContentHeight - content.ActualHeight;
        var moved = Isolation.OffScreenOrigin(window.Width, window.Height);
        window.Left = moved.X;
        window.Top = moved.Y;
        Ui.Pump();
        if (!Isolation.CheckOffScreen(window, "表示の後") || !Isolation.Check(HarnessDialogs.IsInstalled, "(d) 表示の後も Dialogs.Current は差し替えのまま"))
        {
            session.Dispose();
            return null;
        }

        main.AttachServices(services);
        var loaded = Ui.WaitUntil(() => VisibleTabsSettled(main), 20_000);
        Ui.WaitFor(600);
        if (!loaded)
        {
            Console.WriteLine("  WARN 見えているタブの一覧が 20 秒で読み終わらなかった");
        }
        return session;
    }

    /// <summary>
    /// アクティブなグループの、見えているペインのアクティブなタブがどれも読み込みを終えた。スポットライト (0.5.0) の間は、見せているペインだけ
    /// (畳まれたペインは読み込まない。決まりは製品と同じ <see cref="TndFinder.Core.Layout.PaneSpotlight.VisibleIndexes"/>)。
    /// </summary>
    public static bool VisibleTabsSettled(MainViewModel main)
    {
        if (main.ActiveGroup is not { } group)
        {
            return false;
        }
        var active = group.ActivePane is { } ap ? group.Panes.IndexOf(ap) : -1;
        foreach (var index in TndFinder.Core.Layout.PaneSpotlight.VisibleIndexes(group.Panes.Count, active, main.IsSpotlight))
        {
            if (group.Panes[index].ActiveTab is not { } tab || tab.Status is ListingStatus.Empty or ListingStatus.Loading)
            {
                return false;
            }
        }
        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        try
        {
            Window.Close();
            Ui.Pump();
        }
        finally
        {
            _services.Dispose();
            _db.Dispose();
            Perf.Dispose();
        }
    }
}
