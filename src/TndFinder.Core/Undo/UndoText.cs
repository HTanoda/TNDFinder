namespace TndFinder.Core.Undo;

/// <summary>
/// 実行した結果の数え方。文は <see cref="UndoText.Result"/> が作る。<paramref name="RenamedTo"/> は別の名前で戻った最初の 1 つの実際の名前、
/// <paramref name="RenamedCount"/> は別の名前で戻った項目の数 (Codex 2 回目 N12)。
/// </summary>
public sealed record UndoReport(
    int Done,
    string? Destination,
    int MovedUnverified,
    IReadOnlyDictionary<UndoVerdict, int> Skipped,
    int Stopped,
    int WrongObject,
    int WrongPlace,
    int Failed,
    int Unconfirmed,
    IReadOnlyList<string> MovedPlaces,
    IReadOnlyList<string> UnconfirmedPlaces,
    string? RenamedTo,
    int RenamedCount);

/// <summary>知らせの文。<paramref name="Window"/> が true なら知らせの窓で出す。</summary>
public sealed record UndoNotice(string Text, bool Window);

public static class UndoText
{
    public const string Busy = "前の操作が終わってから、もう一度押してください";
    public const string Empty = "元に戻す操作はありません";
    public const string HistoryChanged = "履歴が変わったため、元に戻していません";

    /// <summary>実行した (Proceed) のに数え (報告) が無いときの知らせ (起きないはずの枝。設計書 9.4 の「結果を確かめられなかった」)。</summary>
    public const string NotConfirmed = "元に戻す操作を行いましたが、結果を確認できませんでした";

    private const string MenuBase = "元に戻す";
    private const int MaxNameLength = 40;
    private const int ShortHead = 20;
    private const int ShortTail = 17;
    private const string UnverifiedMoveNote = "ドライブをまたいだため、同じ物かどうかは確かめていません";

    /// <summary>操作の名前 (設計書 9.2)。「報告書.txt」の削除、「報告書.txt」ほか 2 個の貼り付け (移動)、ドロップ、など。</summary>
    public static string OperationName(UndoRecord record)
    {
        if (record.Kind == UndoKind.Marker)
            return MarkerName(record);

        var noun = record.Kind switch
        {
            UndoKind.Rename => "名前の変更",
            UndoKind.NewFolder or UndoKind.NewFile => "作成",
            UndoKind.Recycle => "削除",
            UndoKind.Move => "貼り付け (移動)",
            UndoKind.Copy => "貼り付け (コピー)",
            _ => "操作",
        };
        return Named(record.FirstName, record.Items.Count + record.NotUndoable, noun);
    }

    private static string MarkerName(UndoRecord marker) => marker.Marker switch
    {
        MarkerReason.PermanentDelete => Named(marker.FirstName, marker.NotUndoable, "削除"),
        MarkerReason.NewFile => Named(marker.FirstName, marker.NotUndoable, "作成"),
        MarkerReason.ShellPaste => "貼り付け",
        MarkerReason.Drop => "ドロップ",
        MarkerReason.Drag => "ドラッグ",
        MarkerReason.Properties => "プロパティ",
        MarkerReason.ShellMenu => "右クリックのメニューの項目",
        _ => Named(marker.FirstName, 1, "操作"),
    };

    /// <summary>「名前」の…、「名前」ほか N 個の…。名前が無ければ…だけ。</summary>
    private static string Named(string? name, int total, string noun)
    {
        if (string.IsNullOrEmpty(name))
            return noun;
        var shown = ShortenName(name);
        return total > 1 ? $"「{shown}」ほか {total - 1} 個の{noun}" : $"「{shown}」の{noun}";
    }

    private static string ShortenName(string name) =>
        name.Length <= MaxNameLength ? name : string.Concat(name.AsSpan(0, ShortHead), "…", name.AsSpan(name.Length - ShortTail));

    /// <summary>メニューの行 (設計書 9.2)。履歴が空・進行中は灰色。</summary>
    public static (string Text, bool Enabled) MenuLine(UndoRecord? top, bool inProgress)
    {
        if (top is null || inProgress)
            return (MenuBase, false);
        var op = OperationName(top);
        return top.Kind == UndoKind.Marker ? ($"{MenuBase}: (戻せません) {op}", true) : ($"{MenuBase}: {op}", true);
    }

    public static string MarkerNotice(UndoRecord marker) => $"直前の操作 ({OperationName(marker)}) は元に戻せません";

    /// <summary>実行した (Proceed) あとの知らせ。確かめた範囲だけを言い、戻さなかった理由を必ず言う。</summary>
    public static UndoNotice Result(UndoRecord record, UndoReport report)
    {
        var op = OperationName(record);
        // 窓: 別の物・別の場所・確かめられなかったが在るとき、または 1 つも戻らなかったとき (P01。戻せなかった記録は履歴から外れるので、
        // 読んで閉じるまで次の Ctrl+Z を届かせない)。1 つでも戻したときは、状態バー (隠していれば窓)
        var window = report.WrongObject + report.WrongPlace + report.Unconfirmed > 0 || report.Done + report.MovedUnverified == 0;
        var skipped = report.Skipped
            .Where(kv => kv.Key != UndoVerdict.Go && kv.Value > 0)
            .OrderBy(kv => kv.Key)
            .Select(kv => (Verdict: kv.Key, Count: kv.Value))
            .ToList();
        var skippedTotal = skipped.Sum(s => s.Count);
        var otherHappened = report.Stopped + report.WrongObject + report.WrongPlace + report.Failed + report.Unconfirmed > 0;
        var anything = report.Done > 0 || report.MovedUnverified > 0 || skippedTotal > 0 || otherHappened;

        var parts = new List<string>();
        var skippedIsHeadline = false;

        if (report.Done > 0)
        {
            parts.Add($"{op}{Wo(op)}元に戻しました{DestinationNote(report.Destination)}");
        }
        else if (report.MovedUnverified > 0)
        {
            parts.Add($"{op}{Wo(op)}{MovedTo(report.Destination)}移しました ({UnverifiedMoveNote})");
        }
        else if (skippedTotal > 0 && !otherHappened)
        {
            parts.Add(NothingUndoneSentence(record, skipped));
            skippedIsHeadline = true;
        }
        else if (!anything)
        {
            parts.Add("元に戻しませんでした");
        }

        if (!skippedIsHeadline)
        {
            foreach (var (verdict, count) in skipped)
                parts.Add($"{count} 個は戻していません ({Reason(verdict)})");
        }
        if (report.Done > 0 && report.MovedUnverified > 0)
            parts.Add($"{report.MovedUnverified} 個は{MovedTo(report.Destination)}移しました ({UnverifiedMoveNote})");
        if (!string.IsNullOrEmpty(report.RenamedTo) && report.Done + report.MovedUnverified > 0)
        {
            parts.Add(report.RenamedCount >= 2
                ? $"元の場所に同じ名前の物ができていたため、「{report.RenamedTo}」ほか {report.RenamedCount - 1} 個を、別の名前で戻しました"
                : $"元の場所に同じ名前の物ができていたため、「{report.RenamedTo}」の名前で戻しました");
        }
        if (report.Stopped > 0)
            parts.Add($"{report.Stopped} 個は、元の場所へ移す途中で止まりました。元の場所と今の場所の両方を確かめてください");
        if (report.WrongPlace > 0)
            parts.Add($"{report.WrongPlace} 個は、別の場所へ動かしたかもしれません");
        if (report.WrongObject > 0)
            parts.Add($"元に戻す操作を行いましたが、{report.WrongObject} 個は、動かした物が、操作した物と違うかもしれません");
        if (report.WrongPlace + report.WrongObject > 0 && report.MovedPlaces.Count > 0)
            parts.Add("動かした先:\n" + string.Join("\n", report.MovedPlaces));
        if (report.Failed > 0)
            parts.Add($"{report.Failed} 個は、元に戻せませんでした。詳細はログ (logs/app-YYYYMMDD.log) を確認してください");
        if (report.Unconfirmed > 0)
        {
            parts.Add($"{NotConfirmed} ({report.Unconfirmed} 個)");
            if (report.UnconfirmedPlaces.Count > 0)
                parts.Add("確かめる場所:\n" + string.Join("\n", report.UnconfirmedPlaces));
        }
        AddNotUndoable(parts, record);

        return new UndoNotice(string.Join(window ? "\n" : "。", parts), window);
    }

    /// <summary>実行しなかった (NothingToUndo / KeepUnverifiable / DropUnverifiable) ときの知らせ。どれも知らせの窓 (P01。気づかずに Ctrl+Z を続けて押さないように)。</summary>
    public static UndoNotice NotUndone(UndoRecord record, UndoDecision decision)
    {
        switch (decision.Outcome)
        {
            case UndoOutcome.KeepUnverifiable:
                return new UndoNotice("対象を確認できなかったため、元に戻していません。つながってから、もう一度押してください", true);
            case UndoOutcome.DropUnverifiable:
                return new UndoNotice($"対象を確認できないため、この操作 ({OperationName(record)}) を履歴から外しました", true);
            case UndoOutcome.NothingToUndo:
                var counts = decision.Verdicts
                    .Where(v => v != UndoVerdict.Go)
                    .GroupBy(v => v)
                    .OrderBy(g => g.Key)
                    .Select(g => (Verdict: g.Key, Count: g.Count()))
                    .ToList();
                var parts = new List<string> { NothingUndoneSentence(record, counts) };
                AddNotUndoable(parts, record);
                return new UndoNotice(string.Join("\n", parts), true);
            default:
                throw new ArgumentException("Proceed has no notice of its own; use Result", nameof(decision));
        }
    }

    /// <summary>「元の場所 (行き先) へ」。行き先が分からなければ「元の場所へ」。</summary>
    private static string MovedTo(string? destination) =>
        string.IsNullOrEmpty(destination) ? "元の場所へ" : $"元の場所 ({destination}) へ";

    private static string NothingUndoneSentence(UndoRecord record, IReadOnlyList<(UndoVerdict Verdict, int Count)> skipped)
    {
        if (skipped.Count == 0)
            return "元に戻しませんでした: 戻せる物がありません";
        if (skipped.Count == 1 && skipped[0].Count == 1 && record.Items.Count == 1 && !string.IsNullOrEmpty(record.FirstName))
            return $"元に戻しませんでした: 「{ShortenName(record.FirstName)}」は、{Reason(skipped[0].Verdict)}";
        return "元に戻しませんでした: " + string.Join("。", skipped.Select(s => $"{s.Count} 個は、{Reason(s.Verdict)}"));
    }

    private static void AddNotUndoable(List<string> parts, UndoRecord record)
    {
        if (record.NotUndoable <= 0)
            return;
        // 貼り付け (移動) の数は、記録に入らなかった項目 (動かなかったかもしれない物を含む)。確かめた範囲だけを言う (設計書 9.4。Task 13b の B6)
        parts.Add(record.Kind switch
        {
            // ごみ箱に入っていても記録できなかった項目を含むので、「完全に削除された」とは言わない (通しのレビュー V1)
            UndoKind.Recycle => $"{record.NotUndoable} 個は、ごみ箱へ送れなかったか、記録できなかったため、戻していません",
            UndoKind.Move => $"{record.NotUndoable} 個は、記録できなかったため戻していません",
            _ => $"{record.NotUndoable} 個は、初めから戻せない物でした",
        });
    }

    private static string Reason(UndoVerdict verdict) => verdict switch
    {
        UndoVerdict.Gone => "もうありません",
        UndoVerdict.Replaced => "別の物に置き換わっています",
        UndoVerdict.Changed => "操作のあとに変わっています",
        UndoVerdict.NotEmpty => "中に物があります",
        UndoVerdict.Blocked => "元の場所に同じ名前の物があります",
        UndoVerdict.ParentGone => "元のフォルダーがありません",
        UndoVerdict.ParentReplaced => "元のフォルダーが別の物に替わっています",
        UndoVerdict.NotRecyclable => "ごみ箱へ送れない場所になっています",
        UndoVerdict.Unverifiable => "中身を確かめられません",
        _ => "戻せません",
    };

    /// <summary>操作の名前が「)」で終わるときは、読みやすいよう「を」の前に空白を置く。</summary>
    private static string Wo(string op) => op.EndsWith(')') ? " を" : "を";

    /// <summary>戻した先。フォルダーのパスは「 へ」、「ごみ箱」のような名前は「へ」。</summary>
    private static string DestinationNote(string? destination)
    {
        if (string.IsNullOrEmpty(destination))
            return "";
        return destination.Contains('\\') ? $" ({destination} へ)" : $" ({destination}へ)";
    }
}
