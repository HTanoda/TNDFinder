namespace TndFinder.Core.Startup;

/// <summary>
/// 起動引数の解釈 (起動のいちばん最初に 1 回)。
/// <list type="bullet">
/// <item><c>--data-dir &lt;パス&gt;</c> / <c>--data-dir=&lt;パス&gt;</c>: データの置き場所 (<see cref="DataDir"/>)。値は「開くパス」に入れない
/// (単一起動の 2 つ目の起動が最初の起動へパスを送るので、入れると利用者の窓にタブとして開いてしまう)。</item>
/// <item><c>--perf</c>: 計測ログ (<see cref="Perf"/>)。</item>
/// <item><c>-</c> で始まるほかの語は捨てる。それ以外は <see cref="Paths"/> にそのまま入れる (完全修飾かどうかの絞り込みと正規化は App 側の
/// <c>SingleInstance.PathArguments</c>)。</item>
/// </list>
/// <c>--data-dir</c> の値が無い・空・2 回指定されたときは <see cref="Error"/> に利用者向けの文を入れ、<see cref="DataDir"/> は null。
/// ファイルシステムには触れない。
/// </summary>
public sealed record StartupOptions(string? DataDir, bool Perf, IReadOnlyList<string> Paths, string? Error)
{
    public const string DataDirFlag = "--data-dir";

    public const string PerfFlag = "--perf";

    internal const string MissingValueMessage =
        "起動引数 --data-dir にフォルダーのパスがありません。--data-dir <フォルダー> の形で指定してください。";

    internal const string DuplicateMessage =
        "起動引数 --data-dir が 2 回以上指定されています。1 回だけ指定してください。";

    public static StartupOptions Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        string? dataDir = null;
        string? error = null;
        var perf = false;
        var paths = new List<string>();
        var seenDataDir = false;

        void TakeDataDir(string? raw)
        {
            if (seenDataDir)
            {
                error ??= DuplicateMessage;
                return;
            }
            seenDataDir = true;
            // フォルダーの名前の末尾の全角スペースは名前の一部なので削らない (PathNormalizer.TrimPath)
            var value = TndFinder.Core.Paths.PathNormalizer.TrimPath(TndFinder.Core.Paths.PathNormalizer.TrimPath(raw).Trim('"'));
            if (value.Length == 0)
            {
                error ??= MissingValueMessage;
                return;
            }
            dataDir = value;
        }

        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i] ?? "";
            var t = TndFinder.Core.Paths.PathNormalizer.TrimPath(a);
            if (string.Equals(t, DataDirFlag, StringComparison.OrdinalIgnoreCase))
            {
                // 次の語が値。無い・フラグ (- 始まり) なら値が無い (そのフラグは次の周回で普通に扱う)
                if (i + 1 < args.Count && TndFinder.Core.Paths.PathNormalizer.TrimPath(args[i + 1]) is { Length: > 0 } next && next[0] != '-')
                {
                    TakeDataDir(next);
                    i++;
                }
                else
                {
                    TakeDataDir(null);
                }
                continue;
            }
            if (t.StartsWith(DataDirFlag + "=", StringComparison.OrdinalIgnoreCase))
            {
                TakeDataDir(t[(DataDirFlag.Length + 1)..]);
                continue;
            }
            if (string.Equals(t, PerfFlag, StringComparison.OrdinalIgnoreCase))
            {
                perf = true;
                continue;
            }
            if (t.StartsWith('-'))
            {
                // 知らないフラグは捨てる (今までの動き)
                continue;
            }
            paths.Add(a);
        }

        return error is null
            ? new StartupOptions(dataDir, perf, paths, null)
            : new StartupOptions(null, perf, paths, error);
    }
}
