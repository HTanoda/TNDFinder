using TndFinder.Core.Listing;
using TndFinder.Core.Workspaces;
using TndFinder.Shell;

namespace TndFinder.App.Services;

/// <summary>
/// ドロップ先の規則 (1 か所だけに書く。一覧の行・一覧の背景・タブバーのタブがここを呼ぶ)。
/// 落とせないのは: フォルダーが分からない (特別な場所を解決していないなど)、PC、切断中 (Disconnected / root が切断中)、
/// 見つからない (NotFound)、ドラッグ元と同じフォルダー (行ではなくそのフォルダー自体へ落とすとき)。
/// ディスク・ネットワークには触れない (OLE の DragOver のたびに UI スレッドで呼ばれる)。
/// </summary>
public static class DropTargetRules
{
    /// <param name="folderParsingName">その一覧・タブのフォルダー (解決済みの parsing name。分からなければ null)。</param>
    /// <param name="status">その一覧・タブの状態。</param>
    /// <param name="isRootDown">root が切断中 (監視役の判定)。</param>
    /// <param name="dragSourceFolder">ドラッグ中のドラッグ元のフォルダー (自分のドラッグでなければ null)。</param>
    /// <param name="rowFolder">ポインターの下の行がフォルダーならそのフォルダー (行の中へ落とす。ドラッグ元と同じ一覧の中でも可)。</param>
    public static string? FolderFor(string? folderParsingName, ListingStatus status, bool isRootDown, string? dragSourceFolder, string? rowFolder = null)
    {
        if (string.IsNullOrWhiteSpace(folderParsingName)
            || string.Equals(folderParsingName, WorkspaceService.PcPath, StringComparison.OrdinalIgnoreCase)
            || string.Equals(folderParsingName, KnownPaths.ComputerClsid, StringComparison.OrdinalIgnoreCase)
            || status is ListingStatus.Disconnected or ListingStatus.NotFound
            || isRootDown)
        {
            return null;
        }
        if (rowFolder is not null)
        {
            return rowFolder;
        }
        if (dragSourceFolder is not null && string.Equals(dragSourceFolder, folderParsingName, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        return folderParsingName;
    }
}
