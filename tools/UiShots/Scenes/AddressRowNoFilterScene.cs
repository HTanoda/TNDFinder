namespace UiShots.Scenes;

/// <summary>address-row-no-filter: Features.FilterBar が false。絞り込み欄だけが消え、パンくず欄が幅いっぱいになる (ペインの幅 900)。</summary>
internal sealed class AddressRowNoFilterScene : IScene
{
    public string Name => "address-row-no-filter";

    public void Run(SceneContext context) =>
        AddressRowChecks.Run(context, Name, new AddressRowCase(PaneWidth: 900, FilterText: "", FilterOn: false, Interaction: false));
}
