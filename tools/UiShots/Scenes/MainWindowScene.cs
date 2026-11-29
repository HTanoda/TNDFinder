namespace UiShots.Scenes;

/// <summary>main-window: 窓の全体 (中身 1280×800)。起動直後の状態 (グループ 1、2×2 のペイン、確認用のフォルダーの一覧)。</summary>
internal sealed class MainWindowScene : IScene
{
    public string Name => "main-window";

    public void Run(SceneContext context)
    {
        Ui.WaitFor(200);
        context.Shoot();
    }
}
