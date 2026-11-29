using System.Windows;

namespace TndFinder.App.Services;

/// <summary>
/// 本物のマウスの取り込み (<see cref="UIElement.CaptureMouse"/> / <see cref="UIElement.ReleaseMouseCapture"/>) の差し込み口 (0.2.3 Task 11)。
/// 取り込みは画面外の窓からでも利用者の本物のマウスを奪うので、確認用ハーネスは開始時に「記録するだけ」の口を入れる
/// (<see cref="Controls.FocusSeam"/> と同じ作り: 製品のコードは設定しない。既定は本物の呼び出し)。
/// 今これを通すのは子タブのドラッグ (<see cref="Controls.TabStrip"/>) と親タブのドラッグ (<see cref="Views.GroupBar"/>、Task 13) だけ。記録だけの口では要素は本当には取り込まないので、
/// 「ドラッグ中か」は取り込みの状態 (IsMouseCaptured) ではなく、ドラッグ自身の状態で判断する。
/// </summary>
internal static class MouseCaptureSeam
{
    private static int _realCalls;

    private static readonly Func<UIElement, bool> RealCapture = element =>
    {
        Interlocked.Increment(ref _realCalls);
        return element.CaptureMouse();
    };

    private static readonly Action<UIElement> RealRelease = element =>
    {
        Interlocked.Increment(ref _realCalls);
        if (element.IsMouseCaptured)
        {
            element.ReleaseMouseCapture();
        }
    };

    /// <summary>取り込む。取り込めたら true。既定は本物の <see cref="UIElement.CaptureMouse"/>。</summary>
    internal static Func<UIElement, bool> Capture { get; set; } = RealCapture;

    /// <summary>放す (取り込んでいなければ何もしない)。既定は本物の <see cref="UIElement.ReleaseMouseCapture"/>。</summary>
    internal static Action<UIElement> Release { get; set; } = RealRelease;

    /// <summary>取り込みか放しのどちらかが本物の呼び出しのままか (ハーネスは false であることを窓を作る前に確かめる)。</summary>
    internal static bool IsReal => ReferenceEquals(Capture, RealCapture) || ReferenceEquals(Release, RealRelease);

    /// <summary>本物の取り込み・放しが呼ばれた回数 (ハーネスは 0 であることを走りの終わりに確かめる。製品では数えるだけ)。</summary>
    internal static int RealCalls => Volatile.Read(ref _realCalls);
}
