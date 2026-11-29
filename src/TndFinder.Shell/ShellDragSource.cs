using System.Runtime.InteropServices;
using System.Windows;
using TndFinder.Core.Logging;
using TndFinder.Core.Paths;
using Vanara.PInvoke;
using Vanara.Windows.Shell;
using static Vanara.PInvoke.Ole32;
using static Vanara.PInvoke.Shell32;
using ComIDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace TndFinder.Shell;

/// <summary>
/// ドラッグの終わり方 (<see cref="ShellDragSource.DoDragDrop"/> の戻り値。「元に戻す」0.3.0 の設計書 5.4)。
/// <paramref name="Effect"/> = ドロップ先が報告した効果 (今までの戻り値。移動でも呼び出し側で元を消さない)。
/// <paramref name="Dropped"/> = OLE が「落とされた」(<c>DRAGDROP_S_DROP</c>) を返した。<paramref name="Unknown"/> = 失敗で、落とされたか分からない。
/// どちらも false = 取りやめた (<c>DRAGDROP_S_CANCEL</c>)、またはドラッグを始めなかった (項目が無い・データの入れ物を作れない)。
/// </summary>
public readonly record struct DragOutcome(DragDropEffects Effect, bool Dropped, bool Unknown);

/// <summary>
/// 選択項目をエクスプローラーと同じ形でドラッグする (OLE の <c>DoDragDrop</c>)。データオブジェクトはシェル自身のもの
/// (<see cref="ShellItemArray.ToDataObject"/> = <c>IShellItemArray::BindToHandler(BHID_DataObject)</c>) なので、
/// エクスプローラー・デスクトップ・Outlook (添付)・TND Finder 自身の <see cref="ShellDropTargetHost"/> のどこへでも落とせる。
/// <para>
/// スレッド: UI スレッド (STA、<c>OleInitialize</c> 済み。WPF の UI スレッドはこれを満たす) から呼ぶこと。ドラッグはモーダルループで、
/// 落とすか中止するまで呼び出し元を塞ぐ (その間も UI のメッセージは汲まれる)。
/// </para>
/// <para>
/// 戻り値の <see cref="DragOutcome.Effect"/> はドロップ先が報告した効果。<b>移動 (<see cref="DragDropEffects.Move"/>) が返っても呼び出し側で元を削除しないこと</b>:
/// シェルのドロップ先は移動を自分で行う (最適化された移動では <see cref="DragDropEffects.None"/> を返すこともある)。また、シェルは
/// コピー / 移動を非同期で続けることがあり、戻った時点で完了しているとは限らない。一覧の更新は変更通知に任せる。
/// </para>
/// <para>
/// 失敗 (項目を開けない、データオブジェクトを作れない、<c>DoDragDrop</c> の失敗) は <see cref="AppLog.Warn"/> に記録し、効果は <see cref="DragDropEffects.None"/>。
/// 始める前の失敗は「始めなかった」、<c>DoDragDrop</c> の失敗は「分からない」(<see cref="DragOutcome.Unknown"/>) で返す。
/// </para>
/// </summary>
public static class ShellDragSource
{
    private const string Module = "DragDrop";

    private const int DRAGDROP_S_DROP = 0x00040100;
    private const int DRAGDROP_S_CANCEL = 0x00040101;
    private const int DRAGDROP_S_USEDEFAULTCURSORS = 0x00040102;

    private const uint MK_LBUTTON = 0x0001;
    private const uint MK_RBUTTON = 0x0002;
    private const uint MK_MBUTTON = 0x0010;

    /// <summary><c>CLSID_DragDropHelper</c> (ドラッグイメージの管理役。<c>IDragSourceHelper</c> / <c>IDropTargetHelper</c> を持つ)。</summary>
    internal static readonly Guid ClsidDragDropHelper = new("4657278A-411B-11D2-839A-00C04FD918D0");

    /// <summary>
    /// テストだけが設定する (このスレッドだけに効く): データの入れ物ができたところで、ドラッグイメージと OLE の <c>DoDragDrop</c> の代わりに呼ぶ
    /// (引数はデータの入れ物と項目の数。戻り値をそのまま返す)。本物のドラッグは実際のマウスの位置へ落ちるので、単体テストはここで止める。製品では null。
    /// </summary>
    [ThreadStatic]
    internal static Func<ComIDataObject, int, DragOutcome>? NativeDragOverrideForTest;

    /// <summary>ドラッグを始めなかった (取りやめと同じに扱う: 何も落ちていない)。</summary>
    private static readonly DragOutcome NotStarted = new(DragDropEffects.None, Dropped: false, Unknown: false);

    /// <summary>
    /// OLE の <c>DoDragDrop</c> の戻り値と効果から、終わり方を決める。<c>DRAGDROP_S_DROP</c> → 落とされた (効果つき)、
    /// <c>DRAGDROP_S_CANCEL</c> → 取りやめ、それ以外 (失敗の HRESULT など) → 分からない。
    /// </summary>
    internal static DragOutcome OutcomeOf(int hr, DROPEFFECT effect) => hr switch
    {
        DRAGDROP_S_DROP => new DragOutcome(ToWpf(effect), Dropped: true, Unknown: false),
        DRAGDROP_S_CANCEL => new DragOutcome(DragDropEffects.None, Dropped: false, Unknown: false),
        _ => new DragOutcome(DragDropEffects.None, Dropped: false, Unknown: true),
    };

    /// <summary>
    /// <paramref name="parsingNames"/> (ファイルパスまたはシェルの parsing name) をドラッグする。
    /// <paramref name="allowed"/> は許す効果 (通常 <c>Copy | Move | Link</c>)。<see cref="DragDropEffects.Scroll"/> は無視する。
    /// 項目は <see cref="ShellItemBatch.Create"/> で作る (同じ親の項目は親を 1 回だけ開く)。もう無い項目は外して続け、外した数を
    /// ログに 1 行書いて <paramref name="skipped"/> に渡す。1 つも残らなければドラッグを始めない。
    /// 戻り値は終わり方 (<see cref="DragOutcome"/>)。始めなかったときは、取りやめと同じ (落とされていない・分からなくない)。
    /// </summary>
    public static DragOutcome DoDragDrop(IReadOnlyList<string> parsingNames, DragDropEffects allowed, AppLog log, Action<int>? skipped = null)
    {
        ArgumentNullException.ThrowIfNull(parsingNames);
        ArgumentNullException.ThrowIfNull(log);
        if (parsingNames.Count == 0)
        {
            throw new ArgumentException("項目が 1 つも指定されていません。", nameof(parsingNames));
        }

        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
        {
            throw new InvalidOperationException("ドラッグは UI (STA) スレッドから始めること。");
        }

        var okEffects = ToDropEffect(allowed);
        if (okEffects == DROPEFFECT.DROPEFFECT_NONE)
        {
            return NotStarted;
        }

        List<ShellItem>? items = null;
        ShellItemArray? array = null;
        ComIDataObject? data = null;
        try
        {
            try
            {
                items = ShellItemBatch.Create(parsingNames, out var missing, log);
                if (missing > 0)
                {
                    log.Warn(Module, $"ドラッグから外しました: 見つからない項目 {missing} 個");
                    skipped?.Invoke(missing);
                }

                if (items.Count == 0)
                {
                    log.Warn(Module, "ドラッグを始められませんでした: 項目が見つかりません");
                    return NotStarted;
                }

                array = new ShellItemArray(items);
                data = array.ToDataObject();
            }
            catch (Exception ex) when (IsExpectedFailure(ex))
            {
                log.Warn(Module, $"ドラッグを始められませんでした: {Describe(parsingNames)} ({Summarize(ex)})");
                return NotStarted;
            }

            if (data is null)
            {
                log.Warn(Module, $"ドラッグを始められませんでした (データオブジェクトがありません): {Describe(parsingNames)}");
                return NotStarted;
            }

            var stand = NativeDragOverrideForTest;
            if (stand is null)
            {
                AttachDragImage(data, log);
            }

            HRESULT hr;
            DROPEFFECT effect;
            try
            {
                if (stand is not null)
                {
                    // テストの差し替え: 本物の OLE のドラッグ (実際のマウスで落ちる) へは進まない。投げたときは、本物のドラッグの失敗と同じ道を通る
                    return stand(data, items.Count);
                }

                hr = Ole32.DoDragDrop(data, new DropSource(), okEffects, out effect);
            }
            catch (Exception ex) when (IsExpectedFailure(ex))
            {
                // OLE のドラッグの途中で失敗した: 落とされたかは分からない
                log.Warn(Module, $"ドラッグに失敗しました: {Describe(parsingNames)} ({Summarize(ex)})");
                return new DragOutcome(DragDropEffects.None, Dropped: false, Unknown: true);
            }

            if ((int)hr != DRAGDROP_S_DROP && (int)hr != DRAGDROP_S_CANCEL)
            {
                log.Warn(Module, $"ドラッグに失敗しました: {Describe(parsingNames)} (HRESULT 0x{(uint)(int)hr:X8})");
            }

            return OutcomeOf((int)hr, effect);
        }
        finally
        {
            if (data is not null && Marshal.IsComObject(data))
            {
                Marshal.ReleaseComObject(data);
            }

            ((IDisposable?)array)?.Dispose();
            foreach (var i in items ?? [])
            {
                i.Dispose();
            }
        }
    }

    /// <summary>
    /// ドラッグイメージ (項目のサムネイル) とドロップ先の説明 (「〜へ移動」) をデータオブジェクトに付ける。
    /// <c>InitializeFromWindow(NULL)</c> はシェル項目のデータオブジェクトから既定のイメージを作る。失敗してもドラッグはできるので記録だけする。
    /// </summary>
    private static void AttachDragImage(ComIDataObject data, AppLog log)
    {
        object? helper = null;
        try
        {
            var type = Type.GetTypeFromCLSID(ClsidDragDropHelper, throwOnError: false);
            helper = type is null ? null : Activator.CreateInstance(type);
            switch (helper)
            {
                case IDragSourceHelper2 helper2:
                    helper2.SetFlags(DSH_FLAGS.DSH_ALLOWDROPDESCRIPTIONTEXT);
                    helper2.InitializeFromWindow(default, IntPtr.Zero, data);
                    break;
                case IDragSourceHelper helper1:
                    helper1.InitializeFromWindow(default, IntPtr.Zero, data);
                    break;
            }
        }
        catch (Exception ex) when (IsExpectedFailure(ex))
        {
            log.Warn(Module, $"ドラッグイメージを付けられませんでした ({Summarize(ex)})");
        }
        finally
        {
            if (helper is not null && Marshal.IsComObject(helper))
            {
                Marshal.ReleaseComObject(helper);
            }
        }
    }

    internal static DROPEFFECT ToDropEffect(DragDropEffects effects) =>
        (DROPEFFECT)(uint)(int)(effects & (DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link));

    internal static DragDropEffects ToWpf(DROPEFFECT effect) =>
        (DragDropEffects)(int)((uint)effect & (uint)(DROPEFFECT.DROPEFFECT_COPY | DROPEFFECT.DROPEFFECT_MOVE | DROPEFFECT.DROPEFFECT_LINK));

    internal static bool IsExpectedFailure(Exception ex) =>
        // ExternalException は COMException・Win32Exception・SEHException (壊れたシェル拡張) をまとめて受ける。
        ex is ExternalException or IOException or UnauthorizedAccessException or InvalidCastException or ArgumentException;

    internal static string Summarize(Exception ex) => $"{ex.GetType().Name}, HRESULT 0x{ex.HResult:X8}";

    private static string Describe(IReadOnlyList<string> names) =>
        names.Count == 1 ? PathRedactor.Tail(names[0]) : $"{PathRedactor.Tail(names[0])} ほか {names.Count - 1} 件";

    /// <summary>
    /// エクスプローラーと同じ <c>IDropSource</c>: Esc または左右両方のボタン → 中止、ボタンがすべて離れた → ドロップ、
    /// カーソルは既定 (ドラッグイメージとドロップの説明はシェルが描く)。
    /// </summary>
    [ComVisible(true)]
    private sealed class DropSource : IDropSource
    {
        public HRESULT QueryContinueDrag(bool fEscapePressed, uint grfKeyState)
        {
            if (fEscapePressed || (grfKeyState & (MK_LBUTTON | MK_RBUTTON)) == (MK_LBUTTON | MK_RBUTTON))
            {
                return DRAGDROP_S_CANCEL;
            }

            if ((grfKeyState & (MK_LBUTTON | MK_RBUTTON | MK_MBUTTON)) == 0)
            {
                return DRAGDROP_S_DROP;
            }

            return HRESULT.S_OK;
        }

        public HRESULT GiveFeedback(DROPEFFECT dwEffect) => DRAGDROP_S_USEDEFAULTCURSORS;
    }
}
