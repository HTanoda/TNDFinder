using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace TndFinder.App.Controls;

/// <summary>
/// UI オートメーションに、データ項目ごとの ItemAutomationPeer ではなく、ふつうの要素として見せる ItemsControl
/// (子はビジュアルツリーの順: 各項目のテンプレートの TextBlock・ボタンなど。AutomationId での見つけ方は変わらない)。
/// グループの切り替えで ItemsSource が替わる、ペインの中の項目の並び (タブバーのタブ、パンくずのクラム) に使う。
/// <para>
/// 理由 (最終レビューの Important #1): UI オートメーションのクライアントが購読しているとき (Popup などの窓を 1 回出すと、外部のクライアントが
/// 購読を始めることがある。開発機で確認)、ItemsControl の既定のピアは ItemsSource が替わるたびに全項目分のデータ項目のピアを作り直して
/// 通知する。レイアウトのたびの AutomationPeer.UpdateSubtree がグループの切り替えの UI スレッドの時間の大半になり、200 ms を超えていた
/// (開発機、「+」を 1 回開いた後: 83〜254 ms → タブバーをこのピアにして 68〜177 ms)。
/// </para>
/// </summary>
public sealed class PlainPeerItemsControl : ItemsControl
{
    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
}
