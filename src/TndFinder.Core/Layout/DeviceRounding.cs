namespace TndFinder.Core.Layout;

/// <summary>
/// WPF のレイアウトの丸め (UseLayoutRounding。UIElement.RoundLayoutValue) と同じ規則で、DIP の長さを画面のデバイス ピクセルの
/// 整数倍に丸める (feedback-1 Task 9 修正 1)。丸めた縁の太さと、それを覆うタブバーの重なりを同じ値にするため。
/// 半分のときは偶数へ (Math.Round の既定。WPF と同じ): 1.25 倍の 2.5 px は 2 px、1.5 倍の 1.5 px は 2 px。
/// </summary>
public static class DeviceRounding
{
    /// <summary><paramref name="dip"/> を <paramref name="scale"/> (DPI の倍率、1.0 = 96 DPI) のデバイス ピクセルの整数倍に丸めた DIP。</summary>
    public static double Round(double dip, double scale)
    {
        if (!(scale > 0) || double.IsNaN(scale) || double.IsInfinity(scale) || Math.Abs(scale - 1) < 1e-9)
        {
            return Math.Round(dip);
        }
        var r = Math.Round(dip * scale) / scale;
        return double.IsNaN(r) || double.IsInfinity(r) ? dip : r;
    }
}
