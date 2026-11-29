using TndFinder.Core.Layout;

namespace TndFinder.Core.Tests.Layout;

/// <summary>窓の中の重ね層の閉じる条件とフォーカスの規則 (feedback-3 H10)。</summary>
public class OverlayRulesTests
{
    [Fact]
    public void Non_client_presses_are_the_button_down_and_double_click_messages_of_every_button()
    {
        // WM_NC{L,R,M,X}BUTTONDOWN と DBLCLK。離す (UP)・移動・当たり判定 (WM_NCHITTEST) は押下ではない
        var presses = Enumerable.Range(0, 0x400).Where(OverlayRules.IsNonClientPress).ToArray();

        Assert.Equal(new[] { 0xA1, 0xA3, 0xA4, 0xA6, 0xA7, 0xA9, 0xAB, 0xAD }, presses);
    }

    [Fact]
    public void User_dismissals_are_the_outside_press_escape_title_bar_press_and_resize()
    {
        // 利用者が窓の中で閉じた: 持ち主はキーボードをペインへ戻す。非アクティブ化・基準が消えた・差し替え・持ち主・窓を閉じる、では戻さない
        var user = Enum.GetValues<OverlayCloseReason>().Where(OverlayRules.IsUserDismiss).ToArray();

        Assert.Equal(new[] { OverlayCloseReason.OutsidePress, OverlayCloseReason.Escape, OverlayCloseReason.NonClientPress, OverlayCloseReason.WindowResized },
            user);
    }

    [Fact]
    public void Focus_returns_for_user_dismissals_and_owner_paths_and_only_logically_when_the_window_is_inactive()
    {
        // null = 持ち主の経路 (中身の Esc・キャンセル・確定・作成の知らせ)。非アクティブ化は論理フォーカスだけ。基準が消えた・差し替え・持ち主・窓を閉じる・命令では戻さない
        var active = new[] { (OverlayCloseReason?)null }.Concat(Enum.GetValues<OverlayCloseReason>().Select(r => (OverlayCloseReason?)r))
            .Select(r => $"{r?.ToString() ?? "owner"}:{OverlayRules.ReturnMode(r, true)}/{OverlayRules.ReturnMode(r, false)}").ToArray();

        Assert.Equal(new[]
        {
            "owner:Real/LogicalOnly", "OutsidePress:Real/LogicalOnly", "Escape:Real/LogicalOnly", "NonClientPress:Real/LogicalOnly",
            "WindowDeactivated:LogicalOnly/LogicalOnly", "WindowResized:Real/LogicalOnly", "AnchorGone:None/None", "Replaced:None/None",
            "Owner:None/None", "WindowClosing:None/None", "Command:None/None",
        }, active);
    }

    [Fact]
    public void Only_a_title_bar_press_skips_waiting_for_the_release()
    {
        // 非クライアントの押下の離しは WM_NC*BUTTONUP で、窓の PreviewMouseUp には来ない: 待たずにその場で戻す
        var waits = new[] { (OverlayCloseReason?)null }.Concat(Enum.GetValues<OverlayCloseReason>().Select(r => (OverlayCloseReason?)r))
            .Where(r => !OverlayRules.WaitsForRelease(r)).ToArray();

        Assert.Equal(new OverlayCloseReason?[] { OverlayCloseReason.NonClientPress }, waits);
    }

    [Theory]
    [InlineData(true, false, OverlayFocusOwner.Nowhere, false, OverlayFocusStep.Now)]
    [InlineData(true, false, OverlayFocusOwner.Content, false, OverlayFocusStep.Now)]
    [InlineData(true, false, OverlayFocusOwner.Content, true, OverlayFocusStep.Now)]
    [InlineData(true, true, OverlayFocusOwner.Content, false, OverlayFocusStep.AfterRelease)]
    [InlineData(true, true, OverlayFocusOwner.Nowhere, false, OverlayFocusStep.AfterRelease)]
    [InlineData(true, true, OverlayFocusOwner.Nowhere, true, OverlayFocusStep.Skip)]
    [InlineData(false, false, OverlayFocusOwner.Nowhere, false, OverlayFocusStep.Skip)]
    [InlineData(false, true, OverlayFocusOwner.Content, false, OverlayFocusStep.Skip)]
    [InlineData(true, false, OverlayFocusOwner.Elsewhere, false, OverlayFocusStep.Skip)]
    [InlineData(true, true, OverlayFocusOwner.Elsewhere, false, OverlayFocusStep.Skip)]
    public void Focus_moves_only_to_a_visible_target_when_nothing_else_took_it_and_waits_once_for_the_release(
        bool targetVisible, bool mousePressed, OverlayFocusOwner owner, bool retried, OverlayFocusStep expected)
    {
        Assert.Equal(expected, OverlayRules.FocusStep(targetVisible, mousePressed, owner, retried));
    }
}
