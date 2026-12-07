using System.Runtime.InteropServices;
using TndFinder.Core.Logging;
using TndFinder.Core.Paths;
using Vanara.PInvoke;
using Vanara.Windows.Shell;
using static Vanara.PInvoke.Ole32;
using static Vanara.PInvoke.Shell32;
using ComIDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace TndFinder.Shell;

/// <summary>
/// ウインドウ (HWND) を OLE のドロップ先として登録し、ドラッグ中の操作を「ポインターの下のフォルダー」の
/// <b>シェル自身の <c>IDropTarget</c></b> へそのまま転送する。コピー / 移動の既定判定 (同一ドライブ = 移動、Shift / Ctrl)、
/// 右ドラッグのメニュー、進捗・競合のダイアログ、ドロップの説明 (「〜へ移動」) が、エクスプローラーと同じになる。
/// <para>
/// フォルダーのドロップ先: フォルダーの親の <c>IShellFolder::GetUIObjectOf(IID_IDropTarget)</c>
/// (Vanara <see cref="ShellFolder.GetChildrenUIObjects{TInterface}"/>)。エクスプローラーがフォルダー項目の上へのドロップに使うものと同じ。
/// 親が無いとき (デスクトップなど名前空間の根) はフォルダー自身の <c>CreateViewObject(IID_IDropTarget)</c>
/// (<see cref="ShellFolder.GetViewObject{TInterface}"/>、エクスプローラーのビュー背景と同じ)、それも無ければ
/// <c>IShellItem::BindToHandler(BHID_SFUIObject)</c> を使う。
/// </para>
/// <para>
/// ドロップ先の切り替え: <c>DragOver</c> のたびに <c>folderAtPoint</c> でポインターの下のフォルダーを引き、前回と違えば
/// 古いドロップ先に <c>DragLeave</c>、新しいドロップ先に <c>DragEnter</c> してから <c>DragOver</c> を渡す。シェルのドロップ先を作るのは
/// フォルダーが切り替わったときだけ (作れなかったフォルダーも、離れるまで作り直さない)。<c>folderAtPoint</c> が null ならドロップ不可
/// (<c>DROPEFFECT_NONE</c>)。ドラッグイメージは <c>IDropTargetHelper</c> (<c>CLSID_DragDropHelper</c>) で描く。
/// </para>
/// <para>
/// <b>使い方 (Task 17 / 19 / 20 向け)</b>:
/// (1) WPF の UI スレッドで、ウインドウのハンドルができた後 (<c>SourceInitialized</c> 以降) に作る。UI スレッドは WPF が
/// <c>OleInitialize</c> 済みの STA である必要がある。
/// (2) そのウインドウの中の要素はすべて <c>AllowDrop="False"</c> のままにする。WPF は <c>AllowDrop=true</c> の要素が現れたときに
/// 同じ HWND を自分で <c>RegisterDragDrop</c> するため、競合する (WPF のドラッグイベントは来なくなる、または WPF が登録に失敗する)。
/// 既に登録されていた (<c>DRAGDROP_E_ALREADYREGISTERED</c>) ときは、いったん <c>RevokeDragDrop</c> してから登録し直し、その旨を記録する。
/// (3) <c>folderAtPoint</c> は<b>スクリーン座標</b> (物理ピクセル) を受け取り、ポインターの下のドロップ先フォルダー (タブ、ツリー項目、
/// 一覧のフォルダー行、一覧の背景 = 現在のフォルダー) の parsing name を返す。ドロップ先が無ければ null。ドラッグ中は
/// マウスが動くたびに UI スレッドで呼ばれるので、当たり判定だけの軽い処理にする (ファイルシステムに触らない)。
/// (4) ウインドウを閉じる前に <see cref="Dispose"/> する (UI スレッドで)。
/// </para>
/// <para>
/// 失敗 (登録できない、ドロップ先を作れない、シェルのドロップ先が例外 / 失敗を返した) は <see cref="AppLog.Warn"/> に記録し、
/// その位置ではドロップ不可として扱う。UI には出さない (ドロップ後の説明はシェルのダイアログが行う)。
/// </para>
/// <para>
/// <b>リンクの受け口 (Task 20、お気に入りバー)</b>: 省略可能な <c>isLinkSink</c> がその点で true を返す間は、シェルのドロップ先へ
/// 転送しない。データがパス (<c>CF_HDROP</c> か <c>CFSTR_SHELLIDLIST</c>) を持ち、ドラッグ元が <c>DROPEFFECT_LINK</c> を許していれば
/// LINK を返し (コピー・移動は起きない。MOVE を返すとドラッグ元が元のファイルを消しうるので返さない)、Drop ではパスを読んで
/// <see cref="FolderDropped"/> を出す (UI スレッド、Drop の中で同期的に)。パスがフォルダーかどうかは調べない (受け取り側がワーカーで確かめる)。
/// <c>isLinkSink</c> は <c>folderAtPoint</c> より先に聞く。どちらも当たり判定だけの軽い処理にすること。
/// </para>
/// </summary>
[ComVisible(true)]
public sealed class ShellDropTargetHost : IDisposable, IDropTarget
{
    private const string Module = "DragDrop";

    private const int DRAGDROP_E_ALREADYREGISTERED = unchecked((int)0x80040101);

    private readonly IntPtr _hwnd;
    private readonly Func<System.Drawing.Point, string?> _folderAtPoint;
    private readonly AppLog _log;
    private IDropTargetHelper? _helper;

    /// <summary>ドラッグ中のデータオブジェクト。ドラッグ元が同じプロセスのときは RCW を共有するため、解放せず参照を捨てるだけにする。</summary>
    private ComIDataObject? _data;

    /// <summary>いまドロップ先にしているフォルダー (parsing name)。null = ドロップ先なし。</summary>
    private string? _currentFolder;

    /// <summary><see cref="_currentFolder"/> のシェルのドロップ先。作れなかったときは null (<see cref="_currentFolder"/> は残す)。</summary>
    private IDropTarget? _currentTarget;

    /// <summary>現在のドロップ先の失敗を記録済みか。DragOver はマウスが動くたびに来るので、ドロップ先ごとに 1 件だけ記録する。</summary>
    private bool _warnedForCurrent;

    /// <summary>
    /// 最後の DragEnter / DragOver のキーの状態。Drop の時点ではボタンが離れているため、Drop の中で暗黙にドロップ先を切り替えるときの
    /// DragEnter にはこちらを渡す (右ドラッグの <c>MK_RBUTTON</c> を新しいドロップ先へ伝える)。
    /// </summary>
    private MouseButtonState _lastKeyState;

    /// <summary>最後に返した効果。Drop の前にドラッグイメージを消すとき (<c>IDropTargetHelper.Drop</c>) に渡す。</summary>
    private DROPEFFECT _lastEffect;

    private bool _disposed;

    /// <summary>リンクの受け口の判定 (null = 受け口なし)。</summary>
    private readonly Func<System.Drawing.Point, bool>? _isLinkSink;

    /// <summary>いまポインターがリンクの受け口の上にあるか。</summary>
    private bool _overLinkSink;

    /// <summary>ドラッグ中のデータがパスを持つか (DragEnter で 1 回だけ調べる。受け口が無ければ調べない)。</summary>
    private bool _dataHasPaths;

    public ShellDropTargetHost(IntPtr hwnd, Func<System.Drawing.Point, string?> folderAtPoint, AppLog log,
        Func<System.Drawing.Point, bool>? isLinkSink = null)
    {
        if (hwnd == IntPtr.Zero)
        {
            throw new ArgumentException("ウインドウのハンドルが必要です。", nameof(hwnd));
        }

        _folderAtPoint = folderAtPoint ?? throw new ArgumentNullException(nameof(folderAtPoint));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _isLinkSink = isLinkSink;
        _hwnd = hwnd;

        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
        {
            throw new InvalidOperationException("ドロップ先は UI (STA) スレッドで登録すること。");
        }

        _helper = CreateHelper();
        IsRegistered = Register();
    }

    /// <summary>
    /// テストだけが使う: ウインドウを登録しない (<c>RegisterDragDrop</c> を呼ばない)・ドラッグイメージの表示役を作らない形で作る。
    /// <see cref="IDropTarget"/> の 4 つの呼び出しを、テストが直接呼ぶため。シェルのドロップ先は <see cref="TargetOverrideForTest"/> で差し替える。
    /// </summary>
    internal ShellDropTargetHost(Func<System.Drawing.Point, string?> folderAtPoint, AppLog log, Func<System.Drawing.Point, bool>? isLinkSink)
    {
        _folderAtPoint = folderAtPoint ?? throw new ArgumentNullException(nameof(folderAtPoint));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _isLinkSink = isLinkSink;
        _hwnd = IntPtr.Zero;
    }

    /// <summary>
    /// テストだけが設定する (インスタンスごと。既定 null): フォルダーのシェルのドロップ先を作る代わりに呼ぶ (引数はフォルダー)。
    /// 返したドロップ先へ、DragEnter / DragOver / Drop がそのまま渡る (<c>Forward</c>)。製品のコードは設定しない。
    /// </summary>
    internal Func<string, IDropTarget?>? TargetOverrideForTest { get; set; }

    /// <summary>テストだけが設定する: ドラッグイメージの表示役の作り物 (呼ばれた順を控える)。製品のコードは設定しない。</summary>
    internal IDropTargetHelper? HelperForTest { set => _helper = value; }

    /// <summary>テストだけが設定する: ドラッグの絵の窓へ描き直しの合図を送る代わりに呼ぶ (引数は窓)。製品のコードは設定しない。</summary>
    internal Action<IntPtr>? UpdateDragWindowForTest { get; set; }

    /// <summary>HWND をドロップ先として登録できたか。false のときはドロップを受け付けない (理由はログ)。</summary>
    public bool IsRegistered { get; private set; }

    /// <summary>リンクの受け口へ落とされた (パスは 1 つ以上。フォルダーかどうかは未確認)。UI スレッドで、Drop の中から呼ぶ。</summary>
    public event Action<IReadOnlyList<string>>? FolderDropped;

    /// <summary>
    /// シェルのドロップ先へ Drop を渡し終えた (引数はドロップ先フォルダーの parsing name)。UI スレッドで、Drop の中から呼ぶ。
    /// シェルはコピー / 移動を非同期に続けることがあるので、ここで終わったとは限らない (受け取り側は今と少し後の 2 回読み直す)。
    /// 効果が NONE でも出す (最適化された移動は NONE を返すことがある)。受け取り側の例外は記録して捨てる (Drop の結果は変えない)。
    /// </summary>
    public event Action<string>? DroppedOnFolder;

    /// <summary>
    /// シェルのドロップ先へ Drop を渡す直前に呼ぶ (引数はドロップ先フォルダーの parsing name)。UI スレッド (登録したスレッド。OLE は
    /// <c>IDropTarget</c> の呼び出しをそのスレッドへ届ける) で、Drop の中から同期に呼ぶ。リンクの受け口へのドロップと、ドロップ先を作れなかった
    /// フォルダーでは呼ばない (シェルへ渡さないため)。「元に戻す」(0.3.0) の印を、シェルが動き出す前に履歴へ入れるため (設計書 5.4)。
    /// 受け取り側の例外は記録して捨てる (ドロップは続ける)。
    /// </summary>
    public Action<string>? Dropping { get; set; }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (IsRegistered)
        {
            var hr = RevokeDragDrop(new HWND(_hwnd));
            if (hr.Failed)
            {
                _log.Warn(Module, $"ドロップ先の登録を解除できませんでした (HRESULT 0x{(uint)(int)hr:X8})");
            }

            IsRegistered = false;
        }

        ReleaseTarget();
        _data = null;
        if (_helper is not null && Marshal.IsComObject(_helper))
        {
            Marshal.ReleaseComObject(_helper);
        }

        _helper = null;
    }

    // 4 つのコールバックはすべて最上位で例外を握る。内側 (Forward など) で受けきれなかった例外 (Vanara やシェル拡張の
    // InvalidOperationException など) が CCW へ抜けると、失敗の HRESULT になる一方で pdwEffect が呼び出し元の値のまま残り、
    // ドロップできない所で「コピー」のカーソルが出る。握ったときは DROPEFFECT_NONE + S_OK を返し、記録はパスを含めない。

    HRESULT IDropTarget.DragEnter(ComIDataObject pDataObj, MouseButtonState grfKeyState, POINT pt, ref DROPEFFECT pdwEffect)
    {
        try
        {
            var allowed = pdwEffect;
            _data = pDataObj;
            _warnedDragWindow = false;
            _lastKeyState = grfKeyState;
            ReleaseTarget();
            _dataHasPaths = _isLinkSink is not null && SafeHasPaths(pDataObj);

            DROPEFFECT effect;
            _overLinkSink = IsLinkSink(pt);
            if (_overLinkSink)
            {
                effect = LinkEffect(allowed);
            }
            else
            {
                var folder = FolderAt(pt);
                if (folder is not null)
                {
                    SwitchTo(folder);
                }

                effect = Enter(grfKeyState, pt, allowed);
            }
            pdwEffect = effect;
            _lastEffect = effect;
            HelperCall(h => h.DragEnter(new HWND(_hwnd), pDataObj, in pt, effect));
            return HRESULT.S_OK;
        }
#pragma warning disable CA1031 // OLE のコールバックの最上位: 例外をネイティブへ返さず、ドロップ不可として扱う。
        catch (Exception ex)
        {
            pdwEffect = DROPEFFECT.DROPEFFECT_NONE;
            _lastEffect = DROPEFFECT.DROPEFFECT_NONE;
            WarnUnexpected("DragEnter", ex);
            return HRESULT.S_OK;
        }
#pragma warning restore CA1031
    }

    HRESULT IDropTarget.DragOver(MouseButtonState grfKeyState, POINT pt, ref DROPEFFECT pdwEffect)
    {
        try
        {
            var allowed = pdwEffect;
            _lastKeyState = grfKeyState;
            DROPEFFECT effect;
            if (IsLinkSink(pt))
            {
                var entered = !_overLinkSink;
                if (entered)
                {
                    // シェルのドロップ先から受け口へ入った: 前のドロップ先には DragLeave
                    LeaveTarget();
                    _overLinkSink = true;
                }

                effect = LinkEffect(allowed);
                pdwEffect = effect;
                _lastEffect = effect;
                HelperCall(h => h.DragOver(in pt, effect));
                if (entered)
                {
                    UpdateDragWindow();
                }
                return HRESULT.S_OK;
            }

            // 受け口から出た: _currentFolder は null なので、下でポインターの下のフォルダーへ入り直す
            _overLinkSink = false;
            var folder = FolderAt(pt);
            var switched = !SameFolder(folder, _currentFolder);
            if (switched)
            {
                LeaveTarget();
                if (folder is not null)
                {
                    SwitchTo(folder);
                }

                effect = Enter(grfKeyState, pt, allowed);
            }
            else
            {
                effect = Forward("DragOver", allowed, (IDropTarget t, ref DROPEFFECT e) => t.DragOver(grfKeyState, pt, ref e));
            }

            pdwEffect = effect;
            _lastEffect = effect;
            HelperCall(h => h.DragOver(in pt, effect));
            if (switched)
            {
                UpdateDragWindow();
            }
            return HRESULT.S_OK;
        }
#pragma warning disable CA1031 // OLE のコールバックの最上位: 例外をネイティブへ返さず、ドロップ不可として扱う。
        catch (Exception ex)
        {
            pdwEffect = DROPEFFECT.DROPEFFECT_NONE;
            _lastEffect = DROPEFFECT.DROPEFFECT_NONE;
            WarnUnexpected("DragOver", ex);
            return HRESULT.S_OK;
        }
#pragma warning restore CA1031
    }

    HRESULT IDropTarget.DragLeave()
    {
        try
        {
            LeaveTarget();
            HelperCall(h => h.DragLeave());
            return HRESULT.S_OK;
        }
#pragma warning disable CA1031 // OLE のコールバックの最上位: 例外をネイティブへ返さない。
        catch (Exception ex)
        {
            WarnUnexpected("DragLeave", ex);
            return HRESULT.S_OK;
        }
#pragma warning restore CA1031
        finally
        {
            _data = null;
            _overLinkSink = false;
            _dataHasPaths = false;
        }
    }

    HRESULT IDropTarget.Drop(ComIDataObject pDataObj, MouseButtonState grfKeyState, POINT pt, ref DROPEFFECT pdwEffect)
    {
        try
        {
            var allowed = pdwEffect;
            _data = pDataObj;

            // ドラッグイメージはシェルへ渡す前に消す (右ドラッグのメニューや競合のダイアログの上にイメージが残らないように)。
            var lastEffect = _lastEffect;
            HelperCall(h => h.Drop(pDataObj, in pt, lastEffect));

            if (IsLinkSink(pt))
            {
                LeaveTarget();
                pdwEffect = DropOnLinkSink(pDataObj, allowed);
                return HRESULT.S_OK;
            }

            // 直前の DragOver と位置が違うことがある (DragOver を挟まずに離した)。そのときは先に切り替える。
            // Drop の grfKeyState ではボタンが離れているので、新しいドロップ先の DragEnter には最後の DragOver のキーの状態を渡す。
            var folder = FolderAt(pt);
            if (!SameFolder(folder, _currentFolder))
            {
                LeaveTarget();
                if (folder is not null)
                {
                    SwitchTo(folder);
                    _ = Enter(_lastKeyState, pt, allowed);
                }
            }

            // 右ドラッグのメニュー・コピー / 移動・進捗はシェルのドロップ先が行う (メニューはこの中でモーダルに出る)。
            var dropFolder = _currentTarget is null ? null : _currentFolder;
            if (dropFolder is not null)
            {
                // シェルへ渡す直前 (「元に戻す」の印。Drop は同期なので、シェルが動き出す前に入る)
                NotifyDropping(dropFolder);
            }
            pdwEffect = Forward("Drop", allowed, (IDropTarget t, ref DROPEFFECT e) => t.Drop(pDataObj, grfKeyState, pt, ref e));
            if (dropFolder is not null)
            {
                NotifyDropped(dropFolder);
            }
            return HRESULT.S_OK;
        }
#pragma warning disable CA1031 // OLE のコールバックの最上位: 例外をネイティブへ返さず、ドロップしなかったものとして扱う。
        catch (Exception ex)
        {
            pdwEffect = DROPEFFECT.DROPEFFECT_NONE;
            WarnUnexpected("Drop", ex);
            return HRESULT.S_OK;
        }
#pragma warning restore CA1031
        finally
        {
            // Drop の後は DragLeave を呼ばない (OLE の約束)。参照だけ捨てる。
            ReleaseTarget();
            _data = null;
            _lastEffect = DROPEFFECT.DROPEFFECT_NONE;
            _overLinkSink = false;
            _dataHasPaths = false;
        }
    }

    // ---- リンクの受け口 ----

    private bool IsLinkSink(POINT pt)
    {
        if (_isLinkSink is null)
        {
            return false;
        }

        try
        {
            return _isLinkSink(new System.Drawing.Point(pt.X, pt.Y));
        }
#pragma warning disable CA1031 // OLE のコールバックの中: 例外をネイティブへ返さず、受け口ではないものとして扱う。
        catch (Exception ex)
        {
            _log.Warn(Module, $"リンクの受け口を判定できませんでした ({ex.GetType().Name})");
            return false;
        }
#pragma warning restore CA1031
    }

    /// <summary>受け口の上での効果: データがパスを持ち、ドラッグ元が LINK を許すときだけ LINK (ほかは NONE)。</summary>
    private DROPEFFECT LinkEffect(DROPEFFECT allowed) =>
        _dataHasPaths && (allowed & DROPEFFECT.DROPEFFECT_LINK) != 0 ? DROPEFFECT.DROPEFFECT_LINK : DROPEFFECT.DROPEFFECT_NONE;

    private DROPEFFECT DropOnLinkSink(ComIDataObject data, DROPEFFECT allowed)
    {
        _dataHasPaths = SafeHasPaths(data);
        if (LinkEffect(allowed) == DROPEFFECT.DROPEFFECT_NONE)
        {
            return DROPEFFECT.DROPEFFECT_NONE;
        }

        var paths = ShellDropData.ReadPaths(data);
        if (paths.Count == 0)
        {
            _log.Info(Module, "受け口へのドロップにファイルシステムのパスがありませんでした。");
            return DROPEFFECT.DROPEFFECT_NONE;
        }

        // 受け取り側の例外は Drop の最上位の catch が受ける (NONE を返す)
        FolderDropped?.Invoke(paths);
        return DROPEFFECT.DROPEFFECT_LINK;
    }

    private void NotifyDropping(string folder)
    {
        try
        {
            Dropping?.Invoke(folder);
        }
#pragma warning disable CA1031 // 受け取り側 (履歴の印) の失敗で、利用者のドロップを止めない。
        catch (Exception ex)
        {
            // 印を入れそこねた (大事な出来事) ので ERROR で書く (通しのレビュー W2)。動きは変えない (ドロップは続ける)
            _log.Error(Module, $"ドロップの前の処理 (元に戻すの印) に失敗しました ({ex.GetType().Name})");
        }
#pragma warning restore CA1031
    }

    private void NotifyDropped(string folder)
    {
        try
        {
            DroppedOnFolder?.Invoke(folder);
        }
#pragma warning disable CA1031 // 受け取り側 (読み直しの依頼) の失敗で Drop の結果を変えない。
        catch (Exception ex)
        {
            _log.Warn(Module, $"ドロップの後の処理に失敗しました ({ex.GetType().Name})");
        }
#pragma warning restore CA1031
    }

    private bool SafeHasPaths(ComIDataObject data)
    {
        try
        {
            return ShellDropData.HasPaths(data);
        }
#pragma warning disable CA1031 // ドラッグ元のデータオブジェクトの例外をネイティブへ返さない。
        catch (Exception ex)
        {
            _log.Warn(Module, $"ドロップのデータの形式を調べられませんでした ({ex.GetType().Name})");
            return false;
        }
#pragma warning restore CA1031
    }

    private void WarnUnexpected(string what, Exception ex)
    {
        try
        {
            _log.Warn(Module, $"ドロップの {what} で想定外の例外が出ました。ドロップ不可として続けます ({ShellDragSource.Summarize(ex)})");
        }
#pragma warning disable CA1031 // ログの失敗で OLE のコールバックを落とさない。
        catch (Exception)
        {
        }
#pragma warning restore CA1031
    }

    private bool Register()
    {
        var hr = RegisterDragDrop(new HWND(_hwnd), this);
        if ((int)hr == DRAGDROP_E_ALREADYREGISTERED)
        {
            // WPF の HwndSource は AllowDrop の有無にかかわらず、作った時点で自分の OLE ドロップ先を登録する (Task 17 の実起動で毎回この経路)。
            // 取り上げて登録し直す。異常ではないので INFO。
            _log.Info(Module, "WPF が登録していたドロップ先を、TND Finder のドロップ先に置き換えます。");
            RevokeDragDrop(new HWND(_hwnd));
            hr = RegisterDragDrop(new HWND(_hwnd), this);
        }

        if (hr.Failed)
        {
            _log.Warn(Module, $"ドロップ先を登録できませんでした。このウインドウへのドロップは受け付けません (HRESULT 0x{(uint)(int)hr:X8})");
            return false;
        }

        return true;
    }

    private IDropTargetHelper? CreateHelper()
    {
        object? obj = null;
        try
        {
            var type = Type.GetTypeFromCLSID(ShellDragSource.ClsidDragDropHelper, throwOnError: false);
            obj = type is null ? null : Activator.CreateInstance(type);
            if (obj is IDropTargetHelper helper)
            {
                obj = null;
                return helper;
            }
        }
        catch (Exception ex) when (ShellDragSource.IsExpectedFailure(ex))
        {
            _log.Warn(Module, $"ドラッグイメージの表示役を作れませんでした。イメージ無しで続けます ({ShellDragSource.Summarize(ex)})");
        }
        finally
        {
            if (obj is not null && Marshal.IsComObject(obj))
            {
                Marshal.ReleaseComObject(obj);
            }
        }

        return null;
    }

    /// <summary>ポインターの下のフォルダー。呼び出し側の当たり判定が投げてもドロップ不可として続ける。</summary>
    private string? FolderAt(POINT pt)
    {
        try
        {
            var folder = _folderAtPoint(new System.Drawing.Point(pt.X, pt.Y));
            return string.IsNullOrEmpty(folder) ? null : folder;
        }
#pragma warning disable CA1031 // OLE のコールバックの中: 例外をネイティブへ返さず、ドロップ不可として扱う。
        catch (Exception ex)
        {
            _log.Warn(Module, $"ポインターの下のフォルダーを判定できませんでした ({ex.GetType().Name})");
            return null;
        }
#pragma warning restore CA1031
    }

    /// <summary><paramref name="folder"/> を現在のドロップ先フォルダーにし、そのシェルのドロップ先を作る (作れなければ null のまま)。</summary>
    private void SwitchTo(string folder)
    {
        _currentFolder = folder;
        _currentTarget = TargetOverrideForTest is { } stand ? stand(folder) : CreateFolderDropTarget(folder);
        _warnedForCurrent = false;
    }

    /// <summary>現在のドロップ先に <c>DragEnter</c> を渡し、効果を返す。ドロップ先が無ければ <c>DROPEFFECT_NONE</c>。</summary>
    private DROPEFFECT Enter(MouseButtonState keyState, POINT pt, DROPEFFECT allowed)
    {
        var data = _data;
        if (data is null)
        {
            return DROPEFFECT.DROPEFFECT_NONE;
        }

        return Forward("DragEnter", allowed, (IDropTarget t, ref DROPEFFECT e) => t.DragEnter(data, keyState, pt, ref e));
    }

    private delegate HRESULT TargetCall(IDropTarget target, ref DROPEFFECT effect);

    /// <summary>
    /// 現在のシェルのドロップ先へ 1 回転送する。例外・失敗はドロップ不可 + 記録 (DragOver の連続呼び出しで同じ失敗を並べないよう、
    /// ドロップ先ごとに 1 件。Drop の失敗は常に記録する)。
    /// </summary>
    private DROPEFFECT Forward(string what, DROPEFFECT allowed, TargetCall call)
    {
        var target = _currentTarget;
        if (target is null)
        {
            return DROPEFFECT.DROPEFFECT_NONE;
        }

        var effect = allowed;
        try
        {
            var hr = call(target, ref effect);
            if (hr.Failed)
            {
                WarnOnce(what, $"ドロップ先の {what} が失敗しました: {Redacted()} (HRESULT 0x{(uint)(int)hr:X8})");
                return DROPEFFECT.DROPEFFECT_NONE;
            }

            return effect;
        }
#pragma warning disable CA1031 // OLE のコールバックの中: シェル拡張の例外をネイティブへ返さず、ドロップ不可として扱う。
        catch (Exception ex)
        {
            WarnOnce(what, $"ドロップ先の {what} で例外が出ました: {Redacted()} ({ShellDragSource.Summarize(ex)})");
            return DROPEFFECT.DROPEFFECT_NONE;
        }
#pragma warning restore CA1031
    }

    private void WarnOnce(string what, string message)
    {
        if (what == "Drop" || !_warnedForCurrent)
        {
            _warnedForCurrent = true;
            _log.Warn(Module, message);
        }
    }

    /// <summary>現在のドロップ先に <c>DragLeave</c> を渡して解放する (フォルダーが切り替わった / ドラッグが外へ出た)。</summary>
    private void LeaveTarget()
    {
        var target = _currentTarget;
        if (target is not null)
        {
            try
            {
                var hr = target.DragLeave();
                if (hr.Failed)
                {
                    _log.Warn(Module, $"ドロップ先の DragLeave が失敗しました: {Redacted()} (HRESULT 0x{(uint)(int)hr:X8})");
                }
            }
#pragma warning disable CA1031 // OLE のコールバックの中: 例外をネイティブへ返さない。
            catch (Exception ex)
            {
                _log.Warn(Module, $"ドロップ先の DragLeave で例外が出ました: {Redacted()} ({ShellDragSource.Summarize(ex)})");
            }
#pragma warning restore CA1031
        }

        ReleaseTarget();
    }

    /// <summary>現在のドロップ先を (DragLeave を渡さずに) 解放する。</summary>
    private void ReleaseTarget()
    {
        var target = _currentTarget;
        _currentTarget = null;
        _currentFolder = null;
        if (target is not null && Marshal.IsComObject(target))
        {
            try
            {
                Marshal.ReleaseComObject(target);
            }
            catch (InvalidComObjectException)
            {
                // 既に切り離されている。
            }
        }
    }

    /// <summary>
    /// フォルダーのシェルのドロップ先を作る。親の <c>GetUIObjectOf</c> → フォルダー自身の <c>CreateViewObject</c> →
    /// <c>BindToHandler(BHID_SFUIObject)</c> の順に試す (理由はクラスの説明)。作れなければ記録して null。
    /// </summary>
    private IDropTarget? CreateFolderDropTarget(string folder)
    {
        ShellItem? item = null;
        try
        {
            var shellItem = new ShellItem(folder);
            item = shellItem;

            // ShellItem.Parent は呼ぶたびに新しい ShellFolder を返すので、ここで破棄してよい。
            using (var parent = shellItem.Parent)
            {
                if (parent is not null)
                {
                    var t = TryGet(() => parent.GetChildrenUIObjects<IDropTarget>(new HWND(_hwnd), [shellItem]));
                    if (t is not null)
                    {
                        return t;
                    }
                }
            }

            using (var self = new ShellFolder(shellItem))
            {
                var t = TryGet(() => self.GetViewObject<IDropTarget>(new HWND(_hwnd)));
                if (t is not null)
                {
                    return t;
                }
            }

            return shellItem.GetHandler<IDropTarget>(BHID.BHID_SFUIObject);
        }
        catch (Exception ex) when (ShellDragSource.IsExpectedFailure(ex))
        {
            _log.Warn(Module, $"フォルダーのドロップ先を作れませんでした: {PathRedactor.Tail(folder)} ({ShellDragSource.Summarize(ex)})");
            return null;
        }
        finally
        {
            item?.Dispose();
        }
    }

    private static IDropTarget? TryGet(Func<IDropTarget?> get)
    {
        try
        {
            return get();
        }
        catch (Exception ex) when (ShellDragSource.IsExpectedFailure(ex))
        {
            return null;
        }
    }

    /// <summary>ドラッグイメージの表示役を呼ぶ。イメージは飾りなので、失敗は記録しない (ドラッグ中に連続して出るため)。</summary>
    /// <summary>
    /// ドロップ先が替わった (知らせの文「→ … へ移動」が新しいドロップ先の物に替わりうる): ドラッグの絵の窓 (データの <c>DragWindow</c>) へ
    /// DDWM_UPDATEWINDOW (WM_USER+3) を送る。送るまで、絵は描き直されない (Microsoft の文書の DragWindow。0.8.1 の試用の V03)。窓が無ければ何もしない。
    /// </summary>
    private void UpdateDragWindow()
    {
        try
        {
            if (_data is { } data && ShellDropData.ReadDragWindow(data) is var window && window != IntPtr.Zero)
            {
                if (UpdateDragWindowForTest is { } record)
                {
                    record(window);
                    return;
                }
                // 窓はドラッグの元 (ほかのアプリのこともある) が書いた値: シェルのドラッグの絵の窓 (窓の種類 SysDragImage) のときだけ送る
                // (外部の点検 (V01〜V03) の 2 回目の 3)。違えば送らず、1 回のドラッグに 1 行だけ記録する
                var cls = new System.Text.StringBuilder(64);
                if (IsWindow(window) && GetClassName(window, cls, cls.Capacity) > 0 && cls.ToString() == DragImageWindowClass)
                {
                    PostMessage(window, DdwmUpdateWindow, IntPtr.Zero, IntPtr.Zero);
                }
                else if (!_warnedDragWindow)
                {
                    _warnedDragWindow = true;
                    _log.Info(Module, $"ドラッグの絵の窓の種類が想定と違うので、知らせの描き直しを頼みませんでした (種類「{cls}」)");
                }
            }
        }
#pragma warning disable CA1031 // OLE のコールバックの中: 例外をネイティブへ返さない。知らせの文が替わらないだけ。
        catch (Exception)
        {
        }
#pragma warning restore CA1031
    }

    private const uint DdwmUpdateWindow = 0x0400 + 3; // WM_USER + 3

    private const string DragImageWindowClass = "SysDragImage";

    private bool _warnedDragWindow;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder className, int maxCount);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private void HelperCall(Action<IDropTargetHelper> call)
    {
        var helper = _helper;
        if (helper is null)
        {
            return;
        }

        try
        {
            call(helper);
        }
#pragma warning disable CA1031 // OLE のコールバックの中: 例外をネイティブへ返さない。
        catch (Exception)
        {
            // イメージが出ないだけ。
        }
#pragma warning restore CA1031
    }

    private string Redacted() => _currentFolder is null ? "(なし)" : PathRedactor.Tail(_currentFolder);

    private static bool SameFolder(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
