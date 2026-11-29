using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.Core.Model;
using TndFinder.Shell;

namespace UiShots.Scenes;

/// <summary>
/// delete-busy (最終レビュー B の FB2): 削除が進んでいる間 (見分けの待ち・確認・列の待ち・削除) に来た次の Delete は今までどおり無視するが、
/// ステータスバーに「前の削除が終わるまで、次の削除は受け付けません」を 1 行出す (黙って無視しない)。
/// 承認のあと、作業用スレッドがほかの仕事でふさがっていて待つときも 1 行 (「前の操作が終わってから削除します」)。ふさがっていなければ出さない。
/// 確認はハーネスの口、シェルの削除は差し替え (<see cref="ShellFileOps.DeleteOverrideForHarness"/>。渡すはずだった引数を控えるだけで何も消さない)。
/// 作業用スレッドをふさぐのは、この場面が作った作業用スレッドに積んだ「待つだけの仕事」。対象はハーネスの今回の作業フォルダーのファイル。
/// </summary>
internal sealed class DeleteBusyScene : IScene
{
    private const string IgnoredStatus = "前の削除が終わるまで、次の削除は受け付けません";
    private const string WaitingStatus = "前の操作が終わってから削除します";

    public string Name => "delete-busy";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var services = main.Services;
        if (!Isolation.Check(services is not null && services.FileOps is null, "削除の重なり: 窓につないだ FileOps は無い (ハーネスの差し替えだけを使う)"))
        {
            return;
        }
        var list = main.ActiveGroup!.Panes[0].ActiveTab!.List!;
        var work = Path.GetDirectoryName(context.Fixture.Root)!;
        var dir = Path.Combine(work, "delete-busy-" + context.Theme + (context.HighContrast ? "-hc" : ""));
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, "議事録_写し.txt");
        File.WriteAllBytes(target, new byte[16]);
        if (!Isolation.Check(ConfirmChecks.IsInHarnessWorkFolder(context, target, out var where) && list.CanModify,
                $"削除の重なり: 対象はハーネスの今回の作業フォルダーの中 ({where})、一覧は変更できる"))
        {
            return;
        }

        using var worker = new ShellStaWorker();
        var ops = new ShellFileOps(IntPtr.Zero, context.Log, worker);
        IReadOnlyList<string>? passed = null;
        ops.DeleteOverrideForHarness = (paths, _) => passed = paths.ToArray();
        var probeWait = 0;
        list.RecycleProbeOverride = _ =>
        {
            Thread.Sleep(probeWait);
            return true;
        };
        services!.UseFileOpsForHarness(ops);
        var stub = HarnessDialogs.Instance;
        using var hold = new ManualResetEventSlim();
        var aborted = false;
        try
        {
            bool Done(Task task, string label)
            {
                if (Ui.WaitUntil(() => task.IsCompleted, 10_000))
                {
                    return true;
                }
                Isolation.Abort($"削除の重なり ({label}): 10 秒で終わらなかった (状態 {task.Status})");
                aborted = true;
                return false;
            }

            // 1. 削除の途中 (見分けの待ち 800 ms) に、もう 1 回 Delete
            probeWait = 800;
            main.StatusBar.ShowTransient("", 0);
            var confirmsBefore = stub.ConfirmCalls;
            var first = list.DeleteItemsAsync(new[] { ItemOf(target) }, permanent: false);
            Ui.WaitFor(250);
            var second = list.DeleteItemsAsync(new[] { ItemOf(target) }, permanent: false);
            if (!Done(second, "2 回目"))
            {
                return;
            }
            var ignored = main.StatusBar.TransientText;
            Isolation.Check(ignored == IgnoredStatus, $"削除の途中の Delete: ステータスバーの知らせ「{ignored}」(期待「{IgnoredStatus}」)");
            if (!Done(first, "1 回目"))
            {
                return;
            }
            Isolation.Check(stub.ConfirmCalls - confirmsBefore == 1 && passed is null,
                $"削除の途中の Delete: 確認は 1 回だけ ({stub.ConfirmCalls - confirmsBefore} 回)、「いいえ」なのでシェルの削除は出ていない");

            // 2. 承認のあと、作業用スレッドがほかの仕事でふさがっている
            probeWait = 0;
            main.StatusBar.ShowTransient("", 0);
            passed = null;
            hold.Reset();
            var blocker = worker.RunAsync(() => hold.Wait(TimeSpan.FromSeconds(8)));
            stub.AnswerYesOnce = true;
            var busy = list.DeleteItemsAsync(new[] { ItemOf(target) }, permanent: false);
            Ui.WaitFor(600);
            var waiting = main.StatusBar.TransientText;
            var passedWhileHeld = passed is not null;
            hold.Set();
            if (!Done(busy, "ふさがった作業用スレッド") || !Done(blocker, "待つだけの仕事"))
            {
                return;
            }
            Isolation.Check(waiting == WaitingStatus && !passedWhileHeld,
                $"ふさがった作業用スレッドのあとの削除: ステータスバーの知らせ「{waiting}」(期待「{WaitingStatus}」)、待つ間にシェルの削除は出ていない ({!passedWhileHeld})");
            Isolation.Check(passed is { Count: 1 } p && p[0] == target, $"ふさがった作業用スレッドのあとの削除: 前の仕事が終わったあと、差し替えに 1 個渡った ({passed?.Count ?? 0} 個)");

            // 3. 作業用スレッドが空いていれば、待つ知らせは出さない
            main.StatusBar.ShowTransient("", 0);
            passed = null;
            stub.AnswerYesOnce = true;
            var idle = list.DeleteItemsAsync(new[] { ItemOf(target) }, permanent: false);
            if (!Done(idle, "空いた作業用スレッド"))
            {
                return;
            }
            var none = main.StatusBar.TransientText;
            Isolation.Check(string.IsNullOrEmpty(none) && passed is { Count: 1 },
                $"空いた作業用スレッドの削除: ステータスバーの知らせ「{none}」(期待 なし)、差し替えに {passed?.Count ?? 0} 個渡った");
            Isolation.Check(LengthOf(target) == 16, "削除の重なり: 対象のファイルは残っている (差し替えは何も消さない)");
        }
        finally
        {
            hold.Set();
            stub.AnswerYesOnce = false;
            if (!aborted)
            {
                ops.DeleteOverrideForHarness = null;
                list.RecycleProbeOverride = null;
                services.UseFileOpsForHarness(null);
                main.StatusBar.ShowTransient("", 0);
                Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
                Ui.WaitFor(300);
            }
        }
    }

    /// <summary>大きさを読む (読めなければ -1。存在の確かめに Exists を使わない)。</summary>
    private static long LengthOf(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (IOException)
        {
            return -1;
        }
        catch (UnauthorizedAccessException)
        {
            return -1;
        }
    }

    private static FileItemViewModel ItemOf(string path)
    {
        var info = new FileInfo(path);
        return new FileItemViewModel(
            new ListingEntry
            {
                Name = Path.GetFileName(path), Size = info.Length, Modified = DateTimeOffset.FromFileTime(info.LastWriteTime.ToFileTime()),
                Attributes = 0x20, TypeText = "テキスト ドキュメント",
            },
            path,
            defaultIcon: null);
    }
}
