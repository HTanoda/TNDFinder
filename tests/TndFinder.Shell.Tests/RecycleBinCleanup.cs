using TndFinder.Core.Undo;
using Vanara.PInvoke;
using Vanara.Windows.Shell;
using static Vanara.Windows.Shell.ShellFileOperations;

namespace TndFinder.Shell.Tests;

/// <summary>
/// ごみ箱へ送るテストの片付け。ごみ箱の中の<b>自分の物だけ</b>を、窓を出さないフラグつきの <c>IFileOperation</c> で完全に消す
/// (ごみ箱を空にしない。ほかの物には触れない)。自分の物は、ごみ箱の項目の「元の場所」(System.Recycle.DeletedFrom) がテストの一時フォルダー
/// (GUID 入りの名前) の下にある物だけ (製品が何も返さなかったとき・返し漏れたときも残さない)。製品が返したごみ箱の中の解析名は、消す相手にはせず、
/// 片付けたあとに「無い」と読めるかの確かめにだけ使う。自分の物が残っていたら投げる (黙って残さない)。
/// </summary>
internal static class RecycleBinCleanup
{
    /// <summary>System.Recycle.DeletedFrom (ごみ箱の項目の元のフォルダー)。</summary>
    private static readonly Ole32.PROPERTYKEY DeletedFrom = new(new Guid("9B174B33-40FF-11D2-A27E-00C04FC30871"), 2);

    private const OperationFlags Quiet = OperationFlags.NoUI | OperationFlags.NoConnectedElements;

    /// <summary>
    /// 元の場所が <paramref name="root"/> の下だと読めたごみ箱の項目だけを、完全に消す。<paramref name="known"/> (製品が返したパス) は消さずに、
    /// 「残っていない」の確かめにだけ使う (製品が誤ったパスを返しても、利用者の物を消さない。Codex 1 回目 K)。残ったら投げる。
    /// </summary>
    public static async Task PurgeAsync(ShellStaWorker worker, string root, IEnumerable<string> known)
    {
        var knownList = known.ToList();
        await worker.RunAsync(() =>
        {
            var targets = Mine(root).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(p => UndoStat.Read(p).Kind == UndoReadKind.Present)
                .ToList();
            if (targets.Count > 0)
            {
                using var op = new ShellFileOperations(HWND.NULL) { Options = Quiet };
                var items = targets.Select(p => new ShellItem(p)).ToList();
                try
                {
                    op.QueueDeleteOperation(items);
                    op.PerformOperations();
                }
                finally
                {
                    foreach (var i in items)
                    {
                        i.Dispose();
                    }
                }
            }
            var left = Mine(root).Count + knownList.Count(p => UndoStat.Read(p).Kind != UndoReadKind.Missing);
            if (left > 0)
            {
                throw new InvalidOperationException($"ごみ箱の中の自分の物を {left} 個片付けられなかった (元の場所: {root})");
            }
            return 0;
        }).ConfigureAwait(false);
    }

    /// <summary>元の場所が <paramref name="root"/> の下にある、ごみ箱の項目の解析名 (ほかの項目は読むだけで、名前も控えない)。STA で呼ぶ。</summary>
    public static List<string> Mine(string root)
    {
        var prefix = root.TrimEnd('\\');
        var result = new List<string>();
        using var bin = new ShellFolder(Shell32.KNOWNFOLDERID.FOLDERID_RecycleBinFolder);
        foreach (var item in bin.EnumerateChildren(FolderItemFilter.Folders | FolderItemFilter.NonFolders | FolderItemFilter.IncludeHidden))
        {
            try
            {
                string from;
                try
                {
                    from = ((Shell32.IShellItem2)item.IShellItem).GetString(DeletedFrom) ?? "";
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    continue;
                }
                if (from.Equals(prefix, StringComparison.OrdinalIgnoreCase)
                    || from.StartsWith(prefix + "\\", StringComparison.OrdinalIgnoreCase))
                {
                    if ((item.FileSystemPath ?? item.ParsingName) is { Length: > 0 } name)
                    {
                        result.Add(name);
                    }
                }
            }
            finally
            {
                item.Dispose();
            }
        }
        return result;
    }
}
