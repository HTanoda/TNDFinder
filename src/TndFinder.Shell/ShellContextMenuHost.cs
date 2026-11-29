using System.ComponentModel;
using System.Runtime.InteropServices;
using TndFinder.Core.Clipboard;
using TndFinder.Core.Logging;
using TndFinder.Core.Paths;
using TndFinder.Core.Undo;
using Vanara.PInvoke;
using Vanara.Windows.Shell;
using static Vanara.PInvoke.Shell32;

namespace TndFinder.Shell;

/// <summary>
/// 右クリックメニューの先頭に足す TND Finder 自身の項目。<see cref="Text"/> の <c>&amp;</c> はそのまま表示される (内部で二重にする)。
/// <see cref="Children"/> があればサブメニュー (<see cref="Invoke"/> は呼ばれない)。<see cref="Checked"/> は印を付ける (印の形は <see cref="CheckKind"/>)。
/// </summary>
public sealed record CustomMenuItem(string Text, Action Invoke)
{
    public IReadOnlyList<CustomMenuItem>? Children { get; init; }

    public bool Checked { get; init; }

    /// <summary>
    /// <see cref="Checked"/> の印の形。既定は丸印 (<see cref="MenuCheckKind.Radio"/>。どれか 1 つを選ぶ行: 表示形式・並べ替え・分割)。
    /// オン / オフの行 (「隠しファイルを表示」) は <see cref="MenuCheckKind.Check"/> にする (Win32 のメニューでチェックの印。WPF のメニューはどちらもチェックの印)。
    /// </summary>
    public MenuCheckKind CheckKind { get; init; } = MenuCheckKind.Radio;

    /// <summary>false なら灰色で出し、選べない (<see cref="Invoke"/> は呼ばれない)。</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>区切り線 (サブメニューの中で使う)。</summary>
    public bool IsSeparator { get; init; }

    public static CustomMenuItem Submenu(string text, IReadOnlyList<CustomMenuItem> children) =>
        new(text, static () => { }) { Children = children };

    public static CustomMenuItem Separator { get; } = new("", static () => { }) { IsSeparator = true };
}

/// <summary><see cref="CustomMenuItem.Checked"/> の印の形。</summary>
public enum MenuCheckKind
{
    /// <summary>丸印 (どれか 1 つを選ぶ行)。今までの形。</summary>
    Radio,

    /// <summary>チェックの印 (オン / オフの行)。</summary>
    Check,
}

/// <summary>
/// 貼り付けの verb の結果。<see cref="Invoked"/> = <c>InvokeCommand</c> が成功を返した。<see cref="MovedFrom"/> = クリップボードが切り取りだったときの
/// 元のパス (<c>CF_HDROP</c> から。それ以外は空)。
/// </summary>
public sealed record ShellPasteResult(bool Invoked, IReadOnlyList<string> MovedFrom)
{
    /// <summary>
    /// <see cref="Invoked"/> が false のうち、利用者がシェルの確認で取りやめた (<c>ERROR_CANCELLED</c>) もの。知らせを出さない
    /// (最終レビュー B の FB6: 失敗は 1 行知らせるが、取りやめは失敗ではない)。
    /// </summary>
    public bool Cancelled { get; init; }

    /// <summary>
    /// クリップボードを読んだ時と、verb を呼ぶ直前とで、クリップボードの更新番号が違ったので、verb を呼ばなかった (<see cref="Invoked"/> は false。
    /// 「元に戻す」0.3.0 Task 12。設計書 8.1 の 5)。
    /// </summary>
    public bool ClipboardChanged { get; init; }

    /// <summary>
    /// verb を呼ぶ直前の、切り取りの覚えの確かめで止めた (<see cref="Invoked"/> は false。Codex 3a Q1 の 2)。使う側は <see cref="CutMemoryCheck.StopNotice"/> を知らせる。
    /// </summary>
    public bool CutMemoryStopped { get; init; }
}

/// <summary>
/// 貼り付けの道を決めた結果 (<see cref="ShellContextMenuHost.PlanPasteAsync"/>。台帳の Ruling 18)。使い方 (UI スレッドで):
/// <see cref="CutMemory"/> が <see cref="CutMemoryVerdict.Stop"/> → 何もしない (席を捨て、<see cref="CutMemoryCheck.StopNotice"/> を知らせる。<see cref="Route"/> は見ない)。
/// <see cref="CutMemoryVerdict.Expired"/> → 覚えを消してから、下の道へ。
/// <see cref="Route"/>: <see cref="PasteRoute.Nothing"/> → 何もしない。<see cref="PasteRoute.OwnMove"/> → <see cref="Request"/> を <see cref="ShellTransfer.RunAsync"/> へ。
/// <see cref="PasteRoute.Shell"/> → 印を入れてから、<see cref="Clipboard"/> を渡して <see cref="ShellContextMenuHost.InvokeFolderVerbAsync(IntPtr, string, string, ClipboardFiles?)"/>。
/// <see cref="Clipboard"/> は読んだクリップボード (開けなかったときは null)。<see cref="Request"/> は <see cref="PasteRoute.OwnMove"/> のときだけ。
/// </summary>
public sealed record PastePlan(PasteRoute Route, ClipboardFiles? Clipboard, TransferRequest? Request, CutMemoryVerdict CutMemory);

/// <summary>
/// エクスプローラーと同じ右クリックメニュー (シェル拡張を含む <c>IContextMenu</c>) を、手を加えずに出す。
/// 先頭に <see cref="CustomMenuItem"/> を ID 1〜N で並べ、区切り線を挟んで、シェルの項目を ID 1000〜0x7FFF で並べる。
/// <para>
/// 経路: Vanara の <see cref="ShellContextMenu.ShowContextMenu"/> は使わず、HMENU を自分で組む。理由:
/// (1) 先頭に項目を差し込む口が無い (MenuCreated イベントで HMENU は取れるが、シェルの ID が 1 から始まるため ID が衝突する)、
/// (2) 実行時に <c>InvokeCommand</c> の中で既定のフラグ (<c>CMF_EXTENDEDVERBS</c>) でメニューを作り直すため、
///     Shift を押していないときに選んだ項目の ID がずれうる、
/// (3) <c>TrackPopupMenuEx</c> の所有ウインドウがメッセージ専用ウインドウで、前面化できない (外側クリックで閉じる条件を満たさない)。
/// </para>
/// <para>
/// メニュー表示中に <c>WM_INITMENUPOPUP</c> / <c>WM_DRAWITEM</c> / <c>WM_MEASUREITEM</c> / <c>WM_MENUCHAR</c> を
/// <c>IContextMenu3.HandleMenuMsg2</c> (無ければ <c>IContextMenu2.HandleMenuMsg</c>) へ渡す。これが無いと「送る」「新規作成」の
/// サブメニューが空のままになる。渡し方は、<paramref name="hwnd"/> を所有ウインドウにしたうえで、表示の間だけ
/// <c>SetWindowSubclass</c> で <paramref name="hwnd"/> をサブクラス化する (WPF の HwndSource に依存しない)。
/// </para>
/// <para>
/// スレッド: UI スレッド (STA、<paramref name="hwnd"/> を作ったスレッド) から呼ぶこと。メニューはモーダルループで、戻るまで呼び出し元を
/// 塞ぐ。選ばれたシェルの項目は同じ UI スレッドで <c>InvokeCommand</c> する: <c>IContextMenu</c> は UI スレッドの STA で作られた
/// オブジェクトなので、別の STA スレッドから呼んでも呼び出しは UI スレッドへ戻され、UI を塞ぐ時間は変わらない (かえってマーシャリングの
/// 失敗が増える)。代わりに <c>CMIC_MASK_ASYNCOK</c> を立て、時間のかかる拡張がエクスプローラーと同じく自分のスレッドへ逃げられるようにする。
/// メニューを出さない verb の実行 (<see cref="InvokeItemsVerbAsync"/> / <see cref="InvokeFolderVerbAsync"/>) は別で、メニューの作成から
/// 実行まで、プロセスの間生きてメッセージを汲む 1 本の STA スレッド (<see cref="ShellVerbThread"/>) で 1 つずつ行う (どのスレッドから呼んでもよい)。
/// </para>
/// <para>失敗 (メニューを作れない、拡張の実行が失敗した) は <see cref="AppLog.Warn"/> に記録し、UI には出さない。</para>
/// </summary>
public sealed class ShellContextMenuHost : IDisposable
{
    private const string Module = "ShellMenu";
    private const uint FirstShellId = 1000;
    private const uint LastShellId = 0x7FFF;
    private const int MaxCustomItems = (int)FirstShellId - 2;

    private const int HResultCancelled = unchecked((int)0x800704C7); // HRESULT_FROM_WIN32(ERROR_CANCELLED)

    /// <summary>
    /// 「新規作成 ▸ フォルダー」の verb (Windows の <c>CMDSTR_NEWFOLDER</c>)。何もない所のメニューで、この名前で届くことは
    /// Shell のテスト <c>BackgroundMenu_NewSubmenu_HasNewFolderVerb</c> が確かめる (「元に戻す」0.3.0 Task 11 の Step 2)。
    /// </summary>
    public const string NewFolderVerb = "NewFolder";

    private const uint DropEffectCopy = 1;
    private const uint DropEffectMove = 2;

    private readonly AppLog _log;
    private readonly object _verbGate = new();
    private ShellVerbThread? _verbThread;
    private bool _disposed;

    public ShellContextMenuHost(AppLog log)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    /// <summary>verb のスレッド (初めて verb を頼んだときに作る。破棄の後は null で、新しく作らない。確認用ハーネスも使う)。</summary>
    internal ShellVerbThread? VerbThread
    {
        get
        {
            lock (_verbGate)
            {
                return _disposed ? null : _verbThread ??= new ShellVerbThread(_log);
            }
        }
    }

    /// <summary>アプリの終了時: verb のスレッドを止める (クリップボードの書き出しと OleUninitialize。待ちは最大 1 秒)。以後の verb は取り消しで終わる。</summary>
    public void Dispose()
    {
        ShellVerbThread? thread;
        lock (_verbGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            thread = _verbThread;
        }

        thread?.Dispose();
    }

    /// <summary>verb のスレッドで実行する。破棄の後は (スレッドを作らずに) 取り消しで終わるタスク。</summary>
    private Task<T> RunOnVerbThread<T>(Func<T> work) =>
        VerbThread is { } thread ? thread.RunAsync(work) : Task.FromCanceled<T>(new CancellationToken(canceled: true));

    /// <summary>
    /// シェルの「名前の変更」(verb <c>rename</c>) が選ばれたときに呼ぶ。設定されていればメニューに「名前の変更」が出る
    /// (<c>CMF_CANRENAME</c>)。シェルの rename はエクスプローラーのビューに頼るため、ビューを持たないこのアプリでは自分で行う。
    /// 未設定なら「名前の変更」は出さない。
    /// </summary>
    public Action? RenameRequested { get; set; }

    /// <summary>
    /// シェルの「削除」(正規の verb が <c>delete</c>) が選ばれたときに呼ぶ (引数は Shift を押していたか = 完全に削除)。設定されていれば、
    /// シェルには実行させず、アプリの削除 (テーマに合った確認を出す) へ回す。未設定 (ファイルシステムでない項目など) ならシェルが今までどおり実行する。
    /// verb を取れなかった項目はシェルが実行する (シェルの確認が出る)。
    /// </summary>
    public Action<bool>? DeleteRequested { get; set; }

    /// <summary>
    /// シェルの項目を実行したあとに呼ぶ (引数は verb。取れなければ null)。一覧の読み直しのきっかけに使う
    /// (このアプリはフォルダーの変更通知をまだ持たないため)。自分の項目・取り消しでは呼ばない。
    /// </summary>
    public Action<string?>? CommandInvoked { get; set; }

    /// <summary>
    /// シェルの項目を、シェルに実行させる直前に呼ぶ (引数は verb。取れなければ null)。false を返すと、シェルに実行させない
    /// (<see cref="CommandInvoked"/> も呼ばない)。自前へ回す項目 (<see cref="RenameRequested"/>・<see cref="DeleteRequested"/>・
    /// <see cref="NewFolderRequested"/>) と、自分の項目では呼ばない。UI スレッド (メニューを出したスレッド) で、メニューの処理の中から同期に呼ぶ。
    /// 「元に戻す」(0.3.0) の印を、シェルが動き出す前に履歴へ入れるため (設計書 5.4)。
    /// </summary>
    public Func<string?, bool>? CommandInvoking { get; set; }

    /// <summary>
    /// シェルの「新規作成 ▸ フォルダー」(verb <see cref="NewFolderVerb"/>) が選ばれたときに呼ぶ。設定されていれば、シェルには実行させず、
    /// アプリの新規作成へ回す (<see cref="RenameRequested"/> と同じ形)。未設定ならシェルが今までどおり実行する。
    /// </summary>
    public Action? NewFolderRequested { get; set; }

    /// <summary>選択項目の右クリックメニューを出す。<paramref name="parsingNames"/> はファイルパスまたはシェルの parsing name (<c>::{CLSID}</c>)。</summary>
    public Task ShowForItemsAsync(
        IntPtr hwnd,
        System.Drawing.Point screenPt,
        IReadOnlyList<string> parsingNames,
        IReadOnlyList<CustomMenuItem> prepend)
    {
        ArgumentNullException.ThrowIfNull(parsingNames);
        ArgumentNullException.ThrowIfNull(prepend);
        if (parsingNames.Count == 0)
        {
            throw new ArgumentException("項目が 1 つも指定されていません。", nameof(parsingNames));
        }

        Validate(hwnd, prepend);

        List<ShellItem>? items = null;
        ShellContextMenu? fallbackOwner = null;
        IDisposable? fallbackKeepAlive = null;
        IContextMenu? menu = null;
        try
        {
            try
            {
                // 同じ親の項目は親を 1 回だけ開いて作る (ドラッグと同じ。0.2.5 設計 5.3)。
                // もう無い項目が 1 つでもあれば、0.2.4 と同じく「作れませんでした」で戻る: 残りだけでシェルのメニューを作ると、
                // アプリの側の項目 (名前の変更・削除・パスのコピー) は元の選択全部を見ているので、2 つの選択が食い違う。
                // 作った項目は finally が破棄する。
                items = ShellItemBatch.Create(parsingNames, out var missing, _log);
                if (missing > 0)
                {
                    _log.Warn(Module, $"右クリックメニューを作れませんでした: {Describe(parsingNames)} (見つからない項目 {missing} 個)");
                    return Task.CompletedTask;
                }

                if (ItemsMenuOverrideForTest is { } stand)
                {
                    // テストの差し替え: シェルのメニューを作らず、出さない
                    stand(items.Count);
                    return Task.CompletedTask;
                }

                menu = CreateItemsMenu(hwnd, items, out fallbackOwner, out fallbackKeepAlive);
            }
            catch (Exception ex) when (IsExpectedFailure(ex))
            {
                _log.Warn(Module, $"右クリックメニューを作れませんでした: {Describe(parsingNames)} ({Summarize(ex)})");
                return Task.CompletedTask;
            }

            Show(hwnd, screenPt, menu, prepend, directory: null, Describe(parsingNames));
            return Task.CompletedTask;
        }
        finally
        {
            if (menu is not null && fallbackOwner is null)
            {
                Marshal.ReleaseComObject(menu);
            }

            fallbackOwner?.Dispose();
            fallbackKeepAlive?.Dispose();
            foreach (var i in items ?? [])
            {
                i.Dispose();
            }
        }
    }

    /// <summary>フォルダーの背景 (何も無い所) の右クリックメニューを出す。</summary>
    public Task ShowForBackgroundAsync(
        IntPtr hwnd,
        System.Drawing.Point screenPt,
        string folderParsingName,
        IReadOnlyList<CustomMenuItem> prepend)
    {
        ArgumentNullException.ThrowIfNull(folderParsingName);
        ArgumentNullException.ThrowIfNull(prepend);
        Validate(hwnd, prepend);

        ShellFolder? folder = null;
        IContextMenu? menu = null;
        try
        {
            string? directory;
            try
            {
                folder = new ShellFolder(folderParsingName);

                // IShellFolder::CreateViewObject(IID_IContextMenu): エクスプローラーのビューが背景メニューに使うもの。
                menu = folder.GetViewObject<IContextMenu>(new HWND(hwnd));
                directory = folder.FileSystemPath;
            }
            catch (Exception ex) when (IsExpectedFailure(ex))
            {
                _log.Warn(Module, $"背景の右クリックメニューを作れませんでした: {PathRedactor.Tail(folderParsingName)} ({Summarize(ex)})");
                return Task.CompletedTask;
            }

            if (menu is null)
            {
                _log.Warn(Module, $"背景の右クリックメニューがありません: {PathRedactor.Tail(folderParsingName)}");
                return Task.CompletedTask;
            }

            Show(hwnd, screenPt, menu, prepend, directory, PathRedactor.Tail(folderParsingName));
            return Task.CompletedTask;
        }
        finally
        {
            if (menu is not null)
            {
                Marshal.ReleaseComObject(menu);
            }

            folder?.Dispose();
        }
    }

    /// <summary>
    /// 選択項目に verb (<c>copy</c> / <c>cut</c> など) を実行する (Ctrl+C / Ctrl+X)。メニューは右クリックと同じ作り方
    /// (<see cref="CreateItemsMenu"/> + <c>QueryContextMenu</c>) で作り、画面には出さずに文字列の verb で <c>InvokeCommand</c> する。
    /// 作成から実行まで <see cref="ShellVerbThread"/> (生き続けてメッセージを汲む STA、<c>OleInitialize</c> 済み) で行う (UI スレッドを塞がない)。
    /// 前の verb が <c>InvokeCommand</c> の中にいる間は、キューで待ってから走る (投入順に 1 つずつ)。破棄の後は取り消しで、
    /// スレッドが起動に失敗していればその例外で終わる (どちらもタスクに乗せ、投げない)。
    /// <para>
    /// クリップボード: シェルの copy / cut は <c>OleSetClipboard</c> でデータオブジェクトを置き、中身の一部を遅延レンダリングにする。
    /// 実行のあと同じスレッドで <c>OleFlushClipboard</c> を呼び、中身をすべて書き出す (このプロセスが終わっても他のアプリから貼り付けられる)。
    /// </para>
    /// 実行できたら true。メニューを作れない・実行が失敗したら <see cref="AppLog.Warn"/> に書いて false (取り消しは書かない)。
    /// </summary>
    public Task<bool> InvokeItemsVerbAsync(IntPtr hwnd, IReadOnlyList<string> parsingNames, string verb)
    {
        ArgumentNullException.ThrowIfNull(parsingNames);
        ArgumentException.ThrowIfNullOrEmpty(verb);
        if (parsingNames.Count == 0)
        {
            throw new ArgumentException("項目が 1 つも指定されていません。", nameof(parsingNames));
        }

        if (hwnd == IntPtr.Zero)
        {
            throw new ArgumentException("所有ウインドウのハンドルが必要です。", nameof(hwnd));
        }

        var names = parsingNames.ToArray();
        return RunOnVerbThread(() => InvokeVerbOnItems(hwnd, names, verb) == VerbOutcome.Done);
    }

    /// <summary>
    /// フォルダーに verb (<c>paste</c> / <c>pastelink</c>) を実行する (Ctrl+V、背景メニューの「貼り付け」「ショートカットの貼り付け」)。
    /// フォルダーを「親の中の 1 項目」として取り、その項目のメニューに文字列の verb で <c>InvokeCommand</c> する
    /// (エクスプローラーでフォルダーを右クリックして「貼り付け」を選ぶのと同じ)。切り取り / コピーの区別、進捗と競合のダイアログ、
    /// 「元に戻す」の記録はシェルが行う。スレッドは <see cref="InvokeItemsVerbAsync"/> と同じ。
    /// <c>CMIC_MASK_ASYNCOK</c> は立てないので、タスクの完了はシェルの <c>InvokeCommand</c> が戻ったあと (シェルが仕事を自分のスレッドへ
    /// 渡したときは、その仕事はまだ続いていることがある)。
    /// <para>
    /// <c>paste</c> のときは実行の前に (このスレッドで) クリップボードの <c>Preferred DropEffect</c> と <c>CF_HDROP</c> を読み、
    /// 切り取り (<c>DROPEFFECT_MOVE</c>) なら元のパスを <see cref="ShellPasteResult.MovedFrom"/> に入れて返す (移動元の一覧の読み直し用)。
    /// <c>CF_HDROP</c> が無い (<c>Shell IDList Array</c> だけ) ときは空。
    /// </para>
    /// <para>
    /// この形は、自分でクリップボードを読み、切り取りの覚えを確かめずに verb を呼ぶ。製品からは呼ばない (internal。テストだけ。通しのレビュー W4)。
    /// 製品は、道を決める口が読んだ物と覚えを渡す 5 引数の形を使う。
    /// </para>
    /// </summary>
    internal Task<ShellPasteResult> InvokeFolderVerbAsync(IntPtr hwnd, string folderParsingName, string verb) =>
        InvokeFolderVerbCore(hwnd, folderParsingName, verb, readClipboard: true, readBefore: null, memory: null);

    /// <summary>
    /// <see cref="InvokeFolderVerbAsync(IntPtr, string, string)"/> と同じ。ただし <c>paste</c> のとき、クリップボードを読み直さずに、道を決める口
    /// (<see cref="PlanPasteAsync"/>) が読んだ物 <paramref name="readBefore"/> (<see cref="PastePlan.Clipboard"/>) を使う (「元に戻す」0.3.0 Task 13。
    /// 台帳の Ruling 18)。verb を呼ぶ直前に更新番号を読み直し、<paramref name="readBefore"/> の番号と違えば、verb を呼ばずに
    /// <see cref="ShellPasteResult.ClipboardChanged"/> を返す。<paramref name="readBefore"/> が null (開けなかった) なら、比べずに verb を呼ぶ。
    /// <c>pastelink</c> では <paramref name="readBefore"/> を見ない (今までどおり)。
    /// <para>
    /// <paramref name="memory"/> (省ける。既定 null) は、道を決めた時と同じ切り取りの覚え。<c>paste</c> で渡されたときは、更新番号の見直しのあと、verb を呼ぶ直前に
    /// (同じ verb のスレッドの上で) <see cref="CheckCutMemory"/> をもう一度行い (上限 <see cref="CutMemoryMenuReadLimit"/>)、<see cref="CutMemoryVerdict.Stop"/> なら verb を呼ばずに
    /// <see cref="ShellPasteResult.CutMemoryStopped"/> を返す (Codex 3a Q1 の 2)。今の更新番号が読めない (0) ときも止める。<c>pastelink</c> では見ない。
    /// 更新番号の 0 は「読めなかった」: 読んだ時か今の番号が 0 なら、比べずに verb を呼ぶ (開けなかったときと同じ。Q11 の b)。
    /// </para>
    /// </summary>
    public Task<ShellPasteResult> InvokeFolderVerbAsync(IntPtr hwnd, string folderParsingName, string verb, ClipboardFiles? readBefore, CutMemory? memory = null) =>
        InvokeFolderVerbCore(hwnd, folderParsingName, verb, readClipboard: false, readBefore, memory);

    private Task<ShellPasteResult> InvokeFolderVerbCore(
        IntPtr hwnd, string folderParsingName, string verb, bool readClipboard, ClipboardFiles? readBefore, CutMemory? memory)
    {
        ArgumentException.ThrowIfNullOrEmpty(folderParsingName);
        ArgumentException.ThrowIfNullOrEmpty(verb);
        if (hwnd == IntPtr.Zero)
        {
            throw new ArgumentException("所有ウインドウのハンドルが必要です。", nameof(hwnd));
        }

        var names = new[] { folderParsingName };
        var test = FolderVerbOverrideForTest;
        var readClipboardForTest = ClipboardFilesForTest;
        var readSequenceForTest = ClipboardSequenceForTest;
        // テストの差し替え口が 1 つでも在れば、本物のクリップボードにもシェルの verb にも触れない (差し替えの無い口は「読まない」で通す)
        var testing = AnyClipboardSeam;
        if (testing && test is null)
        {
            throw new InvalidOperationException("クリップボードの差し替え口は、FolderVerbOverrideForTest と一緒に設定してください。");
        }
        // 終了時の待ちと WARN のために数える (Task 5 修正 T3): 積んだ → 走り始めた → 戻った / 始まる前に取り消された
        var started = 0;
        Interlocked.Increment(ref _pastesQueued);
        var task = RunOnVerbThread(() =>
        {
            Interlocked.Exchange(ref started, 1);
            // 走っている数を先に増やし、そのあとで積んだ数を減らす (間に読んでも 0 に見えない。ShellFileOps と同じ順。Codex 4 U9)
            Interlocked.Increment(ref _pastesRunning);
            Interlocked.Decrement(ref _pastesQueued);
            try
            {
                // 1. クリップボードを 1 回開いて読む (paste のときだけ。設計書 8.1 の 1)
                var clip = verb != "paste" ? null
                    : !readClipboard ? readBefore
                    : readClipboardForTest is not null ? readClipboardForTest()
                    : testing ? null
                    : ReadClipboardFiles();
                // 5. verb を呼ぶ直前の確かめ。順は、切り取りの覚えの確かめを先に、更新番号の見直しを最後 (verb を呼ぶ直前) に (Codex 4 U7: 覚えの読み
                // (最長 3 秒) の間にクリップボードが変わっても、最後の見直しが受ける)
                if (verb == "paste" && (clip is not null || memory is not null))
                {
                    uint ReadSequence() => readSequenceForTest is not null ? readSequenceForTest()
                        : testing ? clip?.Sequence ?? 0
                        : NativeMethods.GetClipboardSequenceNumber();
                    // 比べる元の番号: 読んだクリップボードの番号。開けなかったときは、覚えの確かめに使った番号
                    var reference = clip?.Sequence ?? 0;
                    if (memory is not null)
                    {
                        // 切り取りの覚えを、もう一度確かめる (決めてから verb までの間に、切り取った場所に別の物ができうる。Codex 3a Q1 の 2)。
                        // 今の番号を読めなければ、当たっているかを確かめられないので止める
                        var beforeCheck = ReadSequence();
                        if (CheckCutMemory(memory, beforeCheck == 0 ? null : beforeCheck, CutMemoryMenuReadLimit, _log) == CutMemoryVerdict.Stop)
                        {
                            _log.Info(Module, "前の切り取りの場所に別の物が在る (か、読めない) ため、貼り付けの verb を呼びませんでした");
                            return new ShellPasteResult(false, Array.Empty<string>()) { CutMemoryStopped = true };
                        }
                        if (reference == 0)
                        {
                            reference = beforeCheck;
                        }
                    }
                    var now = ReadSequence();
                    if (memory is not null && now == 0)
                    {
                        // 覚えが在るのに、最後の番号を読めない: 確かめたクリップボードのままかを言えないので止める
                        _log.Info(Module, "クリップボードの更新番号を読めないため、貼り付けの verb を呼びませんでした");
                        return new ShellPasteResult(false, Array.Empty<string>()) { CutMemoryStopped = true };
                    }
                    // 0 は「読めなかった」(Codex 3a Q11 の b): 比べられないので、開けなかったときと同じに verb を呼ぶ
                    if (reference != 0 && now != 0 && reference != now)
                    {
                        _log.Info(Module, "クリップボードが読んだあとに変わったため、貼り付けの verb を呼びませんでした");
                        return new ShellPasteResult(false, Array.Empty<string>()) { ClipboardChanged = true };
                    }
                }
                if (test is not null)
                {
                    return test(folderParsingName, verb);
                }
                var movedFrom = CutSourcesOf(clip);
                var outcome = InvokeVerbOnItems(hwnd, names, verb);
                return new ShellPasteResult(outcome == VerbOutcome.Done, movedFrom) { Cancelled = outcome == VerbOutcome.Cancelled };
            }
            finally
            {
                Interlocked.Decrement(ref _pastesRunning);
            }
        });
        _ = task.ContinueWith(t =>
        {
            if (Volatile.Read(ref started) == 0)
            {
                // 走らずに終わった (終了で取り消された・スレッドが無い)
                Interlocked.Decrement(ref _pastesQueued);
                if (t.IsCanceled)
                {
                    Interlocked.Increment(ref _pastesCancelled);
                }
            }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }

    private int _pastesQueued;
    private int _pastesRunning;
    private int _pastesCancelled;

    /// <summary>
    /// テストだけが設定する: 貼り付けの verb の中身の代わり (verb のスレッドの上で呼ぶ。クリップボードにもシェルにも触れずに、走っている貼り付けを作るため)。
    /// 製品のコードは設定しない (既定 null)。
    /// </summary>
    internal Func<string, string, ShellPasteResult>? FolderVerbOverrideForTest { get; set; }

    /// <summary>
    /// テストだけが設定する: 貼り付けの前のクリップボードの読み取り (<see cref="ReadClipboardFiles"/>) の代わり (verb のスレッドの上で呼ぶ)。
    /// <see cref="FolderVerbOverrideForTest"/> と一緒に設定する (無ければ <see cref="InvokeFolderVerbAsync"/> が投げる)。製品のコードは設定しない (既定 null)。
    /// </summary>
    internal Func<ClipboardFiles?>? ClipboardFilesForTest { get; set; }

    /// <summary>
    /// テストだけが設定する: verb を呼ぶ直前の、クリップボードの更新番号の読み直しの代わり (verb のスレッドの上で呼ぶ)。
    /// <see cref="FolderVerbOverrideForTest"/> と一緒に設定する。製品のコードは設定しない (既定 null)。
    /// </summary>
    internal Func<uint>? ClipboardSequenceForTest { get; set; }

    /// <summary>
    /// テストと確認用ハーネスだけが設定する: クリップボードを空にする口 (<see cref="ClearClipboardIfUnchangedAsync"/>) の代わり。引数は求めの更新番号、戻り値は「空にした」。
    /// verb のスレッドの上で呼ぶ。製品のコードは設定しない (既定 null)。
    /// </summary>
    internal Func<uint, bool>? ClearClipboardForTest { get; set; }

    /// <summary>クリップボードに触れる口の差し替えが 1 つでも在るか (在れば、どの口も本物のクリップボードとシェルの verb に触れない)。</summary>
    private bool AnyClipboardSeam =>
        FolderVerbOverrideForTest is not null || ClipboardFilesForTest is not null || ClipboardSequenceForTest is not null || ClearClipboardForTest is not null;

    /// <summary>道を決めるための読み (元の項目・貼り付け先・本当のパス・先祖・同じ名前) の全体の上限 (設計書 8.1 の 3)。切り取りの覚えの読みも、この中に入る。</summary>
    public static readonly TimeSpan PlanReadLimit = TimeSpan.FromSeconds(10);

    /// <summary>一覧の項目の右クリックの「貼り付け」の前の、切り取りの覚えの読みの上限 (UI スレッドで待つので短い。<see cref="UndoCapture.PreReadLimit"/> と同じ長さ)。</summary>
    public static readonly TimeSpan CutMemoryMenuReadLimit = UndoCapture.PreReadLimit;

    /// <summary>
    /// 貼り付けの道を決める (設計書 8.1 の 1〜4。台帳の Ruling 18 の「決める」)。verb のスレッドの上で、続けて行う: クリップボードを 1 回読む →
    /// 切り取りの覚えの確かめ (<paramref name="memory"/>。<see cref="CheckCutMemory"/>。Stop なら、ここで返す) → 形の条件 (<see cref="PasteRouting.FormOk"/>) →
    /// 移動で、親が貼り付け先と違うときだけ、読む (全部で <see cref="PlanReadLimit"/> まで。先祖は本当のパスからたどる) → <see cref="PasteRouting.Decide"/>
    /// (いつも <c>copyUndoEnabled: false</c>)。時間切れ・読めない・例外は、どれも <see cref="PasteRoute.Shell"/> に倒す。クリップボードは開いたままにしない。
    /// 返す物の使い方は <see cref="PastePlan"/>。破棄の後は取り消しのタスク。どのスレッドから呼んでもよい。
    /// テストの差し替え口 (<see cref="ClipboardFilesForTest"/> など) が 1 つでも在れば、本物のクリップボードに触れない (クリップボードの差し替えが無ければ、開けなかった = null)。
    /// <para>
    /// 切り取りの覚え (Codex 3a Q1 の 1、Q11 の a): 今の更新番号が 0 (読めなかった) なら Stop、覚えと違えば Expired (読まない)。当たっているときは、自前の道の読み
    /// (<see cref="ReadFacts"/>) が読んだ元の項目の読みで確かめる (元のパスを 2 回読まない。クリップボードのパスの並びが覚えと序数で同じでなければ Stop)。
    /// 読まずに道が決まるとき (シェルの道・何もしない) は、覚えのための読みを 1 回行う。
    /// </para>
    /// </summary>
    public Task<PastePlan> PlanPasteAsync(string folderParsingName, CutMemory? memory)
    {
        ArgumentException.ThrowIfNullOrEmpty(folderParsingName);
        var readClipboardForTest = ClipboardFilesForTest;
        var readSequenceForTest = ClipboardSequenceForTest;
        var testing = AnyClipboardSeam;
        return RunOnVerbThread(() => Plan(folderParsingName, memory, testing, readClipboardForTest, readSequenceForTest));
    }

    private PastePlan Plan(string folder, CutMemory? memory, bool testing, Func<ClipboardFiles?>? readClipboardForTest, Func<uint>? readSequenceForTest)
    {
        var deadline = UndoCapture.DeadlineAfter(PlanReadLimit);
        var clip = readClipboardForTest is not null ? readClipboardForTest()
            : testing ? null
            : ReadClipboardFiles();

        var verdict = CutMemoryVerdict.NoMemory;
        uint? now = null;
        var matched = false;
        if (memory is not null)
        {
            // 今の更新番号: 読めたクリップボードの物。開けなかったときは、開かずに読む。0 は「読めなかった」(Codex 3a Q11 の a)
            uint raw = clip?.Sequence
                ?? (readSequenceForTest is not null ? readSequenceForTest()
                    : testing ? 0u
                    : NativeMethods.GetClipboardSequenceNumber());
            now = raw == 0 ? null : raw;
            matched = now == memory.Sequence;
            // 当たっていないとき (番号を読めない → Stop、番号が違う → Expired) は、読まずに決まる。当たっているときは、確かめるまで「止める」の側
            verdict = matched ? CutMemoryVerdict.Stop : CutMemoryCheck.Decide(memory, now, null);
            if (verdict == CutMemoryVerdict.Stop && !matched)
            {
                return Stopped(clip);
            }
            // 覚えが当たっているときは、どの枝でも先に、クリップボードのパスを全部読めた・並びが覚えと序数で同じ、を求める (開けなかった・全部は読めなかった、を含めて、
            // 満たさなければ止める。覚えたパスだけを確かめてシェルの道を許さない。Codex 4 U4)
            if (matched && (clip is not { Complete: true } || !SamePaths(clip.Paths, memory.Sources)))
            {
                return Stopped(clip);
            }
        }

        try
        {
            if (clip is null || !PasteRouting.FormOk(clip, folder, out var move, out var sameFolder) || !move || sameFolder)
            {
                // 読まなくても道が決まる (開けなかった → Shell、形の条件を満たさない → Shell、同じフォルダーへの切り取り → Nothing、コピー → Shell)。
                // 覚えが当たっていれば、覚えのための読みを 1 回行う
                if (matched)
                {
                    verdict = CheckCutMemory(memory, now, UndoCapture.RemainingUntil(deadline), _log);
                    if (verdict == CutMemoryVerdict.Stop)
                    {
                        return Stopped(clip);
                    }
                }
                // 開けなかったときは、比べる番号が無いので、今までどおり verb に任せる (設計書 8.1 の 5)
                return clip is null
                    ? new PastePlan(PasteRoute.Shell, null, null, verdict)
                    : new PastePlan(PasteRouting.Decide(clip, folder, null, copyUndoEnabled: false), clip, null, verdict);
            }
            var facts = ReadFacts(clip.Paths, folder, UndoCapture.RemainingUntil(deadline));
            if (matched)
            {
                // 覚えの確かめと道を決める読みを、同じ読みにする (2 回読むと、その間に入れ替わった物の番号で求めを作りうる。Codex 3a Q1 の 1)。
                // クリップボードのパスの並びが、覚えた並びと同じ (数と、1 つずつ序数で) ことを先に見る
                // (並びは上で確かめてある。ここでも見るのは、念のための同じ条件)
                verdict = SamePaths(clip.Paths, memory!.Sources) ? CutMemoryCheck.Decide(memory, now, facts.Sources) : CutMemoryVerdict.Stop;
                if (verdict == CutMemoryVerdict.Stop)
                {
                    return Stopped(clip);
                }
            }
            var route = PasteRouting.Decide(clip, folder, facts, copyUndoEnabled: false);
            if (route != PasteRoute.OwnMove)
            {
                return new PastePlan(route, clip, null, verdict);
            }
            return RequestOf(clip, folder, facts) is { } request
                ? new PastePlan(PasteRoute.OwnMove, clip, request, verdict)
                : new PastePlan(PasteRoute.Shell, clip, null, verdict);
        }
#pragma warning disable CA1031 // 道の判定の失敗は「確かめられなかった」= シェルに任せる (自前の道へ倒さない)
        catch (Exception ex)
        {
            if (verdict == CutMemoryVerdict.Stop)
            {
                // 覚えが当たっていて、確かめ終える前に失敗した: シェルにも回さない
                _log.Warn(Module, $"貼り付けの道を決める途中で失敗しました。切り取りの覚えを確かめられないため、取りやめます ({ex.GetType().Name})");
                return Stopped(clip);
            }
            _log.Warn(Module, $"貼り付けの道を決められませんでした。シェルに任せます ({ex.GetType().Name})");
            return new PastePlan(PasteRoute.Shell, clip, null, verdict);
        }
#pragma warning restore CA1031
    }

    private PastePlan Stopped(ClipboardFiles? clip)
    {
        _log.Info(Module, "前の切り取りの場所に別の物が在る (か、読めない) ため、貼り付けを取りやめました");
        return new PastePlan(PasteRoute.Nothing, clip, null, CutMemoryVerdict.Stop);
    }

    /// <summary>2 つのパスの並びが、数と、1 つずつ序数で同じか。</summary>
    private static bool SamePaths(IReadOnlyList<string> a, IReadOnlyList<string>? b) =>
        b is not null && a.Count == b.Count && a.Zip(b).All(p => string.Equals(p.First, p.Second, StringComparison.Ordinal));

    /// <summary>
    /// 道を決めるために読む (設計書 8.1 の 3、Task 12 の <see cref="PasteFacts"/> の契約): 元の項目 (再解析点をたどらない)、書いてある貼り付け先 (たどらない)、
    /// 貼り付け先の本当のパス (<see cref="UndoStat.FinalPath"/>)、本当のパスの親から根まで (たどらない)、「貼り付け先 + 元の項目の名前」。全部で <paramref name="limit"/> まで
    /// (過ぎた物は時間切れ。本当のパスが得られなければ null のまま = Shell)。<see cref="PasteFacts.DestinationRecyclable"/> は null (0.3.0)。
    /// </summary>
    internal static PasteFacts ReadFacts(IReadOnlyList<string> sources, string folder, TimeSpan limit)
    {
        var deadline = UndoCapture.DeadlineAfter(limit);
        var final = UndoCapture.Bounded(() => SafeFinalPath(folder), null, deadline);
        var ancestors = final is null ? Array.Empty<string>() : ShellTransfer.AncestorPathsOf(final) ?? Array.Empty<string>();
        var paths = new List<string>(sources.Count * 2 + 1 + ancestors.Count);
        paths.AddRange(sources);
        paths.Add(folder);
        paths.AddRange(ancestors);
        foreach (var source in sources)
        {
            paths.Add(NameAt(folder, source));
        }
        var remaining = UndoCapture.RemainingUntil(deadline);
        var reads = remaining <= TimeSpan.Zero
            ? Enumerable.Repeat(UndoRead.TimedOut, paths.Count).ToArray()
            : UndoStat.ReadEach(paths, remaining, SafeRead, UndoRead.TimedOut, UndoRead.Unreachable);
        // 元の項目の親の本当のパス (形の条件で親は 1 つ。根を本当のパスどうしで比べるため。Codex 3a の直しの 2 回目 T1)。要る読みのあとに、残りの時間で読む
        // (止まっても、ほかの読みの上限を使い切らない。Codex 4 U10)
        var sourceParent = sources.Count > 0 ? ParentOrNull(sources[0]) : null;
        var sourceParentFinal = sourceParent is null ? null : UndoCapture.Bounded(() => SafeFinalPath(sourceParent), null, deadline);
        var n = sources.Count;
        return new PasteFacts(
            reads[..n],
            reads[n],
            final,
            reads[(n + 1)..(n + 1 + ancestors.Count)],
            reads[(n + 1 + ancestors.Count)..],
            DestinationRecyclable: null)
        {
            SourceParentFinalPath = sourceParentFinal,
        };
    }

    private static string? ParentOrNull(string path)
    {
        try
        {
            return Path.GetDirectoryName(path.TrimEnd('\\', '/'));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// 自前の移動の求めを作る (<see cref="PasteRouting.Decide"/> が <see cref="PasteRoute.OwnMove"/> を返した読みから。番号が欠けていれば null)。
    /// クリップボードの更新番号が 0 (読めなかった) のときも null (= Shell)。番号 0 の移動が走っていると、同じ切り取りの 2 つ目の貼り付けを見分けられず、
    /// 終わったあとの覚えも作られないため (Codex 5 Z2)。
    /// </summary>
    private static TransferRequest? RequestOf(ClipboardFiles clip, string folder, PasteFacts facts)
    {
        if (clip.Sequence == 0)
        {
            return null;
        }
        if (facts.DestinationFinalPath is not { } final || facts.Destination.Id is not { } destinationId
            || facts.Sources.Any(s => s.Id is null) || facts.DestinationAncestors.Any(a => a.Id is null))
        {
            return null;
        }
        return new TransferRequest(
            Move: true,
            Sources: clip.Paths.ToArray(),
            Destination: folder,
            SourceIds: facts.Sources.Select(s => s.Id!.Value).ToArray(),
            DestinationId: destinationId,
            ClipboardSequence: clip.Sequence,
            DestinationFinalPath: final,
            DestinationAncestorIds: facts.DestinationAncestors.Select(a => a.Id!.Value).ToArray())
        {
            // 始める直前に読み直し、「同じボリュームの中の移動」の決め方にも使う (Codex 4 U5・U8)
            SourceParentFinalPath = facts.SourceParentFinalPath,
        };
    }

    private static string NameAt(string folder, string source)
    {
        try
        {
            return Path.Combine(folder, Path.GetFileName(source.TrimEnd('\\', '/')));
        }
        catch (ArgumentException)
        {
            return folder; // 形の誤ったパスは FormOk が先に断る。ここへ来ても、貼り付け先そのものは「在る」ので Shell になる
        }
    }

    private static UndoRead SafeRead(string path)
    {
        try
        {
            return UndoStat.Read(path);
        }
#pragma warning disable CA1031 // 読めなかった物は「見に行けなかった」= シェルに任せる側
        catch (Exception)
        {
            return UndoRead.Unreachable;
        }
#pragma warning restore CA1031
    }

    private static string? SafeFinalPath(string path)
    {
        try
        {
            return UndoStat.FinalPath(path);
        }
#pragma warning disable CA1031 // 得られなければ「見に行けなかった」
        catch (Exception)
        {
            return null;
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// 切り取りの覚えの確かめ (設計書 8.2。判定は <see cref="CutMemoryCheck.Decide"/>): 覚えが在り、<paramref name="currentSequence"/> が覚えた番号と同じとき、
    /// 覚えた元のパスを読み直す (再解析点をたどらない。全体で <paramref name="limit"/> まで)。<b>投げない</b>: 途中の例外は、覚えが在るなら Stop に倒す。
    /// クリップボードは開かない (今の更新番号は呼ぶ側が渡す。UI スレッドからは <see cref="ClipboardSequence"/> を渡す)。
    /// UI スレッドから呼んでよい (最長 <paramref name="limit"/> 待つ。一覧の項目の右クリックの「貼り付け」では <see cref="CutMemoryMenuReadLimit"/> を渡す)。
    /// </summary>
    public static CutMemoryVerdict CheckCutMemory(CutMemory? memory, uint? currentSequence, TimeSpan limit, AppLog? log = null)
    {
        if (memory is null)
        {
            return CutMemoryVerdict.NoMemory;
        }
        try
        {
            if (currentSequence is not { } sequence || sequence != memory.Sequence)
            {
                return CutMemoryCheck.Decide(memory, currentSequence, null);
            }
            var reads = memory.Sources is { Count: > 0 } sources
                ? (limit <= TimeSpan.Zero ? Enumerable.Repeat(UndoRead.TimedOut, sources.Count).ToArray() : UndoStat.ReadBatch(sources, limit))
                : Array.Empty<UndoRead>();
            return CutMemoryCheck.Decide(memory, sequence, reads);
        }
#pragma warning disable CA1031 // 投げない形 (呼ぶ側は、投げるとシェルに実行させてしまう)。覚えが在って確かめられない = 止める
        catch (Exception ex)
        {
            // 例外の型だけを書く (フルパスは書かない。通しのレビュー W3)。log は省ける (省けば書かない)
            log?.Warn(Module, $"切り取りの覚えを確かめられませんでした。貼り付けを止めます ({ex.GetType().Name})");
            return CutMemoryVerdict.Stop;
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// 切り取りの貼り付けのあとの片付け (設計書 8.2): verb のスレッドの上で、クリップボードを開き、開いている間に更新番号を読み、<paramref name="sequence"/>
    /// (<see cref="TransferRequest.ClipboardSequence"/>) と同じときだけ空にして、閉じる。開けない・番号が違う・空にできない → 触らずに false。空にしたら true。
    /// 差し替え口が 1 つでも在れば本物に触れない (<see cref="ClearClipboardForTest"/> が無ければ投げる)。破棄の後は取り消しのタスク。単体テストでは本物を通さない。
    /// </summary>
    public Task<bool> ClearClipboardIfUnchangedAsync(uint sequence)
    {
        var clear = ClearClipboardForTest;
        if (AnyClipboardSeam && clear is null)
        {
            throw new InvalidOperationException("クリップボードの差し替え口を付けたときは、ClearClipboardForTest も設定してください。");
        }
        if (sequence == 0)
        {
            // 0 は「読めなかった」: 当てる番号が無いので触らない (Codex 3a Q11 の c)
            _log.Info(Module, "切り取りの貼り付けのあと、クリップボードの更新番号が分からないため、そのままにしました");
            return Task.FromResult(false);
        }
        return RunOnVerbThread(() => clear is not null ? clear(sequence) : ClearClipboardIfSequence(sequence));
    }

    /// <summary>本物のクリップボードを空にする (<see cref="ClearClipboardIfUnchangedAsync"/> の中身。verb のスレッドで呼ぶ。単体テストでは通さない)。</summary>
    private bool ClearClipboardIfSequence(uint expected)
    {
        var opened = false;
        for (var i = 0; i < 5 && !(opened = NativeMethods.OpenClipboard(IntPtr.Zero)); i++)
        {
            Thread.Sleep(20);
        }
        if (!opened)
        {
            _log.Warn(Module, $"切り取りの貼り付けのあと、クリップボードを開けませんでした。そのままにします (Win32 {Marshal.GetLastPInvokeError()})");
            return false;
        }
        try
        {
            var now = NativeMethods.GetClipboardSequenceNumber();
            if (now == 0 || now != expected)
            {
                _log.Info(Module, "切り取りの貼り付けのあと、クリップボードが変わっていたため、そのままにしました");
                return false;
            }
            if (!NativeMethods.EmptyClipboard())
            {
                _log.Warn(Module, $"切り取りの貼り付けのあと、クリップボードを空にできませんでした (Win32 {Marshal.GetLastPInvokeError()})");
                return false;
            }
            return true;
        }
        finally
        {
            NativeMethods.CloseClipboard();
        }
    }

    /// <summary>
    /// テストだけが設定する: 選択項目の右クリックメニューで、項目を作り終えたところで、シェルのメニューを作って出す代わりに呼ぶ (引数は項目の数)。
    /// メニューを画面に出さずに「どの項目でメニューを作るか」を確かめるため。製品のコードは設定しない (既定 null)。
    /// </summary>
    internal Action<int>? ItemsMenuOverrideForTest { get; set; }

    /// <summary>
    /// 走っている貼り付け (verb のスレッドの <c>InvokeCommand</c> の中にいる) の数 (Task 5 修正 T3)。verb が戻っても、シェルが転送を自分のスレッドへ渡して
    /// 続けていることがある (その分は数えられない)。
    /// </summary>
    public int PastesRunning => Volatile.Read(ref _pastesRunning);

    /// <summary>積まれていて、まだ走り始めていない貼り付けの数。</summary>
    public int PastesQueued => Volatile.Read(ref _pastesQueued);

    /// <summary>終了で始まる前に取り消した貼り付けの数。</summary>
    public int PastesCancelled => Volatile.Read(ref _pastesCancelled);

    /// <summary>積まれているか走っている貼り付けがあるか。</summary>
    public bool PastesInFlight => Volatile.Read(ref _pastesQueued) + Volatile.Read(ref _pastesRunning) > 0;

    /// <summary>
    /// クリップボードを 1 回開いて読む (設計書 8.1 の 1。今までの <c>ReadCutSources</c> を広げた物): <c>CF_HDROP</c> のパスの並び (読めた物だけ) と、
    /// 全部を読めたか、<c>Preferred DropEffect</c> (無ければ null)、開いている間に読んだ更新番号。
    /// verb のスレッドで呼ぶ (遅延レンダリングなら持ち主の応答を待つため、UI スレッドでは呼ばない)。開けなければ null (記録だけ)。
    /// 単体テストでは通さない (本物のクリップボードを開くため。テストは <see cref="ClipboardFilesForTest"/> を通す)。
    /// </summary>
    private ClipboardFiles? ReadClipboardFiles()
    {
        var opened = false;
        for (var i = 0; i < 5 && !(opened = NativeMethods.OpenClipboard(IntPtr.Zero)); i++)
        {
            Thread.Sleep(20);
        }

        if (!opened)
        {
            _log.Warn(Module, $"貼り付けの前にクリップボードを開けませんでした (Win32 {Marshal.GetLastPInvokeError()})");
            return null;
        }

        try
        {
            return ComposeClipboardRead(ReadPreferredDropEffect, ReadDroppedPaths, NativeMethods.GetClipboardSequenceNumber);
        }
        finally
        {
            NativeMethods.CloseClipboard();
        }
    }

    /// <summary>
    /// 開いたクリップボードから読む順を決める (本物の読み取りは引数で受ける。順だけを単体テストで固定するため)。
    /// <b>更新番号は、全部の <c>GetClipboardData</c> (と <c>DragQueryFile</c>) のあと、<c>CloseClipboard</c> の前に読む</b> (Task 12 のレビュー I2)。
    /// 理由: エクスプローラーやシェルの <c>cut</c> / <c>copy</c> が置く OLE のクリップボードは、形式を遅延レンダリングで置く。
    /// <c>GetClipboardData</c> が持ち主に実体化させる (<c>WM_RENDERFORMAT</c> → <c>SetClipboardData</c>) ときに番号が進む仕様だと、先に読んだ番号は
    /// 自分の読み取りで古くなり、直後の見直しが毎回「変わった」になる。進まない仕様でも、読み取りのあとに読んだ番号は同じ値になる。
    /// 開いている間は、持ち主の実体化のほかに中身を変えられる物が無いので、あとで読んでも守りは弱くならない。どちらの仕様でも正しい。
    /// </summary>
    internal static ClipboardFiles ComposeClipboardRead(
        Func<uint?> readEffect, Func<(IReadOnlyList<string> Paths, bool Complete)?> readFiles, Func<uint> readSequence)
    {
        var effect = readEffect();
        var files = readFiles();
        var sequence = readSequence(); // データを全部読んだあと (CF_HDROP が無いときも同じ)
        return files is { } f
            ? new ClipboardFiles(f.Paths, f.Complete, effect, sequence)
            : new ClipboardFiles(Array.Empty<string>(), false, effect, sequence);
    }

    /// <summary>開いたクリップボードの <c>Preferred DropEffect</c> (無い・読めなければ null)。</summary>
    private static uint? ReadPreferredDropEffect()
    {
        var effectFormat = NativeMethods.RegisterClipboardFormat("Preferred DropEffect");
        return effectFormat == 0 ? null : ReadDword(NativeMethods.GetClipboardData(effectFormat));
    }

    /// <summary>開いたクリップボードの <c>CF_HDROP</c> のパス (読めた物だけ) と、全部を読めたか。<c>CF_HDROP</c> が無ければ null。</summary>
    private static (IReadOnlyList<string> Paths, bool Complete)? ReadDroppedPaths()
    {
        var hDrop = NativeMethods.GetClipboardData(NativeMethods.CF_HDROP);
        if (hDrop == IntPtr.Zero)
        {
            return null;
        }

        var count = NativeMethods.DragQueryFile(hDrop, 0xFFFFFFFF, null, 0);
        var paths = new List<string>((int)Math.Min(count, 4096));
        var complete = true;
        for (uint i = 0; i < count; i++)
        {
            var len = NativeMethods.DragQueryFile(hDrop, i, null, 0);
            var buf = new char[len + 1];
            var got = NativeMethods.DragQueryFile(hDrop, i, buf, (uint)buf.Length);
            if (got > 0)
            {
                paths.Add(new string(buf, 0, (int)got));
            }
            else
            {
                complete = false;
            }
        }

        return (paths.ToArray(), complete);
    }

    /// <summary>
    /// 今までの <see cref="ShellPasteResult.MovedFrom"/> の値: クリップボードが切り取り (<c>Preferred DropEffect</c> が MOVE で COPY を含まない) なら
    /// <c>CF_HDROP</c> の (読めた) パス、それ以外 (開けなかった、効果が無い、<c>CF_HDROP</c> が無い) は空。
    /// </summary>
    internal static IReadOnlyList<string> CutSourcesOf(ClipboardFiles? clip) =>
        clip is { Effect: { } effect } && (effect & DropEffectMove) != 0 && (effect & DropEffectCopy) == 0
            ? clip.Paths
            : Array.Empty<string>();

    /// <summary>読んだ時の更新番号 (<see cref="ClipboardFiles.Sequence"/>) と、verb を呼ぶ直前に読み直した番号 <paramref name="now"/> が違うか。</summary>
    internal static bool ClipboardChangedSince(ClipboardFiles clip, uint now) => clip.Sequence != now;

    private static uint? ReadDword(IntPtr hMem)
    {
        if (hMem == IntPtr.Zero || (ulong)NativeMethods.GlobalSize(hMem) < 4)
        {
            return null;
        }

        var p = NativeMethods.GlobalLock(hMem);
        if (p == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return (uint)Marshal.ReadInt32(p);
        }
        finally
        {
            NativeMethods.GlobalUnlock(hMem);
        }
    }

    /// <summary>
    /// クリップボードの更新番号 (<c>GetClipboardSequenceNumber</c>。中身が置き換わるたびに進む)。クリップボードを開かずに読むだけ
    /// (Task 5 F5: コピー / 切り取りの失敗のあと、中身が前のままかを確かめてから言う)。
    /// </summary>
    public static uint ClipboardSequence() => NativeMethods.GetClipboardSequenceNumber();

    /// <summary>
    /// クリップボードに貼り付けられるシェルの項目 (<c>CF_HDROP</c> か <c>Shell IDList Array</c>) があるか。
    /// クリップボードを開かずに形式の有無だけを見る (どのスレッドから呼んでもよい。待ちは無い)。
    /// </summary>
    public static bool ClipboardHasShellItems()
    {
        if (NativeMethods.IsClipboardFormatAvailable(NativeMethods.CF_HDROP))
        {
            return true;
        }

        var idList = ShellIdListFormat;
        return idList != 0 && NativeMethods.IsClipboardFormatAvailable(idList);
    }

    /// <summary>
    /// クリップボードを開かずに読む値 (更新番号、持ち主の窓、持ち主がこのプロセスの窓か、シェルの項目が在るか。切り取りの薄い表示の判定用)。
    /// 持ち主が無いときは Owner 0、OwnerInThisProcess false。持ち主の窓のプロセスを調べられないときは、Owner はそのままで OwnerInThisProcess false
    /// (印は付かない側に倒れる)。
    /// </summary>
    public static ClipboardStamp ReadClipboardStamp()
    {
        var sequence = NativeMethods.GetClipboardSequenceNumber();
        var owner = NativeMethods.GetClipboardOwner();
        var inThisProcess = false;
        if (owner != IntPtr.Zero)
        {
            NativeMethods.GetWindowThreadProcessId(owner, out var processId);
            inThisProcess = processId == (uint)Environment.ProcessId;
        }

        return new ClipboardStamp(sequence, owner, inThisProcess, ClipboardHasShellItems());
    }

    private static uint ShellIdListFormat => s_shellIdListFormat != 0
        ? s_shellIdListFormat
        : s_shellIdListFormat = NativeMethods.RegisterClipboardFormat("Shell IDList Array");

    private static uint s_shellIdListFormat;

    /// <summary>verb の実行の結果 (取りやめを失敗と分けるため。最終レビュー B の FB6)。</summary>
    private enum VerbOutcome
    {
        Done,
        Cancelled,
        Failed,
    }

    private VerbOutcome InvokeVerbOnItems(IntPtr hwnd, string[] names, string verb)
    {
        var redacted = Describe(names);
        var items = new List<ShellItem>(names.Length);
        ShellContextMenu? fallbackOwner = null;
        IDisposable? fallbackKeepAlive = null;
        IContextMenu? menu = null;
        try
        {
            try
            {
                foreach (var name in names)
                {
                    items.Add(new ShellItem(name));
                }

                menu = CreateItemsMenu(hwnd, items, out fallbackOwner, out fallbackKeepAlive);
            }
            catch (Exception ex) when (IsExpectedFailure(ex))
            {
                _log.Warn(Module, $"{verb} のメニューを作れませんでした: {redacted} ({Summarize(ex)})");
                return VerbOutcome.Failed;
            }

            return InvokeStringVerb(hwnd, menu, verb, redacted);
        }
        finally
        {
            if (menu is not null && fallbackOwner is null)
            {
                Marshal.ReleaseComObject(menu);
            }

            fallbackOwner?.Dispose();
            fallbackKeepAlive?.Dispose();
            foreach (var i in items)
            {
                i.Dispose();
            }
        }
    }

    /// <summary>右クリックと同じフラグでメニューを組み (表示はしない)、文字列の verb で実行する。copy / cut のあとはクリップボードを書き出す。</summary>
    private VerbOutcome InvokeStringVerb(IntPtr hwnd, IContextMenu menu, string verb, string redactedTarget)
    {
        var hmenu = IntPtr.Zero;
        var verbA = IntPtr.Zero;
        var verbW = IntPtr.Zero;
        var pInfo = IntPtr.Zero;
        try
        {
            // 確保はすべて try の中 (途中で投げても、確保できた分は finally で返す)。
            hmenu = NativeMethods.CreatePopupMenu();
            if (hmenu == IntPtr.Zero)
            {
                _log.Warn(Module, $"メニューを作れませんでした (Win32 {Marshal.GetLastPInvokeError()})");
                return VerbOutcome.Failed;
            }

            verbA = Marshal.StringToCoTaskMemAnsi(verb);
            verbW = Marshal.StringToCoTaskMemUni(verb);
            var info = new NativeMethods.CMINVOKECOMMANDINFOEX
            {
                cbSize = (uint)Marshal.SizeOf<NativeMethods.CMINVOKECOMMANDINFOEX>(),
                fMask = NativeMethods.CMIC_MASK_UNICODE,
                hwnd = hwnd,
                lpVerb = verbA,
                lpVerbW = verbW,
                nShow = NativeMethods.SW_SHOWNORMAL,
            };
            pInfo = Marshal.AllocCoTaskMem((int)info.cbSize);

            // 文字列の verb でも先にメニューを組む (拡張・既定のメニューには QueryContextMenu の前の InvokeCommand を受けないものがある)。
            var qhr = menu.QueryContextMenu(new HMENU(hmenu), 0, FirstShellId, LastShellId, CMF.CMF_NORMAL | CMF.CMF_EXPLORE);
            if (qhr.Failed)
            {
                _log.Warn(Module, $"{verb} のメニューを組めませんでした: {redactedTarget} (HRESULT 0x{(uint)(int)qhr:X8})");
            }

            Marshal.StructureToPtr(info, pInfo, fDeleteOld: false);
            var hr = menu.InvokeCommand(pInfo);
            if (hr.Failed)
            {
                if ((int)hr != HResultCancelled)
                {
                    _log.Warn(Module, $"{verb} を実行できませんでした: {redactedTarget} (HRESULT 0x{(uint)(int)hr:X8})");
                }

                return (int)hr == HResultCancelled ? VerbOutcome.Cancelled : VerbOutcome.Failed;
            }
        }
        catch (Exception ex) when (IsExpectedFailure(ex))
        {
            if (ex.HResult != HResultCancelled)
            {
                _log.Warn(Module, $"{verb} を実行できませんでした: {redactedTarget} ({Summarize(ex)})");
            }

            return ex.HResult == HResultCancelled ? VerbOutcome.Cancelled : VerbOutcome.Failed;
        }
        finally
        {
            // FreeCoTaskMem は IntPtr.Zero を受け付ける (何もしない)。
            Marshal.FreeCoTaskMem(pInfo);
            Marshal.FreeCoTaskMem(verbA);
            Marshal.FreeCoTaskMem(verbW);
            if (hmenu != IntPtr.Zero)
            {
                NativeMethods.DestroyMenu(hmenu);
            }
        }

        if (verb is "copy" or "cut")
        {
            FlushOwnClipboard(verb);
        }

        return VerbOutcome.Done;
    }

    /// <summary>
    /// このスレッドがクリップボードの持ち主なら <c>OleFlushClipboard</c> で中身を書き出す (データをこのプロセスから切り離す。
    /// プロセスが終わっても、他のアプリの貼り付けがこのプロセスを待たない)。持ち主でなければ (verb がクリップボードに置かなかった) 記録だけ。
    /// </summary>
    private void FlushOwnClipboard(string verb)
    {
        if (!ShellVerbThread.OwnsClipboard())
        {
            _log.Warn(Module, $"{verb} のあと、クリップボードにこのアプリのデータがありません");
            return;
        }

        var (hr, attempts) = ClipboardFlush.Run(NativeMethods.OleFlushClipboard, ClipboardFlush.PumpingWait);
        if (hr < 0)
        {
            _log.Warn(Module, $"クリップボードを書き出せませんでした (HRESULT 0x{(uint)hr:X8})");
        }
        else if (attempts > 1)
        {
            _log.Info(Module, $"クリップボードの書き出しは {attempts} 回目で通りました");
        }
    }

    private static void Validate(IntPtr hwnd, IReadOnlyList<CustomMenuItem> prepend)
    {
        if (hwnd == IntPtr.Zero)
        {
            throw new ArgumentException("所有ウインドウのハンドルが必要です。", nameof(hwnd));
        }

        if (CountLeaves(prepend) > MaxCustomItems)
        {
            throw new ArgumentException($"先頭に足せる項目は {MaxCustomItems} 個までです。", nameof(prepend));
        }

        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
        {
            throw new InvalidOperationException("右クリックメニューは UI (STA) スレッドから出すこと。");
        }
    }

    /// <summary>
    /// 選択項目の <c>IContextMenu</c> を作る。全項目が同じ親を持つなら、エクスプローラーと同じく親フォルダーの
    /// <c>IShellFolder::GetUIObjectOf</c> で作る。親が無い / ばらばらのときだけ Vanara の <see cref="ShellContextMenu.CreateFromItems"/>
    /// (<c>SHCreateDefaultContextMenuEx</c>) に落とす (その場合 <paramref name="owner"/> と <paramref name="keepAlive"/> を呼び出し側が破棄する)。
    /// </summary>
    private static IContextMenu CreateItemsMenu(
        IntPtr hwnd,
        List<ShellItem> items,
        out ShellContextMenu? owner,
        out IDisposable? keepAlive)
    {
        owner = null;
        keepAlive = null;

        // ShellItem.Parent は呼ぶたびに新しい ShellFolder を返すので、ここで破棄してよい。
        using var parent = items[0].Parent;
        if (parent is not null && items.All(parent.IsChild))
        {
            return parent.GetChildrenUIObjects<IContextMenu>(new HWND(hwnd), items.ToArray());
        }

        owner = ShellContextMenu.CreateFromItems(items, out var alive);
        keepAlive = alive;
        return owner.ComInterface;
    }

    private void Show(
        IntPtr hwnd,
        System.Drawing.Point screenPt,
        IContextMenu menu,
        IReadOnlyList<CustomMenuItem> prepend,
        string? directory,
        string redactedTarget)
    {
        var hmenu = NativeMethods.CreatePopupMenu();
        if (hmenu == IntPtr.Zero)
        {
            _log.Warn(Module, $"メニューを作れませんでした (Win32 {Marshal.GetLastPInvokeError()})");
            return;
        }

        try
        {
            // 自分の項目は ID 1 から振る (サブメニューの中の項目も通し番号)。サブメニューの HMENU は親の DestroyMenu で一緒に消える。
            var actions = new List<Action>();
            AppendCustom(hmenu, prepend, actions);

            if (prepend.Count > 0)
            {
                NativeMethods.AppendMenu(hmenu, NativeMethods.MF_SEPARATOR, UIntPtr.Zero, null);
            }

            var shift = NativeMethods.IsKeyDown(NativeMethods.VK_SHIFT);
            var flags = CMF.CMF_NORMAL | CMF.CMF_EXPLORE;
            if (shift)
            {
                flags |= CMF.CMF_EXTENDEDVERBS;
            }

            if (RenameRequested is not null)
            {
                flags |= CMF.CMF_CANRENAME;
            }

            var hr = menu.QueryContextMenu(new HMENU(hmenu), (uint)(prepend.Count > 0 ? prepend.Count + 1 : 0), FirstShellId, LastShellId, flags);
            if (hr.Failed)
            {
                // シェルの項目が出せなくても、自分の項目だけは出す。
                _log.Warn(Module, $"シェルの項目を取得できませんでした: {redactedTarget} (HRESULT 0x{(uint)(int)hr:X8})");
                if (prepend.Count == 0)
                {
                    return;
                }
            }

            var cmd = Track(hwnd, hmenu, screenPt, menu);
            if (cmd <= 0)
            {
                return;
            }

            if (cmd <= actions.Count)
            {
                actions[cmd - 1]();
                return;
            }

            if (cmd >= FirstShellId)
            {
                var offset = (int)(cmd - FirstShellId);
                var verb = GetVerb(menu, offset);
                RunChosen(verb, () => InvokeShellCommand(hwnd, screenPt, menu, offset, verb, directory, redactedTarget));
            }
        }
        finally
        {
            NativeMethods.DestroyMenu(hmenu);
        }
    }

    /// <summary>
    /// 選ばれたシェルの項目を振り分ける (自前へ回す・止める・シェルに実行させる) 1 か所。<paramref name="invokeShell"/> はシェルに実行させる処理
    /// (製品では <c>InvokeCommand</c>)。振り分けたあと、止めなかったときだけ <see cref="CommandInvoked"/> を呼ぶ。
    /// </summary>
    private void RunChosen(string? verb, Action invokeShell)
    {
        if (!Dispatch(verb, invokeShell))
        {
            return;
        }

        try
        {
            CommandInvoked?.Invoke(verb);
        }
#pragma warning disable CA1031 // 呼び出し側の後始末の失敗でメニューの後始末を止めない。
        catch (Exception ex)
        {
            _log.Warn(Module, $"メニューの実行後の処理に失敗しました ({ex.GetType().Name})");
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// 自前へ回す項目 (名前の変更・削除・新規作成 ▸ フォルダー) はその口を呼ぶ。それ以外は <see cref="CommandInvoking"/> に聞いてから
    /// <paramref name="invokeShell"/> を呼ぶ。止めた (<see cref="CommandInvoking"/> が false) ときだけ false。
    /// </summary>
    private bool Dispatch(string? verb, Action invokeShell)
    {
        if (string.Equals(verb, "rename", StringComparison.OrdinalIgnoreCase) && RenameRequested is { } rename)
        {
            rename();
            return true;
        }

        if (string.Equals(verb, "delete", StringComparison.OrdinalIgnoreCase) && DeleteRequested is { } delete)
        {
            delete(NativeMethods.IsKeyDown(NativeMethods.VK_SHIFT));
            return true;
        }

        if (string.Equals(verb, NewFolderVerb, StringComparison.OrdinalIgnoreCase) && NewFolderRequested is { } newFolder)
        {
            newFolder();
            return true;
        }

        if (CommandInvoking is { } invoking)
        {
            bool go;
            try
            {
                go = invoking(verb);
            }
#pragma warning disable CA1031 // 呼び出し側 (履歴の印) の失敗で、利用者が選んだ項目を黙って捨てない。記録して実行する。
            catch (Exception ex)
            {
                // 印を入れそこねた (大事な出来事) ので ERROR で書く (通しのレビュー W2)。動きは変えない (シェルに実行させる)
                _log.Error(Module, $"メニューの実行前の処理 (元に戻すの印) に失敗しました ({ex.GetType().Name})");
                go = true;
            }
#pragma warning restore CA1031
            if (!go)
            {
                return false;
            }
        }

        invokeShell();
        return true;
    }

    /// <summary>
    /// 確認用ハーネスとテストだけが呼ぶ: メニューを出さずに、シェルの項目 (verb <paramref name="verb"/>) が選ばれたときと同じ振り分けを通す
    /// (<paramref name="invokeShell"/> は <c>InvokeCommand</c> の代わり。数えるだけにする)。製品のコードは呼ばない。
    /// </summary>
    internal void ChooseShellItemForHarness(string? verb, Action invokeShell) => RunChosen(verb, invokeShell);

    /// <summary>自分の項目を <paramref name="hmenu"/> に足す (表示はしない。単体テストが作ったメニューの印を読む)。</summary>
    internal static void AppendCustom(IntPtr hmenu, IReadOnlyList<CustomMenuItem> items, List<Action> actions)
    {
        foreach (var item in items)
        {
            if (item.IsSeparator)
            {
                NativeMethods.AppendMenu(hmenu, NativeMethods.MF_SEPARATOR, UIntPtr.Zero, null);
                continue;
            }

            var text = (item.Text ?? string.Empty).Replace("&", "&&", StringComparison.Ordinal);
            if (item.Children is { } children)
            {
                var sub = NativeMethods.CreatePopupMenu();
                if (sub == IntPtr.Zero)
                {
                    continue;
                }
                AppendCustom(sub, children, actions);
                // 無効の親の行 (「PC」での「グループ化」など) は灰色にして開けなくする
                NativeMethods.AppendMenu(hmenu, NativeMethods.MF_POPUP | (item.Enabled ? 0 : NativeMethods.MF_GRAYED), (UIntPtr)(ulong)sub, text);
                continue;
            }

            actions.Add(item.Invoke);
            var id = (uint)actions.Count;
            NativeMethods.AppendMenu(hmenu, NativeMethods.MF_STRING | (item.Enabled ? 0 : NativeMethods.MF_GRAYED), (UIntPtr)id, text);
            if (item.Checked)
            {
                if (item.CheckKind == MenuCheckKind.Check)
                {
                    // オン / オフの行: チェックの印 (丸印にしない。0.2.4 設計 4.3「チェック付き」)
                    NativeMethods.CheckMenuItem(hmenu, id, NativeMethods.MF_BYCOMMAND | NativeMethods.MF_CHECKED);
                }
                else
                {
                    NativeMethods.CheckMenuRadioItem(hmenu, id, id, id, NativeMethods.MF_BYCOMMAND);
                }
            }
        }
    }

    private static int CountLeaves(IReadOnlyList<CustomMenuItem> items) =>
        items.Sum(i => i.IsSeparator ? 0 : i.Children is { } c ? CountLeaves(c) : 1);

    /// <summary>表示の間だけ <paramref name="hwnd"/> をサブクラス化してメニューのメッセージをシェルへ渡し、選ばれた ID を返す (0 = 取り消し)。</summary>
    private int Track(IntPtr hwnd, IntPtr hmenu, System.Drawing.Point screenPt, IContextMenu menu)
    {
        var menu2 = menu as IContextMenu2;
        var menu3 = menu as IContextMenu3;

        NativeMethods.SubclassProc proc = (h, msg, wParam, lParam, _, _) =>
        {
            if (msg is NativeMethods.WM_INITMENUPOPUP or NativeMethods.WM_DRAWITEM or NativeMethods.WM_MEASUREITEM or NativeMethods.WM_MENUCHAR)
            {
                try
                {
                    if (menu3 is not null && menu3.HandleMenuMsg2(msg, wParam, lParam, out var result).Succeeded)
                    {
                        return result;
                    }

                    if (menu2 is not null && msg != NativeMethods.WM_MENUCHAR && menu2.HandleMenuMsg(msg, wParam, lParam).Succeeded)
                    {
                        return IntPtr.Zero;
                    }
                }
#pragma warning disable CA1031 // ウインドウプロシージャの中: 例外がネイティブ境界を越えるとプロセスが落ちるため、すべて握る。
                catch (Exception)
                {
                    // 拡張の描画失敗でメニュー全体を落とさない。既定の処理に任せる。
                }
#pragma warning restore CA1031
            }

            return NativeMethods.DefSubclassProc(h, msg, wParam, lParam);
        };

        var subclassed = NativeMethods.SetWindowSubclass(hwnd, proc, UIntPtr.Zero, UIntPtr.Zero);
        if (!subclassed)
        {
            _log.Warn(Module, $"メニューのメッセージ転送を設定できませんでした (Win32 {Marshal.GetLastPInvokeError()})。サブメニューが空になることがあります。");
        }

        try
        {
            // シェルの要件: 所有ウインドウを前面にしてから出す (外側のクリックで閉じるように)。
            NativeMethods.SetForegroundWindow(hwnd);
            return NativeMethods.TrackPopupMenuEx(
                hmenu,
                NativeMethods.TPM_RETURNCMD | NativeMethods.TPM_RIGHTBUTTON,
                screenPt.X,
                screenPt.Y,
                hwnd,
                IntPtr.Zero);
        }
        finally
        {
            if (subclassed)
            {
                NativeMethods.RemoveWindowSubclass(hwnd, proc, UIntPtr.Zero);
            }

            GC.KeepAlive(proc);
        }
    }

    /// <summary>選ばれたシェルの項目を、シェルに実行させる (<paramref name="verb"/> はログ用。取れなければ null)。</summary>
    private void InvokeShellCommand(IntPtr hwnd, System.Drawing.Point screenPt, IContextMenu menu, int offset, string? verb, string? directory, string redactedTarget)
    {
        // MAKEINTRESOURCE(offset) を lpVerb と lpVerbW の両方に入れる (エクスプローラーと同じ渡し方)。
        var fMask = NativeMethods.CMIC_MASK_UNICODE | NativeMethods.CMIC_MASK_PTINVOKE | NativeMethods.CMIC_MASK_ASYNCOK;
        if (NativeMethods.IsKeyDown(NativeMethods.VK_SHIFT))
        {
            fMask |= NativeMethods.CMIC_MASK_SHIFT_DOWN;
        }

        if (NativeMethods.IsKeyDown(NativeMethods.VK_CONTROL))
        {
            fMask |= NativeMethods.CMIC_MASK_CONTROL_DOWN;
        }

        var dirW = directory is null ? IntPtr.Zero : Marshal.StringToCoTaskMemUni(directory);
        var info = new NativeMethods.CMINVOKECOMMANDINFOEX
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.CMINVOKECOMMANDINFOEX>(),
            fMask = fMask,
            hwnd = hwnd,
            lpVerb = (IntPtr)offset,
            lpVerbW = (IntPtr)offset,
            lpDirectoryW = dirW,
            nShow = NativeMethods.SW_SHOWNORMAL,
            ptInvokeX = screenPt.X,
            ptInvokeY = screenPt.Y,
        };
        var pInfo = Marshal.AllocCoTaskMem((int)info.cbSize);
        try
        {
            Marshal.StructureToPtr(info, pInfo, fDeleteOld: false);
            var hr = menu.InvokeCommand(pInfo);
            if (hr.Failed && (int)hr != HResultCancelled)
            {
                _log.Warn(Module, $"メニューの項目を実行できませんでした: {verb ?? "(verb なし)"} / {redactedTarget} (HRESULT 0x{(uint)(int)hr:X8})");
            }
        }
        catch (Exception ex) when (IsExpectedFailure(ex))
        {
            if (ex.HResult != HResultCancelled)
            {
                _log.Warn(Module, $"メニューの項目を実行できませんでした: {verb ?? "(verb なし)"} / {redactedTarget} ({Summarize(ex)})");
            }
        }
        finally
        {
            Marshal.FreeCoTaskMem(pInfo);
            if (dirW != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(dirW);
            }
        }
    }

    private static string? GetVerb(IContextMenu menu, int offset)
    {
        try
        {
            return menu.GetCommandString((uint)offset, GCS.GCS_VERBW, out var verb).Succeeded ? verb : null;
        }
        catch (Exception ex) when (IsExpectedFailure(ex))
        {
            return null;
        }
    }

    private static bool IsExpectedFailure(Exception ex) =>
        // ExternalException は COMException・Win32Exception・SEHException (壊れたシェル拡張) をまとめて受ける。
        ex is ExternalException or IOException or UnauthorizedAccessException or InvalidCastException;

    private static string Summarize(Exception ex) => $"{ex.GetType().Name}, HRESULT 0x{ex.HResult:X8}";

    private static string Describe(IReadOnlyList<string> names) =>
        names.Count == 1 ? PathRedactor.Tail(names[0]) : $"{PathRedactor.Tail(names[0])} ほか {names.Count - 1} 件";
}
