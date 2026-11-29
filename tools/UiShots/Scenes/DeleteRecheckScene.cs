using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.Core.Dialogs;
using TndFinder.Core.Model;
using TndFinder.Shell;

namespace UiShots.Scenes;

/// <summary>
/// delete-recheck (Task 5 F1): 削除の確認のあと、対象が入れ替わっていたら消さない。
/// 確認の口 (<see cref="HarnessDialogs.DuringNextConfirm"/>) の最中に、ハーネスが今回の作業フォルダーに作ったファイルを書き換える・消す・フォルダーに物を足す
/// (確認ダイアログを開いている間に、ほかの人が対象を変えた、を作る)。シェルの削除はいつも差し替え (<see cref="ShellFileOps.DeleteOverrideForHarness"/>:
/// 対象とフラグを控えるだけ。ごみ箱にもディスクにも触れない)。主張: 変わっていた → 削除を出さない (差し替えが呼ばれない) と知らせ /
/// 無くなっていた → それを外して残りだけ / 全部無い → 何もしない / 見に行けなかった → 出さない。Shift+Delete と Delete の両方。
/// 選択が 1000 個のときの見直しの時間も測る (今回の作業フォルダーのローカルのファイル。共有での時間は要手動確認)。
/// </summary>
internal sealed class DeleteRecheckScene : IScene
{
    public string Name => "delete-recheck";

    public void Run(SceneContext context)
    {
        var services = context.Main.Services;
        if (!Isolation.Check(services is not null && services.FileOps is null, "見直し: 窓につないだ FileOps は無い (ハーネスの差し替えだけを使う)"))
        {
            return;
        }
        var list = ConfirmChecks.ListWith(context, "見積書.xlsx");
        var work = Path.GetDirectoryName(context.Fixture.Root)!;
        var dir = Path.Combine(work, "delete-recheck-" + context.Theme + (context.HighContrast ? "-hc" : ""));
        Directory.CreateDirectory(dir);

        using var worker = new ShellStaWorker();
        var ops = new ShellFileOps(IntPtr.Zero, context.Log, worker);
        IReadOnlyList<string>? passed = null;
        ops.DeleteOverrideForHarness = (paths, _) => passed = paths.ToArray();
        list.RecycleProbeOverride = _ => true;
        services!.UseFileOpsForHarness(ops);
        var aborted = false;
        try
        {
            bool Case(string label, bool permanent, string[] names, Action<string[]> during, string[] expectDeleted, string? expectNotice,
                Func<string, DeleteNow>? recheck = null, Action<string[]>? whileQueued = null, Func<bool>? after = null, bool expectConfirm = true)
            {
                var caseDir = Path.Combine(dir, label);
                Directory.CreateDirectory(caseDir);
                var paths = names.Select(n => Path.Combine(caseDir, n)).ToArray();
                foreach (var p in paths)
                {
                    if (p.EndsWith("フォルダー", StringComparison.Ordinal))
                    {
                        Directory.CreateDirectory(p);
                    }
                    else
                    {
                        File.WriteAllBytes(p, new byte[16]);
                    }
                }
                if (paths.Any(p => p.EndsWith("フォルダー", StringComparison.Ordinal)))
                {
                    // フォルダーを作った直後は、親の索引の更新日時が追いつく前のことがある。控えを取る前に落ち着かせる
                    Ui.WaitFor(2500);
                }
                var inWork = paths.All(p => ConfirmChecks.IsInHarnessWorkFolder(context, p, out _));
                if (!Isolation.Check(inWork && ops.DeleteOverrideForHarness is not null && list.CanModify,
                        $"見直し ({label}): 対象はハーネスの今回の作業フォルダーの中、シェルの削除は差し替え、一覧は変更できる状態"))
                {
                    aborted = true;
                    return false;
                }
                var items = paths.Select(ItemOf).ToArray();
                var stub = HarnessDialogs.Instance;
                var noticesBefore = stub.Notices.Count;
                passed = null;
                ops.RecheckOverrideForHarness = recheck;
                var confirmed = false;
                stub.DuringNextConfirm = _ =>
                {
                    during(paths);
                    confirmed = true;
                };
                stub.AnswerYesOnce = true;
                // 列で待つ間の変化 (T1 (a)): 作業用スレッドに先の仕事を入れておき、確認のあと (見直しが UI の側なら済んだあと) に対象を変えてから放す
                using var gate = new ManualResetEventSlim();
                if (whileQueued is not null)
                {
                    _ = worker.RunAsync(() => gate.Wait(30_000));
                }
                // 最終レビュー B の FB4: 見直しでやめたときは、知らせを出す時点で読み直しを頼んである (控えるだけ。主張は下で)
                var refreshBefore = list.RefreshRequests;
                int? refreshAtNotice = null;
                stub.DuringNextNotify = _ => refreshAtNotice = list.RefreshRequests - refreshBefore;
                var task = list.DeleteItemsAsync(items, permanent);
                if (whileQueued is not null)
                {
                    Ui.WaitUntil(() => confirmed, 10_000);
                    Ui.WaitFor(800);
                    whileQueued(paths);
                    gate.Set();
                }
                var finished = Ui.WaitUntil(() => task.IsCompleted, 40_000);
                if (!finished)
                {
                    Isolation.Abort($"見直し ({label}): 待ちの上限までに終わらなかった (状態 {task.Status})");
                    aborted = true;
                    return false;
                }
                ops.RecheckOverrideForHarness = null;
                var notices = stub.Notices.Skip(noticesBefore).ToArray();
                var expected = expectDeleted.Select(n => Path.Combine(caseDir, n)).ToArray();
                if (expectConfirm)
                {
                    Isolation.Check(stub.DuringNextConfirm is null && !stub.AnswerYesOnce, $"見直し ({label}): 確認が 1 回あった (最中の書き換えを使い切った)");
                }
                else
                {
                    Isolation.Check(stub.DuringNextConfirm is not null && stub.AnswerYesOnce, $"見直し ({label}): 確認は出ていない");
                    stub.DuringNextConfirm = null;
                    stub.AnswerYesOnce = false;
                }
                Isolation.Check(expected.Length == 0 ? passed is null : passed is not null && passed.SequenceEqual(expected),
                    $"見直し ({label}): シェルへ渡した対象 {(passed is null ? "なし (削除を出さない)" : string.Join(" / ", passed.Select(Path.GetFileName)))}"
                    + $" (期待 {(expected.Length == 0 ? "なし" : string.Join(" / ", expectDeleted))})");
                Isolation.Check(expectNotice is null ? notices.Length == 0 : notices.Length == 1 && notices[0] == expectNotice,
                    $"見直し ({label}): 知らせ {(notices.Length == 0 ? "なし" : "「" + string.Join("」「", notices) + "」")} (期待 {(expectNotice is null ? "なし" : "「" + expectNotice + "」")})");
                stub.DuringNextNotify = null;
                if (expectNotice?.StartsWith("一覧に表示されていた内容から", StringComparison.Ordinal) == true)
                {
                    Isolation.Check(refreshAtNotice is >= 1,
                        $"見直し ({label}): 知らせを出す時点で一覧の読み直しを頼んである (頼んだ回数 {refreshAtNotice?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "知らせなし"}、期待 1 以上)");
                }
                if (after is not null)
                {
                    after();
                }
                return true;
            }

            void Rewrite(string p) => File.WriteAllBytes(p, new byte[32]);
            const string Changed1 = "一覧に表示されていた内容から 1 個の項目が変わっていたため、削除をやめました。一覧を読み直します。確かめて、もう一度やり直してください";

            // 時間切れ (T1 (c)): 1 項目の読み取りを 1 秒かかるようにして、100 個を確かめさせる (同時に 8 個 → 10 秒の上限を超える)。数えた読み取りの数で、
            // 時間切れのあとに残りの読み取りが止まったかを見る
            var reads = 0;
            var readsAtReturn = 0;
            DeleteNow SlowRead(string p)
            {
                Interlocked.Increment(ref reads);
                Thread.Sleep(1000);
                // 読めた項目は「無い」にする (見に行けなかった項目があると、時間切れより先にそちらの知らせになるため)
                return DeleteNow.Missing;
            }

            var ok = Case("unchanged", permanent: true, new[] { "見積書_控え.txt" }, _ => { }, new[] { "見積書_控え.txt" }, null)
                && Case("replaced-permanent", permanent: true, new[] { "見積書_控え.txt", "メモ_控え.txt" }, p => Rewrite(p[0]), Array.Empty<string>(), Changed1)
                && Case("replaced-recycle", permanent: false, new[] { "見積書_控え.txt" }, p => Rewrite(p[0]), Array.Empty<string>(), Changed1)
                && Case("one-gone", permanent: true, new[] { "見積書_控え.txt", "メモ_控え.txt" }, p => File.Delete(p[1]), new[] { "見積書_控え.txt" },
                    "1 個はすでにありませんでした")
                && Case("all-gone", permanent: false, new[] { "見積書_控え.txt", "メモ_控え.txt" }, p => { File.Delete(p[0]); File.Delete(p[1]); },
                    Array.Empty<string>(), "2 個はすでにありませんでした")
                // T1 (b): フォルダーの日時を自分では進めない。中にファイルを足した直後に見直す (親の索引の値はまだ前のまま)
                && Case("folder-grew", permanent: true, new[] { "作業中フォルダー" },
                    p => File.WriteAllBytes(Path.Combine(p[0], "足した.txt"), new byte[4]),
                    Array.Empty<string>(), Changed1)
                // T1 (a): 確認のあと、作業用スレッドの列で待つ間に対象が変わった
                && Case("changed-while-queued", permanent: true, new[] { "見積書_控え.txt" }, _ => { }, Array.Empty<string>(), Changed1,
                    whileQueued: p => Rewrite(p[0]))
                && Case("unreachable", permanent: true, new[] { "見積書_控え.txt" }, _ => { }, Array.Empty<string>(),
                    "対象を確認できなかったため、削除をやめました", recheck: _ => DeleteNow.Unreachable)
                // 修正 T1b: 索引の値と開いた値がずっと違う相手 (共有) を作る: 読み取りは、索引の値 = 行の値、開いた値 = 行の値 + 5 秒をいつも返す。
                // 押してから何も変わっていないので消す (T1 のままでは、開いた値を行の値と比べて毎回やめていた)
                && Case("folder-index-differs", permanent: true, new[] { "共有の箱フォルダー" }, _ => { }, new[] { "共有の箱フォルダー" }, null,
                    recheck: p => DeleteNow.Present(true, 0, ItemStat.ReadForRecheck(p).Modified, ItemStat.ReadForRecheck(p).Modified.AddSeconds(5)))
                // 修正 T1b: 押した時点にフォルダーを確かめられなかったら、確認を出さない
                && Case("folder-unreachable-at-press", permanent: true, new[] { "届かない箱フォルダー" }, _ => { }, Array.Empty<string>(),
                    "対象を確認できなかったため、削除をやめました", recheck: _ => DeleteNow.Unreachable, expectConfirm: false)
                && Case("timed-out", permanent: true, Enumerable.Range(1, 100).Select(i => $"確認用_{i:000}.txt").ToArray(), _ => { }, Array.Empty<string>(),
                    "対象を時間内に確認できなかったため、削除をやめました", recheck: SlowRead,
                    after: () =>
                    {
                        readsAtReturn = Volatile.Read(ref reads);
                        Ui.WaitFor(3000);
                        var later = Volatile.Read(ref reads) - readsAtReturn;
                        return Isolation.Check(readsAtReturn < 100 && later <= DeleteRecheck.MaxParallel,
                            $"見直し (timed-out): 時間切れのあとは残りの読み取りを止める (返ったときに {readsAtReturn} / 100 個、そのあと 3 秒で {later} 個。走っていた {DeleteRecheck.MaxParallel} 個まで)");
                    });
            if (ok)
            {
                MeasureThousand(context, dir);
            }
        }
        finally
        {
            // 打ち切ったときは差し替えを外さない: 終わっていない削除が遅れて進んでも、シェルではなく差し替えに届く
            if (!aborted)
            {
                ops.DeleteOverrideForHarness = null;
                list.RecycleProbeOverride = null;
                ops.RecheckOverrideForHarness = null;
                services.UseFileOpsForHarness(null);
            }
            HarnessDialogs.Instance.AnswerYesOnce = false;
            HarnessDialogs.Instance.DuringNextConfirm = null;
        }
    }

    /// <summary>選択 1000 個・5000 個の見直しの時間 (今回の作業フォルダーのローカルのファイル、製品と同じ <see cref="ItemStat.ReadBatch"/>)。共有での時間は要手動確認。</summary>
    private static void MeasureThousand(SceneContext context, string dir)
    {
        foreach (var count in new[] { 1000, 5000 })
        {
            var many = Path.Combine(dir, "many-" + count);
            Directory.CreateDirectory(many);
            var paths = Enumerable.Range(1, count).Select(i => Path.Combine(many, $"確認用_{i:00000}.txt")).ToArray();
            foreach (var p in paths)
            {
                File.WriteAllBytes(p, new byte[8]);
            }
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var now = ItemStat.ReadBatch(paths, null, DeleteRecheck.TimeLimit);
            var ms = watch.ElapsedMilliseconds;
            var present = now.Count(n => n.Kind == DeleteNowKind.Present);
            Isolation.Check(present == count && ms < DeleteRecheck.TimeLimit.TotalMilliseconds,
                $"見直し ({count} 個、ローカル): {ms} ms で全部 Present ({present} 個)、上限 {DeleteRecheck.TimeLimit.TotalSeconds} 秒より短い (同時に {DeleteRecheck.MaxParallel} 個)");
        }
        // 修正 T1b: 押した時点のフォルダーの読み取り (確認が出る前の待ちに足される時間。ごみ箱の見分けと同じ待ちの中で並んで走る)
        foreach (var count in new[] { 1, 100, 1000 })
        {
            var folders = Path.Combine(dir, "folders-" + count);
            Directory.CreateDirectory(folders);
            var paths = Enumerable.Range(1, count).Select(i => Path.Combine(folders, $"確認用の箱_{i:0000}")).ToArray();
            foreach (var p in paths)
            {
                Directory.CreateDirectory(p);
            }
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var now = ItemStat.ReadBatch(paths, null, DeleteRecheck.TimeLimit);
            var ms = watch.Elapsed.TotalMilliseconds;
            var opened = now.Count(n => n is { Kind: DeleteNowKind.Present, IsDirectory: true, OpenedModified: not null });
            Isolation.Check(opened == count, $"押した時点のフォルダーの読み取り ({count} 個、ローカル): {ms:0.0} ms、開いた値を読めた {opened} 個");
        }
        _ = context;
    }

    /// <summary>
    /// 一覧の行と同じ値の行を作る: 種類・大きさ・更新日時は一覧の列挙と同じ読み方 (<see cref="ItemStat.ReadForRecheck"/> = 親の索引の値。
    /// Shell のテストが一覧の列挙の値と一致することを固定している)。
    /// </summary>
    private static FileItemViewModel ItemOf(string path)
    {
        var now = ItemStat.ReadForRecheck(path);
        var entry = new ListingEntry
        {
            Name = Path.GetFileName(path),
            IsDirectory = now.IsDirectory,
            Size = now.Size,
            Modified = now.Modified,
            Attributes = now.IsDirectory ? 0x10u : 0x20u,
            TypeText = now.IsDirectory ? "ファイル フォルダー" : "テキスト ドキュメント",
        };
        return new FileItemViewModel(entry, path, defaultIcon: null);
    }
}
