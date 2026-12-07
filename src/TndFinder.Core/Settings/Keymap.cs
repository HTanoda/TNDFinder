namespace TndFinder.Core.Settings;

/// <summary>
/// コマンド ID → ジェスチャ文字列の割当。不変。ジェスチャの比較は大文字小文字を区別しない。
/// Core は WPF を参照しないため、ジェスチャは文字列のまま保持する (解釈は UI 層)。
/// </summary>
public sealed class Keymap
{
    private static readonly Lazy<Keymap> DefaultValue = new(() => new Keymap(DefaultKeymap.Create()));

    private readonly Dictionary<string, string> _gestureToCommand;

    public Keymap(IReadOnlyDictionary<string, IReadOnlyList<string>> bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        var copy = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var reverse = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (command, gestures) in bindings)
        {
            var list = (gestures ?? Array.Empty<string>())
                .Where(g => !string.IsNullOrWhiteSpace(g))
                .Select(g => g.Trim())
                .ToArray();
            copy[command] = list;
            foreach (var g in list)
            {
                reverse.TryAdd(g, command); // 重複時は先に宣言された方を優先
            }
        }

        Bindings = copy;
        _gestureToCommand = reverse;
    }

    public IReadOnlyDictionary<string, IReadOnlyList<string>> Bindings { get; }

    public static Keymap Default => DefaultValue.Value;

    /// <summary>
    /// overrides に含まれるコマンドだけ、そのジェスチャ一覧で丸ごと置き換える。空リストは割当解除。
    /// 利用者が明示したジェスチャは常に勝つ: overrides に無いコマンド (既定のまま) のジェスチャが overrides のどれかと重なったら、
    /// 既定の側からそのジェスチャを外す (そのコマンドはそのキーを持たない)。宣言の順で勝ち負けを決めない
    /// (新しい版で足した既定 (例: 0.1.1 の Ctrl+C / X / V) が、前の版で手で割り当てたキーを黙って奪わないように)。
    /// </summary>
    public Keymap Merge(Keymap overrides)
    {
        ArgumentNullException.ThrowIfNull(overrides);
        // 前の版の既定と同じ行は、利用者が変えたのではなく書き出されただけなので、無かった物として扱う (今の既定を使う。以降は、この絞り込み後の物だけを見る)
        var kept = overrides.Bindings
            .Where(kv => !IsFormerDefault(kv.Key, kv.Value))
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        // 衝突に数えるのは、存在するコマンド (既定の表か CommandIds) に割り当てたジェスチャだけ。綴りを誤った ID ("list.coppy" など) は
        // 何も実行しないので、既定のキーを奪わせない (重なったら既定のほうが先に宣言されていて勝つ)
        var userGestures = new HashSet<string>(
            kept.Where(kv => Bindings.ContainsKey(kv.Key) || CommandIds.All.Contains(kv.Key)).SelectMany(kv => kv.Value),
            StringComparer.OrdinalIgnoreCase);
        var merged = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var (command, gestures) in Bindings)
        {
            merged[command] = kept.TryGetValue(command, out var user)
                ? user
                : gestures.Where(g => !userGestures.Contains(g)).ToArray();
        }
        foreach (var (command, gestures) in kept)
        {
            merged[command] = gestures;
        }

        return new Keymap(merged);
    }

    private static bool IsFormerDefault(string command, IReadOnlyList<string> gestures) =>
        DefaultKeymap.FormerDefaults.TryGetValue(command, out var formers)
        && formers.Any(former => new HashSet<string>(former, StringComparer.OrdinalIgnoreCase)
            .SetEquals(gestures.Select(g => g.Trim())));

    /// <summary>コマンドの割り当ての 1 つ目。割り当てが空・ID が無いときは null。</summary>
    public string? FirstGesture(string commandId) =>
        Bindings.TryGetValue(commandId, out var gestures) && gestures.Count > 0 ? gestures[0] : null;

    /// <summary>ジェスチャに割り当てられたコマンド ID。未割当は null。</summary>
    public string? CommandFor(string gesture) =>
        gesture is not null && _gestureToCommand.TryGetValue(gesture.Trim(), out var id) ? id : null;
}
