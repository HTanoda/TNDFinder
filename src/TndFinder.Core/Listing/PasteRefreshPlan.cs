namespace TndFinder.Core.Listing;

/// <summary>
/// 貼り付けのあとの追加の読み直し (Task 5 F6)。シェルは貼り付けを頼まれると戻り、大きな転送は戻ったあとも続く。今の読み直しは戻った直後と 1.5 秒後の 2 回だけなので、
/// 見張りの効かないフォルダー (ネットワークの見張りを切っている・付け直しを止めている) では一覧が古いまま残りうる。
/// そのフォルダーに生きた見張りが無いときだけ、戻ってから <see cref="ExtraAt"/> の時刻に読み直しを足す (間を広げながら)。
/// 見張りがあるとき・タブが別のフォルダーへ移ったときは足さない / やめる。
/// </summary>
public static class PasteRefreshPlan
{
    /// <summary>シェルが戻ってからの、追加の読み直しの時刻 (5 秒・15 秒・60 秒)。</summary>
    public static readonly IReadOnlyList<TimeSpan> ExtraAt = new[]
    {
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(15),
        TimeSpan.FromSeconds(60),
    };

    /// <summary><paramref name="step"/> 回目 (0 から) の追加の読み直しまでの待ち (前の回からの間)。もう無ければ null。</summary>
    public static TimeSpan? DelayBefore(int step) =>
        step < 0 || step >= ExtraAt.Count ? null : ExtraAt[step] - (step == 0 ? TimeSpan.Zero : ExtraAt[step - 1]);

    /// <summary>次の追加の読み直しをするか: 同じフォルダーを表示したままで、生きた見張りが無いときだけ。</summary>
    public static bool Continue(bool sameFolder, bool watched) => sameFolder && !watched;
}
