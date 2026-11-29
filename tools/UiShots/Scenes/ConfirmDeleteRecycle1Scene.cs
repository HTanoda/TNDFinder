using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.Core.Dialogs;

namespace UiShots.Scenes;

/// <summary>
/// confirm-delete-recycle-1 (ui-refresh Task 9、設計 5.12): Delete で 1 個をごみ箱へ。「この項目をごみ箱へ移動しますか?」/「ごみ箱へ移動」、
/// 項目のアイコンと 4 行 (名前・種類・サイズ・更新日時。一覧が持っている値)。ダイアログは出さずに中身を画像にする (<see cref="ConfirmChecks"/>)。
/// </summary>
internal sealed class ConfirmDeleteRecycle1Scene : IScene
{
    public string Name => "confirm-delete-recycle-1";

    public void Run(SceneContext context)
    {
        var list = ConfirmChecks.ListWith(context, "見積書.xlsx");
        var item = list.Items.Single(i => i.Name == "見積書.xlsx");
        var prompt = DeletePrompt.Build(new[] { ConfirmChecks.TargetOf(item) }, recyclable: true)!;
        var detail = FileListViewModel.DetailOf(item);
        // 対象の入っているフォルダーの行 (Task 5 F2)。画像に利用者の一時フォルダーのパスを写さないよう、架空の場所にする
        var request = ConfirmRequest.ForDelete(prompt, detail) with { Folder = @"D:\共有_サンプル課\02_文書" };
        Isolation.Check(request.Message == "この項目をごみ箱へ移動しますか?" && request.ActionLabel == "ごみ箱へ移動" && !request.IsWarning
                && request.Title == "削除の確認" && request.CancelLabel == "キャンセル",
            $"文言「{request.Title}」「{request.Message}」/「{request.ActionLabel}」「{request.CancelLabel}」、警告なし");
        ConfirmChecks.Shoot(context, request, null, (dialog, root, _) => ConfirmChecks.CheckSingleItem(dialog, root, detail));
    }
}
