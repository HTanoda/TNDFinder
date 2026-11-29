using TndFinder.Core.Model;

namespace TndFinder.Core.Workspaces;

/// <summary>起動のときに作業場をどこから読むか (<see cref="StartupRecovery.Plan"/>)。</summary>
public enum StartupLoadKind
{
    /// <summary>保存済みの行をそのまま使う (正常に読めた)。</summary>
    Saved,

    /// <summary>初めての起動 (行が無く、復元ポイントも退避したデータベースも無い)。既定の作業場と取り込みのウィザード。</summary>
    FirstRun,

    /// <summary>立て直す: 復元ポイントを新しい順に試す (どれも駄目なら既定の作業場)。</summary>
    Recover,

    /// <summary>立て直しが要るのに、復元ポイントが新しい版の形式: 何も書かずに起動をやめる (A7 と同じ知らせ。Task 6 D5)。</summary>
    RefuseNewer,
}

/// <summary>復元ポイントの削除 (期限・個数) を止める印をどうするか (<see cref="StartupRecovery.HoldAfter"/>)。</summary>
public enum PruneHoldChange
{
    /// <summary>そのまま。</summary>
    Keep,

    /// <summary>止める (立て直しに失敗して既定の作業場に落ちた)。</summary>
    TurnOn,

    /// <summary>止めるのをやめる (正常に読み込めた)。</summary>
    TurnOff,
}

/// <summary>作業場の行の状態 (起動のとき)。</summary>
public enum WorkspaceRowState
{
    /// <summary>行が無い。</summary>
    Absent,

    /// <summary>読めて、検査を通った (直した物を含む)。</summary>
    Usable,

    /// <summary>行はあるが、読めない・形が正しくない (JSON が壊れた、文字列でない、検査で拒まれた)。</summary>
    Broken,
}

/// <summary>復元ポイントの置き場所 (snapshots.db) の状態 (Task 6 D1: 「読めなかった」を「無い」と読まない)。</summary>
public enum RestorePointStore
{
    /// <summary>snapshots.db が無い (「無い」と言われた)。</summary>
    Missing,

    /// <summary>開けて、0 件。</summary>
    Empty,

    /// <summary>開けて、1 件以上。</summary>
    HasPoints,

    /// <summary>あるはずだが確かめられない (開けない・一覧が失敗・在るかを確かめられない)。</summary>
    Unreadable,

    /// <summary>より新しい版の TND Finder が作った snapshots.db (触らない。Task 6 D5)。</summary>
    Newer,
}

/// <summary>上書きの前のデータベースの写しのあと、起動をどうするか (<see cref="StartupRecovery.AfterBackupCopy"/>。Task 6 Q2)。</summary>
public enum BackupCopyOutcome
{
    /// <summary>続ける (写せた・写しが要らなかった)。</summary>
    Continue,

    /// <summary>続けるが、その起動で 1 回知らせる (読めて直した行の写しを残せなかった)。</summary>
    ContinueWithNotice,

    /// <summary>起動をやめる (壊れた行の写しを残せなかった: 上書きしない)。</summary>
    Stop,
}

/// <summary>復元ポイントの削除を止めているか (Task 6 E3)。</summary>
public enum PruneHoldState
{
    /// <summary>止めていない。</summary>
    Off,

    /// <summary>止めている (印のファイルが残っているので、次の起動でも止まる)。</summary>
    On,

    /// <summary>この起動の間だけ止めている (印を書けなかった。次の起動では保証できない)。</summary>
    OnThisRunOnly,
}

/// <summary>
/// 起動のときの作業場の立て直し (Task 6 A3・A4・D1)。どれも純粋な関数 (App は結果に従う)。
/// </summary>
public static class StartupRecovery
{
    /// <summary>
    /// どこから読むか。行が無くても、復元ポイントがある・置き場所を確かめられない・退避したデータベースがある、なら初めての起動ではない
    /// (立て直しの途中で落ちた。A4。読めなかったときは守る側: D1)。
    /// </summary>
    public static StartupLoadKind Plan(bool dbRecovered, WorkspaceRowState row, RestorePointStore points, bool hasQuarantinedDb)
    {
        if (!dbRecovered && row == WorkspaceRowState.Usable)
        {
            // 作業場が正常に読めた: 復元ポイントの状態に依らず続ける (新しい版の snapshots.db は使わずに知らせるだけ)
            return StartupLoadKind.Saved;
        }
        // ここから先は、立て直しが要る・初めての起動かもしれない。新しい版の復元ポイントには触らず起動をやめる (D5)
        if (points == RestorePointStore.Newer)
        {
            return StartupLoadKind.RefuseNewer;
        }
        if (dbRecovered || row == WorkspaceRowState.Broken)
        {
            return StartupLoadKind.Recover;
        }
        return points is RestorePointStore.HasPoints or RestorePointStore.Unreadable || hasQuarantinedDb
            ? StartupLoadKind.Recover
            : StartupLoadKind.FirstRun;
    }

    /// <summary>上書きの前にデータベースの写しを残すか (行はあるが使えないとき。DB を作り直したときは退避済み)。</summary>
    public static bool NeedsBackupCopy(bool dbRecovered, WorkspaceRowState row) => !dbRecovered && row == WorkspaceRowState.Broken;

    /// <summary>
    /// 上書きの前にデータベースの写しを残すか (Task 6 N7): 行が壊れていたとき、または読めたが直した (<paramref name="repairs"/> が 1 以上。
    /// 閉じたタブの上限での切り詰めも数える: N12) とき。最初の保存 (2 秒後) で直した形が元の行を上書きするので、その前に残す。
    /// DB を作り直したときは退避済みなので残さない。
    /// </summary>
    /// <summary>
    /// 上書きの前の写し (<see cref="NeedsBackupCopy(bool, WorkspaceRowState, int)"/>) のあと、起動をどうするか (Task 6 Q2)。
    /// 写せた → 続ける。写せなかった: 壊れた行はやめる (立て直しの保存で、残せなかった行を上書きしない)。
    /// 読めて直した行 (直した数 ≥ 1) は続け、その起動で 1 回知らせる (写しは読めた行の 2 つ目の安全網。やめると、ディスクの空き不足などで
    /// 起動のたびに締め出される。閉じたタブの 201 → 200 の切り詰めだけでも当たる)。
    /// </summary>
    public static BackupCopyOutcome AfterBackupCopy(WorkspaceRowState row, int repairs, bool copied)
    {
        if (copied)
        {
            return BackupCopyOutcome.Continue;
        }
        if (row == WorkspaceRowState.Usable && repairs > 0)
        {
            return BackupCopyOutcome.ContinueWithNotice;
        }
        return row == WorkspaceRowState.Broken ? BackupCopyOutcome.Stop : BackupCopyOutcome.Continue;
    }

    /// <summary>読めて直した作業場の、元のデータベースの写しを残せなかった起動の知らせ (Q2)。</summary>
    public const string RepairedNotCopiedNotice =
        "前回の作業場は、形を直して読み込みました。直す前のデータベースの写しを残せませんでした (ディスクの空きと権限を確認してください)。詳細はログを確認してください。";

    public static bool NeedsBackupCopy(bool dbRecovered, WorkspaceRowState row, int repairs) =>
        NeedsBackupCopy(dbRecovered, row) || (!dbRecovered && row == WorkspaceRowState.Usable && repairs > 0);

    /// <summary>
    /// 置き場所の状態を決める。<paramref name="fileExists"/> は「無い」と言われたら false、確かめられなければ null。
    /// <paramref name="opened"/> は開けたか、<paramref name="count"/> は一覧の件数 (一覧が失敗したら null)。
    /// 「無い」と言われたときだけ Missing。確かめられない・開けない・一覧が失敗は Unreadable (守る側)。
    /// </summary>
    public static RestorePointStore StoreOf(bool? fileExists, bool opened, long? count, bool newer = false, bool recreated = false) => fileExists switch
    {
        _ when newer => RestorePointStore.Newer,
        // 開くときに壊れていて退避した (中身は snapshots.broken-* にある): 0 件でも「読めなかった」側 (N1 / M7)
        _ when recreated => RestorePointStore.Unreadable,
        false => RestorePointStore.Missing,
        null => RestorePointStore.Unreadable,
        _ when !opened || count is null => RestorePointStore.Unreadable,
        _ => count > 0 ? RestorePointStore.HasPoints : RestorePointStore.Empty,
    };

    /// <summary>
    /// 復元ポイントを新しい順 (<paramref name="newestFirst"/>) に試し、読めて (<paramref name="load"/> が例外を出さず)、
    /// 形が正しい (<see cref="WorkspaceCheck.Prepare"/> を通る) 最初の 1 つを返す。試した数も返す。どれも駄目なら Workspace が null。
    /// 中身が新しい版の物 (読み込みが <see cref="NewerFormatException"/> を出した・読めたが版が新しい) は飛ばすが、壊れた物とは別に
    /// <c>Newer</c> に数える (Task 6 N6: 1 つでもあれば、呼び出し側は削除を止めて知らせる)。
    /// </summary>
    public static (Workspace? Workspace, T? Chosen, int Tried, int Newer) FirstUsable<T>(IReadOnlyList<T> newestFirst, Func<T, Workspace> load)
    {
        ArgumentNullException.ThrowIfNull(newestFirst);
        ArgumentNullException.ThrowIfNull(load);
        var tried = 0;
        var newer = 0;
        foreach (var point in newestFirst)
        {
            tried++;
            Workspace loaded;
            try
            {
                loaded = load(point);
            }
            catch (NewerFormatException)
            {
                newer++;
                continue;
            }
            catch (Exception)
            {
                // 読めない復元ポイント (JSON が壊れた・行が消えたなど): 次の (古い) ものへ
                continue;
            }
            if (loaded.SchemaVersion > Workspace.CurrentSchemaVersion)
            {
                newer++;
                continue;
            }
            if (WorkspaceCheck.Prepare(loaded).Workspace is { } usable)
            {
                return (usable, point, tried, newer);
            }
        }
        return (null, default, tried, newer);
    }

    /// <summary>
    /// <see cref="HoldAfter(StartupLoadKind, bool)"/> に、立て直しで見つけた新しい版の復元ポイントの数を足したもの (Task 6 N6)。
    /// 1 つでもあれば、古い物から戻せても止める (この版では使えない物を、期限・個数の削除で消さない)。
    /// </summary>
    public static PruneHoldChange HoldAfter(StartupLoadKind kind, bool restoredFromPoint, int newerPoints) =>
        newerPoints > 0 ? PruneHoldChange.TurnOn : HoldAfter(kind, restoredFromPoint);

    /// <summary>新しい版の復元ポイントが見つかったときの知らせ (無ければ null。Task 6 N6)。</summary>
    public static string? NewerPointsNotice(int count) => count > 0
        ? $"より新しい版で作られた復元ポイントが {count} 個あります。この版では使えませんが、消さずに残します。"
        : null;

    /// <summary>
    /// 起動のときの立て直しの結果から、復元ポイントの削除を止める印をどうするか。既定の作業場に落ちた立て直し (どの復元ポイントも使えなかった) で止める
    /// (止め直すと 30 日を数え直す)。それ以外の起動では変えない: 外すのは <see cref="ShouldReleaseHold"/> の 2 つの場合だけ
    /// (「次に正常に読み込めた起動」で外すと、既定に落ちた起動が既定の作業場を保存するので、実質 1 起動分しか守らない)。
    /// </summary>
    public static PruneHoldChange HoldAfter(StartupLoadKind kind, bool restoredFromPoint) =>
        kind == StartupLoadKind.Recover && !restoredFromPoint ? PruneHoldChange.TurnOn : PruneHoldChange.Keep;

    /// <summary>印を立ててから、外すまでの日数 (それまでに利用者が判断しているはず。無期限に止めると復元ポイントが増え続ける)。</summary>
    public static readonly TimeSpan HoldLifetime = TimeSpan.FromDays(30);

    /// <summary>
    /// 印を外すか。(a) 利用者が復元ポイントから戻すのに成功した、(b) 印を立ててから <see cref="HoldLifetime"/> たった、のどちらかだけ。
    /// 立てた日時が分からない・時計がそれより前なら (b) では外さない (消さない側)。
    /// </summary>
    public static bool ShouldReleaseHold(DateTimeOffset? heldSince, DateTimeOffset now, bool userRestored) =>
        userRestored || (heldSince is { } since && now >= since && now - since >= HoldLifetime);

    /// <summary>そのあとの起動で (b) の知らせを出す回数 (Task 6 N3)。</summary>
    public const int ReminderStarts = 3;

    /// <summary>
    /// (a) 立て直しに失敗したその起動の知らせ (Task 6 N3)。何が起きたか (データベースを開けなかった / 作業場を読めなかった、
    /// 復元ポイントの置き場所を読めなかった / 無かった / 使える物が無かった) と、いま既定の状態で始めていること、削除を止めたこと。
    /// 「復元ポイントから戻す…」は、その起動で実際に項目が出ているとき (<paramref name="canOpenRestorePoints"/>) だけ案内する (M5)。
    /// 印を書けなかった (<see cref="PruneHoldState.OnThisRunOnly"/>) ときは、次の起動のことを約束しない (E3)。
    /// 日付は <paramref name="zone"/> の日付 (yyyy/MM/dd)。
    /// </summary>
    public static string FallbackNotice(bool dbRecovered, RestorePointStore store, PruneHoldState hold, DateTimeOffset failedAt,
        bool canOpenRestorePoints, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var sb = new System.Text.StringBuilder();
        sb.Append(dbRecovered ? "前回のデータベースを開けなかったため、作り直しました。" : "前回の作業場を読み込めませんでした。");
        sb.Append(store switch
        {
            RestorePointStore.Unreadable => "復元ポイントの置き場所も読めませんでした。",
            RestorePointStore.HasPoints => "復元ポイントも、使える物がありませんでした。",
            _ => "復元ポイントもありませんでした。",
        });
        sb.Append("既定の状態で始めています。");
        sb.Append(hold switch
        {
            PruneHoldState.OnThisRunOnly =>
                "復元ポイントは、この起動の間は削除しません (印を残せなかったため、次の起動では削除が始まることがあります)。",
            PruneHoldState.On => $"残っている復元ポイントを消さないよう、自動の削除を {Day(failedAt + HoldLifetime, zone)} まで止めています。",
            _ => "",
        });
        if (canOpenRestorePoints)
        {
            sb.Append("ツールバーの「設定 ▾」→「復元ポイントから戻す…」で、残っている復元ポイントを確かめられます。");
        }
        sb.Append("詳細はログを確認してください。");
        return sb.ToString();
    }

    /// <summary>
    /// (b) そのあとの起動の知らせ (Task 6 N3)。削除を止めていることと期限だけを言う (今の作業場については何も言わない:
    /// この起動は作業場を正常に読んでいる)。出すのは最初の <see cref="ReminderStarts"/> 回の起動だけ (<see cref="ShouldRemind"/>)。
    /// 立てた日時が分からなければ日付を言わない。
    /// </summary>
    public static string HoldReminder(DateTimeOffset? heldSince, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        return heldSince is { } since
            ? $"{Day(since, zone)} に作業場を読み込めなかったため、復元ポイントの自動の削除を {Day(since + HoldLifetime, zone)} まで止めています。"
            : "以前に作業場を読み込めなかったため、復元ポイントの自動の削除を止めています。";
    }

    /// <summary>(b) の知らせを出すか (それまでに出した回数が <see cref="ReminderStarts"/> 未満のときだけ)。</summary>
    public static bool ShouldRemind(int shownBefore) => shownBefore < ReminderStarts;

    /// <summary>
    /// (b) の知らせを、この起動で実際に出すか (Task 6 Q5): 3 回未満で、かつ今回の回数を印に書けたときだけ。
    /// 書けないまま出すと、次の起動も同じ回数を読み、3 回を超えて出続ける。
    /// </summary>
    public static bool ShowReminder(int shownBefore, bool recorded) => recorded && ShouldRemind(shownBefore);

    private static string Day(DateTimeOffset at, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(at, zone).ToString("yyyy/MM/dd", System.Globalization.CultureInfo.InvariantCulture);
}
