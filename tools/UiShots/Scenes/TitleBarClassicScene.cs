namespace UiShots.Scenes;

/// <summary>
/// title-bar-classic: <c>appearance.customTitleBar</c> = false の窓 (設定は窓を作るときに読むので、別の窓を画面外にもう 1 つ開く)。
/// OS 標準のタイトルバーのまま (WindowChrome なし、自前のタイトルバーの行は隠れる)、親タブはその下の Base の行にあり、
/// 選択中の親タブだけが Surface で下のツールバーとつながる。
/// </summary>
internal sealed class TitleBarClassicScene : IScene
{
    public string Name => "title-bar-classic";

    public void Run(SceneContext context)
    {
        using var session = context.OpenSession(customTitleBar: false);
        if (session is null)
        {
            return;
        }
        Ui.WaitFor(300);
        TitleBarChecks.Run(context, session.Window, custom: false);
        context.Shoot(session.Window);
    }
}
