using System.Globalization;
using System.Text;
using TndFinder.Core.Settings;

namespace TndFinder.Storage;

/// <summary>
/// 復元ポイントの削除 (期限・個数) を止めている印 (Task 6 A3)。データフォルダーの小さなファイル 1 つで、起動をまたいで残る。
/// 中身は 1 行目が立てた日時 (ISO-8601、UTC)、2 行目が「そのあとの起動で知らせを出した回数」(Task 6 N3。前の版の印は 1 行だけ = 0 回)。
/// 立て直しに失敗して既定の作業場に落ちた起動で付け、利用者が復元ポイントから戻すのに成功したときか、立ててから 30 日たったときだけ外す
/// (判定は Core の StartupRecovery.HoldAfter / ShouldReleaseHold)。
/// </summary>
public sealed class SnapshotPruneHold
{
    /// <summary>印のファイル名 (データフォルダーの直下)。</summary>
    public const string FileName = "snapshots-prune-hold";

    private readonly string _path;
    private readonly Func<string, FileAttributes> _getAttributes;
    private readonly Action<TimeSpan> _sleep;

    public SnapshotPruneHold(string path) : this(path, File.GetAttributes, Thread.Sleep)
    {
    }

    /// <param name="getAttributes">印があるかを確かめる (確認用に差し替えられる)。</param>
    /// <param name="sleep">やり直しの前の待ち (確認用に差し替えられる)。</param>
    internal SnapshotPruneHold(string path, Func<string, FileAttributes> getAttributes, Action<TimeSpan> sleep)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        _path = path;
        _getAttributes = getAttributes ?? throw new ArgumentNullException(nameof(getAttributes));
        _sleep = sleep ?? throw new ArgumentNullException(nameof(sleep));
    }

    /// <summary>
    /// 止めているか。印のファイルが「無い」(FileNotFound) と言われたときだけ false。確かめられなかったとき
    /// (権限・使用中・途中のフォルダーに届かないなど) は、設定と同じ短い待ち (<see cref="SettingsSaveRetry.StoreRetryDelays"/>) でやり直し、
    /// それでも確かめられなければ、消さない側に倒して true (Task 6 N3: 一瞬の失敗だけで止めない)。
    /// </summary>
    public bool IsOn()
    {
        var delays = SettingsSaveRetry.StoreRetryDelays;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                _getAttributes(_path);
                return true;
            }
            catch (FileNotFoundException)
            {
                return false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (attempt > delays.Count)
                {
                    return true;
                }
                _sleep(delays[attempt - 1]);
            }
        }
    }

    /// <summary>止める (印に立てた日時と、知らせの回数 0 を書く。止め直すと日時も書き直す)。書けなければ例外。</summary>
    public void TurnOn(DateTimeOffset now) => Write(now, 0);

    /// <summary>
    /// 印を立てた日時。印が無ければ null (作らない)。中身の日時を読めない (0 バイト・前の版の印・壊れた中身・読み取りの失敗) ときは、
    /// ファイルの更新日時を起点にする。それも取れなければ、<paramref name="now"/> で書き直してそれを返す
    /// (Task 6 N3: いつからか分からないまま 30 日では外れず、削除が止まり続けない)。書き直せなければ null (消さない側)。
    /// </summary>
    public DateTimeOffset? HeldSince(DateTimeOffset now)
    {
        try
        {
            if (Parse(File.ReadAllText(_path)).Since is { } since)
            {
                return since;
            }
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // 読めない: 下の更新日時へ
        }
        try
        {
            var written = File.GetLastWriteTimeUtc(_path);
            // 無いファイルでは 1601-01-01 が返る (例外にならない): 取れなかった側
            if (written.Year > 1601)
            {
                return new DateTimeOffset(written, TimeSpan.Zero);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // 下で書き直す
        }
        try
        {
            Write(now, RemindersShown());
            return now;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// そのあとの起動で知らせを出した回数 (前の版の 1 行だけの印は 0)。読めなければ <see cref="int.MaxValue"/>
    /// (出したものとする: 読めない印のために、毎回の起動で出し続けない)。
    /// </summary>
    public int RemindersShown()
    {
        try
        {
            return Parse(File.ReadAllText(_path)).Shown;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return int.MaxValue;
        }
    }

    /// <summary>知らせを 1 回出したと記録する (1 行目は <paramref name="since"/> で書く。前の版の印もこの形に直る)。書けなければ例外。</summary>
    public void RecordReminderShown(DateTimeOffset since)
    {
        var shown = RemindersShown();
        Write(since, shown == int.MaxValue ? shown : shown + 1);
    }

    /// <summary>止めるのをやめる (印を消す。無ければ何もしない: File.Delete は無いファイルで例外を出さない)。消せなければ例外。</summary>
    public void TurnOff() => File.Delete(_path);

    private static (DateTimeOffset? Since, int Shown) Parse(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.TrimEntries);
        DateTimeOffset? since = lines.Length > 0
            && DateTimeOffset.TryParse(lines[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var s) ? s : null;
        var shown = lines.Length > 1 && int.TryParse(lines[1], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
        return (since, shown);
    }

    /// <summary>
    /// 一時ファイルに書いてディスクへ書き出し (<c>Flush(true)</c>)、置き換える (Task 6 N3: 書きかけの 0 バイトの印を残さない)。
    /// 失敗したら一時ファイルを消して例外。
    /// </summary>
    private void Write(DateTimeOffset since, int shown)
    {
        var text = since.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture) + "\n"
            + shown.ToString(CultureInfo.InvariantCulture) + "\n";
        var temp = _path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.Write(new UTF8Encoding(false).GetBytes(text));
                fs.Flush(flushToDisk: true);
            }
            File.Move(temp, _path, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // 残った一時ファイルは印として読まれない (名前が違う)
            }
            throw;
        }
    }
}
