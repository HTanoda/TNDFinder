using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using TndFinder.App.Controls;
using TndFinder.Core.Layout;
using static UiShots.Scenes.GroupViewsChecks;
using static UiShots.Scenes.OverlayChecks;

namespace UiShots.Scenes;

/// <summary>
/// overlay-group-switch (feedback-3 H10 と 0.2.1 の表示を残す仕組み): 自分の窓 (親タブ 3 つ × 各 4 ペイン、残す数 3) で、
/// 重ね層に出した小窓が、親タブの切り替え (表示は隠れて残る) で閉じ、層が隠れた表示を握らないことを主張する。
/// (1) 親タブ 1 の「＋」を開いたまま親タブ 2 へ: 閉じて子 0、ViewModel も閉じ、フォーカスの依頼なし。マウスを押したままの外側の押下で待っていた
///     フォーカスの処理も、宛先 (隠れたバー) が見えなくなった時点で捨てる。
/// (2) 親タブ 1 の「他 N ▾」の一覧を開いたまま親タブ 2 へ: 同じ。
/// (3) 隠れた親タブ 1 を消す: その 4 つの PaneView と一覧の View の弱い参照が、全部の GC のあとで死んでいる (層・待っている処理が握っていない)。
/// (4) 親タブ 2 の「＋」を開いたまま窓を閉じる: 層は「窓を閉じる」で閉じ、子 0。
/// 親タブ 1 の表示に触る処理は別のメソッド (NoInlining) で行い、強い参照をこのメソッドのローカルに残さない (group-views-release と同じ決まり)。
/// </summary>
internal sealed class OverlayGroupSwitchScene : IScene
{
    public string Name => "overlay-group-switch";

    public void Run(SceneContext context)
    {
        var session = Open(context, keptGroups: 3, groups: 3);
        if (session is null)
        {
            return;
        }
        OverlayHost host;
        try
        {
            var window = session.Window;
            host = Host(window);
            var main = session.Main;
            var ready = Switch(session, main.Groups[1]) & Switch(session, main.Groups[0]);
            Isolation.Check(ready && Count(window) == (8, 4), $"準備: 親タブ 2 の表示を作って 1 へ戻った (PaneView {Count(window)})");

            // (1) 「＋」
            var requests = new int[1];
            OpenNewItemInGroup(session, 0, requests, pressOutsideWhilePressed: true);
            var waiting = host.IsWaitingForRelease;
            OverlayHost.MouseButtonsPressedOverride = () => false;
            Switch(session, main.Groups[1]);
            Isolation.Check(waiting && !host.IsWaitingForRelease && !host.IsOpen && host.ChildCount == 0 && requests[0] == 0,
                $"(1) 押したままの外側の押下で待っていたフォーカスの処理は、親タブ 2 へ切り替えて窓の上の行の結び付く相手が替わったら捨てた (待ち {waiting} → {host.IsWaitingForRelease})、依頼 {requests[0]} 回");
            Switch(session, main.Groups[0]);
            OpenNewItemInGroup(session, 0, requests, pressOutsideWhilePressed: false);
            Isolation.Check(host.IsOpen && host.ChildCount == 1, "(1) 親タブ 1 のペイン 1 の「＋」を開いた");
            Switch(session, main.Groups[1]);
            Isolation.Check(!host.IsOpen && host.ChildCount == 0 && host.LastCloseReason is OverlayCloseReason.AnchorGone or OverlayCloseReason.Owner
                    && !NewItemOpenInGroup(session, 0) && requests[0] == 0,
                $"(1) 親タブ 2 へ: 「＋」は閉じ (理由 {host.LastCloseReason})、子 0、ViewModel も閉じ、フォーカスの依頼 {requests[0]} 回");

            // (2) 「他 N ▾」の一覧
            Switch(session, main.Groups[0]);
            OpenTabsListInGroup(session, 0);
            Isolation.Check(host.IsOpen && host.ChildCount == 1, "(2) 親タブ 1 のペイン 2 の「他 N ▾」の一覧を開いた");
            Switch(session, main.Groups[1]);
            Isolation.Check(!host.IsOpen && host.ChildCount == 0 && !TabsListOpenInGroup(session, 0),
                $"(2) 親タブ 2 へ: 一覧は閉じ (理由 {host.LastCloseReason})、子 0、ViewModel も閉じた");

            // (3) 隠れた親タブ 1 を消す
            var weak = WeakViewsOfGroup(session, 0);
            session.Main.Service.RemoveGroup(session.Main.Groups[0].Model);
            Ui.WaitFor(300);
            CollectAll();
            if (Alive(weak.Panes) > 0 || Alive(weak.Lists) > 0)
            {
                // 1 回目で生きていた: 手がかりを出して必ず WARN を残し、待ってやり直す。まだ生きていれば下の主張で FAIL (黙って通さない。修正 S5)
                Isolation.Warn($"(3) 1 回目の GC のあとで、消した親タブ 1 の PaneView が生きていた: {Clues(weak, window)}");
                Ui.WaitFor(2000);
                CollectAll();
                Console.WriteLine($"  info (3) 2 秒待って GC をやり直したあと: {Clues(weak, window)}");
            }
            Isolation.Check(weak.Panes.Count == 4 && Alive(weak.Panes) == 0 && Alive(weak.Lists) == 0,
                $"(3) 消した親タブ 1 の PaneView と一覧の View の弱い参照が GC のあとで死んでいる (生きている {Alive(weak.Panes)} / {weak.Panes.Count}、{Alive(weak.Lists)} / {weak.Lists.Count})" +
                (Alive(weak.Panes) > 0 ? ": " + DescribeAlive(weak.Panes, window) : ""));

            // (4) 窓を閉じる
            OpenNewItemInGroup(session, 0, requests, pressOutsideWhilePressed: false);
            Isolation.Check(host.IsOpen, "(4) 今の親タブの「＋」を開いた");
            Isolation.CheckOffScreen(window, "overlay-group-switch の終わり");
            context.Shoot(window);
        }
        finally
        {
            OverlayHost.MouseButtonsPressedOverride = () => false;
            session.Dispose();
        }
        Isolation.Check(!host.IsOpen && host.ChildCount == 0 && host.LastCloseReason == OverlayCloseReason.WindowClosing,
            $"(4) 窓を閉じると層は「窓を閉じる」で閉じた (理由 {host.LastCloseReason}、子 {host.ChildCount})");
    }

    /// <summary>
    /// 親タブ <paramref name="group"/> のペイン 1 の「＋」を開く (名前の欄のフォーカスと一覧へのフォーカスの依頼は差し込み口)。
    /// <paramref name="pressOutsideWhilePressed"/> なら、マウスのボタンが押されている状態で外側の押下を流し、フォーカスの処理を待たせる。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void OpenNewItemInGroup(Session session, int group, int[] requests, bool pressOutsideWhilePressed)
    {
        // 窓の上の行 (アクティブな親タブのアクティブなペインのタブ。R09)。呼ぶのは、その親タブが今のときだけ
        Isolation.Check(ReferenceEquals(session.Main.ActiveGroup, session.Main.Groups[group]) && session.Main.Groups[group].Panes[0].IsActive,
            $"親タブ {group + 1} のペイン 1 が今のペイン (窓の上の行が、その「+」を出す)");
        var bar = AddressRows.TopBar(session.Window);
        bar.NewItemFocusOverride = _ => { };
        bar.FocusListRequestOverride = () => requests[0]++;
        ((Button)bar.FindName("NewButton")!).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Ui.WaitFor(300);
        if (pressOutsideWhilePressed)
        {
            OverlayHost.MouseButtonsPressedOverride = () => true;
            Host(session.Window).PressOutside();
            Ui.WaitFor(100);
        }
    }

    /// <summary>生きていた位置と、保持の道の手がかり (窓のピア・聞いているクライアント・キーボードと論理のフォーカス)。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string Clues((List<WeakReference> Panes, List<WeakReference> Lists) weak, Window window)
    {
        var panes = string.Join(", ", Enumerable.Range(0, weak.Panes.Count).Where(i => weak.Panes[i].IsAlive));
        var lists = string.Join(", ", Enumerable.Range(0, weak.Lists.Count).Where(i => weak.Lists[i].IsAlive));
        var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.FromElement(window) is not null;
        var listener = System.Windows.Automation.Peers.AutomationPeer.ListenerExists(System.Windows.Automation.Peers.AutomationEvents.StructureChanged);
        var keyboard = System.Windows.Input.Keyboard.FocusedElement?.GetType().Name ?? "null";
        var logical = System.Windows.Input.FocusManager.GetFocusedElement(window)?.GetType().Name ?? "null";
        return $"生きている PaneView の位置 [{panes}]、一覧の View の位置 [{lists}]、窓のピア {(peer ? "あり" : "なし")}、構造の変化を聞くクライアント {listener}、" +
               $"Keyboard.FocusedElement {keyboard}、窓の論理フォーカス {logical}";
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool NewItemOpenInGroup(Session session, int group) => AddressRows.TopVm(session.Main.Groups[group].Panes[0].ActiveTab!).NewItem.IsOpen;

    /// <summary>親タブ <paramref name="group"/> のペイン 2 の「他 N ▾」の一覧を本物の重ね層に開く (絞り込みの入力へのフォーカスは差し込み口)。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void OpenTabsListInGroup(Session session, int group)
    {
        var pane = session.Main.Groups[group].Panes[1];
        var strip = PaneChecks.StripOf(ViewOf(session.Window, pane)!);
        strip.OverflowListControl.FocusBoxOverride = _ => { };
        strip.FocusListRequestOverride = () => { };
        pane.TabList.ToggleCommand.Execute(null);
        Ui.WaitFor(300);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TabsListOpenInGroup(Session session, int group) => session.Main.Groups[group].Panes[1].TabList.IsOpen;
}
