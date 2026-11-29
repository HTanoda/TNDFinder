using TndFinder.Core.Settings;

namespace TndFinder.Core.Tests.Settings;

public class KeymapTests
{
    [Fact]
    public void Default_HasAllCommandIds()
    {
        var keymap = Keymap.Default;

        Assert.Contains(CommandIds.PaneCycle, CommandIds.All);
        Assert.Contains("pane.1", CommandIds.All);
        Assert.Contains("pane.6", CommandIds.All);
        foreach (var id in CommandIds.All)
        {
            Assert.True(keymap.Bindings.TryGetValue(id, out var gestures), $"no binding for {id}");
            if (CommandIds.NoDefaultKey.Contains(id))
            {
                // 既定のキーをわざと付けないコマンド: 行はある (キーの設定の画面に出て、keymap.json で割り当てられる) が、キーは空
                Assert.Empty(gestures!);
            }
            else
            {
                Assert.NotEmpty(gestures!);
            }
        }
    }

    [Fact]
    public void NoDefaultKey_IsSubsetOfAll_AndHasToggleHidden()
    {
        Assert.Contains(CommandIds.ViewToggleHidden, CommandIds.NoDefaultKey);
        Assert.All(CommandIds.NoDefaultKey, id => Assert.Contains(id, CommandIds.All));
        Assert.Equal("view.toggleHidden", CommandIds.ViewToggleHidden);
    }

    [Fact]
    public void NoDefaultKey_HasGroupCollapseCommands_WithEmptyDefault()
    {
        Assert.Equal("list.groups.collapseAll", CommandIds.ListGroupsCollapseAll);
        Assert.Equal("list.groups.expandAll", CommandIds.ListGroupsExpandAll);
        foreach (var id in new[] { CommandIds.ListGroupsCollapseAll, CommandIds.ListGroupsExpandAll })
        {
            Assert.Contains(id, CommandIds.All);
            Assert.Contains(id, CommandIds.NoDefaultKey);
            Assert.True(Keymap.Default.Bindings.TryGetValue(id, out var gestures), $"no binding for {id}");
            Assert.Empty(gestures!);
        }
    }

    [Fact]
    public void Merge_AssignsKeyToCommandWithoutDefault()
    {
        var overrides = new Keymap(new Dictionary<string, IReadOnlyList<string>>
        {
            [CommandIds.ViewToggleHidden] = new[] { "Ctrl+Alt+H" },
        });

        var merged = Keymap.Default.Merge(overrides);

        Assert.Equal(CommandIds.ViewToggleHidden, merged.CommandFor("Ctrl+Alt+H"));
    }

    [Fact]
    public void Default_NoGestureBoundTwice()
    {
        var all = Keymap.Default.Bindings.SelectMany(kv => kv.Value).ToList();
        var dup = all.GroupBy(g => g, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.Empty(dup);
    }

    [Fact]
    public void CommandFor_Gesture_ReturnsId()
    {
        Assert.Equal(CommandIds.TabReopenClosed, Keymap.Default.CommandFor("Ctrl+Shift+T"));
        Assert.Equal(CommandIds.TabReopenClosed, Keymap.Default.CommandFor("ctrl+shift+t"));
        Assert.Equal(CommandIds.NavBack, Keymap.Default.CommandFor("XButton1"));
        Assert.Null(Keymap.Default.CommandFor("Ctrl+Alt+Shift+F12"));
    }

    [Fact]
    public void DefaultKeymap_CtrlZ_IsEditUndo()
    {
        Assert.Equal("edit.undo", CommandIds.EditUndo);
        Assert.Contains(CommandIds.EditUndo, CommandIds.All);
        Assert.DoesNotContain(CommandIds.EditUndo, CommandIds.NoDefaultKey);
        Assert.Equal(new[] { "Ctrl+Z" }, Keymap.Default.Bindings[CommandIds.EditUndo]);
        Assert.Equal(CommandIds.EditUndo, Keymap.Default.CommandFor("Ctrl+Z"));
    }

    /// <summary>
    /// 0.2.5 までの keymap.json (edit.undo の行が無い。設定画面の「keymap.json を開く」は、その時の割当を全部書き出す) を読んでも、
    /// 既定の Ctrl+Z が edit.undo に届く (<see cref="Keymap.Merge"/>: 上書きに無いコマンドは既定のまま。0.2.4 の list.groupBy.* と同じ届き方)。
    /// </summary>
    [Fact]
    public void Merge_OldFullKeymapWithoutEditUndo_KeepsCtrlZ()
    {
        var old = Keymap.Default.Bindings
            .Where(kv => kv.Key != CommandIds.EditUndo)
            .ToDictionary(kv => kv.Key, kv => kv.Value);

        var merged = Keymap.Default.Merge(new Keymap(old));

        Assert.Equal(CommandIds.EditUndo, merged.CommandFor("Ctrl+Z"));
    }

    /// <summary>利用者が Ctrl+Z をほかのコマンドに割り当てていたら、利用者の割当が勝つ (既定の edit.undo は Ctrl+Z を持たない)。</summary>
    [Fact]
    public void Merge_UserCtrlZ_WinsOverEditUndoDefault()
    {
        var overrides = new Keymap(new Dictionary<string, IReadOnlyList<string>>
        {
            [CommandIds.TabNew] = new[] { "Ctrl+Z" },
        });

        var merged = Keymap.Default.Merge(overrides);

        Assert.Equal(CommandIds.TabNew, merged.CommandFor("Ctrl+Z"));
        Assert.Empty(merged.Bindings[CommandIds.EditUndo]);
    }

    [Fact]
    public void Merge_OverrideReplacesOnlyGivenCommand()
    {
        var overrides = new Keymap(new Dictionary<string, IReadOnlyList<string>>
        {
            [CommandIds.TabNew] = new[] { "Ctrl+T" },
            [CommandIds.NavRefresh] = Array.Empty<string>(),
        });

        var merged = Keymap.Default.Merge(overrides);

        Assert.Equal(new[] { "Ctrl+T" }, merged.Bindings[CommandIds.TabNew]);
        Assert.Equal(CommandIds.TabNew, merged.CommandFor("Ctrl+T"));
        Assert.Null(merged.CommandFor("Ctrl+N"));
        Assert.Empty(merged.Bindings[CommandIds.NavRefresh]);
        Assert.Null(merged.CommandFor("F5"));
        Assert.Equal(Keymap.Default.Bindings[CommandIds.TabClose], merged.Bindings[CommandIds.TabClose]);
        Assert.Equal(CommandIds.TabClose, merged.CommandFor("Ctrl+W"));
    }

    [Fact]
    public void Default_PaletteTabs_IsCtrlT()
    {
        Assert.Equal(new[] { "Ctrl+T" }, Keymap.Default.Bindings[CommandIds.PaletteTabs]);
        Assert.Equal(CommandIds.PaletteTabs, Keymap.Default.CommandFor("Ctrl+T"));
    }

    [Fact]
    public void Default_ViewSpotlight_IsCtrlShiftEnter()
    {
        Assert.Equal(new[] { "Ctrl+Shift+Enter" }, Keymap.Default.Bindings[CommandIds.ViewSpotlight]);
        Assert.Equal(CommandIds.ViewSpotlight, Keymap.Default.CommandFor("Ctrl+Shift+Enter"));
        Assert.Equal(CommandIds.ListProperties, Keymap.Default.CommandFor("Alt+Enter"));
    }

    [Fact]
    public void Default_NewDatedFolder_IsCtrlShiftD()
    {
        Assert.Equal(new[] { "Ctrl+Shift+D" }, Keymap.Default.Bindings[CommandIds.ListNewDatedFolder]);
        Assert.Equal(CommandIds.ListNewDatedFolder, Keymap.Default.CommandFor("Ctrl+Shift+D"));
        Assert.Equal(CommandIds.ListNewFolder, Keymap.Default.CommandFor("Ctrl+Shift+N"));
    }

    [Fact]
    public void Default_PaletteCommands_IsCtrlShiftP()
    {
        Assert.Equal(new[] { "Ctrl+Shift+P" }, Keymap.Default.Bindings[CommandIds.PaletteCommands]);
        Assert.Equal(CommandIds.PaletteCommands, Keymap.Default.CommandFor("Ctrl+Shift+P"));
    }

    [Fact]
    public void Merge_UserCtrlTOnTabNew_PaletteTabsLosesItsKey()
    {
        var overrides = new Keymap(new Dictionary<string, IReadOnlyList<string>>
        {
            [CommandIds.TabNew] = new[] { "Ctrl+T" },
        });

        var merged = Keymap.Default.Merge(overrides);

        Assert.Equal(CommandIds.TabNew, merged.CommandFor("Ctrl+T"));
        Assert.Null(merged.FirstGesture(CommandIds.PaletteTabs));
    }

    [Fact]
    public void FirstGesture_ReturnsFirstOfTwo()
    {
        var keymap = new Keymap(new Dictionary<string, IReadOnlyList<string>>
        {
            [CommandIds.EditUndo] = new[] { "Ctrl+Z", "Alt+Back" },
        });

        Assert.Equal("Ctrl+Z", keymap.FirstGesture(CommandIds.EditUndo));
    }

    [Fact]
    public void FirstGesture_EmptyOrUnknown_IsNull()
    {
        var keymap = new Keymap(new Dictionary<string, IReadOnlyList<string>>
        {
            [CommandIds.EditUndo] = Array.Empty<string>(),
        });

        Assert.Null(keymap.FirstGesture(CommandIds.EditUndo));
        Assert.Null(keymap.FirstGesture("no.such.command"));
    }
}
