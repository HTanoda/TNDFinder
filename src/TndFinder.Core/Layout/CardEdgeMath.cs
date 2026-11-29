namespace TndFinder.Core.Layout;

/// <summary>
/// ペインのカードの縁 (外と内の 2 つの輪) の太さ。どれもデバイス ピクセルの整数 (ui-refresh Task 5)。
/// <para>
/// 縁の全体は 2 DIP をデバイス ピクセルに丸めた値 (2 以上)、内の輪 (非アクティブなペインで Stroke で描く 1 DIP の線) は 1 DIP を丸めた値
/// (1 以上、全体 − 1 以下)、外の輪 (非アクティブなペインでは Base、地と同じ色で見えない) は残り。丸めは WPF と同じ偶数への丸め
/// (<see cref="DeviceRounding"/> と同じ規則)。アクティブなペインは両方の輪を Accent で描くので、縁の形はどちらの状態でも同じで、
/// アクティブになっても中身の位置は動かない。
/// </para>
/// <para>
/// 全体 / 内 / 外: 100 % 2 / 1 / 1、125 % 2 / 1 / 1、150 % 3 / 2 / 1、175 % 4 / 2 / 2、200 % 4 / 2 / 2、250 % 5 / 2 / 3。
/// 以前 (feedback-1 Task 9) はタブバーがカードの縁に重なる量も決めていたが、タブの列がカードの中に入ったので要らない。
/// </para>
/// </summary>
public static class CardEdgeMath
{
    /// <param name="scale">DPI の倍率 (1.0 = 96 DPI)。0 以下・NaN・無限大は 1.0 として扱う。</param>
    public static (int OuterPx, int InnerPx) EdgePx(double scale)
    {
        if (!(scale > 0) || double.IsInfinity(scale))
        {
            scale = 1;
        }
        var edge = Math.Max(2, (int)Math.Round(2 * scale));
        var inner = Math.Clamp((int)Math.Round(scale), 1, edge - 1);
        return (edge - inner, inner);
    }
}
