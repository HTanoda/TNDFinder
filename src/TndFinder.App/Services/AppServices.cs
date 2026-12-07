using System.Net.NetworkInformation;
using System.Windows.Threading;
using TndFinder.Core.Listing;
using TndFinder.Core.Logging;
using TndFinder.Core.Network;
using TndFinder.Core.Settings;
using TndFinder.Core.Time;
using TndFinder.Shell;
using TndFinder.Storage;

namespace TndFinder.App.Services;

/// <summary>
/// 一覧まわりのサービスの入れ物。<see cref="ViewModels.MainViewModel.Services"/> から引く (App が起動時に作って渡す。
/// 確認用ハーネスなどで渡さなければ一覧は読み込まない)。
/// <para>
/// 作る順 (どれもファイル・ネットワークに触れない。読み込みはタブを Activate してから):
/// <see cref="WindowsPathProbe"/> → <see cref="DriveHealthMonitor"/> → <see cref="FolderListingService"/> (キャッシュは workspace.db)。
/// ウインドウのハンドルが要るもの (<see cref="FileOps"/>、ドロップ受け) は <see cref="AttachWindow"/> で後から作る。
/// </para>
/// <para>
/// <see cref="Post"/>: 一覧サービスへの呼び出し (Activate はキャッシュの SQLite を読む) と表示設定の記憶の読み書きを、
/// UI スレッドの外で<b>投入順に 1 つずつ</b>行う。順序を保つので、素早いタブの切り替え (A → B → A) でも
/// Deactivate と Activate が入れ替わらない。
/// </para>
/// </summary>
public sealed class AppServices : IDisposable
{
    private const string Module = "services";

    private readonly AppLog _log;
    private readonly object _postGate = new();
    private Task _tail = Task.CompletedTask;
    private bool _monitoring;
    private bool _disposed;

    /// <param name="modal">モーダルのダイアログを開いていた時間の時計 (J12)。<c>WindowDialogs</c> は窓を作る前に入るので、App が先に作って同じ物を渡す。null なら新しく作る。</param>
    public AppServices(AppLog log, PerfLog perf, AppSettings settings, WorkspaceDb db, IconProvider icons, IClock clock, ModalClock? modal = null)
    {
        _log = log;
        Modal = modal ?? new ModalClock();
        Perf = perf;
        Icons = icons;
        Probe = new WindowsPathProbe();
        Drives = new DriveHealthMonitor(Probe, clock, IsNetworkRoot, settings.Network, log);
        Enumerator = new ShellEnumerator();
        ListingCache = new ListingCacheRepository(db);
        Listing = new FolderListingService(Enumerator, ListingCache, Drives, clock, perf, sinceProcessStartMs: StartupClock.ElapsedMs);
        ViewMemory = new FolderViewMemoryRepository(db);
        Menus = new ShellContextMenuHost(log);
        Clock = clock;
        DriveCatalog = new DriveCatalog(Drives, log, Dispatcher.CurrentDispatcher);
        Watcher = new FolderChangeWatcher(Post, log, Dispatcher.CurrentDispatcher, Drives, settings.Network.WatchRemoteFolders) { Clock = clock };
        UndoService = new UndoService(this);
        PasteMoves = new PasteMoveService(this);
        CutMarks = new CutMarkService(log);
    }

    /// <summary>テスト・ハーネス用: 任意の部品で組む (ウインドウ・タイマーは使わない)。</summary>
    public AppServices(AppLog log, PerfLog perf, IPathProbe probe, DriveHealthMonitor drives, FolderListingService listing,
        FolderViewMemoryRepository? viewMemory, IconProvider icons, IClock clock, IFolderEnumerator? enumerator = null)
    {
        _log = log;
        Modal = new ModalClock();
        Perf = perf;
        Icons = icons;
        Enumerator = enumerator;
        Probe = probe;
        Drives = drives;
        Listing = listing;
        ViewMemory = viewMemory;
        Menus = new ShellContextMenuHost(log);
        Clock = clock;
        DriveCatalog = new DriveCatalog(drives, log, Dispatcher.CurrentDispatcher);
        Watcher = new FolderChangeWatcher(Post, log, Dispatcher.CurrentDispatcher, drives, watchRemoteFolders: true) { Clock = clock };
        UndoService = new UndoService(this);
        PasteMoves = new PasteMoveService(this);
        CutMarks = new CutMarkService(log);
    }

    public FolderListingService Listing { get; }

    /// <summary>モーダルのダイアログ (確認・復元ポイント・取り込み) を開いていた時間の時計 (J12)。UI スレッドだけで使う。</summary>
    public ModalClock Modal { get; }

    /// <summary>一覧キャッシュ (workspace.db)。間引き (<see cref="AutosaveService.RequestRetention"/>) が使う。ハーネス用の組み方では null。</summary>
    public ListingCacheRepository? ListingCache { get; }

    /// <summary>
    /// 表示中のタブのフォルダーの変更の見張り (ローカルの固定ドライブと、接続中と分かっているネットワーク先。UI スレッドで作る。
    /// watcher 自体はワーカー、ネットワーク先は根ごとの列で作る)。
    /// </summary>
    public FolderChangeWatcher Watcher { get; }

    /// <summary>ドライブの一覧 (ツリーとドライブバーが読む。UI スレッドで作る)。</summary>
    public DriveCatalog DriveCatalog { get; }

    /// <summary>
    /// フォルダーの列挙 (アドレスの入力候補が使う。同期的に回るので必ずワーカーから呼ぶ)。null なら候補にフォルダーを出さない。
    /// </summary>
    public IFolderEnumerator? Enumerator { get; }

    public DriveHealthMonitor Drives { get; }

    public IPathProbe Probe { get; }

    /// <summary>フォルダーごとの表示設定の記憶 (null = 記憶しない)。</summary>
    public FolderViewMemoryRepository? ViewMemory { get; }

    public IconProvider Icons { get; }

    public PerfLog Perf { get; }

    public IClock Clock { get; }

    public AppLog Log => _log;

    /// <summary>名前の並べ方 (エクスプローラーと同じ自然順)。</summary>
    public IComparer<string> NameComparer { get; } = NaturalStringComparer.Instance;

    public ShellContextMenuHost Menus { get; }

    /// <summary>メインウインドウのハンドル (<see cref="AttachWindow"/> 前は 0)。</summary>
    public IntPtr OwnerHwnd { get; private set; }

    /// <summary>ファイル操作 (<see cref="AttachWindow"/> 前は null)。</summary>
    public ShellFileOps? FileOps { get; private set; }

    /// <summary>
    /// 確認用ハーネスだけが呼ぶ: 窓につながずに <see cref="FileOps"/> を差し替える (削除の経路を通しで確かめるため。使い終わったら null に戻す)。
    /// 製品では呼ばない (<see cref="AttachWindow"/> が作る)。
    /// </summary>
    internal void UseFileOpsForHarness(ShellFileOps? ops) => FileOps = ops;

    private readonly FileOpGate _fileOpGate = new();

    /// <summary>
    /// 終わっていないファイル操作の帳簿 (R08。設計書 2026-12-03 の 5.2。アプリに 1 つ。窓につなぐ前から在る)。今の <see cref="FileOps"/> の帳簿
    /// (製品では、いつも同じ物。確認用ハーネスが <see cref="UseFileOpsForHarness"/> で差し替えた間は、その場面の帳簿)。
    /// </summary>
    public FileOpGate FileOpGate => FileOps?.Gate ?? _fileOpGate;

    public ShellStaWorker? FileOpsWorker { get; private set; }

    /// <summary>
    /// 転送用のスレッド (設計書 8.3。<see cref="AttachWindow"/> 前は null): 戻す操作 (<see cref="Undo"/>) を、名前の変更・削除・新規作成の作業用スレッド
    /// (<see cref="FileOpsWorker"/>) とは別に、順に 1 つずつ走らせる。終了の扱いは作業用スレッドと同じ (App の <c>FinishFileOperations</c>)。
    /// </summary>
    public ShellStaWorker? TransferWorker { get; private set; }

    /// <summary>戻す操作の実行 (<see cref="AttachWindow"/> 前は null。画面からは <see cref="UndoService"/> が呼ぶ)。</summary>
    public ShellUndo? Undo { get; private set; }

    /// <summary>
    /// 自前の貼り付け (移動) の実行 (<see cref="AttachWindow"/> 前は null。<see cref="Undo"/> と同じ転送用のスレッドで、順に 1 つずつ走る。設計書 8.3。
    /// 画面からは <see cref="ViewModels.FileListViewModel.PasteAsync"/> が呼ぶ)。
    /// </summary>
    public ShellTransfer? Transfer { get; private set; }

    /// <summary>自前の貼り付けの、アプリに 1 つの状態 (一部だけ移った切り取りの覚え、走っている移動の数。0.3.0 Task 13)。</summary>
    public PasteMoveService PasteMoves { get; }

    /// <summary>切り取りの印 (アプリに 1 つ。一覧が切り取った項目を薄く描く。N01)。UI スレッドだけが触る。</summary>
    public CutMarkService CutMarks { get; }

    /// <summary>
    /// 「元に戻す」の履歴と、Ctrl+Z の流れ (アプリに 1 つ。設計書 5.5、9.3)。窓につなぐ前から在る (名前の変更・新規作成・削除の入口が席を取る)。
    /// 戻す操作そのものは <see cref="Undo"/> (null の間は、戻さずに何もしない)。
    /// </summary>
    public UndoService UndoService { get; }

    public ShellDropTargetHost? DropTarget { get; private set; }

    /// <summary>
    /// ウインドウのハンドルができたあと (SourceInitialized) に UI スレッドで呼ぶ。
    /// <paramref name="isLinkSink"/> / <paramref name="onLinkDrop"/>: お気に入りバー (リンクの受け口) の当たり判定と、そこへ落とされたパスの受け取り。
    /// </summary>
    public void AttachWindow(IntPtr hwnd, Func<System.Drawing.Point, string?> folderAtPoint,
        Func<System.Drawing.Point, bool>? isLinkSink = null, Action<IReadOnlyList<string>>? onLinkDrop = null,
        Action<string>? onShellDrop = null)
    {
        OwnerHwnd = hwnd;
        FileOpsWorker ??= new ShellStaWorker();
        FileOps = new ShellFileOps(hwnd, _log, FileOpsWorker, _fileOpGate);
        TransferWorker ??= new ShellStaWorker();
        Undo = new ShellUndo(hwnd, _log, TransferWorker);
        Transfer = new ShellTransfer(hwnd, _log, TransferWorker);
        try
        {
            DropTarget = new ShellDropTargetHost(hwnd, folderAtPoint, _log, isLinkSink);
            ConnectDropTarget(DropTarget);
            if (onLinkDrop is not null)
            {
                DropTarget.FolderDropped += onLinkDrop;
            }
            if (onShellDrop is not null)
            {
                DropTarget.DroppedOnFolder += onShellDrop;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            _log.Error(Module, "ドロップ先を登録できませんでした", ex);
        }
    }

    /// <summary>
    /// ドロップ先に、シェルへ渡す直前の知らせ (<see cref="ShellDropTargetHost.Dropping"/>) をつなぐ: 「元に戻す」の印「ドロップ」
    /// (一覧・ツリー・タブ・お気に入りのフォルダーへのドロップは、どれもこの 1 つのドロップ先を通る。0.3.0 Task 11)。
    /// <see cref="AttachWindow"/> が呼ぶ。確認用ハーネスは、窓を登録しないドロップ先に対して呼んで、つながることを確かめる。
    /// </summary>
    internal void ConnectDropTarget(ShellDropTargetHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        host.Dropping = UndoService.ShellDropping;
    }

    /// <summary>
    /// ウインドウを閉じる直前 (HWND がまだあるうち) に呼ぶ。ドロップ先の登録を外す
    /// (HWND が消えたあとの解除は DRAGDROP_E_INVALIDHWND で失敗する)。
    /// </summary>
    public void DetachWindow()
    {
        DropTarget?.Dispose();
        DropTarget = null;
    }

    /// <summary>
    /// ネットワークの変化の通知 (<see cref="NetworkChange"/>) を <see cref="DriveHealthMonitor.OnNetworkChanged"/> へつなぐ。UI スレッドで 1 回呼ぶ。
    /// 1 秒ごとの <see cref="TickDrivesAsync"/> はここでは回さない: 自動保存のタイマー (<see cref="AutosaveService"/>) が
    /// 保存の判定と一緒に呼ぶ (タイマーは 1 つ。Task 22)。確認用ハーネスは必要なら自分で TickDrivesAsync を呼ぶ。
    /// </summary>
    public void StartMonitoring()
    {
        if (_monitoring)
        {
            return;
        }
        _monitoring = true;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
    }

    /// <summary>UI スレッドの外で、投入順に 1 つずつ実行する。例外はログに書いて捨てる。</summary>
    public void Post(Action action)
    {
        lock (_postGate)
        {
            if (_disposed)
            {
                return;
            }
            _tail = _tail.ContinueWith(_ =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    _log.Error(Module, "一覧サービスへの要求に失敗しました", ex);
                }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    /// <summary>
    /// <see cref="Dispose"/> で、投入済みの書き込みの列が空になったか (false なら、まだ走っている: 呼び出し側はデータベースを閉じない。Task 6 B2)。
    /// </summary>
    public bool WorkerDrained { get; private set; } = true;

    /// <summary>
    /// true なら <see cref="Dispose"/> はシェルの作業用スレッド (<see cref="FileOpsWorker"/>)・転送用のスレッド (<see cref="TransferWorker"/>) と verb のスレッド (<see cref="Menus"/>) を終えない
    /// (App が終了の次の段 <c>FinishFileOperations</c> で、走っている操作・貼り付けを待ってから終える。Task 5 F7・修正 T3)。既定 false (確認用ハーネス・テストは Dispose で終える)。
    /// </summary>
    public bool KeepFileOpsWorkerOnDispose { get; set; }

    /// <summary>Dispose で書き込みの列を待つ上限 (既定 1 秒。App は終了を始めてから合計 10 秒になるように渡す)。</summary>
    public TimeSpan DrainWait { get; set; } = TimeSpan.FromSeconds(1);

    public void Dispose()
    {
        // 見張りはワーカーで捨てる (下の待ちに入る)。以後の変更の通知は出さない。
        Watcher.DetachAll();
        Watcher.Dispose();
        Task tail;
        lock (_postGate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            tail = _tail;
        }
        // 投入済みの要求 (終了時の保存・表示設定の記憶の書き込みなど) を待つ (このあと workspace.db が閉じられる)
        try
        {
            WorkerDrained = tail.Wait(DrainWait);
        }
        catch (AggregateException)
        {
            // 個々の失敗は Post の中で記録済み (列は終わっている)。
            WorkerDrained = true;
        }
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        Listing.Dispose();
        Drives.Dispose();
        DropTarget?.Dispose();
        if (!KeepFileOpsWorkerOnDispose)
        {
            FileOpsWorker?.Dispose();
            TransferWorker?.Dispose();
        }
        // verb のスレッド: クリップボードの書き出しと OleUninitialize (最大 1 秒)。App は終了の次の段で、走っている貼り付けを待ってから止める (Task 5 修正 T3)
        if (!KeepFileOpsWorkerOnDispose)
        {
            Menus.Dispose();
        }
    }

    /// <summary>
    /// root がネットワークか。UNC は常にネットワーク。ドライブ文字は <see cref="DriveInfo.DriveType"/> (GetDriveType: 中身には触れない)。
    /// 判定できなければネットワーク扱い (確かめずに「接続」と言うより安全)。
    /// </summary>
    internal static bool IsNetworkRoot(string root)
    {
        if (root.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return true;
        }
        try
        {
            return new DriveInfo(root).DriveType == DriveType.Network;
        }
        catch (Exception)
        {
            return true;
        }
    }

    /// <summary>
    /// ドライブの監視を 1 回進める (<see cref="DriveHealthMonitor.TickAsync"/>)。自動保存の 1 秒のタイマーが待たずに呼ぶ。
    /// 失敗はログに書いて捨てる (例外を投げない)。破棄の後は何もしない。
    /// </summary>
    public async Task TickDrivesAsync()
    {
        if (_disposed)
        {
            return;
        }
        try
        {
            await Drives.TickAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Error(Module, "ドライブの監視に失敗しました", ex);
        }
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e) => NetworkChanged();

    private void OnNetworkAddressChanged(object? sender, EventArgs e) => NetworkChanged();

    private void NetworkChanged()
    {
        try
        {
            Drives.OnNetworkChanged();
        }
        catch (Exception ex)
        {
            _log.Error(Module, "ネットワークの変化を反映できませんでした", ex);
        }
    }
}
