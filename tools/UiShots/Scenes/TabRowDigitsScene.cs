using System.Windows;
using System.Windows.Controls;
using TndFinder.App.Controls;

namespace UiShots.Scenes;

/// <summary>
/// tab-row-digits (feedback-3 の調査で見つかった穴、TabRowPanel の「他 N」の幅の控え): 行の上限 1、子 100 個の <see cref="TabRowPanel"/> を窓の外で単独に作って測る。
/// 「他 N」の幅は N の桁ごとに控える。1 回目は全部の数 (100 = 3 桁) の幅で並べて隠れた数 h1、2 回目は h1 の桁の幅で並べ直して h2。
/// 幅の控えが正しければ、子の幅と使える幅を選ぶと h1 = 10 (2 桁)、h2 = 9 (1 桁) になり、控えに無い 1 桁を引いて KeyNotFoundException を投げる、というのが調査の読み。
/// 実際に測ると再現しなかった (下の注)。子とボタンは架空の物 (Border と、タブバーと同じ見た目の Button)。窓・フォーカス・入力には触れない。
/// </summary>
internal sealed class TabRowDigitsScene : IScene
{
    public string Name => "tab-row-digits";

    public void Run(SceneContext context)
    {
        // 本物の「他 N ▾」と同じ見た目のボタン (タブバーの TabMoreButtonStyle)。窓には入れない
        var strip = PaneChecks.StripOf(PaneChecks.ViewOf(context, context.Main.ActiveGroup!.Panes[0]));
        var style = (Style)strip.Resources["TabMoreButtonStyle"];
        var more = new Button { Style = style };
        double WidthOf(string label)
        {
            var probe = new Button { Style = style, Content = label };
            probe.Measure(new Size(double.PositiveInfinity, 26));
            return probe.DesiredSize.Width;
        }
        var m3 = WidthOf(TabRowPanel.MoreLabel(999));
        var m2 = WidthOf(TabRowPanel.MoreLabel(99));
        var diff = m3 - m2;
        if (!Isolation.Check(diff > 0.5, $"「他 999」と「他 99」の幅の差がある ({m3:0.###} / {m2:0.###})"))
        {
            return;
        }
        const int count = 100;
        // 子の幅 w、使える幅 A = 91 w + M2 + 差 / 2 (差 = M3 - M2 < 2 w)。1 回目 (3 桁の幅 M3): 表示 floor(91 - 差 / 2w) = 90、隠れた 10 (2 桁)。
        // 2 回目 (2 桁の幅 M2): 表示 floor(91 + 差 / 2w) = 91、隠れた 9 (1 桁)。全部は入らない: 100 w > A ⇔ 9 w > M2 + 差 / 2 (w = (M2 + 差) / 9 + 0.5 で満たす)
        var child = (m2 + diff) / 9 + 0.5;
        var available = 91 * child + m2 + diff / 2;
        var panel = new TabRowPanel { MaxRows = 1, MoreButton = more };
        for (var i = 0; i < count; i++)
        {
            panel.Children.Add(new Border { Width = child, Height = 26 });
        }
        Exception? thrown = null;
        try
        {
            panel.Measure(new Size(available, 26));
        }
        catch (KeyNotFoundException ex)
        {
            thrown = ex;
        }
        // 再現しなかった (2026-11-14): 2 回目の並べ直しも隠れた 10 のまま。パネルは控えに無い桁の代表 (「他 99」) を書いてすぐ測るが、
        // ボタン自身は測り直しの印が付かないので (中の文字だけが無効になる)、直前の文字の幅が返り、1 回目と同じ幅で並べ直す。
        // そのため h2 は h1 と同じ桁になり、控えに無い桁を引かない。この場面は「例外が出ない」ことの見張り (修正前のコードでも通る) と、数の記録
        Console.WriteLine($"  info 子 {count} 個・幅 {child:0.###}・使える幅 {available:0.###}・「他 999」{m3:0.###}・「他 99」{m2:0.###}: 隠れた {panel.HiddenCount}、文字 {more.Content}、表示 {panel.DisplayOrder.Count}");
        Isolation.Check(thrown is null && panel.HiddenCount + panel.DisplayOrder.Count == count,
            $"見張り: 控えに無い桁を引く配置を作っても KeyNotFoundException は出ない (例外 {thrown?.GetType().Name ?? "なし"}、隠れた {panel.HiddenCount} + 表示 {panel.DisplayOrder.Count} = {count})");
    }
}
