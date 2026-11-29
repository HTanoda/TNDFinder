using System.Windows.Threading;
using TndFinder.Core.Undo;
using TndFinder.Shell;

namespace TndFinder.App.Services;

/// <summary>
/// 自前の貼り付け (移動) のアプリに 1 つの状態 (「元に戻す」0.3.0 Task 13。設計書 8.2、8.3)。<see cref="AppServices.PasteMoves"/>。UI スレッドだけが触る。
/// <list type="bullet">
/// <item>一部だけ移った切り取りの覚え (<see cref="Memory"/>。クリップボードは 1 つなので、一覧ごとに持たない。台帳の Ruling 20)。</item>
/// <item>転送用のスレッドへ渡して、まだ終わっていない自前の移動の数 (<see cref="InFlight"/>。「前の貼り付けが終わってから始めます」に使う) と、その元のパスと貼り付け先
/// (同じ物の切り取り直しを断る <see cref="SourcesInFlight"/> と、関わりの無い貼り付けをシェルへ回す <see cref="RelatedToInFlight"/>。0.3.1 P03、0.3.2 Q01)。</item>
/// <item>一覧の項目の右クリックからシェルが実行する「貼り付け」の前の確かめ (<see cref="MenuCommandInvoking"/>。<see cref="ShellContextMenuHost.CommandInvoking"/> へ渡す)。</item>
/// </list>
/// </summary>
public sealed class PasteMoveService
{
    private const string Module = "Paste";

    private readonly AppServices _services;

    public PasteMoveService(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
    }

    /// <summary>一部だけ移った切り取りの覚え (無ければ null)。</summary>
    public CutMemory? Memory { get; private set; }

    /// <summary>今の覚えが、確認用ハーネスの差し替えた転送から作られたか (そのときは、本物の更新番号を読まない)。</summary>
    internal bool MemoryFromHarness { get; private set; }

    // 転送用のスレッドへ渡して、まだ終わっていない自前の移動の、クリップボードの更新番号ごとの数 (最後の直しの U1)
    private readonly Dictionary<uint, int> _inFlight = new();
    private int _harnessInFlight;

    /// <summary>転送用のスレッドへ渡して、まだ終わっていない自前の移動の数。</summary>
    internal int InFlight { get; private set; }

    /// <summary>同じ切り取りの貼り付けを断ったときの知らせ (状態バー。隠していれば窓。最後の直しの U1)。</summary>
    internal const string SameCutBusyNotice = "同じ切り取りの貼り付けが、まだ終わっていません";

    /// <summary>
    /// 道を決めている間に、同じ切り取り (更新番号) の自前の移動が始まった・終わった・覚えになったため、その決め方を捨てたときの知らせ
    /// (状態バー。隠していれば窓。Codex 5 Z1、台帳の Ruling 38。前の貼り付けは、もう終わっていることがある)。
    /// </summary>
    internal const string PlanOverlappedNotice = "前の貼り付けと重なったため、貼り付けを取りやめました。もう一度、貼り付けてください";

    // 道を決めている間の見張りのうち、開いている物 (Codex 5 Z1。開いている物が無いときは、何も溜めない)
    private readonly List<PlanWatch> _watches = new();

    /// <summary>
    /// 道を決めている間の見張り (Codex 5 Z1、台帳の Ruling 37): 開いている間に、自前の移動が始まった・終わった (<see cref="Started"/>・<see cref="Ended"/>) 更新番号と、
    /// 覚え (<see cref="Remember"/>) の番号を控える。<see cref="BeginPlan"/> で作り、<see cref="EndPlan"/> で閉じる。UI スレッドだけが触る。
    /// </summary>
    internal sealed class PlanWatch
    {
        private readonly HashSet<uint> _written = new();

        internal void Write(uint sequence) => _written.Add(sequence);

        /// <summary>
        /// 更新番号 <paramref name="sequence"/> の切り取りについて、見張りの間に何かが書かれたか。<paramref name="sequence"/> が 0 (読めない) なら、
        /// 何か 1 つでも書かれていれば true (同じ切り取りかを確かめられない)。0 でなければ、その番号か、番号 0 が書かれていれば true。
        /// </summary>
        internal bool Touched(uint sequence) => sequence == 0 ? _written.Count > 0 : _written.Contains(sequence) || _written.Contains(0);
    }

    /// <summary>道を決める直前に呼ぶ: 見張りを 1 つ開く。どの出口でも <see cref="EndPlan"/> で閉じる (2 回呼んでもよい)。</summary>
    internal PlanWatch BeginPlan()
    {
        var watch = new PlanWatch();
        _watches.Add(watch);
        return watch;
    }

    // 開いている見張りの全部に、更新番号を書く (開いている物が無ければ何もしない)
    private void Touch(uint sequence)
    {
        foreach (var watch in _watches)
        {
            watch.Write(sequence);
        }
    }

    /// <summary>見張りを閉じる (開いている一覧から外す。もう外れていれば何もしない)。</summary>
    internal void EndPlan(PlanWatch watch) => _watches.Remove(watch);

    /// <summary>
    /// 今の更新番号 <paramref name="sequence"/> の貼り付けを、始めてはいけないか (最後の直しの U1): 同じ更新番号の自前の移動が積まれているか走っている。
    /// 更新番号が 0 (読めない) で、自前の移動が 1 つでも積まれているか走っているときも、同じ切り取りかを確かめられないので true。
    /// </summary>
    internal bool SameCutInFlight(uint sequence) => InFlight > 0 && (sequence == 0 || _inFlight.ContainsKey(sequence));

    // 積まれている・走っている自前の移動の元のパス (PathKey の形) ごとの数 (0.3.1 P03。同じパスの移動が 2 つ在っても、片方の終わりでもう片方の分を外さない)
    private readonly Dictionary<string, int> _inFlightPaths = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// <paramref name="paths"/> のどれかが、積まれている・走っている自前の移動の元のパスと同じか (0.3.1 P03: 切り取り直すと更新番号が変わるので、パスでも見る)。
    /// 比べ方: 末尾の <c>\</c> を落とし、大文字と小文字を畳んで綴りが同じ。親と子の関係は見ない。
    /// </summary>
    internal bool SourcesInFlight(IReadOnlyList<string> paths) => paths.Any(p => _inFlightPaths.ContainsKey(PathKey(p)));

    private static string PathKey(string path) => path.TrimEnd('\\');

    // 積まれている・走っている自前の移動の求め (0.3.2 Q01。関わりの判定に、元のパス・貼り付け先と、道を決めた時に読んだ番号を使う。1 つの移動に 1 つ)
    private readonly List<TransferRequest> _running = new();

    /// <summary>
    /// 自前の移動の求め <paramref name="request"/> (切り取りの貼り付け) が、積まれている・走っている自前の移動のどれかと関わりが在るか (0.3.2 Q01)。
    /// 綴りで関わりが在る (<see cref="PasteRouting.RelatedToRunning"/>) か、物の番号で関わりが在る (<see cref="PasteRouting.RelatedByIds"/>。割り当てたドライブと UNC、
    /// ジャンクション越しを拾う。再レビュー M1) なら true。関わりが在れば自前の移動の後ろで待たせ、無ければシェルに任せて並べて走らせる。
    /// 同じ物の切り取り直し (<see cref="SourcesInFlight"/>) は、これより先に断る。
    /// </summary>
    internal bool RelatedToInFlight(TransferRequest request) =>
        // つながった項目を持ちうる元・同じボリュームで根の綴りが違う・同じ貼り付け先へ同じ名前は、言い切れないので待つ (0.3.3。Codex 6 の指摘 1・2・3)
        PasteRouting.MayHaveConnectedItems(request.Sources)
        || PasteRouting.RelatedToRunning(request.Sources, request.Destination, _running.Select(r => (r.Sources, r.Destination)))
        || PasteRouting.RelatedByIds(request.SourceIds, request.DestinationId, request.DestinationAncestorIds,
            _running.Select(r => (r.SourceIds, r.DestinationId, r.DestinationAncestorIds)))
        || PasteRouting.RelatedOnSameVolume(request.Sources, request.SourceIds, request.Destination, request.DestinationId,
            _running.Select(r => (r.Sources, r.SourceIds, r.Destination, r.DestinationId)))
        // 同じサーバーの別の共有は、ボリュームの番号に頼らずに待つ (再レビュー I1)。割り当てたドライブは、求めが持っている本当のパスで見る
        || PasteRouting.RelatedAcrossShares(PathsOf(request), _running.Select(PathsOf))
        // サーバーの別名で同じ場所かもしれない 2 つのネットワークの貼り付け先へ、同じ名前の物は並べない (0.3.4。Codex 7 の指摘 N1)
        || PasteRouting.RelatedBySameNameOnAnotherNetworkRoot(request.Sources, request.Destination, request.DestinationFinalPath,
            _running.Select(r => (r.Sources, r.Destination, (string?)r.DestinationFinalPath)));

    // 書いてあるパス (元・貼り付け先) と、求めが道を決めた時に読んだ本当のパス (貼り付け先・元の親)
    private static IEnumerable<string?> PathsOf(TransferRequest r) =>
        r.Sources.Append(r.Destination).Append(r.DestinationFinalPath).Append(r.SourceParentFinalPath);

    /// <summary>
    /// 確認用ハーネスだけが設定する: 右クリックの「貼り付け」の前の確かめで読む、クリップボードの更新番号の代わり。
    /// 製品のコードは設定しない (既定 null = <see cref="ShellContextMenuHost.ClipboardSequence"/>)。
    /// </summary>
    internal Func<uint>? SequenceOverride { get; set; }

    /// <summary>自前の移動が終わったあとに覚える (全部が移り終わったかに関わらず。前の覚えは置き換える。最後の直しの U2)。</summary>
    internal void Remember(CutMemory memory, bool fromHarness)
    {
        Memory = memory ?? throw new ArgumentNullException(nameof(memory));
        MemoryFromHarness = fromHarness;
        Touch(memory.Sequence);
    }

    /// <summary>覚えを消す (更新番号が違うと分かった)。</summary>
    internal void Forget()
    {
        Memory = null;
        MemoryFromHarness = false;
    }

    /// <summary>今の覚えが <paramref name="memory"/> そのものなら消す (クリップボードを空にできた時。そのあいだに置き換わった新しい覚えは消さない)。</summary>
    internal void ForgetIf(CutMemory memory)
    {
        if (ReferenceEquals(Memory, memory))
        {
            Forget();
        }
    }

    /// <summary>
    /// 自前の移動を転送用のスレッドへ渡す前に呼ぶ (求め <paramref name="request"/> の更新番号・元のパス・貼り付け先・番号を「走っている」に足す)。
    /// 終わったら、どの出口でも <see cref="Ended"/> を、同じ求めで 1 回。
    /// <paramref name="fromHarness"/> = 確認用ハーネスの差し替えた転送 (右クリックの確かめで、本物の更新番号を読まない)。
    /// </summary>
    internal void Started(TransferRequest request, bool fromHarness)
    {
        var sequence = request.ClipboardSequence;
        var sources = request.Sources;
        InFlight++;
        _running.Add(request);
        _inFlight[sequence] = _inFlight.TryGetValue(sequence, out var n) ? n + 1 : 1;
        foreach (var source in sources)
        {
            var key = PathKey(source);
            _inFlightPaths[key] = _inFlightPaths.TryGetValue(key, out var m) ? m + 1 : 1;
        }
        if (fromHarness)
        {
            _harnessInFlight++;
        }
        Touch(sequence);
    }

    internal void Ended(TransferRequest request, bool fromHarness)
    {
        var sequence = request.ClipboardSequence;
        var sources = request.Sources;
        InFlight = Math.Max(0, InFlight - 1);
        // Started に渡した同じ求めを 1 つ外す (同じ形の移動が 2 つ在っても、片方の終わりで両方を外さない)
        var at = _running.FindIndex(r => ReferenceEquals(r, request));
        if (at >= 0)
        {
            _running.RemoveAt(at);
        }
        foreach (var source in sources)
        {
            var key = PathKey(source);
            if (_inFlightPaths.TryGetValue(key, out var m))
            {
                if (m <= 1)
                {
                    _inFlightPaths.Remove(key);
                }
                else
                {
                    _inFlightPaths[key] = m - 1;
                }
            }
        }
        if (_inFlight.TryGetValue(sequence, out var n))
        {
            if (n <= 1)
            {
                _inFlight.Remove(sequence);
            }
            else
            {
                _inFlight[sequence] = n - 1;
            }
        }
        if (fromHarness)
        {
            _harnessInFlight = Math.Max(0, _harnessInFlight - 1);
        }
        Touch(sequence);
    }

    /// <summary>
    /// シェルの右クリックのメニューの項目を、シェルに実行させる直前 (<see cref="ShellContextMenuHost.CommandInvoking"/>。UI スレッドで、同期に呼ばれる)。
    /// 「貼り付け」(verb <c>paste</c>) で、一部だけ移った切り取りの覚えが在るときは、先に確かめる (設計書 8.2。クリップボードは開かない: 更新番号は
    /// <see cref="ShellContextMenuHost.ClipboardSequence"/>、パスは覚えの物。読みは <see cref="ShellContextMenuHost.CutMemoryMenuReadLimit"/> まで)。
    /// 止める (別の物ができている・読めない) ときは、印を入れずに false (シェルに実行させない) を返し、知らせの窓を、メニューの処理が戻ってから出す。
    /// 番号が変わっていたら、確かめた覚えを消す。止めなかったあとに更新番号をもう一度読み、確かめに使った番号と違う・読めないなら、印を入れずに false を返し、
    /// 「クリップボードが変わったため、貼り付けを取りやめました」を、メニューの処理が戻ってから窓で出す (Codex 5 Z4)。通すときと、ほかの verb は、今までどおり <see cref="UndoService.ShellCommandInvoking"/> (印を入れて true)。
    /// <b>投げない</b> (<see cref="ShellContextMenuHost"/> は、この関数が投げるとシェルに実行させる): 確かめの途中の例外は、覚えが在るので「止める」に倒す。
    /// </summary>
    internal bool MenuCommandInvoking(string? verb)
    {
        var paste = string.Equals(verb, "paste", StringComparison.OrdinalIgnoreCase);
        if (paste && InFlight > 0)
        {
            // 自前の移動が走っている間の、同じ切り取りの貼り付けは始めない (最後の直しの U1)。読めない番号は「同じかもしれない」
            bool busy;
            try
            {
                busy = SameCutInFlight(CurrentSequence());
            }
#pragma warning disable CA1031 // 投げない形。確かめられない = 止める
            catch (Exception ex)
            {
                _services.Log.Warn(Module, $"右クリックの「貼り付け」の前に、走っている貼り付けとの比べに失敗しました。実行させません ({ex.GetType().Name})");
                busy = true;
            }
#pragma warning restore CA1031
            if (busy)
            {
                _services.Log.Info(Module, "同じ切り取りの自前の貼り付けがまだ終わっていないため、右クリックの「貼り付け」を実行させませんでした");
                ShowLater(new UndoNotice(SameCutBusyNotice, false));
                return false;
            }
        }
        if (paste && Memory is { } memory)
        {
            CutMemoryVerdict verdict;
            // 確かめに使う更新番号は 1 回だけ読み、確かめと、あとの比べの両方に使う (Codex 5 Z4)
            uint checkedSequence = 0;
            try
            {
                checkedSequence = CurrentSequence();
                verdict = ShellContextMenuHost.CheckCutMemory(memory, checkedSequence, ShellContextMenuHost.CutMemoryMenuReadLimit);
            }
#pragma warning disable CA1031 // 投げない形。覚えが在って確かめられない = 止める
            catch (Exception ex)
            {
                _services.Log.Warn(Module, $"右クリックの「貼り付け」の前の確かめに失敗しました。実行させません ({ex.GetType().Name})");
                verdict = CutMemoryVerdict.Stop;
            }
#pragma warning restore CA1031
            if (verdict == CutMemoryVerdict.Stop)
            {
                _services.Log.Info(Module, "前の切り取りの場所に別の物が在る (か、読めない) ため、右クリックの「貼り付け」を実行させませんでした");
                NotifyLater(CutMemoryCheck.StopNotice);
                return false;
            }
            if (verdict == CutMemoryVerdict.Expired)
            {
                // 確かめた覚えそのもののときだけ消す (そのあいだに置き換わった新しい覚えは消さない)
                ForgetIf(memory);
            }
            // 確かめ (最長 CutMemoryMenuReadLimit) の間にクリップボードが変わっていたら、シェルに実行させない (Codex 5 Z4。読めない番号も「変わったかもしれない」)
            uint now;
            try
            {
                now = CurrentSequence();
            }
#pragma warning disable CA1031 // 投げない形。読めない = 0 = 止める
            catch (Exception ex)
            {
                _services.Log.Warn(Module, $"右クリックの「貼り付け」の前に、クリップボードの更新番号を読み直せませんでした。実行させません ({ex.GetType().Name})");
                now = 0;
            }
#pragma warning restore CA1031
            if (now == 0 || now != checkedSequence)
            {
                _services.Log.Info(Module, "切り取りの覚えを確かめている間にクリップボードが変わった (か、更新番号を読めない) ため、右クリックの「貼り付け」を実行させませんでした");
                NotifyLater(ViewModels.FileListViewModel.PasteClipboardChangedNotice);
                return false;
            }
        }
        try
        {
            return _services.UndoService.ShellCommandInvoking(verb);
        }
#pragma warning disable CA1031 // 印の失敗で、利用者が選んだ項目を黙って捨てない (ShellContextMenuHost が投げたときと同じ扱い)
        catch (Exception ex)
        {
            _services.Log.Warn(Module, $"メニューの実行前の印に失敗しました ({ex.GetType().Name})");
            return true;
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// 今のクリップボードの更新番号 (開かずに読む)。確認用ハーネスの差し替えた転送から作った覚えなのに、更新番号の差し替えが無いときは、
    /// 本物を読まずに投げる (呼ぶ側が「止める」に倒す。ハーネスの差し替え忘れで本物に触れないため)。
    /// </summary>
    private uint CurrentSequence()
    {
        if (SequenceOverride is { } read)
        {
            return read();
        }
        if (MemoryFromHarness || _harnessInFlight > 0)
        {
            throw new InvalidOperationException("確認用ハーネスの覚え・転送には、更新番号の差し替え (SequenceOverride) が要ります");
        }
        return ShellContextMenuHost.ClipboardSequence();
    }

    /// <summary>知らせを、今の処理 (メニューのモーダルの処理) が戻ってから、状態バー (隠していれば窓) に出す。</summary>
    private void ShowLater(UndoNotice notice)
    {
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
        {
            try
            {
                _services.UndoService.ShowNotice(notice);
            }
#pragma warning disable CA1031 // 知らせの失敗は、ログだけ (ディスパッチャーの外へ出さない)
            catch (Exception ex)
            {
                _services.Log.Error(Module, "同じ切り取りの貼り付けを断った知らせを出せませんでした", ex);
            }
#pragma warning restore CA1031
        }));
    }

    /// <summary>知らせの窓を、今の処理 (メニューのモーダルの処理) が戻ってから出す。</summary>
    private void NotifyLater(string text)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
        {
            try
            {
                Dialogs.Current.Notify(text);
            }
#pragma warning disable CA1031 // 知らせの失敗は、ログだけ (ディスパッチャーの外へ出さない)
            catch (Exception ex)
            {
                _services.Log.Error(Module, "貼り付けを取りやめた知らせを出せませんでした", ex);
            }
#pragma warning restore CA1031
        }));
    }
}
