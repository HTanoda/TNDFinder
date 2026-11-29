using TndFinder.Core.Help;
using TndFinder.Core.Settings;

namespace TndFinder.Core.Tests.Help;

public class HelpKeysTests
{
    private static string G(string g) => "<" + g + ">";

    private static Keymap With(string id, params string[] gestures) =>
        new(new Dictionary<string, IReadOnlyList<string>> { [id] = gestures });

    [Fact]
    public void Expand_ReplacesMarkerWithFirstGesture()
    {
        var keymap = With(CommandIds.EditUndo, "Ctrl+Z", "Alt+Back");

        Assert.Equal("<Ctrl+Z> で戻します", HelpKeys.Expand("{key:edit.undo} で戻します", keymap, G));
    }

    [Fact]
    public void Expand_CommandWithoutGesture_SaysNoKey()
    {
        var keymap = With(CommandIds.ViewToggleHidden);

        Assert.Equal(HelpKeys.NoKey, HelpKeys.Expand("{key:view.toggleHidden}", keymap, G));
        Assert.Equal("(キーなし)", HelpKeys.NoKey);
    }

    [Fact]
    public void Expand_UnknownCommand_LeavesMarker()
    {
        Assert.Equal("{key:no.such}", HelpKeys.Expand("{key:no.such}", Keymap.Default, G));
    }

    [Fact]
    public void Expand_TextWithoutMarker_IsUnchanged()
    {
        Assert.Equal("印の無い文", HelpKeys.Expand("印の無い文", Keymap.Default, G));
    }

    [Fact]
    public void Expand_TwoMarkersInOneText()
    {
        Assert.Equal("<Ctrl+C> と <Ctrl+V>", HelpKeys.Expand("{key:list.copy} と {key:list.paste}", Keymap.Default, G));
    }

    [Fact]
    public void DefaultKeymap_AppHelp_IsF1()
    {
        Keymap.Default.Bindings.TryGetValue(CommandIds.AppHelp, out var gestures);

        Assert.Equal(new[] { "F1" }, gestures ?? Array.Empty<string>());
    }

    [Fact]
    public void DefaultKeymap_F1_IsNotSharedWithAnotherCommand()
    {
        var owners = Keymap.Default.Bindings
            .Where(kv => kv.Value.Contains("F1", StringComparer.OrdinalIgnoreCase))
            .Select(kv => kv.Key)
            .ToArray();

        Assert.Equal(new[] { CommandIds.AppHelp }, owners);
    }
}
