using System.Globalization;
using Microsoft.Data.Sqlite;
using TndFinder.Core.Model;
using TndFinder.Core.Time;

namespace TndFinder.Storage;

/// <summary>
/// ワークスペース用の SQLite ファイル 1 つ分の接続。workspace.db と snapshots.db の両方を
/// このクラスで開き、どちらにも同じスキーマ (全テーブル) を作る。
/// 開けない・整合性チェックが ok でないときは、
/// 元のファイル (と -wal / -shm) を &lt;名前&gt;.broken-yyyyMMdd-HHmmss&lt;拡張子&gt; に退避して新規作成する。
/// 新しい版のアプリが書いた形式 (user_version が大きい) は退避せず、何も書かずに <see cref="NewerFormatException"/> を投げる。
/// </summary>
public sealed class WorkspaceDb : IDisposable
{
    /// <summary>このコードが作る・読めるスキーマの版 (PRAGMA user_version)。</summary>
    public const int SchemaVersion = 1;

    /// <summary>WasRecovered のときに利用者へ見せる文。</summary>
    public const string RecoveredUserMessage = "前回のデータベースを開けなかったため、新しく作成しました。詳細はログを確認してください。";

    // 退避 (改名して作り直し) するのは「壊れている」と分かるコードだけ。
    // それ以外 (BUSY / LOCKED / FULL / IOERR / READONLY / PERM / NOMEM など) は健全な DB を
    // 消すことになりうるので、そのまま上へ出す。
    private const int SqliteCorrupt = 11;
    private const int SqliteNotADb = 26;

    private WorkspaceDb(SqliteConnection connection, string? recoveryReason, string fullPath)
    {
        FilePath = fullPath;
        Connection = connection;
        WasRecovered = recoveryReason is not null;
        RecoveryMessage = WasRecovered ? RecoveredUserMessage : null;
        RecoveryReason = recoveryReason;
    }

    public SqliteConnection Connection { get; }

    /// <summary>
    /// <see cref="Connection"/> は複数スレッドから同時に使えない。リポジトリの公開メソッドは 1 呼び出しごとに
    /// これを握ってから接続を使う (中で await しない)。
    /// </summary>
    public object SyncRoot { get; } = new();

    /// <summary>既存のファイルを退避して新しく作り直したとき true。</summary>
    public bool WasRecovered { get; }

    /// <summary>WasRecovered のときの利用者向けの文 (<see cref="RecoveredUserMessage"/>)。それ以外は null。</summary>
    public string? RecoveryMessage { get; }

    /// <summary>WasRecovered のときの技術的な理由 (SQLite のメッセージなど。ログ用)。それ以外は null。</summary>
    public string? RecoveryReason { get; }

    /// <summary>
    /// DB を開く (無ければ作る)。壊れている (SQLITE_NOTADB / SQLITE_CORRUPT、quick_check が ok でない)
    /// ときだけ退避して作り直す。新しい版の形式は <see cref="NewerFormatException"/> (何も書かない)。
    /// それ以外の SqliteException (使用中・容量不足・読み取り専用など) と、退避できなかったとき
    /// (-wal / -shm / 本体のどれかを改名できない。消さずに、移した分を戻す) は例外をそのまま投げる。
    /// その場合も元のファイルには手を付けていない。呼び出し側 (App) は利用者に案内して非 0 で終了する。
    /// </summary>
    public static WorkspaceDb Open(string dbPath, IClock clock) =>
        Open(dbPath, clock, static (from, to) => File.Move(from, to, overwrite: false));

    /// <param name="refuseQuarantine">
    /// 壊れていたときに退避してよいかを、退避の前に聞く。例外を返したら、退避せず (何も書かず) にその例外を投げる
    /// (Task 6 N1 / M7: 立て直しに要る復元ポイントが新しい版のとき、退避してから止まらない)。
    /// </param>
    public static WorkspaceDb Open(string dbPath, IClock clock, Func<Exception?> refuseQuarantine) =>
        Open(dbPath, clock, static (from, to) => File.Move(from, to, overwrite: false), refuseQuarantine);

    /// <summary>
    /// 版の印 (<c>PRAGMA user_version</c>) だけを、読み取り専用で読む (ファイルを作らない・書かない)。無い・読めなければ null。
    /// </summary>
    public static long? PeekUserVersion(string dbPath)
    {
        try
        {
            File.GetAttributes(dbPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        // ファイルの頭がもう「新しい版」と言うなら、SQLite で開かずに答える (Task 6 Q7: 読み取り専用で開いても、WAL の DB の横に
        // -wal / -shm を作る。新しい版の物の横に何も書かない)。頭が新しいと言わないときだけ SQLite で読む (-wal にだけある版の印を拾う)
        if (ReadHeaderUserVersion(Path.GetFullPath(dbPath)) is { } headerVersion && headerVersion > SchemaVersion)
        {
            return headerVersion;
        }
        try
        {
            using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.GetFullPath(dbPath),
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
            conn.Open();
            return Convert.ToInt64(Scalar(conn, "PRAGMA user_version"), CultureInfo.InvariantCulture);
        }
        catch (SqliteException)
        {
            // SQLite で開けない (壊れている): ファイルの頭から直接読む (Task 6 Q3)。それも読めなければ null (分からない)
            return ReadHeaderUserVersion(Path.GetFullPath(dbPath));
        }
    }

    /// <summary>
    /// ファイルの頭 (100 バイト) から、SQLite の版の印 (<c>user_version</c>。オフセット 60 の 4 バイト、ビッグエンディアン) を直接読む (Task 6 Q3)。
    /// 中身のページが壊れていても頭が残っていれば読める。無い・短い・SQLite の印 ("SQLite format 3\0") が無い・読めないなら null (分からない)。
    /// -wal にだけある新しい版の印は見えない (その場合は SQLite で開けたときの読み取りが拾う)。
    /// </summary>
    internal static long? ReadHeaderUserVersion(string fullPath)
    {
        try
        {
            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var header = new byte[100];
            var read = 0;
            while (read < header.Length)
            {
                var n = fs.Read(header, read, header.Length - read);
                if (n == 0)
                {
                    return null;
                }
                read += n;
            }
            var magic = "SQLite format 3\0"u8;
            if (!header.AsSpan(0, magic.Length).SequenceEqual(magic))
            {
                return null;
            }
            return System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(60, 4));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <param name="moveNoOverwrite">退避の改名 (確認用に差し替えられる。既定は上書きしない File.Move)。</param>
    internal static WorkspaceDb Open(string dbPath, IClock clock, Action<string, string> moveNoOverwrite, Func<Exception?>? refuseQuarantine = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(dbPath);
        ArgumentNullException.ThrowIfNull(clock);

        var fullPath = Path.GetFullPath(dbPath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        // 開く前に、ファイルの頭の版を見る (Task 6 Q3: 開くと journal_mode=WAL がファイルの頭を書き換える。新しい版の物には何も書かない)
        if (ReadHeaderUserVersion(fullPath) is { } fileVersion && fileVersion > SchemaVersion)
        {
            throw new NewerFormatException(Path.GetFileName(fullPath), fileVersion, SchemaVersion);
        }

        string reason;
        SqliteConnection? conn = null;
        try
        {
            conn = OpenConnection(fullPath);
            var problem = CheckAndMigrate(conn, Path.GetFileName(fullPath));
            if (problem is null)
            {
                return new WorkspaceDb(conn, null, fullPath);
            }

            reason = problem;
        }
        catch (SqliteException e) when (e.SqliteErrorCode is SqliteNotADb or SqliteCorrupt)
        {
            conn?.Dispose();
            conn = null;
            reason = e.Message;
        }
        catch
        {
            conn?.Dispose();
            throw;
        }

        conn?.Dispose();
        // 中身は壊れていても、頭の版が読めて新しければ退避しない (Task 6 Q3: 新しい版の TND Finder のデータを、作り直して置き換えない)。
        // 版が読めない (頭も壊れている) なら「分からない」: 今までどおり壊れた物として退避する
        if (ReadHeaderUserVersion(fullPath) is { } headerVersion && headerVersion > SchemaVersion)
        {
            throw new NewerFormatException(Path.GetFileName(fullPath), headerVersion, SchemaVersion);
        }
        if (refuseQuarantine?.Invoke() is { } refusal)
        {
            throw refusal;
        }
        Quarantine(fullPath, clock, moveNoOverwrite, Thread.Sleep);

        var fresh = OpenConnection(fullPath);
        try
        {
            var problem = CheckAndMigrate(fresh, Path.GetFileName(fullPath));
            if (problem is not null)
            {
                throw new InvalidOperationException($"新しく作成したデータベースも使えませんでした ({problem})");
            }
        }
        catch
        {
            fresh.Dispose();
            throw;
        }

        return new WorkspaceDb(fresh, reason, fullPath);
    }

    /// <summary>開いているファイルの絶対パス (ログ・利用者への文には出さない)。</summary>
    public string FilePath { get; }

    /// <summary>
    /// 今の中身 (-wal の分も含む) の写しを、同じフォルダーの &lt;名前&gt;.broken-yyyyMMdd-HHmmss[-N]&lt;拡張子&gt; に作る (重ならない名前。上書きしない)。
    /// 作業場の行が壊れていたとき、立て直しの保存で上書きする前に残すため (Task 6 A3)。作った写しのファイル名 (パスなし) を返す。
    /// 作れなければ例外 (SqliteException / IOException / UnauthorizedAccessException)。中途半端な写しは消す。
    /// </summary>
    public string BackupCopy(IClock clock) => BackupCopy(clock, VacuumInto, Thread.Sleep);

    private void VacuumInto(string target)
    {
        lock (SyncRoot)
        {
            using var cmd = Connection.CreateCommand();
            cmd.CommandText = "VACUUM INTO $path";
            cmd.Parameters.AddWithValue("$path", target);
            cmd.ExecuteNonQuery();
        }
    }

    /// <param name="vacuumInto">写しを書く (確認用に差し替えられる)。</param>
    /// <param name="sleep">やり直しの前の待ち (確認用に差し替えられる)。</param>
    internal string BackupCopy(IClock clock, Action<string> vacuumInto, Action<TimeSpan> sleep) =>
        BackupCopy(clock, vacuumInto, sleep, ReserveName);

    private static void ReserveName(string target)
    {
        using (new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
        }
    }

    internal string BackupCopy(IClock clock, Action<string> vacuumInto, Action<TimeSpan> sleep, Action<string> reserve)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var dir = Path.GetDirectoryName(FilePath) ?? "";
        var stamp = clock.UtcNow.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var stem = Path.GetFileNameWithoutExtension(FilePath);
        var ext = Path.GetExtension(FilePath);
        ArgumentNullException.ThrowIfNull(vacuumInto);
        ArgumentNullException.ThrowIfNull(sleep);
        ArgumentNullException.ThrowIfNull(reserve);
        // 名前の予約 (CreateNew) と写し (VACUUM INTO は空のファイルへなら書ける) を 1 つの操作としてやり直す (Task 6 E2・N8)。
        // 失敗したら (ほかのプログラムが作ったばかりのファイルを一瞬開いた、など) 自分で作った書きかけを消し、短く待ってから予約からやり直す。
        // 投げるのは最初の失敗 (やり直しの中の別の失敗で置き換えない)
        var delays = TndFinder.Core.Settings.SettingsSaveRetry.StoreRetryDelays;
        Exception? first = null;
        var attempt = 0;
        for (var n = 1; ; n++)
        {
            var name = n == 1 ? $"{stem}.broken-{stamp}{ext}" : $"{stem}.broken-{stamp}-{n}{ext}";
            var target = Path.Combine(dir, name);
            while (true)
            {
                attempt++;
                try
                {
                    reserve(target);
                }
                catch (IOException e) when (IsAlreadyExists(e) && n < MaxQuarantineNames)
                {
                    // この名前はふさがっている (ほかの写しなど): 数えずに次の番号へ
                    attempt--;
                    break;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    first ??= e;
                    if (attempt > delays.Count)
                    {
                        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
                    }
                    sleep(delays[attempt - 1]);
                    continue;
                }
                try
                {
                    vacuumInto(target);
                    return name;
                }
                catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException)
                {
                    first ??= e;
                    // 中途半端な写しは残さない (この名前は自分で取った空のファイルか、その書きかけ。利用者のデータではない)
                    var cleaned = TryDelete(target);
                    if (attempt > delays.Count || !cleaned)
                    {
                        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
                    }
                    sleep(delays[attempt - 1]);
                }
            }
        }
    }

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// -wal にある確定済みの書き込みを本体へ書き戻し、ディスクへ確実に書き出す (チェックポイント。Task 6 B4)。
    /// 全体は WAL + synchronous=NORMAL のまま (一覧のキャッシュの書き込みのたびに待たない)。入れ替える前の復元ポイントと終了時の保存の最後だけで呼ぶ。
    /// </summary>
    /// <returns>
    /// 書き戻しが終わりきったか (Task 6 N5)。<c>wal_checkpoint(FULL)</c> が返す行 (busy, log, checkpointed) を読み、busy が 0 で、
    /// -wal の全フレームを書き戻したときだけ true。ほかの読み手が古い時点を読んでいる (busy) と false (確定した書き込みは -wal にあり、失われてはいない。
    /// 困るのは、ディスクへの書き出しが済む前の停電だけ)。
    /// </returns>
    public bool CheckpointFull()
    {
        lock (SyncRoot)
        {
            using var cmd = Connection.CreateCommand();
            cmd.CommandText = "PRAGMA wal_checkpoint(FULL)";
            using var r = cmd.ExecuteReader();
            if (!r.Read())
            {
                return false;
            }
            var busy = r.GetInt64(0);
            var log = r.GetInt64(1);
            var checkpointed = r.GetInt64(2);
            return busy == 0 && log == checkpointed;
        }
    }

    /// <summary>
    /// 接続の鍵 (<see cref="SyncRoot"/>) を最大 <paramref name="wait"/> 待って取れたら閉じて true。取れなければ閉じずに false
    /// (ほかのスレッドが使っている最中: 書き込みの列を通らない一覧のキャッシュの Put など。Task 6 N2)。
    /// </summary>
    public bool TryDispose(TimeSpan wait)
    {
        if (!Monitor.TryEnter(SyncRoot, wait))
        {
            return false;
        }
        try
        {
            Connection.Dispose();
            return true;
        }
        finally
        {
            Monitor.Exit(SyncRoot);
        }
    }

    /// <summary>接続の鍵を取ってから閉じる (使っている最中の接続を閉じない。Task 6 N2)。</summary>
    public void Dispose()
    {
        lock (SyncRoot)
        {
            Connection.Dispose();
        }
    }

    private static SqliteConnection OpenConnection(string fullPath)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = false, // 退避時にファイルを改名できるよう、閉じたら本当に閉じる
        }.ToString();

        var conn = new SqliteConnection(cs);
        try
        {
            conn.Open();
            Exec(conn, null, "PRAGMA journal_mode=WAL");
            Exec(conn, null, "PRAGMA synchronous=NORMAL");
            Exec(conn, null, "PRAGMA foreign_keys=ON");
            return conn;
        }
        catch
        {
            conn.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 問題 (壊れている) があればその説明を返す。問題が無ければマイグレーションを済ませて null。
    /// 新しい版の形式 (<c>user_version</c> がこの版より大きい) は壊れた物ではないので、何も書かずに <see cref="NewerFormatException"/> を投げる
    /// (Task 6 A7: 退避して作り直すと、古いインストーラーを入れ直したときに作業場と復元ポイントが目の前から消える)。
    /// </summary>
    private static string? CheckAndMigrate(SqliteConnection conn, string fileName)
    {
        // 版を整合性の確認より先に読む (Task 6 Q3: 新しい版で、中身だけ壊れた物を退避しない)。読めなければ「分からない」として確認へ進む
        long? peeked = null;
        try
        {
            peeked = Convert.ToInt64(Scalar(conn, "PRAGMA user_version"), CultureInfo.InvariantCulture);
        }
        catch (SqliteException)
        {
            // 版が読めない: 下の確認が壊れた物として扱う (呼び出し側は退避の前に、ファイルの頭の版をもう一度見る)
        }
        if (peeked > SchemaVersion)
        {
            throw new NewerFormatException(fileName, peeked.Value, SchemaVersion);
        }

        var check = Convert.ToString(Scalar(conn, "PRAGMA quick_check"), CultureInfo.InvariantCulture);
        if (!string.Equals(check, "ok", StringComparison.Ordinal))
        {
            return $"整合性チェックの結果: {check}";
        }

        var version = Convert.ToInt64(Scalar(conn, "PRAGMA user_version"), CultureInfo.InvariantCulture);
        if (version > SchemaVersion)
        {
            throw new NewerFormatException(fileName, version, SchemaVersion);
        }

        if (version < 1)
        {
            using var tx = conn.BeginTransaction();
            Exec(conn, tx, "CREATE TABLE workspace(id INTEGER PRIMARY KEY CHECK(id=1), json TEXT, saved_at TEXT)");
            Exec(conn, tx, "CREATE TABLE tab_listing_cache(tab_id TEXT PRIMARY KEY, captured_at TEXT, json TEXT)");
            Exec(conn, tx, "CREATE TABLE folder_view_memory(norm_path TEXT PRIMARY KEY, json TEXT, last_used TEXT)");
            Exec(conn, tx, "CREATE TABLE snapshots(id INTEGER PRIMARY KEY AUTOINCREMENT, taken_at TEXT, reason TEXT, json TEXT)");
            Exec(conn, tx, "CREATE TABLE drive_map(letter TEXT PRIMARY KEY, unc_root TEXT)");
            Exec(conn, tx, "PRAGMA user_version = 1");
            tx.Commit();
        }

        return null;
    }

    /// <summary>重ならない退避の名前を探す上限 (…broken-日時.db、-2 … -N)。</summary>
    private const int MaxQuarantineNames = 100;

    /// <summary>
    /// -wal / -shm を先に、本体を最後に、同じ名前 (…broken-日時[-N]) へ退避する (上書きしない)。
    /// 順序の理由: 本体だけ消えて古い -wal が残ると、次回作る空の DB に SQLite がその -wal を
    /// 再生してしまう。付属ファイルを片付けられないうちは本体に触らない。
    /// その名前のどれかがすでにあれば、移した分を戻して次の番号 (-2, -3 …) で試す (同じ秒の前の退避を上書きしない。Task 6 A6)。
    /// <para>
    /// Task 6 D7 / E2: どのファイルも<b>消さない</b>。移せなければ (その名前がある、以外の失敗)、設定と同じ短い待ち
    /// (<see cref="TndFinder.Core.Settings.SettingsSaveRetry.StoreRetryDelays"/>) でやり直し、それでも駄目なら移した物を元の名前へ戻して例外を投げる
    /// (ほかのプログラムが一瞬握っているだけで起動を断らない。-wal には確定済みでまだ本体にないデータがありうる)。
    /// 例外の文は、実際に移した物・戻した物・残っている場所を言う。戻すのにも失敗したら、元の失敗と戻しの失敗を両方 AggregateException で運ぶ。
    /// </para>
    /// </summary>
    internal static void Quarantine(string fullPath, IClock clock, Action<string, string> moveNoOverwrite, Action<TimeSpan> sleep)
    {
        var dir = Path.GetDirectoryName(fullPath) ?? "";
        var stamp = clock.UtcNow.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var stem = Path.GetFileNameWithoutExtension(fullPath);
        var ext = Path.GetExtension(fullPath);
        var fileName = Path.GetFileName(fullPath);

        for (var n = 1; ; n++)
        {
            var broken = Path.Combine(dir, n == 1 ? $"{stem}.broken-{stamp}{ext}" : $"{stem}.broken-{stamp}-{n}{ext}");
            var moved = new List<(string From, string To)>();
            var current = "";
            try
            {
                // 付属ファイルが先、本体が最後
                foreach (var suffix in new[] { "-wal", "-shm", "" })
                {
                    current = suffix;
                    if (MoveWithRetry(fullPath + suffix, broken + suffix, moveNoOverwrite, sleep))
                    {
                        moved.Add((fullPath + suffix, broken + suffix));
                    }
                }
                return;
            }
            catch (IOException e) when (IsAlreadyExists(e) && n < MaxQuarantineNames)
            {
                // この番号の名前はふさがっている: 移した分を戻して次の番号へ (戻せなければ下と同じく両方を運んでやめる)
                if (RollBack(moved) is { } stuck)
                {
                    throw StuckError(fileName + current, e, stuck);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (RollBack(moved) is { } stuck)
                {
                    throw StuckError(fileName + current, e, stuck);
                }
                throw new IOException(moved.Count == 0
                    ? $"壊れたデータベースのファイル ({fileName}{current}) を退避できませんでした。移したファイルはありません (消したファイルもありません)。"
                    : $"壊れたデータベースのファイル ({fileName}{current}) を退避できませんでした。移しかけた {moved.Count} 個のファイルは元の名前へ戻しました (消したファイルはありません)。", e);
            }
        }
    }

    // 移す。「無い」なら false (退避するものが無い)。「その名前がある」はやり直さずに投げる。それ以外の失敗は短くやり直し、最後の例外を投げる
    private static bool MoveWithRetry(string from, string to, Action<string, string> move, Action<TimeSpan> sleep)
    {
        var delays = TndFinder.Core.Settings.SettingsSaveRetry.StoreRetryDelays;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                move(from, to);
                return true;
            }
            catch (FileNotFoundException)
            {
                return false;
            }
            catch (Exception e) when ((e is UnauthorizedAccessException || (e is IOException io && !IsAlreadyExists(io)))
                && attempt <= delays.Count)
            {
                sleep(delays[attempt - 1]);
            }
        }
    }

    private static IOException StuckError(string what, Exception cause, (string StuckAt, Exception Error) stuck) =>
        new($"壊れたデータベースのファイル ({what}) を退避できず、移したファイルを元の名前へ戻せませんでした。{Path.GetFileName(stuck.StuckAt)} に残っています (消したファイルはありません)。",
            new AggregateException(cause, stuck.Error));

    // 退避の途中で失敗した: 移した分を元の名前へ戻す。戻せなかった物があれば、その場所と最初の失敗を返す (消さない)
    private static (string StuckAt, Exception Error)? RollBack(List<(string From, string To)> moved)
    {
        (string, Exception)? stuck = null;
        for (var i = moved.Count - 1; i >= 0; i--)
        {
            try
            {
                File.Move(moved[i].To, moved[i].From, overwrite: false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                stuck ??= (moved[i].To, e);
            }
        }
        return stuck;
    }

    // ERROR_FILE_EXISTS (80) / ERROR_ALREADY_EXISTS (183)
    private static bool IsAlreadyExists(IOException e) => (e.HResult & 0xFFFF) is 80 or 183;

    /// <summary>
    /// 日時は UTC に直してから ISO-8601 往復書式 ("o") の文字列で保存する。
    /// オフセットを +00:00 にそろえるので、文字列の大小 = 時刻の前後になる。
    /// </summary>
    internal static string ToDbTime(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);

    internal static DateTimeOffset FromDbTime(string text) =>
        DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    internal static void Exec(SqliteConnection conn, SqliteTransaction? tx, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }
}
