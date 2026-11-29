using System.Runtime.InteropServices;
using TndFinder.Core.Logging;
using Vanara.PInvoke;
using Vanara.Windows.Shell;
using static Vanara.PInvoke.Shell32;

namespace TndFinder.Shell;

/// <summary>
/// 選んだ項目 (parsing name) をまとめて <see cref="ShellItem"/> に直す (ドラッグと右クリックのシェルのメニューの始まり。0.2.5 設計 5.3、L08)。
/// <para>
/// 全部の名前がファイルシステムのフルパスで、親のフォルダーの綴りが (大文字と小文字まで) 同じ 1 つのとき: 親を 1 回だけ開き
/// (<c>SHParseDisplayName</c> → デスクトップの <c>BindToObject</c>)、子を相対の名前で直し (<c>IShellFolder::ParseDisplayName</c>)、
/// 親と子の PIDL をつないだ物から項目を作る (名前ごとのフルパスの解析をしない。1 個あたり約 2.8 ms かかっていた所)。
/// 子を直す呼び出しが「見つからない」を返した名前 (もう無い) だけを外して <c>missing</c> に数える。それ以外の失敗は「見に行けなかった」として、
/// 全部を今までの作りで作り直す (「無い」とは言わない)。順は入力の順。親の綴りは大文字と小文字まで同じときだけ同じ親とする。
/// 「/」を含む名前・「.」「..」の段・末尾が点か空白の名前・装置や長いパスの接頭辞は、元の綴りのまま今までの作りへ。
/// </para>
/// <para>
/// それ以外 (親が違う物が混ざる、フルパスでない名前、親を開けない・ファイルシステムでない) は今までの作り (<c>new ShellItem(name)</c> を 1 つずつ。
/// 失敗は今までどおり例外)。親を開けない・ファイルシステムでないときは、ログに 1 行 (理由と HRESULT。パスは書かない) を書く。
/// 速い道の中で想定外の例外が出たら、作りかけの項目と PIDL を片付けてから今までの作りでやり直し、ログに 1 行 (例外の型・HRESULT・段階。パスは書かない) を書く。
/// </para>
/// <para>スレッド: 呼び出し側のスレッド (STA) で作る。返した項目は呼び出し側が破棄する。</para>
/// </summary>
internal static class ShellItemBatch
{
    private const string Module = "ShellItems";

    /// <summary>
    /// 直前の <see cref="Create"/> が選んだ道 (テストが主張する。スレッドごと)。選んだ時点 (作り始める前) に記録するので、
    /// 作る途中で投げても、どの道を選んだかが残る。<see cref="Unstarted"/> は、まだ選んでいない (スレッドの既定値)。
    /// </summary>
    internal enum Route
    {
        Unstarted,
        PerItem,
        SameParent,
        FallbackAfterError,
    }

    /// <summary>このスレッドで直前に <see cref="Create"/> が通った道 (テスト用の観測。製品は読まない)。</summary>
    [ThreadStatic]
    internal static Route LastRoute;

    /// <summary>テストだけが設定する: 速い道で子の項目を作るたびに、その番号で呼ぶ (投げると、想定外の例外からのやり直しを確かめられる)。製品では null。</summary>
    [ThreadStatic]
    internal static Action<int>? FaultForTest;

    /// <summary>
    /// テストだけが設定する: 速い道で子を直したあと、その番号で呼ぶ。null 以外を返すと、子の解析の HRESULT をその値に置き換え、
    /// 返った PIDL を捨てる (0 を返すと「成功なのに PIDL が無い」)。拒否や、PIDL の無い成功を、本物の共有なしで作るため。製品では null。
    /// </summary>
    [ThreadStatic]
    internal static Func<int, int?>? ChildParseHResultForTest;

    internal static List<ShellItem> Create(IReadOnlyList<string> parsingNames, out int missing, AppLog? log = null)
    {
        ArgumentNullException.ThrowIfNull(parsingNames);
        missing = 0;
        LastRoute = Route.Unstarted;
        if (TrySplitSameParent(parsingNames, out var parent, out var children))
        {
            var stage = Stage.ParentParse;
            try
            {
                LastRoute = Route.SameParent;
                var fast = TryCreateFromParent(parent, children, ref stage, out var gone, out var parentHr, out var notFileSystem);
                if (fast is not null)
                {
                    missing = gone;
                    return fast;
                }

                // 親を開けない・ファイルシステムでない: 黙って今の作りに戻ると、速い道が効かないドライブが記録に残らない
                log?.Warn(Module, notFileSystem
                    ? "親がファイルシステムのフォルダーではないため、1 つずつ作ります"
                    : $"親のフォルダーを開けないため、1 つずつ作ります (段階: {StageName(stage)}, HRESULT 0x{parentHr:X8})");
            }
#pragma warning disable CA1031 // 速い道の失敗は、どんな例外でも今までの作りでやり直す (ドラッグを黙ってやめない)。
            catch (Exception ex)
#pragma warning restore CA1031
            {
                // パスは書かない (例外の型・HRESULT・段階だけ)。やり直しが投げた例外は、そのまま呼び出し側へ出る
                log?.Warn(Module, $"まとめての作成に失敗したため、1 つずつ作り直します ({ex.GetType().Name}, HRESULT 0x{ex.HResult:X8}, 段階: {StageName(stage)})");
                LastRoute = Route.FallbackAfterError;
                return CreatePerItem(parsingNames);
            }
        }

        LastRoute = Route.PerItem;
        return CreatePerItem(parsingNames);
    }

    /// <summary>今までの作り: 名前ごとに <c>new ShellItem(name)</c>。途中で投げたら、作った分を破棄してから投げ直す。</summary>
    private static List<ShellItem> CreatePerItem(IReadOnlyList<string> parsingNames)
    {
        var items = new List<ShellItem>(parsingNames.Count);
        try
        {
            foreach (var name in parsingNames)
            {
                items.Add(new ShellItem(name));
            }
        }
        catch
        {
            DisposeAll(items);
            throw;
        }

        return items;
    }

    /// <summary>
    /// 全部がファイルシステムのフルパスで、親の綴りが (大文字と小文字まで) 同じ 1 つなら、その親と子の名前を返す。
    /// 「/」を含む名前があれば false (<c>Path.GetDirectoryName</c> が区切りを直すので、元の綴りで判定した結果と食い違いうる)。
    /// </summary>
    private static bool TrySplitSameParent(IReadOnlyList<string> names, out string parent, out string[] children)
    {
        parent = string.Empty;
        children = Array.Empty<string>();
        if (names.Count == 0)
        {
            return false;
        }

        var kids = new string[names.Count];
        string? common = null;
        for (var i = 0; i < names.Count; i++)
        {
            var name = names[i];
            if (string.IsNullOrEmpty(name)
                || name.Contains('/', StringComparison.Ordinal)
                || name.StartsWith("::", StringComparison.Ordinal)
                || name.StartsWith(@"\\?\", StringComparison.Ordinal)
                || name.StartsWith(@"\\.\", StringComparison.Ordinal)
                || name.StartsWith(@"\??\", StringComparison.Ordinal)
                || !Path.IsPathFullyQualified(name)
                || HasDotSegment(name))
            {
                return false;
            }

            var dir = Path.GetDirectoryName(name);
            var kid = Path.GetFileName(name);
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(kid) || kid.EndsWith('.') || kid.EndsWith(' '))
            {
                // ドライブの根・UNC の共有の根・末尾が区切りの名前、相対の解析が今の作りと違いうる名前 (末尾が点・空白。
                // フルパスの解析は落として同じ名前に直すが、相対の解析の扱いは確かめていない)。元の綴りのまま今の作りへ。
                return false;
            }

            if (common is null)
            {
                common = dir;
            }
            else if (!string.Equals(common, dir, StringComparison.Ordinal))
            {
                // 綴りが大文字と小文字まで同じときだけ同じ親 (大文字と小文字を区別するフォルダーでは、A と a は別のフォルダー)
                return false;
            }

            kids[i] = kid;
        }

        parent = common!;
        children = kids;
        return true;
    }

    /// <summary>パスに「.」か「..」の段があるか (相対の解析は、これを呼び出し側が取り除く前提)。</summary>
    private static bool HasDotSegment(string name)
    {
        foreach (var part in name.Split('\\', '/'))
        {
            if (part is "." or "..")
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 親を 1 回だけ開いて子を相対の名前で直す。親を開けない・ファイルシステムのフォルダーでないときは null (今までの作りへ)。
    /// 子の解析が「見つからない」(<c>0x80070002</c> / <c>0x80070003</c>) を返した名前だけを外して <paramref name="gone"/> に数える。
    /// それ以外の失敗 (拒否・ネットワークの失敗・名前を受けない提供元) と、成功なのに PIDL が無い返りは「見に行けなかった」で、投げる
    /// (呼び出し側が今の作りで全部を作り直す)。投げたときは、作った項目と PIDL を全部片付けてから投げ直す。
    /// <paramref name="stage"/> は今いる段階 (ログ用)。null を返したときの <paramref name="parentHr"/> は親の解析の HRESULT、
    /// <paramref name="notFileSystem"/> は「親は解析できたが、ファイルシステムのフォルダーではない」。
    /// </summary>
    private static List<ShellItem>? TryCreateFromParent(
        string parent, string[] children, ref Stage stage, out int gone, out uint parentHr, out bool notFileSystem)
    {
        gone = 0;
        notFileSystem = false;
        stage = Stage.ParentParse;
        var hr = SHParseDisplayName(parent, null, out var pidlParent, SFGAO.SFGAO_FILESYSTEM, out var attrs);
        parentHr = (uint)(int)hr;
        using (pidlParent)
        {
            if (hr.Failed || pidlParent is null || pidlParent.IsInvalid)
            {
                return null;
            }

            if ((attrs & SFGAO.SFGAO_FILESYSTEM) == 0)
            {
                notFileSystem = true;
                return null;
            }

            IShellFolder? desktop = null;
            IShellFolder? folder = null;
            var items = new List<ShellItem>(children.Length);
            try
            {
                stage = Stage.ParentBind;
                SHGetDesktopFolder(out desktop).ThrowIfFailed();
                folder = desktop.BindToObject<IShellFolder>(pidlParent)
                    ?? throw new InvalidCastException("親のフォルダーを開けませんでした (IShellFolder がありません)。");
                for (var i = 0; i < children.Length; i++)
                {
                    stage = Stage.ChildParse;
                    var kidHr = folder.ParseDisplayName(HWND.NULL, null, children[i], out _, out var kid, IntPtr.Zero);
                    // 返った PIDL は、すぐにこの using の持ち物にする (差し替え口が投げても解放される)
                    using (kid)
                    {
                        var kidValid = kid is not null && !kid.IsInvalid;
                        if (ChildParseHResultForTest?.Invoke(i) is { } forced)
                        {
                            // テストの差し替え: HRESULT を置き換え、返った PIDL は無かったことにする (解放は using が行う)
                            kidHr = new HRESULT(forced);
                            kidValid = false;
                        }

                        if (kidHr.Failed)
                        {
                            if (IsNotFound(kidHr))
                            {
                                gone++;
                                continue;
                            }

                            throw new COMException("子の項目を直せませんでした (見つからない以外の失敗)。", (int)kidHr);
                        }

                        if (!kidValid || kid is null)
                        {
                            throw new COMException("子の項目を直せませんでした (成功なのに PIDL がありません)。", (int)kidHr);
                        }

                        stage = Stage.Combine;
                        using var full = PIDL.Combine(pidlParent, kid);
                        stage = Stage.ItemCreate;
                        items.Add(new ShellItem(full));
                    }

                    FaultForTest?.Invoke(i);
                }

                return items;
            }
            catch
            {
                DisposeAll(items);
                throw;
            }
            finally
            {
                if (folder is not null && Marshal.IsComObject(folder))
                {
                    Marshal.ReleaseComObject(folder);
                }

                if (desktop is not null && Marshal.IsComObject(desktop))
                {
                    Marshal.ReleaseComObject(desktop);
                }
            }
        }
    }

    /// <summary>ERROR_FILE_NOT_FOUND (<c>0x80070002</c>) か ERROR_PATH_NOT_FOUND (<c>0x80070003</c>)。これだけを「もう無い」とする。</summary>
    private static bool IsNotFound(HRESULT hr) =>
        (uint)(int)hr is 0x80070002 or 0x80070003;

    /// <summary>速い道の段階 (ログに書く。パスは書かない)。</summary>
    private enum Stage
    {
        ParentParse,
        ParentBind,
        ChildParse,
        Combine,
        ItemCreate,
    }

    private static string StageName(Stage stage) => stage switch
    {
        Stage.ParentParse => "親の解析",
        Stage.ParentBind => "親を開く",
        Stage.ChildParse => "子の解析",
        Stage.Combine => "PIDL をつなぐ",
        _ => "項目の作成",
    };

    private static void DisposeAll(List<ShellItem> items)
    {
        foreach (var i in items)
        {
            i.Dispose();
        }

        items.Clear();
    }
}
