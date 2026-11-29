using TndFinder.App.ViewModels;

namespace UiShots.Scenes;

/// <summary>
/// confirm-pinned-tab (ui-refresh Task 9、設計 5.12): ピン留めのタブを閉じる確認。文言は今までのまま、実行する側は「閉じる」、キャンセルは「キャンセル」。
/// 製品と同じ <see cref="PaneViewModel.PinnedTabCloseRequest"/> を画像にする。
/// </summary>
internal sealed class ConfirmPinnedTabScene : IScene
{
    public string Name => "confirm-pinned-tab";

    public void Run(SceneContext context)
    {
        var tab = context.Main.ActiveGroup!.Panes[0].ActiveTab!;
        var request = PaneViewModel.PinnedTabCloseRequest(tab.Title);
        Isolation.Check(request.Message == $"ピン留めしたタブ「{tab.Title}」を閉じますか?" && request.ActionLabel == "閉じる"
                && request.CancelLabel == "キャンセル" && request.Title == "TND Finder" && !request.IsWarning,
            $"文言「{request.Message}」/「{request.ActionLabel}」「{request.CancelLabel}」");
        ConfirmChecks.Shoot(context, request, null);
    }
}
