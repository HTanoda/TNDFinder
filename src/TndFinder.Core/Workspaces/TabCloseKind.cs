namespace TndFinder.Core.Workspaces;

/// <summary>タブを 1 つ閉じる前の扱い (<see cref="WorkspaceService.CloseKindOf"/>)。</summary>
public enum TabCloseKind
{
    /// <summary>確認せずに閉じる。</summary>
    Close,

    /// <summary>確認して、はいなら閉じる (ピン留めのタブ)。</summary>
    ConfirmFirst,

    /// <summary>閉じない・確認もしない (ロックしたタブ)。</summary>
    Never,
}
