using TndFinder.Core.Clipboard;
using TndFinder.Core.Logging;
using TndFinder.Shell;

namespace TndFinder.App.Services;

/// <summary>
/// 切り取りの印 (N01。設計書 2026-11-21 の 4.1、4.2。<see cref="AppServices.CutMarks"/>)。アプリに 1 つ。UI スレッドだけが触る。
/// 印を持ち、入口 (<see cref="On"/>) で <see cref="CutMarkCheck.Next"/> を当てる。変わったら <see cref="Changed"/> を上げ、一覧は項目の
/// <c>IsCut</c> を当て直す (<see cref="ViewModels.MainViewModel"/> が全部の一覧へ配る)。
/// <para>
/// クリップボードは開かない・中身を読まない: 読むのは、開かずに読める値 (<see cref="ShellContextMenuHost.ReadClipboardStamp"/>) だけ。
/// 確認用ハーネスのプロセスでは (<see cref="IsolateForHarness"/>)、差し替え (<see cref="StampOverride"/>) が無ければ値は「読めない」で、本物を読まない。
/// </para>
/// </summary>
public sealed class CutMarkService
{
    private const string Module = "Cut";

    private readonly AppLog _log;

    public CutMarkService(AppLog log)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    /// <summary>
    /// 確認用ハーネスのプロセスが立てる (<c>tools/UiShots</c> の Program)。立っている間、<see cref="StampOverride"/> が無ければ値は「読めない」(default) で、
    /// 本物を読まない。メインウインドウは、クリップボードの知らせの聞き手を登録しない (Task 3)。製品のコードは立てない。
    /// </summary>
    internal static bool IsolateForHarness { get; set; }

    /// <summary>確認用ハーネスの場面だけが設定する: 開かずに読む値の代わり。製品のコードは設定しない (既定 null)。</summary>
    internal Func<ClipboardStamp>? StampOverride { get; set; }

    /// <summary>値を読んだ回数 (差し替え・隔離の「読めない」を含む。<see cref="Before"/> は含まない。確認用)。</summary>
    internal int StampReads { get; private set; }

    /// <summary>今の印 (無ければ null)。</summary>
    public CutMark? Mark { get; private set; }

    /// <summary>印が変わるたびに進む (付けた・消した・置き換えた。番号を進めただけでは進めない)。一覧は最後に当てた値を覚える。</summary>
    public int Version { get; private set; }

    /// <summary><see cref="Version"/> が進んだ時。UI スレッド。</summary>
    public event Action? Changed;

    /// <summary>この項目 (parsing name。大文字と小文字は畳む) が、今の印に入っているか。</summary>
    public bool IsCut(string parsingName) => Mark is { } mark && mark.Contains(parsingName);

    /// <summary>verb の直前に控える、今の更新番号 (読めなければ 0)。投げない。</summary>
    public uint Before()
    {
        try
        {
            if (StampOverride is { } read)
            {
                return read().Sequence;
            }
            return IsolateForHarness ? 0u : ShellContextMenuHost.ClipboardSequence();
        }
#pragma warning disable CA1031 // 投げない形。読めない = 0 (印を付けない側に倒れる)
        catch (Exception ex)
        {
            _log.Warn(Module, $"クリップボードの更新番号を読めませんでした ({ex.GetType().Name})");
            return 0;
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// 入口の 1 つの関数 (設計書 4.2 の表)。<see cref="CutMarkCheck.NeedsStamp"/> が false なら値を読まない。値を 1 回読み、<see cref="CutMarkCheck.Next"/> を当てる。
    /// <b>投げない</b>: 途中の例外はログに書き、印を消す (分からないときは薄くしない側。設計書 5 章の 4)。
    /// </summary>
    /// <param name="before">verb の直前に <see cref="Before"/> で控えた番号 (見直しだけの出来事では使わない)。</param>
    /// <param name="paths">verb に渡した項目のパス (印を付ける出来事だけ)。</param>
    public void On(ClipboardEvent ev, uint before = 0, IReadOnlyList<string>? paths = null)
    {
        var current = Mark;
        CutMark? next;
        var marked = false;
        ClipboardStamp now = default;
        try
        {
            if (CutMarkCheck.NeedsStamp(current, ev))
            {
                now = ReadStamp();
            }
            next = CutMarkCheck.Next(current, ev, before, now, paths);
            marked = ev is ClipboardEvent.CutSucceeded or ClipboardEvent.MenuCut && CutMarkCheck.CanMark(before, now, paths);
        }
#pragma warning disable CA1031 // 投げない形 (入口は貼り付けの帳簿のあとなど、投げてはいけない所から呼ばれる)。分からない = 印を消す
        catch (Exception ex)
        {
            _log.Warn(Module, $"切り取りの印を決められませんでした。印を消します ({ev}、{ex.GetType().Name})");
            next = null;
        }
#pragma warning restore CA1031
        Set(current, next, marked, ev, before, now, paths);
    }

    /// <summary>
    /// 開かずに読める値を 1 回読む (Esc の取りやめの前の確かめ。0.3.3、Codex 6 の指摘 4)。差し替え (<see cref="StampOverride"/>) と隔離 (<see cref="IsolateForHarness"/>) は
    /// <see cref="On"/> と同じ。<b>投げない</b>: 読めなければ default (持ち主 0・番号 0 = 空にしない側)。
    /// </summary>
    internal ClipboardStamp ReadNow()
    {
        try
        {
            return ReadStamp();
        }
#pragma warning disable CA1031 // 投げない形。読めない = default (空にしない側に倒れる)
        catch (Exception ex)
        {
            _log.Warn(Module, $"クリップボードの値を読めませんでした ({ex.GetType().Name})");
            return default;
        }
#pragma warning restore CA1031
    }

    private ClipboardStamp ReadStamp()
    {
        StampReads++;
        if (StampOverride is { } read)
        {
            return read();
        }
        return IsolateForHarness ? default : ShellContextMenuHost.ReadClipboardStamp();
    }

    private void Set(CutMark? current, CutMark? next, bool marked, ClipboardEvent ev, uint before, ClipboardStamp now, IReadOnlyList<string>? paths)
    {
        var marking = ev is ClipboardEvent.CutSucceeded or ClipboardEvent.MenuCut;
        if (!marked && (next is not null || current is null))
        {
            // 新しい印ではない: 前の印のまま (見直しで番号だけ進めた物を含む)、か印なしのまま。知らせない
            Mark = next;
            if (marking)
            {
                _log.Info(Module, $"切り取りの印を付けませんでした ({ev}、{paths?.Count ?? 0} 個、理由: {WhyNotMarked(before, now, paths)}。前の印は{(next is null ? "無い" : "残す")})");
            }
            return;
        }
        Mark = next;
        Version++;
        if (next is not null)
        {
            _log.Info(Module, $"切り取りの印を付けました ({ev}、{next.Count} 個)");
        }
        else if (marking)
        {
            _log.Info(Module, $"切り取りの印を付けず、前の印を消しました ({ev}、{paths?.Count ?? 0} 個、理由: {WhyNotMarked(before, now, paths)})");
        }
        else
        {
            _log.Info(Module, $"切り取りの印を消しました ({ev}、{current!.Count} 個、理由: {WhyCleared(ev, before, now, current)})");
        }
        try
        {
            Changed?.Invoke();
        }
#pragma warning disable CA1031 // 投げない形。一覧の当て直しの失敗は、ログだけ
        catch (Exception ex)
        {
            _log.Error(Module, "切り取りの印の変化を一覧に当てられませんでした", ex);
        }
#pragma warning restore CA1031
    }

    private static string WhyNotMarked(uint before, ClipboardStamp now, IReadOnlyList<string>? paths)
    {
        if (before == 0 || now.Sequence == 0)
        {
            return "番号が読めない";
        }
        if (now.Sequence == before)
        {
            return "番号が進んでいない";
        }
        if (!now.HasShellItems)
        {
            return "項目なし";
        }
        if (now.Owner != 0 && !now.OwnerInThisProcess)
        {
            return "持ち主がほかのプロセス";
        }
        if (paths is not { Count: > 0 })
        {
            return "項目なし";
        }
        return "不明";
    }

    private static string WhyCleared(ClipboardEvent ev, uint before, ClipboardStamp now, CutMark mark)
    {
        switch (ev)
        {
            case ClipboardEvent.CopySucceeded:
            case ClipboardEvent.MenuCopy:
                // 右クリックのコピーは、番号が進んでいなくても消す (値は読まない。設計書 4.2)
                return "コピーした";
            case ClipboardEvent.Emptied:
                return "クリップボードを空にした";
        }
        if (now.Sequence == 0)
        {
            return "番号が読めない";
        }
        if (ev is ClipboardEvent.VerbFailed or ClipboardEvent.MenuOther
            && (before == 0 || now.Sequence != before))
        {
            return "番号が進んだ";
        }
        if (!now.HasShellItems)
        {
            return "項目なし";
        }
        return mark.Owner == 0 ? "番号が変わった (持ち主なし)" : "持ち主が変わった";
    }
}
