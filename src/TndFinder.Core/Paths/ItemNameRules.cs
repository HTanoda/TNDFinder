namespace TndFinder.Core.Paths;

/// <summary>
/// ファイル / フォルダーの名前の規則。名前を入れる所の全部が、同じこの答えを使う: 「+」とツリーの「新しいフォルダー」の入力欄の赤字 (理由)、
/// 一覧の名前の変更の欄 (打った文字・貼り付けのふるいと、確定の前の確かめ)、<c>ShellFileOps</c> がシェルへ渡す前の検査 (作成と名前の変更)。
/// ファイルにもネットワークにも触れない (名前の文字列だけで決める)。
/// <para>
/// シェルへ渡す前に断る理由 (0.2.5 の試用、2026-11-20): <c>IFileOperation</c> の名前の変更は、「:」「/」「\」を含む名前を受け取ると戻ってこない
/// (進行状況の窓が 0% のまま止まる。窓を出さないフラグでも 20 秒戻らないことを試作で確かめた)。ほかの 6 文字と制御文字はシェルがすぐ断り、
/// 末尾の「.」と空白はシェルが黙って落とす。
/// </para>
/// </summary>
public static class ItemNameRules
{
    public const string EmptyMessage = "名前を入力してください";
    public const string ForbiddenCharacterMessage = "次の文字は使えません: \\ / : * ? \" < > |";
    public const string DotNameMessage = "「.」と「..」は名前にできません";
    public const string TrailingMessage = "名前の末尾に「.」や空白は使えません";

    public const string ReservedNameMessage = "「CON」「NUL」「COM1」などは、Windows が予約している名前のため使えません";

    /// <summary>Windows のファイル名に使えない文字 (制御文字は別に見る)。</summary>
    private static readonly char[] Forbidden = { '\\', '/', ':', '*', '?', '"', '<', '>', '|' };

    /// <summary>1 行の入力欄が貼り付けを切る、行の区切りの文字 (WPF の TextBox と同じ集まり)。</summary>
    private static readonly char[] LineSeparators = { (char)0x000D, (char)0x000A, (char)0x000B, (char)0x000C, (char)0x0085, (char)0x2028, (char)0x2029 };

    /// <summary>
    /// Windows が装置の名前として予約している名前 (CON・PRN・AUX・NUL・COM0〜9・LPT0〜9 と、上付きの 1〜3 の COM / LPT、CONIN$・CONOUT$)。
    /// 大文字と小文字は区別しない。断るのは、名前の全体が予約の名前のときだけ (末尾の「.」と半角の空白は、Windows が落とすので無視する)。
    /// <b>拡張子が付いた名前 (「CON.log」「NUL.txt」) は断らない</b>: Windows 11 のエクスプローラーが通すので、それに合わせた
    /// (利用者の指示、2026-11-20。エクスプローラーは「CON」だけの名前を「指定されたデバイス名は無効です」と断り、拡張子つきは通す)。
    /// Windows 10 までは拡張子つきも装置として扱われる。そこではシェルが断る見込みだが、確かめていない。
    /// </summary>
    internal static bool IsReservedDeviceName(string name)
    {
        var stem = name.AsSpan().TrimEnd(" .");
        if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("CONIN$", StringComparison.OrdinalIgnoreCase) || stem.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return stem.Length == 4
            && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
            && stem[3] is (>= '0' and <= '9') or '¹' or '²' or '³';
    }

    /// <summary>使える名前なら <see langword="null"/>、使えなければ利用者に見せる理由。</summary>
    public static string? Validate(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return EmptyMessage;
        }
        if (name.IndexOfAny(Forbidden) >= 0 || name.Any(char.IsControl))
        {
            return ForbiddenCharacterMessage;
        }
        if (name is "." or "..")
        {
            return DotNameMessage;
        }
        if (name.EndsWith('.') || name.EndsWith(' '))
        {
            return TrailingMessage;
        }
        if (IsReservedDeviceName(name))
        {
            return ReservedNameMessage;
        }
        return null;
    }

    /// <summary>
    /// 名前に使えない 9 つの文字 (<see cref="ForbiddenCharacterMessage"/> に出している文字) か。名前の変更の欄が、打った文字を入れる前に見る。
    /// 制御文字はここでは見ない (Enter・BackSpace・Esc も文字として届くため)。制御文字を含む名前は、確定のときに <see cref="Validate"/> が断る。
    /// </summary>
    public static bool IsForbiddenCharacter(char c) => Array.IndexOf(Forbidden, c) >= 0;

    /// <summary><paramref name="text"/> に、名前に使えない 9 つの文字 (<see cref="IsForbiddenCharacter"/>) が 1 つでもあるか。</summary>
    public static bool ContainsForbiddenCharacter(string? text) => text is not null && text.IndexOfAny(Forbidden) >= 0;

    /// <summary>
    /// 名前の欄へ貼り付ける文字を整える: 最初の行だけを使い (1 行の入力欄の貼り付けと同じ)、名前に使えない文字 (9 つの文字と制御文字) を落とす。
    /// <c>Removed</c> は、使えない文字を落としたか (行の区切りと、その後ろを捨てただけなら false。利用者に知らせるのは true のときだけ)。
    /// </summary>
    public static (string Text, bool Removed) CleanPasted(string? pasted)
    {
        if (string.IsNullOrEmpty(pasted))
        {
            return (string.Empty, false);
        }
        // 行の区切りは、制御文字として落とす前に見る (落とすと、2 行目が 1 行目につながってしまう)
        var end = pasted.IndexOfAny(LineSeparators);
        var line = end < 0 ? pasted : pasted[..end];
        if (line.IndexOfAny(Forbidden) < 0 && !line.Any(char.IsControl))
        {
            return (line, false);
        }
        return (string.Concat(line.Where(c => !IsForbiddenCharacter(c) && !char.IsControl(c))), true);
    }

    /// <summary>
    /// 名前の変更の欄に打った名前を、確定の前に整える: 前後の空白を落とし (0.2.5 までと同じ <c>Trim</c>)、そのあとの末尾の「.」と半角の空白を落とす
    /// (シェルの名前の変更が黙って落としていた分。エクスプローラーと同じ結果)。「.」「..」・空白だけ・null は空になる (呼び出し元は、空なら名前を変えない)。
    /// 結果は <see cref="TrailingMessage"/>・<see cref="DotNameMessage"/> では断られない。
    /// 「.」の手前にあった全角の空白は残す (0.2.5 までと同じ結果。シェルが落とすのは「.」と半角の空白だけ)。
    /// </summary>
    public static string TrimTyped(string? typed) => (typed ?? string.Empty).Trim().TrimEnd('.', ' ');

    /// <summary>
    /// 名前の変更の欄の文字 <paramref name="typed"/> から、付ける名前を決める (<paramref name="current"/> は今の名前)。名前を変えないなら null:
    /// 打ち替えていない (前後の空白だけの違いを含む)、空、整える (<see cref="TrimTyped"/>) と今の名前と同じ。
    /// 打ち替えていないことを、整える前に見る: 末尾が「.」の名前や先頭が空白の名前の項目 (ほかの OS から来た物) を、欄を開いて閉じただけで改名しない。
    /// 戻り値が使える名前かどうかは見ない (呼び出し元が <see cref="Validate"/> で確かめる)。
    /// </summary>
    public static string? RenameTarget(string? typed, string current)
    {
        ArgumentNullException.ThrowIfNull(current);
        typed ??= string.Empty;
        if (string.Equals(typed, current, StringComparison.Ordinal) || string.Equals(typed.Trim(), current, StringComparison.Ordinal))
        {
            return null;
        }
        var name = TrimTyped(typed);
        return name.Length == 0 || string.Equals(name, current, StringComparison.Ordinal) ? null : name;
    }

    /// <summary>
    /// 入力欄で最初に選んでおく長さ (先頭から)。エクスプローラーの名前の変更と同じく、最後の拡張子の手前まで。
    /// 拡張子が無い・先頭の「.」だけ (".gitignore") なら全体。
    /// </summary>
    public static int NamePartLength(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var dot = name.LastIndexOf('.');
        return dot > 0 ? dot : name.Length;
    }
}
