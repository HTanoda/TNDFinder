namespace UiShots.Scenes;

/// <summary>address-row-narrow: ペインの幅 360。絞り込み欄は幅 150・プレースホルダー「絞り込み」、パンくずの末尾が見えている。</summary>
internal sealed class AddressRowNarrowScene : IScene
{
    public string Name => "address-row-narrow";

    public void Run(SceneContext context) =>
        AddressRowChecks.Run(context, Name, new AddressRowCase(PaneWidth: 360, FilterText: "", FilterOn: true, Interaction: false));
}
