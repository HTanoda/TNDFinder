using TndFinder.Core.Layout;

namespace TndFinder.Core.Tests.Layout;

public class TitleBarMathTests
{
    // 1920×1080 のモニター、下にタスクバー 48 px。最大化した窓は枠の分 (8 px) だけ四方へはみ出す
    private static readonly PixelRect Work = new(0, 0, 1920, 1032);

    [Fact]
    public void MaximizedOverhang_is_the_part_outside_the_work_area()
    {
        var window = new PixelRect(-8, -8, 1928, 1040);

        Assert.Equal(new PixelEdges(8, 8, 8, 8), TitleBarMath.MaximizedOverhang(window, Work));
    }

    [Fact]
    public void MaximizedOverhang_on_a_monitor_left_of_the_primary_with_the_taskbar_on_top()
    {
        // 主モニターの左の 1280×1024 (作業領域は上のタスクバー 40 px を除く)。150 % の枠は 11 px
        var work = new PixelRect(-1280, 40, 0, 1024);
        var window = new PixelRect(-1291, 29, 11, 1035);

        Assert.Equal(new PixelEdges(11, 11, 11, 11), TitleBarMath.MaximizedOverhang(window, work));
    }

    [Fact]
    public void MaximizedOverhang_is_zero_when_the_window_is_inside()
    {
        // タスクバーを自動的に隠す設定で、Windows が下だけ 1 px あけた場合も、内側は 0 (負にしない)
        var window = new PixelRect(0, 0, 1920, 1031);

        Assert.Equal(new PixelEdges(0, 0, 0, 0), TitleBarMath.MaximizedOverhang(window, Work));
    }

    // 窓 (100,100)-(1100,700)、右端に 46×40 の操作ボタン 3 つ、サイズ変更の帯 8 px
    private static readonly PixelRect Window = new(100, 100, 1100, 700);
    private static readonly PixelRect Min = new(962, 100, 1008, 140);
    private static readonly PixelRect Max = new(1008, 100, 1054, 140);
    private static readonly PixelRect Close = new(1054, 100, 1100, 140);
    private static readonly PixelEdges Resize = new(8, 8, 8, 8);

    private static CaptionButton Hit(int x, int y, bool maximized = false) =>
        TitleBarMath.HitCaptionButton(x, y, Window, maximized, Resize, Min, Max, Close);

    [Theory]
    [InlineData(985, 120, CaptionButton.Minimize)]
    [InlineData(1030, 120, CaptionButton.Maximize)]
    [InlineData(1008, 139, CaptionButton.Maximize)]
    [InlineData(1070, 120, CaptionButton.Close)]
    [InlineData(1070, 140, CaptionButton.None)] // ボタンの下 (ツールバー)
    [InlineData(960, 120, CaptionButton.None)] // ボタンの左 (ドラッグの空き)
    public void HitCaptionButton_finds_the_button_under_the_point(int x, int y, CaptionButton expected)
    {
        Assert.Equal(expected, Hit(x, y));
    }

    [Theory]
    [InlineData(1030, 103)] // 最大化ボタンの上の帯 → 上へのサイズ変更
    [InlineData(1095, 120)] // 閉じるボタンの右の帯 → 右へのサイズ変更
    [InlineData(1098, 102)] // 右上の角
    public void HitCaptionButton_leaves_the_resize_border_to_the_default_handling(int x, int y)
    {
        Assert.Equal(CaptionButton.None, Hit(x, y));
    }

    [Theory]
    [InlineData(1030, 103, CaptionButton.Maximize)]
    [InlineData(1095, 120, CaptionButton.Close)]
    [InlineData(1098, 102, CaptionButton.Close)]
    public void HitCaptionButton_when_maximized_has_no_resize_border(int x, int y, CaptionButton expected)
    {
        Assert.Equal(expected, Hit(x, y, maximized: true));
    }
}
