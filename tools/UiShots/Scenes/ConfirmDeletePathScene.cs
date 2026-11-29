using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.Core.Model;
using TndFinder.Shell;
using Vanara.Windows.Shell;

namespace UiShots.Scenes;

/// <summary>
/// confirm-delete-path (ui-refresh Task 9 の修正 1): 削除の経路 (<see cref="FileListViewModel.DeleteItemsAsync"/>) を通しで確かめる。
/// 一覧の ViewModel に、今回の一時フォルダーだけを触る <see cref="ShellFileOps"/> を一時的に持たせ (<see cref="AppServices.UseFileOpsForHarness"/>)、
/// ハーネスが作ったファイルを対象に:
/// (1) 確認が「いいえ」→ シェルの削除は呼ばれず (<see cref="ShellFileOps.DeleteCalls"/> = 0)、ファイルは残り、INFO「…は中止されました」がちょうど 1 行 (区切りの \ を含まない)。
/// 確認は呼び出しが戻ったあとに出る (呼んだ直後はまだ確認の口が呼ばれていない)。進んでいる間に来た 2 つ目の削除は無視される。
/// (2) 確認が「はい」(1 回だけ) → 完全に削除で、そのファイルだけが消える (<see cref="File.GetAttributes(string)"/> が FileNotFoundException)。
/// 本物の削除は完全に削除だけ (見分けの問い合わせもごみ箱も使わない)。対象がハーネスの今回の作業フォルダーの中であることを先に主張する
/// (<see cref="ConfirmChecks.IsInHarnessWorkFolder"/>)。確認のダイアログは出さない (口はハーネスの差し替え)。
/// (3) Delete キーの経路は、見分けとシェルの削除の両方を差し替えて、表示した文言とフラグの組だけを見る (<see cref="ShownWordingSetsTheFlags"/>)。
/// 続けて知らせの形 (ボタン 1 つ) を画像にする。
/// </summary>
internal sealed class ConfirmDeletePathScene : IScene
{
    public string Name => "confirm-delete-path";

    private const string CancelledText = "delete は中止されました";

    public void Run(SceneContext context)
    {
        var services = context.Main.Services;
        if (!Isolation.Check(services is not null && services.FileOps is null, "削除の経路: 窓につないだ FileOps は無い (ハーネスの差し替えだけを使う)"))
        {
            return;
        }
        var list = ConfirmChecks.ListWith(context, "見積書.xlsx");
        var work = Path.GetDirectoryName(context.Fixture.Root)!;
        var dir = Path.Combine(work, "delete-path-" + context.Theme);
        Directory.CreateDirectory(dir);
        var keep = Path.Combine(dir, "残す確認用.txt");
        var remove = Path.Combine(dir, "消す確認用.txt");
        File.WriteAllBytes(keep, new byte[16]);
        File.WriteAllBytes(remove, new byte[16]);
        var inWork = ConfirmChecks.IsInHarnessWorkFolder(context, keep, out var whereKeep) & ConfirmChecks.IsInHarnessWorkFolder(context, remove, out var whereRemove);
        if (!Isolation.Check(inWork && list.CanModify,
                $"削除の経路: 対象はハーネスが今回の作業フォルダーに作ったファイル ({whereRemove} / 残す側 {whereKeep})、一覧は変更できる状態"))
        {
            return;
        }

        using var worker = new ShellStaWorker();
        var ops = new ShellFileOps(IntPtr.Zero, context.Log, worker);
        services!.UseFileOpsForHarness(ops);
        var aborted = false;
        try
        {
            CancelPath(list, ops, keep);
            YesPath(list, ops, keep, remove);
            aborted = !ShownWordingSetsTheFlags(list, ops, keep, recyclable: false)
                      || !ShownWordingSetsTheFlags(list, ops, keep, recyclable: true)
                      || !ShownWordingSetsTheFlags(list, ops, keep, recyclable: true, slowProbe: true);
        }
        finally
        {
            // 打ち切ったときは差し替えを外さない: 終わっていない削除が遅れて進んでも、シェルではなく差し替えに届く
            if (!aborted)
            {
                ops.DeleteOverrideForHarness = null;
                list.RecycleProbeOverride = null;
                services.UseFileOpsForHarness(null);
            }
            HarnessDialogs.Instance.AnswerYesOnce = false;
        }
        if (aborted)
        {
            return;
        }

        ConfirmChecks.Shoot(context, new ConfirmRequest("作業場を復元ポイントから戻しました。") { CancelLabel = null }, "notice");
    }

    private static void CancelPath(FileListViewModel list, ShellFileOps ops, string keep)
    {
        var stub = HarnessDialogs.Instance;
        var callsBefore = stub.ConfirmCalls;
        var linesBefore = CancelledLines();
        var item = ItemOf(keep);

        var first = list.DeleteItemsAsync(new[] { item }, permanent: true);
        var confirmedSynchronously = stub.ConfirmCalls != callsBefore;
        var second = list.DeleteItemsAsync(new[] { item }, permanent: true);
        Isolation.Check(!confirmedSynchronously, "削除の経路: 確認は呼び出しが戻ったあとに出る (呼んだ直後は確認の口がまだ呼ばれていない)");
        Isolation.Check(second.IsCompleted, "削除の経路: 進んでいる間に来た 2 つ目の削除は、その場で無視される");
        var finished = Ui.WaitUntil(() => first.IsCompleted, 10_000);

        var stillThere = false;
        try
        {
            stillThere = (File.GetAttributes(keep) & FileAttributes.Directory) == 0;
        }
        catch (FileNotFoundException)
        {
            stillThere = false;
        }
        var newLines = CancelledLines().Skip(linesBefore.Count).ToArray();
        Isolation.Check(finished && stub.ConfirmCalls == callsBefore + 1,
            $"削除の経路 (いいえ): 確認はちょうど 1 回 ({stub.ConfirmCalls - callsBefore} 回)、文言「{stub.LastRequest?.Message}」/「{stub.LastRequest?.ActionLabel}」");
        Isolation.Check(ops.DeleteCalls == 0, $"削除の経路 (いいえ): シェルの削除は呼ばれていない (DeleteCalls {ops.DeleteCalls})");
        Isolation.Check(stillThere, "削除の経路 (いいえ): ファイルは残っている (File.GetAttributes が成功)");
        Isolation.Check(newLines.Length == 1 && newLines[0].Contains("[INFO] ShellFileOps: ", StringComparison.Ordinal) && !newLines[0].Contains('\\'),
            $"削除の経路 (いいえ): INFO「…は中止されました」がちょうど 1 行 ({newLines.Length} 行)、パスの区切りを含まない");
    }

    private static void YesPath(FileListViewModel list, ShellFileOps ops, string keep, string remove)
    {
        var stub = HarnessDialogs.Instance;
        var linesBefore = CancelledLines().Count;
        stub.AnswerYesOnce = true;
        var task = list.DeleteItemsAsync(new[] { ItemOf(remove) }, permanent: true);
        var finished = Ui.WaitUntil(() => task.IsCompleted, 10_000);
        if (!Isolation.Check(finished && task.IsCompletedSuccessfully && !stub.AnswerYesOnce,
                $"削除の経路 (はい): 10 秒以内に終わった (状態 {task.Status})、「はい」は 1 回で使い切った"))
        {
            return;
        }
        var gone = false;
        try
        {
            File.GetAttributes(remove);
        }
        catch (FileNotFoundException)
        {
            gone = true;
        }
        var keepThere = true;
        try
        {
            File.GetAttributes(keep);
        }
        catch (FileNotFoundException)
        {
            keepThere = false;
        }
        Isolation.Check(ops.DeleteCalls == 1 && gone, $"削除の経路 (はい): シェルの削除が 1 回 (DeleteCalls {ops.DeleteCalls})、File.GetAttributes が FileNotFoundException");
        Isolation.Check(keepThere && CancelledLines().Count == linesBefore, "削除の経路 (はい): もう 1 つのファイルは残り、「中止されました」の行は増えていない");
    }

    /// <summary>
    /// (3) Delete キー (permanent = false) の、表示した文言とシェルへ渡すフラグの組 (final F1)。見分けは差し替え (<see cref="FileListViewModel.RecycleProbeOverride"/>:
    /// ネットワーク ドライブの「送れない」を本物のネットワークに触れずに作る)。シェルの削除も差し替え (<see cref="ShellFileOps.DeleteOverrideForHarness"/>:
    /// 対象とフラグを控えるだけ。ごみ箱にもディスクにも触れない)。「完全に削除」と表示したら WantNukeWarning を付けない (シェルの 2 つ目の確認を出さない)、
    /// 「ごみ箱へ移動」と表示したら付ける (送れなかったときの安全網)。確認した対象と、シェルへ渡した対象が同じであること。
    /// 待ちが時間切れになったら差し替えを付けたまま走りを打ち切り (<see cref="Isolation.Abort"/>)、false を返す (遅れて進んだ削除も本物のシェルへは行かない)。
    /// </summary>
    private static bool ShownWordingSetsTheFlags(FileListViewModel list, ShellFileOps ops, string keep, bool recyclable, bool slowProbe = false)
    {
        var answer = recyclable;
        if (slowProbe)
        {
            // final F5: 3 秒答えない見分け (応答の遅い共有) は、上限 1.5 秒で「送れない」の文言にする (答えは「送れる」でも待たない)
            recyclable = false;
        }
        var stub = HarnessDialogs.Instance;
        IReadOnlyList<string>? passed = null;
        ShellFileOperations.OperationFlags? passedFlags = null;
        ops.DeleteOverrideForHarness = (paths, flags) =>
        {
            passed = paths.ToArray();
            passedFlags = flags;
        };
        list.RecycleProbeOverride = _ =>
        {
            if (slowProbe)
            {
                Thread.Sleep(3000);
            }
            return answer;
        };
        var callsBefore = ops.DeleteCalls;
        stub.AnswerYesOnce = true;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var task = list.DeleteItemsAsync(new[] { ItemOf(keep) }, permanent: false);
        var finished = Ui.WaitUntil(() => task.IsCompleted, 10_000);
        var elapsed = watch.ElapsedMilliseconds;
        if (!finished)
        {
            // 差し替えは外さない (外すと、このあと進んだ削除が本物のシェルでごみ箱へ行く)
            Isolation.Abort($"削除の経路 (Delete キー、見分け{(slowProbe ? "が 3 秒答えない" : "")}): 待ちの上限までに終わらなかった (状態 {task.Status}、{elapsed} ms)");
            return false;
        }
        ops.DeleteOverrideForHarness = null;
        list.RecycleProbeOverride = null;

        var label = recyclable ? "ごみ箱へ移動" : "完全に削除";
        if (slowProbe)
        {
            Isolation.Check(finished && elapsed < 2_800,
                $"削除の経路 (見分けが 3 秒答えない): 上限 1.5 秒で確認へ進んだ ({elapsed} ms。置いていった問い合わせは自分で終わる)");
            label = "完全に削除";
        }
        var flags = passedFlags ?? default;
        var nuke = flags.HasFlag(ShellFileOperations.OperationFlags.WantNukeWarning);
        Isolation.Check(finished && !stub.AnswerYesOnce && stub.LastRequest?.ActionLabel == label,
            $"削除の経路 (表示「{label}」): 確認の文言「{stub.LastRequest?.ActionLabel}」、「はい」は 1 回で使い切った (状態 {task.Status})");
        Isolation.Check(ops.DeleteCalls == callsBefore + 1 && passed is { Count: 1 } && passed[0] == keep,
            $"削除の経路 (表示「{label}」): 確認した 1 個がそのままシェルへ渡る ({passed?.Count ?? 0} 個)");
        Isolation.Check(flags.HasFlag(ShellFileOperations.OperationFlags.NoConfirmation) && flags.HasFlag(ShellFileOperations.OperationFlags.AllowUndo)
                        && nuke == recyclable,
            $"削除の経路 (表示「{label}」): フラグ NoConfirmation + AllowUndo、WantNukeWarning {(recyclable ? "あり" : "なし")} (実際 {flags})");
        var keepThere = true;
        try
        {
            File.GetAttributes(keep);
        }
        catch (FileNotFoundException)
        {
            keepThere = false;
        }
        Isolation.Check(keepThere, $"削除の経路 (表示「{label}」): 差し替えたのでファイルは残っている");
        return true;
    }

    /// <summary>
    /// 行は、一覧が見せるのと同じ姿 (大きさ・更新日時はファイルから) で作る: 削除の直前の見直し (Task 5 F1) が、確認のあとに変わっていないことを確かめるため
    /// (作り物の値の行だと「変更された」として削除を出さない)。
    /// </summary>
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

    /// <summary>今回のログ (一時フォルダーの中) の「delete は中止されました」の行。</summary>
    private static List<string> CancelledLines() =>
        Directory.GetFiles(AppPaths.LogDir, "app-*.log")
            .OrderBy(f => f, StringComparer.Ordinal)
            .SelectMany(f =>
            {
                using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var r = new StreamReader(s);
                return r.ReadToEnd().Split('\n');
            })
            .Where(l => l.Contains(CancelledText, StringComparison.Ordinal))
            .ToList();
}
