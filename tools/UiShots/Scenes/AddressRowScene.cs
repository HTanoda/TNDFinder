namespace UiShots.Scenes;

/// <summary>
/// address-row: アドレス行 (ui-refresh Task 6、設計書 5.7)。ペインの幅 900、絞り込みは空。部位の確認は <see cref="AddressRowChecks"/>。
/// ここでは続けて、タブの切り替えで欄の文字が替わること・list.filter でフォーカスと全選択・消去の ×・Esc も確かめる。
/// </summary>
internal sealed class AddressRowScene : IScene
{
    public string Name => "address-row";

    public void Run(SceneContext context) =>
        AddressRowChecks.Run(context, Name, new AddressRowCase(PaneWidth: 900, FilterText: "", FilterOn: true, Interaction: true));
}
