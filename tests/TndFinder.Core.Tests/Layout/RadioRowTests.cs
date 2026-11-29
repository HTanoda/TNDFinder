using TndFinder.Core.Layout;

namespace TndFinder.Core.Tests.Layout;

public class RadioRowTests
{
    [Theory]
    [InlineData(0, 7, true, 1)]
    [InlineData(4, 7, true, 5)] // 1 行目の末尾 (5 個目) から 2 行目の先頭へ
    [InlineData(6, 7, true, 0)] // 末尾から先頭へ回る
    [InlineData(0, 7, false, 6)] // 先頭から末尾へ回る
    [InlineData(5, 7, false, 4)] // 2 行目の先頭から 1 行目の末尾へ
    [InlineData(-1, 7, true, 0)] // 選択なし: 次は先頭
    [InlineData(-1, 7, false, 6)] // 選択なし: 前は末尾
    [InlineData(9, 7, true, 0)]
    [InlineData(0, 1, true, 0)]
    [InlineData(0, 0, true, -1)]
    public void Step_moves_in_order_and_wraps(int index, int count, bool forward, int expected)
    {
        Assert.Equal(expected, RadioRow.Step(index, count, forward));
    }

    [Fact]
    public void Seven_steps_forward_visit_every_swatch_once()
    {
        var seen = new List<int>();
        var i = 0;
        for (var n = 0; n < 7; n++)
        {
            seen.Add(i);
            i = RadioRow.Step(i, 7, true);
        }
        Assert.Equal(Enumerable.Range(0, 7), seen);
        Assert.Equal(0, i);
    }
}
