using System.Text.RegularExpressions;
using TndFinder.Core.Settings;

namespace TndFinder.Core.Help;

/// <summary>解説の文の中の <c>{key:コマンド ID}</c> を、今のキーマップのキーに置き換える。</summary>
public static partial class HelpKeys
{
    public const string NoKey = "(キーなし)";

    [GeneratedRegex(@"\{key:([^{}]+)\}")]
    private static partial Regex Marker();

    /// <summary>
    /// 割り当ての 1 つ目を <paramref name="gestureText"/> に通した文字に置き換える。割り当てが無い・空なら <see cref="NoKey"/>。
    /// <see cref="CommandIds.All"/> に無い ID の印は、そのまま残す (場面が「印が残っていない」で拾う)。
    /// </summary>
    public static string Expand(string text, Keymap keymap, Func<string, string> gestureText) =>
        Marker().Replace(text, m =>
        {
            var id = m.Groups[1].Value;
            if (!CommandIds.All.Contains(id))
            {
                return m.Value;
            }
            return keymap.FirstGesture(id) is { } first ? gestureText(first) : NoKey;
        });
}
