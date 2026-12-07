using System.Text.Json.Serialization;
using TndFinder.Core.Layout;

namespace TndFinder.Core.Model;

public sealed class GroupModel
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string? Color { get; set; }
    public bool Locked { get; set; }
    public PaneLayout Layout { get; set; } = new();
    public List<PaneModel> Panes { get; set; } = new();
    public int ActivePaneIndex { get; set; }

    /// <summary>左ペインの表示 / 非表示をこの親タブで覚えた値 (R07)。null は覚えていない (全体の値に従う)。</summary>
    public bool? SideVisible { get; set; }

    /// <summary>
    /// 分割を減らして見えなくなったペイン (0.2.3 J08)。<see cref="Panes"/> の続きとして順番に意味がある:
    /// 親タブのペインの全体は「Panes のあとに HiddenPanes」の 1 本の列で、分割の種類が要る数だけ先頭から見える。
    /// 1 つのペインは Panes か HiddenPanes のどちらか一方にだけあり、非表示のペインはタブを 1 つ以上持つ。
    /// </summary>
    public List<PaneModel> HiddenPanes { get; set; } = new();

    /// <summary>
    /// 種類ごとに最後に使った分割の比。種類を離れるときに入れ、入るときに個数が合えば使う (無ければ既定)。
    /// JSON では知らない種類のキーを読み飛ばす (<see cref="RatiosByKindJsonConverter"/>)。
    /// </summary>
    [JsonConverter(typeof(RatiosByKindJsonConverter))]
    public Dictionary<SplitKind, double[]> RatiosByKind { get; set; } = new();

    /// <summary>全部のペイン (<see cref="Panes"/> のあとに <see cref="HiddenPanes"/>)。「全部のタブ」を対象にする処理はここを通す。</summary>
    public IEnumerable<PaneModel> AllPanes() => Panes.Concat(HiddenPanes ?? Enumerable.Empty<PaneModel>());

    /// <summary>非表示のペインの数と、そのタブの合計。</summary>
    public (int Panes, int Tabs) HiddenCounts() =>
        HiddenPanes is { } hidden ? (hidden.Count, hidden.Sum(p => p.Tabs.Count)) : (0, 0);
}
