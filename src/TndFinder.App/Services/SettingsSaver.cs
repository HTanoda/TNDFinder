using System.Windows.Threading;
using TndFinder.Core.Logging;
using TndFinder.Core.Settings;
using TndFinder.Storage;

namespace TndFinder.App.Services;

/// <summary>
/// settings.json の保存の窓口 (Task 24)。設定画面・ツリーの幅・ウインドウの位置などの変更は <see cref="Request"/> で頼み、
/// 最後の依頼から <see cref="Delay"/> (500 ms) 待ってから 1 回だけ書く (続けて切り替えても書き込みは 1 回)。
/// 写しは UI スレッドで作り (<see cref="SettingsStore.Clone"/>)、書き込みはワーカー (<see cref="AppServices.Post"/>、
/// 投入順に 1 つずつ。取り込みの保存も同じワーカーなので、後から積んだ新しい写しが勝つ)。UI スレッドはファイルに触れない。
/// 書き込みが最後まで失敗したら (<c>SettingsStore</c> の中の短いやり直しのあと)、<see cref="SettingsSaveRetry.ReRequestDelay"/> (5 秒) 後に
/// もう一度書く (feedback-3 H12。続けての失敗の数え方と上限は <see cref="SettingsSaveRetry.AfterSave"/>。終了時の保存は頼み直さない)。
/// 公開メソッドは UI スレッドで呼ぶ。
/// </summary>
public sealed class SettingsSaver
{
    private const string Module = "settings";

    /// <summary>まとめる時間。</summary>
    public static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// 終了時の書き込みを待つ上限 (この後に作業場の保存を最大 3 秒待つ)。短いやり直しの待ちの合計 (700 ms) はこれより短いが、列の待ちと
    /// 書き込みの時間は含まないので、収まるとは限らない (超えたら WARN を残して続ける。<see cref="SettingsSaveRetry.StoreRetryTotal"/>)。
    /// </summary>
    public static readonly TimeSpan ExitWait = SettingsSaveRetry.ExitWait;

    private readonly AppSettings _settings;
    private readonly Func<AppSettings, SettingsWriteResult> _write;
    private readonly Action<Action> _post;
    private readonly AppLog _log;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _retryTimer;
    private int _writes;

    // 続けて失敗した回数 (UI スレッドだけが触る。利用者の依頼 Request と成功で 0 に戻す)
    private int _failures;

    // 終了時の保存を始めた (以後は頼み直さない)
    private bool _exiting;

    /// <param name="write">写しを書く (ワーカーで呼ぶ。既定は <see cref="SettingsStore.SaveSettings"/>。確認用に差し替えられる)。</param>
    public SettingsSaver(AppSettings settings, SettingsStore store, Action<Action> post, AppLog log, Action<AppSettings>? write = null)
    {
        _settings = settings;
        // 差し替え (確認用) は書いたものとして扱う。既定は書いた / わざと書かなかった を返す (Task 6 D9)
        _write = write is null ? store.SaveSettings : s =>
        {
            write(s);
            return SettingsWriteResult.Written;
        };
        _post = post;
        _log = log;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _timer = new DispatcherTimer(Delay, DispatcherPriority.Background, (_, _) => SaveNow(), _dispatcher);
        _timer.Stop();
        _retryTimer = new DispatcherTimer(SettingsSaveRetry.ReRequestDelay, DispatcherPriority.Background, (_, _) => OnRetryTick(), _dispatcher);
        _retryTimer.Stop();
    }

    /// <summary>保存を待っている依頼があるか。</summary>
    public bool IsPending => _timer.IsEnabled;

    /// <summary>ワーカーで書き終えた回数 (確認用)。</summary>
    public int WriteCount => Volatile.Read(ref _writes);

    /// <summary>保存を頼む (<see cref="Delay"/> 後に 1 回書く。待っている間に来た依頼は待ち時間を延ばすだけ)。</summary>
    public void Request()
    {
        // 利用者の操作で頼まれた: 続けての失敗を数え直す (頼み直しの待ちは、この依頼の保存に任せる)
        _failures = 0;
        _retryTimer.Stop();
        _timer.Stop();
        _timer.Start();
    }

    /// <summary>待っている依頼があれば、すぐ書く (設定画面を閉じたとき)。無ければ何もしない。</summary>
    public void Flush()
    {
        if (IsPending)
        {
            SaveNow();
        }
    }

    /// <summary>
    /// 今の設定をすぐ書く (待っている依頼は取り消す)。書き終えたら完了する Task。結果は 書いた / わざと書かなかった (起動のときに読めなかった) /
    /// 失敗 (ログに ERROR) の 3 つ (Task 6 D9)。わざと書かなかったのは失敗ではないので、頼み直さない。
    /// </summary>
    public Task<SettingsWriteResult> SaveNow() => Save(onExit: false);

    private Task<SettingsWriteResult> Save(bool onExit)
    {
        _timer.Stop();
        _retryTimer.Stop();
        var copy = SettingsStore.Clone(_settings);
        var done = new TaskCompletionSource<SettingsWriteResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _post(() =>
        {
            SettingsWriteResult result;
            try
            {
                result = _write(copy);
                if (result == SettingsWriteResult.Written)
                {
                    Interlocked.Increment(ref _writes);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Error(Module, "設定を保存できませんでした", ex);
                result = SettingsWriteResult.Failed;
            }
            // 数えと頼み直しは UI スレッドで (終了時は Closing の中で UI スレッドが待っているので、結果を先に返す)
            done.TrySetResult(result);
            var ok = result != SettingsWriteResult.Failed;
            _dispatcher.BeginInvoke(DispatcherPriority.Background, () => AfterSave(ok, onExit));
        });
        return done.Task;
    }

    // UI スレッド。数える → 頼み直す → 上限を見る (SettingsSaveRetry.AfterSave の順)
    private void AfterSave(bool ok, bool onExit)
    {
        var follow = SettingsSaveRetry.AfterSave(_failures, ok, onExit || _exiting);
        _failures = follow.Failures;
        if (follow.ReRequest)
        {
            _log.Info(Module, $"設定の保存を {SettingsSaveRetry.ReRequestDelay.TotalSeconds:0} 秒後にやり直します ({follow.Failures} 回目の失敗)");
            _retryTimer.Stop();
            _retryTimer.Start();
        }
        else if (!ok && !onExit && !_exiting)
        {
            _log.Warn(Module, $"設定の保存が続けて {follow.Failures} 回失敗したため、やり直しをやめます。次に設定を変えたとき・終了するときにもう一度保存します");
        }
    }

    private void OnRetryTick()
    {
        _retryTimer.Stop();
        if (_exiting || IsPending)
        {
            // 終了時の保存か、利用者の依頼の保存が、今の設定をまとめて書く
            return;
        }
        Save(onExit: false);
    }

    /// <summary>
    /// 終了時 (メインウインドウの Closing、作業場の保存の前): 今の設定 (ウインドウの位置を含む) を書き、
    /// 最大 <see cref="ExitWait"/> 待つ。間に合わなければ WARN を残して続ける (書き込みはワーカーで続く)。失敗しても頼み直さない。
    /// </summary>
    public void FlushOnExit()
    {
        _exiting = true;
        var task = Save(onExit: true);
        if (!task.Wait(ExitWait))
        {
            _log.Warn(Module, "終了時の設定の保存が時間内に終わりませんでした");
        }
        else if (task.Result == SettingsWriteResult.Failed)
        {
            // 書けなかった (ERROR は Save の中で記録済み)。終了時は頼み直さないので、失われたことを WARN で残す (Task 6 B3)
            _log.Warn(Module, "終了時に設定を保存できませんでした。この起動で変えた設定は失われます");
        }
        else if (task.Result == SettingsWriteResult.Skipped)
        {
            // 起動のときに読めず写しも残せなかったので、書かなかった (Task 6 D9)
            _log.Warn(Module, "設定は起動のときに読めなかったため、終了時も保存しませんでした。この起動で変えた設定は失われます");
        }
    }
}
