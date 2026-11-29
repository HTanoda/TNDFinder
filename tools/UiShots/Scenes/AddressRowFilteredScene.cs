namespace UiShots.Scenes;

/// <summary>address-row-filtered: ペインの幅 900、絞り込みの文字あり。「Ctrl+E」の代わりに消去の ×。list.filter では文字が全選択になる。</summary>
internal sealed class AddressRowFilteredScene : IScene
{
    public string Name => "address-row-filtered";

    public void Run(SceneContext context) =>
        AddressRowChecks.Run(context, Name, new AddressRowCase(PaneWidth: 900, FilterText: "見積 *.xlsx", FilterOn: true, Interaction: true));
}
