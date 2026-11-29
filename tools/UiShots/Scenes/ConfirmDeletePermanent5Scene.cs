using TndFinder.App.Services;
using TndFinder.Core.Dialogs;

namespace UiShots.Scenes;

/// <summary>
/// confirm-delete-permanent-5 (ui-refresh Task 9、設計 5.12): 5 個を完全に削除 (読み取り専用を 1 個含む)。
/// 「5 個の項目を完全に削除しますか? 元に戻せません。」、名前 3 個 +「ほか 2 個」+ 注意の 1 行、警告の印。
/// </summary>
internal sealed class ConfirmDeletePermanent5Scene : IScene
{
    public string Name => "confirm-delete-permanent-5";

    public void Run(SceneContext context)
    {
        var list = ConfirmChecks.ListWith(context, "議事録_20261105.docx");
        var items = list.Items.Where(i => !i.IsDirectory).Take(5).ToArray();
        // 確認用のファイルに読み取り専用は無いので、2 個目の属性に読み取り専用 (0x1) を足して渡す (ファイルの属性は変えない)
        var targets = items.Select((i, n) => ConfirmChecks.TargetOf(i) with { Attributes = n == 1 ? i.Attributes | 0x1 : i.Attributes }).ToArray();
        var prompt = DeletePrompt.Build(targets, recyclable: false)!;
        // 対象の入っているフォルダーの行 (Task 5 F2)。長いパスは末尾を「…」で省略し、全文はホバーで出る (架空の場所)
        var request = ConfirmRequest.ForDelete(prompt, item: null) with
        {
            Folder = @"\\192.0.2.10\共有_サンプル課\02_文書\2026年度\20261106_【ABC】見積\作業中\控え_第2版\確認用の長いフォルダー名",
        };
        Isolation.Check(items.Length == 5 && request.Message == "5 個の項目を完全に削除しますか? 元に戻せません。" && request.IsWarning
                && request.ActionLabel == "完全に削除" && request.Note == "読み取り専用またはシステムの項目が含まれています。",
            $"文言「{request.Message}」/「{request.ActionLabel}」、注意「{request.Note}」 (項目 {items.Length} 個)");
        ConfirmChecks.Shoot(context, request, null,
            (dialog, _, _) => ConfirmChecks.CheckSeveral(dialog, items.Take(3).Select(i => i.Name).ToArray(), 2, request.Note));
    }
}
