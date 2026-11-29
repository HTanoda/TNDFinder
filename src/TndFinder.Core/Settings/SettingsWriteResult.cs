namespace TndFinder.Core.Settings;

/// <summary>settings.json / keymap.json の保存の結果 (Task 6 D9。B3 の「結果を返す」と同じ作り)。</summary>
public enum SettingsWriteResult
{
    /// <summary>書いた。</summary>
    Written,

    /// <summary>わざと書かなかった (起動のときに読めず、元のファイルを別名に写せなかったので、この起動の間は保存しない)。</summary>
    Skipped,

    /// <summary>書こうとして失敗した (短いやり直しのあとも)。</summary>
    Failed,
}
