using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TndFinder.Core.Paths;
using TndFinder.Core.Time;

namespace TndFinder.Core.Logging;

/// <summary>
/// 日次ローテーションのアプリログ (app-yyyyMMdd.log、UTF-8 BOM なし、LF)。
/// 行形式: "yyyy-MM-dd HH:mm:ss [LEVEL] module: メッセージ" (時刻はローカル時刻)。
/// スレッドセーフ。msg 自体は加工しない: 呼び出し側が PathRedactor.Tail などで
/// 末尾要素だけにしてから渡すこと (ログにフルパスを出さない規約)。例外のメッセージと Warn の detail は
/// AppLog がパスを末尾要素だけにする (引用符つき → 引用符なしの 2 段)。ex.Message を msg に埋め込まないこと。
/// </summary>
public sealed class AppLog : IDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private readonly string _logDir;
    private readonly IClock _clock;
    private readonly object _gate = new();

    public AppLog(string logDir, IClock clock)
    {
        _logDir = logDir;
        _clock = clock;
    }

    public void Info(string module, string msg) => Write("INFO", module, msg);

    public void Warn(string module, string msg) => Write("WARN", module, msg);

    /// <summary>WARN に例外の型とメッセージを添える。メッセージは Error と同じくパスを末尾要素だけにする (スタックは書かない)。</summary>
    public void Warn(string module, string msg, Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        Write("WARN", module, $"{msg} ({ex.GetType().Name}: {RedactPaths(OneLine(ex.Message))})");
    }

    /// <summary>WARN に技術的な詳細 (SQLite のメッセージなど) を添える。詳細はパスを末尾要素だけにしてから書く。</summary>
    public void Warn(string module, string msg, string? detail) =>
        Write("WARN", module, detail is null ? msg : $"{msg} ({RedactPaths(OneLine(detail))})");

    /// <summary>例外の型・メッセージ・スタックを DEBUG の 1 行に (パスは末尾要素だけ)。INFO / WARN に例外のメッセージを出したくないときに使う。</summary>
    public void Debug(string module, Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        Write("DEBUG", module, RedactPaths(OneLine(ex.ToString())));
    }

    public void Error(string module, string msg, Exception? ex = null)
    {
        if (ex is null)
        {
            Write("ERROR", module, msg);
            return;
        }

        Write("ERROR", module, $"{msg} ({ex.GetType().Name}: {RedactPaths(OneLine(ex.Message))})");
        Write("DEBUG", module, RedactPaths(OneLine(ex.StackTrace ?? ex.ToString())));
    }

    /// <summary>keepDays 日分を残し、それより古い app-*.log / perf-*.csv を削除する。削除数を返す。</summary>
    public int Prune(int keepDays = 14)
    {
        var cutoff = _clock.UtcNow.ToLocalTime().Date.AddDays(-Math.Max(1, keepDays));
        var deleted = 0;
        if (!Directory.Exists(_logDir)) return 0;

        foreach (var (pattern, prefix, ext) in new[] { ("app-*.log", "app-", ".log"), ("perf-*.csv", "perf-", ".csv") })
        {
            foreach (var file in Directory.GetFiles(_logDir, pattern))
            {
                var name = Path.GetFileName(file);
                var stamp = name.Substring(prefix.Length, name.Length - prefix.Length - ext.Length);
                if (!DateTime.TryParseExact(stamp, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                    continue;
                if (date > cutoff) continue;
                try
                {
                    File.Delete(file);
                    deleted++;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        return deleted;
    }

    /// <summary>解放するものは無い (将来バッファ書き込みにした場合のフラッシュ用に残す)。</summary>
    public void Dispose()
    {
    }

    private void Write(string level, string module, string msg)
    {
        var now = _clock.UtcNow.ToLocalTime();
        var line = $"{now:yyyy-MM-dd HH:mm:ss} [{level}] {module}: {msg}\n";
        var path = Path.Combine(_logDir, $"app-{now:yyyyMMdd}.log");
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(_logDir);
                File.AppendAllText(path, line, Utf8NoBom);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // ログ失敗で業務処理を止めない。行は捨てる。
                System.Diagnostics.Debug.WriteLine("AppLog write failed: " + e.GetType().Name);
            }
        }
    }

    /// <summary>
    /// 1 段目: 引用符 ('…' / "…") で囲まれたドライブ / UNC のパス。.NET の例外メッセージはパスを引用符で囲むので、
    /// 空白や ' を含むフォルダー名 (K:\02_文書 R7\…、K:\Bob's\…) でも丸ごと取る。閉じの引用符は、後ろが空白・句読点・行末のものだけ。
    /// </summary>
    private static readonly Regex QuotedPathPattern = new(
        @"(?<q>['""])(?<p>(?:[A-Za-z]:\\|\\\\)[^""\r\n]*?)\k<q>(?=[\s.,;:!?)\]]|$)", RegexOptions.Compiled);

    /// <summary>2 段目: 引用符なしのパス (空白の手前まで)。</summary>
    private static readonly Regex PathPattern = new(@"[A-Za-z]:\\[^\s""'<>|]+|\\\\[^\s""'<>|]+", RegexOptions.Compiled);

    private static string RedactPaths(string s)
    {
        var quoted = QuotedPathPattern.Replace(s, m => m.Groups["q"].Value + PathRedactor.Tail(m.Groups["p"].Value) + m.Groups["q"].Value);
        return PathPattern.Replace(quoted, m => PathRedactor.Tail(m.Value));
    }

    private static string OneLine(string s) =>
        s.Replace("\r\n", " | ").Replace("\n", " | ").Replace("\r", " | ");
}
