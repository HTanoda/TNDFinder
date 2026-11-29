using TndFinder.Core.Model;

namespace TndFinder.Core.Workspaces;

/// <summary>入れ替えたあとの画面の作り直しが失敗したので、元の作業場へ戻した (Task 6 D3)。InnerException が作り直しの失敗。</summary>
public sealed class WorkspaceRolledBackException(Exception cause)
    : InvalidOperationException("作業場を画面に反映できなかったため、元の作業場に戻しました。", cause);

/// <summary>
/// 作業場の入れ替えを、画面の作り直しまで含めて 1 つの単位にする (Task 6 D3)。順: 元を控える → 入れ替える → 作り直す →
/// 作り直しが失敗したら元へ戻して作り直し直す。戻すのにも失敗したら、両方の例外を <see cref="AggregateException"/> で運ぶ
/// (元の失敗を、戻しの失敗で置き換えない)。
/// </summary>
public static class WorkspaceSwap
{
    /// <param name="current">今の作業場 (控えるため。JSON にする)。</param>
    /// <param name="replace">入れ替える (表示中の一覧を止め、モデルを入れ替え、画面の物を捨てる)。検査で拒まれたら、何も変えずに例外。</param>
    /// <param name="rebuild">画面を作り直す。</param>
    public static void Run(Workspace current, Workspace incoming, Action<Workspace> replace, Action rebuild)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(incoming);
        ArgumentNullException.ThrowIfNull(replace);
        ArgumentNullException.ThrowIfNull(rebuild);
        // 元を控える (入れ替えのあとは、今の作業場のインスタンスの中身が変わる)
        var original = WorkspaceJson.Serialize(current);
        // 検査で拒まれたら、ここで何も変えずに投げる (作り直しもしない)
        replace(incoming);
        try
        {
            rebuild();
        }
        catch (Exception first) when (first is not OutOfMemoryException)
        {
            try
            {
                replace(WorkspaceJson.Deserialize(original));
                rebuild();
            }
            catch (Exception second) when (second is not OutOfMemoryException)
            {
                throw new AggregateException("作業場を画面に反映できず、元の作業場にも戻せませんでした。", first, second);
            }
            throw new WorkspaceRolledBackException(first);
        }
    }
}
