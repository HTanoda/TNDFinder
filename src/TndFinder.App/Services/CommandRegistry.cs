using TndFinder.App.ViewModels;

namespace TndFinder.App.Services;

/// <summary>コマンドを実行するときの文脈 (どのペイン・タブ・選択に対してか)。</summary>
public sealed record CommandContext(MainViewModel Main, PaneViewModel? Pane, TabViewModel? Tab, IReadOnlyList<string> SelectedPaths);

/// <summary>
/// コマンド ID (<see cref="TndFinder.Core.Settings.CommandIds"/>) と処理の対応。キー割当・メニュー・
/// コマンドパレットはここを通して実行する。未登録の ID と canRun が false のときの Run は何もしない
/// (キー割当に後のタスクで実装するコマンドが含まれていても落ちないように)。
/// </summary>
public sealed class CommandRegistry
{
    private readonly Dictionary<string, (Action<CommandContext> Run, Func<CommandContext, bool>? CanRun)> _commands =
        new(StringComparer.Ordinal);

    public IEnumerable<string> Ids => _commands.Keys;

    /// <summary>同じ ID を登録し直すと後の登録で置き換える。</summary>
    public void Register(string id, Action<CommandContext> run, Func<CommandContext, bool>? canRun = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentNullException.ThrowIfNull(run);
        _commands[id] = (run, canRun);
    }

    public bool IsRegistered(string id) => _commands.ContainsKey(id);

    public bool CanRun(string id, CommandContext ctx) =>
        _commands.TryGetValue(id, out var c) && (c.CanRun?.Invoke(ctx) ?? true);

    public void Run(string id, CommandContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (!_commands.TryGetValue(id, out var c))
        {
            return;
        }
        if (c.CanRun is not null && !c.CanRun(ctx))
        {
            return;
        }
        c.Run(ctx);
    }
}
