using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.Core.Dialogs;
using TndFinder.Shell;

namespace UiShots.Scenes;

/// <summary>
/// confirm-delete-permanent-1 (ui-refresh Task 9、設計 5.12): Shift+Delete で 1 個を完全に削除 (警告の印、「完全に削除」)。
/// 続けて、本物の削除を 1 回だけ確かめる: ハーネスが今回の一時フォルダーに作ったファイルを <see cref="ShellFileOps.DeleteAsync"/> (permanent) で
/// 直接消し (確認の画面は通さない)、シェルの確認が出ずに (呼び出しが塞がらずに) 終わり、<see cref="File.GetAttributes(string)"/> が
/// <see cref="FileNotFoundException"/> を出すこと。ごみ箱へ送る削除はしない (利用者のごみ箱に物が入る)。ほかの場所は消さない。
/// </summary>
internal sealed class ConfirmDeletePermanent1Scene : IScene
{
    public string Name => "confirm-delete-permanent-1";

    public void Run(SceneContext context)
    {
        var list = ConfirmChecks.ListWith(context, "手順書.pdf");
        var item = list.Items.Single(i => i.Name == "手順書.pdf");
        var prompt = DeletePrompt.Build(new[] { ConfirmChecks.TargetOf(item) }, recyclable: false)!;
        var detail = FileListViewModel.DetailOf(item);
        // 対象の入っているフォルダーの行 (Task 5 F2。架空のネットワークの場所)
        var request = ConfirmRequest.ForDelete(prompt, detail) with { Folder = @"\\192.0.2.10\共有_サンプル課\02_文書" };
        Isolation.Check(request.Message == "この項目を完全に削除しますか? 元に戻せません。" && request.ActionLabel == "完全に削除" && request.IsWarning,
            $"文言「{request.Message}」/「{request.ActionLabel}」、警告あり");
        ConfirmChecks.Shoot(context, request, null, (dialog, root, _) => ConfirmChecks.CheckSingleItem(dialog, root, detail));

        RealPermanentDelete(context);
    }

    private static void RealPermanentDelete(SceneContext context)
    {
        // 確認用のフォルダー (一覧が見ている) の外で、今回の一時フォルダーの中 (終了時に丸ごと消える)
        var work = Path.GetDirectoryName(context.Fixture.Root)!;
        var dir = Path.Combine(work, "delete-probe-" + context.Theme);
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "消す確認用.txt");
        File.WriteAllBytes(file, new byte[16]);
        var inWork = ConfirmChecks.IsInHarnessWorkFolder(context, file, out var where);
        if (!Isolation.Check(inWork && (File.GetAttributes(file) & FileAttributes.Directory) == 0,
                $"本物の削除: 対象はハーネスが今回の作業フォルダーに作ったファイル 1 個 ({where})"))
        {
            return;
        }

        using var worker = new ShellStaWorker();
        var ops = new ShellFileOps(IntPtr.Zero, context.Log, worker);
        var task = ops.DeleteAsync(new[] { file }, permanent: true);
        var finished = Ui.WaitUntil(() => task.IsCompleted, 10_000);
        if (!Isolation.Check(finished && task.IsCompletedSuccessfully,
                $"本物の削除: DeleteAsync(permanent) が 10 秒以内に終わった (シェルの確認で塞がれていない。状態 {task.Status})"))
        {
            return;
        }
        var gone = false;
        try
        {
            File.GetAttributes(file);
        }
        catch (FileNotFoundException)
        {
            gone = true;
        }
        Isolation.Check(gone, "本物の削除: File.GetAttributes が FileNotFoundException (無い) を出す");
        Isolation.CheckOffScreen(context.Window, "本物の削除の後");
    }
}
