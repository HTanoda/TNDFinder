using TndFinder.Core.Layout;
using TndFinder.Core.Model;

namespace TndFinder.Core.Tests.Model;

public class WorkspaceJsonTests
{
    private static TabModel MakeTab(int i) => new()
    {
        Id = Guid.NewGuid(),
        IntendedPath = $@"C:\Work\Folder{i}",
        Alias = i == 2 ? "設計書" : null,
        Pinned = i == 2,
        Locked = i == 2,
        History = new List<string> { @"C:\A", @"C:\B", @"C:\C" },
        HistoryIndex = 1,
        View = new ViewSettings
        {
            Mode = ViewMode.Details,
            Filter = "*.xlsx",
            Columns = new List<ColumnSpec> { new("System.ItemNameDisplay", 240) },
        },
        LastActivated = new DateTimeOffset(2026, 11, 8, 10, 0, 0, TimeSpan.FromHours(9)),
    };

    private static Workspace MakeWorkspace()
    {
        var w = new Workspace();
        for (var g = 0; g < 2; g++)
        {
            var group = new GroupModel
            {
                Id = Guid.NewGuid(),
                Name = $"Group{g}",
                Layout = new PaneLayout { Kind = SplitKind.Cols2, Ratios = new[] { 0.5, 0.5 } },
            };
            for (var p = 0; p < 2; p++)
            {
                var pane = new PaneModel { Id = Guid.NewGuid() };
                for (var t = 0; t < 3; t++) pane.Tabs.Add(MakeTab(t));
                group.Panes.Add(pane);
            }
            w.Groups.Add(group);
        }
        return w;
    }

    [Fact]
    public void RoundTrip_PreservesStructureAndValues()
    {
        var json = WorkspaceJson.Serialize(MakeWorkspace());
        var r = WorkspaceJson.Deserialize(json);

        Assert.Equal(2, r.Groups.Count);
        var tab = r.Groups[1].Panes[0].Tabs[2];
        Assert.Equal(3, tab.History.Count);
        Assert.Equal(1, tab.HistoryIndex);
        Assert.Equal(ViewMode.Details, tab.View.Mode);
        Assert.Equal("*.xlsx", tab.View.Filter);
        Assert.True(tab.Locked);
        Assert.True(tab.Pinned);
        Assert.Equal("設計書", tab.Alias);
        Assert.Equal(SplitKind.Cols2, r.Groups[1].Layout.Kind);
    }

    [Fact]
    public void Deserialize_UnknownProperty_IsIgnored()
    {
        var r = WorkspaceJson.Deserialize("{\"SchemaVersion\":1,\"futureField\":1,\"Groups\":[]}");
        Assert.Empty(r.Groups);
    }

    // ---- 0.2.4 K03: タブのグループ化 ----

    [Fact]
    public void Serialize_NullGroupBy_WritesNoKey()
    {
        // グループ化の無いタブは 0.2.3 と同じ形で書く (キー自体を書かない)
        var json = WorkspaceJson.Serialize(MakeWorkspace());

        Assert.DoesNotContain("groupby", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RoundTrip_GroupBy()
    {
        var w = MakeWorkspace();
        w.Groups[0].Panes[1].Tabs[2].GroupBy = TndFinder.Core.Listing.ListingColumns.Modified;

        var r = WorkspaceJson.Deserialize(WorkspaceJson.Serialize(w));

        Assert.Equal(TndFinder.Core.Listing.ListingColumns.Modified, r.Groups[0].Panes[1].Tabs[2].GroupBy);
        Assert.Null(r.Groups[0].Panes[1].Tabs[1].GroupBy);
    }

    [Fact]
    public void Deserialize_TabWithUnknownProperty_IsRead()
    {
        // 0.2.3 が 0.2.4 のデータ (タブに知らない項目) を読める仕組みの見張り
        const string json = "{\"SchemaVersion\":1,\"Groups\":[{\"Id\":\"bbbbbbbb-0000-0000-0000-000000000001\",\"Name\":\"作業\","
            + "\"Layout\":{\"Kind\":\"Single\",\"Ratios\":[]},\"Panes\":[{\"Id\":\"cccccccc-0000-0000-0000-000000000001\","
            + "\"Tabs\":[{\"Id\":\"aaaaaaaa-0000-0000-0000-000000000001\",\"IntendedPath\":\"C:\\\\Demo\\\\見積\",\"futureThing\":1}]}]}]}";

        var r = WorkspaceJson.Deserialize(json);

        Assert.Equal(@"C:\Demo\見積", r.Groups[0].Panes[0].Tabs[0].IntendedPath);
    }

    // ---- 0.2.5 L: タブの畳んだグループのキー ----

    private static string WorkspaceWithTabProperty(string tabProperties) =>
        "{\"SchemaVersion\":1,\"Groups\":[{\"Id\":\"bbbbbbbb-0000-0000-0000-000000000001\",\"Name\":\"作業\","
        + "\"Layout\":{\"Kind\":\"Single\",\"Ratios\":[]},\"Panes\":[{\"Id\":\"cccccccc-0000-0000-0000-000000000001\","
        + "\"Tabs\":[{\"Id\":\"aaaaaaaa-0000-0000-0000-000000000001\",\"IntendedPath\":\"C:\\\\Demo\\\\見積\"" + tabProperties + "}]}]}],\"ActiveGroupIndex\":0}";

    [Fact]
    public void CollapsedGroups_Null_NotWritten()
    {
        var json = WorkspaceJson.Serialize(MakeWorkspace());

        Assert.DoesNotContain("collapsedgroups", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CollapsedGroups_RoundTrips()
    {
        var w = MakeWorkspace();
        w.Groups[0].Panes[1].Tabs[2].GroupBy = TndFinder.Core.Listing.ListingColumns.Modified;
        w.Groups[0].Panes[1].Tabs[2].CollapsedGroups = new List<string> { "date.older", "date.today" };

        var json = WorkspaceJson.Serialize(w);
        var r = WorkspaceJson.Deserialize(json);

        Assert.Contains("\"CollapsedGroups\":[\"date.older\",\"date.today\"]", json);
        Assert.Equal(new[] { "date.older", "date.today" }, r.Groups[0].Panes[1].Tabs[2].CollapsedGroups);
        Assert.Null(r.Groups[0].Panes[1].Tabs[1].CollapsedGroups);
        Assert.Equal(json, WorkspaceJson.Serialize(r));
    }

    /// <summary>0.2.4 の TabModel の形 (CollapsedGroups を持たない)。0.2.4 の読み手の代わり (同じ設定 <see cref="WorkspaceJson.Options"/> で読む)。</summary>
    private sealed class TabShape024
    {
        public Guid Id { get; set; }
        public string IntendedPath { get; set; } = "";
        public string? Alias { get; set; }
        public string? Color { get; set; }
        public bool Pinned { get; set; }
        public bool Locked { get; set; }
        public List<string> History { get; set; } = new();
        public int HistoryIndex { get; set; }
        public ViewSettings View { get; set; } = new();
        public string? GroupBy { get; set; }
        public DateTimeOffset LastActivated { get; set; }
    }

    [Fact]
    public void TabWithCollapsedGroups_ReadByShapeWithoutTheProperty()
    {
        var tab = MakeTab(2);
        tab.GroupBy = TndFinder.Core.Listing.ListingColumns.Modified;
        tab.CollapsedGroups = new List<string> { "date.older" };
        tab.Color = "tag-1";

        var json = System.Text.Json.JsonSerializer.Serialize(tab, WorkspaceJson.Options);
        Assert.Contains("CollapsedGroups", json);
        var old = System.Text.Json.JsonSerializer.Deserialize<TabShape024>(json, WorkspaceJson.Options)!;

        Assert.Equal(tab.Id, old.Id);
        Assert.Equal(tab.IntendedPath, old.IntendedPath);
        Assert.Equal(tab.Alias, old.Alias);
        Assert.Equal(tab.Pinned, old.Pinned);
        Assert.Equal(tab.Locked, old.Locked);
        Assert.Equal(tab.History, old.History);
        Assert.Equal(tab.HistoryIndex, old.HistoryIndex);
        Assert.Equal(tab.Color, old.Color);
        // View は中身ごと比べる (JSON の文字列。Mode・Filter・列・並べ替えのどれが落ちても違いが出る)
        Assert.Equal(
            System.Text.Json.JsonSerializer.Serialize(tab.View, WorkspaceJson.Options),
            System.Text.Json.JsonSerializer.Serialize(old.View, WorkspaceJson.Options));
        Assert.Equal(tab.GroupBy, old.GroupBy);
        Assert.Equal(tab.LastActivated, old.LastActivated);
    }

    [Fact]
    public void Deserialize_Tab024_NoCollapsedGroupsProperty_LoadsAsNull()
    {
        var r = WorkspaceJson.Deserialize(WorkspaceWithTabProperty(",\"GroupBy\":\"System.DateModified\""));

        var tab = r.Groups[0].Panes[0].Tabs[0];
        Assert.Equal(@"C:\Demo\見積", tab.IntendedPath);
        Assert.Equal(TndFinder.Core.Listing.ListingColumns.Modified, tab.GroupBy);
        Assert.Null(tab.CollapsedGroups);
    }

    // 読み方: 文字列でない要素は読み飛ばし、配列でない値は null にする (作業場全体を読めなくしない。設計書 4.3 の検査の前に型で落ちないように)

    [Theory]
    [InlineData("[1,\"date.today\"]", new[] { "date.today" })]
    [InlineData("[\"a\",{\"x\":[1,2]},[\"b\"],true,\"c\"]", new[] { "a", "c" })]
    [InlineData("[2.5,false,\"a\"]", new[] { "a" })]
    [InlineData("[null,\"a\"]", new string?[] { null, "a" })] // null の要素は残す (落として数えるのは WorkspaceCheck)
    public void Deserialize_CollapsedGroups_NonStringElements_AreSkipped_RestLoads(string value, string?[] expected)
    {
        Workspace? r = null;
        var ex = Record.Exception(() => r = WorkspaceJson.Deserialize(WorkspaceWithTabProperty(",\"CollapsedGroups\":" + value + ",\"Pinned\":true")));

        Assert.Null(ex);
        var tab = r!.Groups[0].Panes[0].Tabs[0];
        Assert.Equal(expected, tab.CollapsedGroups);
        Assert.True(tab.Pinned); // あとの項目も読み進めている
        Assert.Equal(@"C:\Demo\見積", tab.IntendedPath);
    }

    [Theory]
    [InlineData("\"x\"")]
    [InlineData("5")]
    [InlineData("true")]
    [InlineData("{\"a\":[\"b\"]}")]
    public void Deserialize_CollapsedGroups_NotAnArray_IsNull_RestLoads(string value)
    {
        Workspace? r = null;
        var ex = Record.Exception(() => r = WorkspaceJson.Deserialize(WorkspaceWithTabProperty(",\"CollapsedGroups\":" + value + ",\"Pinned\":true")));

        Assert.Null(ex);
        var tab = r!.Groups[0].Panes[0].Tabs[0];
        Assert.Null(tab.CollapsedGroups);
        Assert.True(tab.Pinned);
        Assert.Equal("作業", r.Groups[0].Name);
    }

    [Fact]
    public void Deserialize_CollapsedGroups_UndecodableString_IsDropped_NeighborsAndLaterPropertiesSurvive()
    {
        // 対になっていない代用対 (サロゲート) のエスケープは、トークンとしては読めるが GetString() が例外にする
        Workspace? r = null;
        var ex = Record.Exception(() => r = WorkspaceJson.Deserialize(WorkspaceWithTabProperty(",\"CollapsedGroups\":[\"keep\",\"\\uD800\",\"also-keep\"],\"Pinned\":true")));

        Assert.Null(ex);
        var tab = r!.Groups[0].Panes[0].Tabs[0];
        Assert.Equal(new[] { "keep", "also-keep" }, tab.CollapsedGroups);
        Assert.True(tab.Pinned);
    }

    [Fact]
    public void Deserialize_CollapsedGroups_NullValue_IsNull()
    {
        var r = WorkspaceJson.Deserialize(WorkspaceWithTabProperty(",\"CollapsedGroups\":null"));

        Assert.Null(r.Groups[0].Panes[0].Tabs[0].CollapsedGroups);
    }

    [Fact]
    public void Deserialize_CollapsedGroups_AllNonStrings_BecomesEmptyList_TheCheckMakesItNull()
    {
        var r = WorkspaceJson.Deserialize(WorkspaceWithTabProperty(",\"GroupBy\":\"System.DateModified\",\"CollapsedGroups\":[1,2]"));

        // 読んだ直後は空の一覧 (変換が null を返しているのではない)。null にするのは検査
        Assert.NotNull(r.Groups[0].Panes[0].Tabs[0].CollapsedGroups);
        Assert.Empty(r.Groups[0].Panes[0].Tabs[0].CollapsedGroups!);
        var check = TndFinder.Core.Workspaces.WorkspaceCheck.Prepare(r);

        Assert.Null(check.Workspace!.Groups[0].Panes[0].Tabs[0].CollapsedGroups);
    }

    [Theory]
    [InlineData("[\"a\",")]
    [InlineData("[\"a\" \"b\"]")]
    public void Deserialize_CollapsedGroups_SyntaxError_StillThrows(string value)
    {
        Assert.ThrowsAny<System.Text.Json.JsonException>(() =>
            WorkspaceJson.Deserialize(WorkspaceWithTabProperty(",\"CollapsedGroups\":" + value)));
    }

    [Fact]
    public void Serialize_EnumIsString()
    {
        var json = WorkspaceJson.Serialize(MakeWorkspace());
        Assert.Contains("\"Mode\":\"Details\"", json);
    }

    // ---- 0.2.3 J08: 書く版は中身で決める (非表示のペインがあれば 2、無ければ 1。設計書 3.7) ----

    private static Workspace WithHiddenPane(Workspace w)
    {
        var hidden = new PaneModel { Id = Guid.NewGuid() };
        hidden.Tabs.Add(MakeTab(7));
        w.Groups[1].HiddenPanes.Add(hidden);
        return w;
    }

    [Fact]
    public void Serialize_NoHiddenPanes_WritesVersion1()
    {
        // 版 2 で読んだ作業場でも、非表示のペインが無くなれば 1 で書く (0.2.2 へ戻しても開ける)
        var w = MakeWorkspace();
        w.SchemaVersion = 2;

        var json = WorkspaceJson.Serialize(w);

        Assert.Equal(1, WorkspaceJson.PeekSchemaVersion(json));
        Assert.StartsWith("{\"SchemaVersion\":1,", json);
        Assert.Equal(1, WorkspaceJson.VersionFor(w));
    }

    [Fact]
    public void Serialize_WithHiddenPanes_WritesVersion2()
    {
        var w = WithHiddenPane(MakeWorkspace());
        w.SchemaVersion = 1;

        var json = WorkspaceJson.Serialize(w);

        Assert.Equal(2, WorkspaceJson.PeekSchemaVersion(json));
        Assert.Equal(2, WorkspaceJson.VersionFor(w));
    }

    [Fact]
    public void Serialize_IgnoresTheModelsSchemaVersion()
    {
        var without = MakeWorkspace();
        without.SchemaVersion = 7;
        var with = WithHiddenPane(MakeWorkspace());
        with.SchemaVersion = 7;

        Assert.Equal(1, WorkspaceJson.PeekSchemaVersion(WorkspaceJson.Serialize(without)));
        Assert.Equal(2, WorkspaceJson.PeekSchemaVersion(WorkspaceJson.Serialize(with)));
        // モデルは書き換えない
        Assert.Equal(7, without.SchemaVersion);
        Assert.Equal(7, with.SchemaVersion);
    }

    [Fact]
    public void RoundTrip_PreservesHiddenPanesAndRatiosByKind()
    {
        var w = WithHiddenPane(MakeWorkspace());
        w.Groups[1].RatiosByKind[SplitKind.Grid2x2] = new[] { 0.3, 0.7 };
        var hiddenId = w.Groups[1].HiddenPanes[0].Id;

        var r = WorkspaceJson.Deserialize(WorkspaceJson.Serialize(w));

        var hidden = Assert.Single(r.Groups[1].HiddenPanes);
        Assert.Equal(hiddenId, hidden.Id);
        Assert.Equal(@"C:\Work\Folder7", Assert.Single(hidden.Tabs).IntendedPath);
        Assert.Equal(new[] { 0.3, 0.7 }, r.Groups[1].RatiosByKind[SplitKind.Grid2x2]);
        Assert.Empty(r.Groups[0].HiddenPanes);
        Assert.Equal(WorkspaceJson.Serialize(w), WorkspaceJson.Serialize(r));
    }

    [Fact]
    public void Serialize_SideVisibleNull_IsNotWritten()
    {
        // 見張り: 覚えていない (null) 親タブには、キーそのものが書かれない
        Assert.DoesNotContain("SideVisible", WorkspaceJson.Serialize(MakeWorkspace()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RoundTrip_SideVisible(bool value)
    {
        var w = MakeWorkspace();
        w.Groups[1].SideVisible = value;

        var json = WorkspaceJson.Serialize(w);
        var r = WorkspaceJson.Deserialize(json);

        Assert.Contains("\"SideVisible\":" + (value ? "true" : "false"), json);
        Assert.Equal(value, r.Groups[1].SideVisible);
        Assert.Null(r.Groups[0].SideVisible);
    }

    [Fact]
    public void Deserialize_WithoutSideVisible_ReadsNull()
    {
        // 見張り: この項目の無い JSON (0.6.1 以前の形) は読めて、null
        var r = WorkspaceJson.Deserialize("{\"SchemaVersion\":1,\"Groups\":[{\"Id\":\"bbbbbbbb-0000-0000-0000-000000000001\",\"Name\":\"作業\","
            + "\"Locked\":false,\"Layout\":{\"Kind\":\"Single\",\"Ratios\":[]},\"Panes\":[],\"ActivePaneIndex\":0}],\"ActiveGroupIndex\":0,\"ClosedTabs\":[],\"Favorites\":[]}");

        Assert.Null(r.Groups[0].SideVisible);
    }

    [Fact]
    public void VersionFor_SideVisibleSet_IsStill1()
    {
        // 見張り: 非表示のペインが無ければ、SideVisible を覚えていても版は 1 のまま (古い版でも開ける)
        var w = MakeWorkspace();
        w.Groups[0].SideVisible = false;

        Assert.Equal(1, WorkspaceJson.VersionFor(w));
    }

    [Fact]
    public void Deserialize_Version1Shape_HiddenPanesEmpty()
    {
        // 0.2.2 の形: HiddenPanes と RatiosByKind の項目そのものが無い
        var r = WorkspaceJson.Deserialize("{\"SchemaVersion\":1,\"Groups\":[{\"Id\":\"bbbbbbbb-0000-0000-0000-000000000001\",\"Name\":\"作業\","
            + "\"Locked\":false,\"Layout\":{\"Kind\":\"Single\",\"Ratios\":[]},\"Panes\":[{\"Id\":\"cccccccc-0000-0000-0000-000000000001\",\"Tabs\":[],"
            + "\"ActiveTabIndex\":0}],\"ActivePaneIndex\":0}],\"ActiveGroupIndex\":0,\"ClosedTabs\":[],\"Favorites\":[]}");

        Assert.NotNull(r.Groups[0].HiddenPanes);
        Assert.Empty(r.Groups[0].HiddenPanes);
        Assert.NotNull(r.Groups[0].RatiosByKind);
        Assert.Empty(r.Groups[0].RatiosByKind);
    }

    [Fact]
    public void Version1Shape_RoundTrips_AddingOnlyTheTwoEmptyFields()
    {
        // 0.2.2 が書いた形を読んで書き直すと、違いは空の 2 項目 (0.2.2 は読み飛ばす) だけ。版は 1 のまま
        var current = WorkspaceJson.Serialize(MakeWorkspace());
        var shape022 = current.Replace(",\"HiddenPanes\":[],\"RatiosByKind\":{}", "", StringComparison.Ordinal);
        Assert.NotEqual(current, shape022);

        var rewritten = WorkspaceJson.Serialize(WorkspaceJson.Deserialize(shape022));

        Assert.Equal(current, rewritten);
        Assert.StartsWith("{\"SchemaVersion\":1,", rewritten);
    }

    [Fact]
    public void Serialize_RatiosByKind_IsWrittenAsBefore()
    {
        // 2928f17 (Task 7) が書いていた文字列と 1 バイトも違わない (変換器を付けても書き方は変えない)
        var w = new Workspace { Groups = { new GroupModel { RatiosByKind = { [SplitKind.Grid2x2] = new[] { 0.3, 0.7 } } }, new GroupModel() } };

        Assert.Equal(
            "{\"SchemaVersion\":1,\"Groups\":["
            + "{\"Id\":\"00000000-0000-0000-0000-000000000000\",\"Name\":\"\",\"Locked\":false,\"Layout\":{\"Kind\":\"Single\",\"Ratios\":[]},\"Panes\":[],"
            + "\"ActivePaneIndex\":0,\"HiddenPanes\":[],\"RatiosByKind\":{\"Grid2x2\":[0.3,0.7]}},"
            + "{\"Id\":\"00000000-0000-0000-0000-000000000000\",\"Name\":\"\",\"Locked\":false,\"Layout\":{\"Kind\":\"Single\",\"Ratios\":[]},\"Panes\":[],"
            + "\"ActivePaneIndex\":0,\"HiddenPanes\":[],\"RatiosByKind\":{}}],"
            + "\"ActiveGroupIndex\":0,\"ClosedTabs\":[],\"Favorites\":[]}",
            WorkspaceJson.Serialize(w));
    }

    [Fact]
    public void RoundTrip_RatiosByKind_AllKinds()
    {
        var g = new GroupModel();
        foreach (var kind in Enum.GetValues<SplitKind>())
        {
            g.RatiosByKind[kind] = PaneLayout.Default(kind).Ratios;
        }

        var r = WorkspaceJson.Deserialize(WorkspaceJson.Serialize(new Workspace { Groups = { g } })).Groups[0].RatiosByKind;

        Assert.Equal(Enum.GetValues<SplitKind>(), r.Keys);
        foreach (var kind in Enum.GetValues<SplitKind>())
        {
            Assert.Equal(PaneLayout.Default(kind).Ratios, r[kind]);
        }
    }

    // ---- RatiosByKind の読み方: 知らない種類の名前で作業場全体を読めなくしない (設計書 1 と 3.4) ----

    [Fact]
    public void Deserialize_RatiosByKind_UnknownKeyName_IsSkipped_RestLoads()
    {
        Workspace? r = null;
        var ex = Record.Exception(() => r = WorkspaceJson.Deserialize("{\"SchemaVersion\":2,\"Groups\":[{\"RatiosByKind\":{\"Grid9x9\":[0.5],\"Cols2\":[0.4]}}]}"));

        Assert.Null(ex);
        var ratios = Assert.Single(r!.Groups).RatiosByKind;
        Assert.Equal(new[] { 0.4 }, Assert.Single(ratios).Value);
        Assert.Equal(SplitKind.Cols2, ratios.Keys.Single());
    }

    [Fact]
    public void Deserialize_RatiosByKind_NumericKey_IsReadAsTheNumber()
    {
        // 今の読み方のまま (定義に無い値もそのまま読み、落とすのは WorkspaceCheck)
        var r = WorkspaceJson.Deserialize("{\"Groups\":[{\"RatiosByKind\":{\"99\":[0.5],\"1\":[0.6],\"Cols2\":[0.4]}}]}").Groups[0].RatiosByKind;

        Assert.Equal(new[] { 0.5 }, r[(SplitKind)99]);
        Assert.Equal(new[] { 0.4 }, r[SplitKind.Cols2]); // "1" (= Cols2) のあとの "Cols2" が上書き (後勝ち)
        Assert.Equal(2, r.Count);
    }

    [Fact]
    public void Deserialize_RatiosByKind_NameCase_IsIgnoredAsBefore()
    {
        // 2928f17 の既定の読み方は大文字・小文字を区別しない ("grid2x2" は Grid2x2)。それを保つ
        var r = WorkspaceJson.Deserialize("{\"Groups\":[{\"RatiosByKind\":{\"grid2x2\":[0.3,0.7]}}]}").Groups[0].RatiosByKind;

        Assert.Equal(new[] { 0.3, 0.7 }, r[SplitKind.Grid2x2]);
    }

    [Fact]
    public void Deserialize_RatiosByKind_Null_DoesNotThrow()
    {
        var r = WorkspaceJson.Deserialize("{\"Groups\":[{\"RatiosByKind\":null}]}");

        // 項目そのものの null では変換器は呼ばれず (System.Text.Json の既定)、null が入る。空にするのは WorkspaceCheck
        Assert.Null(r.Groups[0].RatiosByKind);
        var checkedRatios = TndFinder.Core.Workspaces.WorkspaceCheck.Prepare(r).Workspace!.Groups[0].RatiosByKind;
        Assert.NotNull(checkedRatios);
        Assert.Empty(checkedRatios);
    }

    // ---- 使えない比の値には「使えない」の印 (null) を入れ、WorkspaceCheck が落として 1 つと数える ----
    // 比は失っても害が無いが、作業場を読めないのは害。印を空の配列にすると、比が 0 個の Single では検査を通ってしまう (修正の波 2)

    private static string RatiosWorkspace(string entry) =>
        "{\"SchemaVersion\":1,\"Groups\":[{\"Id\":\"bbbbbbbb-0000-0000-0000-000000000001\",\"Name\":\"作業\",\"Layout\":{\"Kind\":\"Single\",\"Ratios\":[]},"
        + "\"Panes\":[{\"Id\":\"cccccccc-0000-0000-0000-000000000001\",\"Tabs\":[{\"Id\":\"aaaaaaaa-0000-0000-0000-000000000001\","
        + "\"IntendedPath\":\"\\\\\\\\demo-sv\\\\share\\\\見積\",\"History\":[\"\\\\\\\\demo-sv\\\\share\\\\見積\"]}]}],"
        + "\"RatiosByKind\":{" + entry + ",\"Rows2\":[0.4]},\"ActivePaneIndex\":0},"
        + "{\"Id\":\"bbbbbbbb-0000-0000-0000-000000000002\",\"Name\":\"次\"}],\"ActiveGroupIndex\":1}";

    /// <summary>
    /// 読める・印が入る・置き換え (検査の前に写しを作る) が落ちない・検査がその項目だけを落として 1 つと数える・ほかは残る。
    /// </summary>
    private static void AssertMarkedThenDroppedAndCounted(SplitKind kind, string value)
    {
        Workspace? r = null;
        var ex = Record.Exception(() => r = WorkspaceJson.Deserialize(RatiosWorkspace("\"" + kind + "\":" + value)));

        Assert.Null(ex);
        var w = r!;
        var ratios = w.Groups[0].RatiosByKind;
        Assert.True(ratios.ContainsKey(kind));
        Assert.Null(ratios[kind]);
        Assert.Equal(new[] { 0.4 }, ratios[SplitKind.Rows2]);
        // 悪い値のあとも読み進めている (中の配列・オブジェクトを読み残さない)
        Assert.Equal("作業", w.Groups[0].Name);
        Assert.Equal("次", w.Groups[1].Name);
        Assert.Equal(1, w.ActiveGroupIndex);

        Workspace? replaced = null;
        var exReplace = Record.Exception(() => replaced = TndFinder.Core.Paths.PathReplacement.Apply(w, new List<(string From, string To)> { (@"\\demo-sv\share", @"T:\") }));
        Assert.Null(exReplace);
        Assert.Equal(@"T:\見積", replaced!.Groups[0].Panes[0].Tabs[0].IntendedPath);

        foreach (var input in new[] { w, replaced })
        {
            var check = TndFinder.Core.Workspaces.WorkspaceCheck.Prepare(input);
            var g = check.Workspace!.Groups[0];
            Assert.Equal(new[] { SplitKind.Rows2 }, g.RatiosByKind.Keys);
            Assert.Equal(new[] { 0.4 }, g.RatiosByKind[SplitKind.Rows2]);
            Assert.Equal(1, check.Repairs);
            Assert.Single(g.Panes[0].Tabs);
            Assert.Equal(2, check.Workspace.Groups.Count);
        }
    }

    [Theory]
    [InlineData("null")]
    [InlineData("5")]
    [InlineData("\"0.5\"")]
    [InlineData("{\"a\":[0.5]}")]
    [InlineData("[null]")]
    [InlineData("[\"x\",0.5]")]
    [InlineData("[[0.5],{\"a\":1}]")]
    [InlineData("[0.5,[0.5,{\"a\":[1,2]}],true]")]
    public void Deserialize_RatiosByKind_ValueNotANumberArray_IsMarked_AndTheCheckDropsIt(string value) =>
        AssertMarkedThenDroppedAndCounted(SplitKind.Grid2x2, value);

    [Theory]
    [InlineData("null")]
    [InlineData("[\"x\"]")]
    [InlineData("{}")]
    public void Deserialize_RatiosByKind_InvalidValueForSingle_IsMarked_AndTheCheckDropsIt(string value) =>
        AssertMarkedThenDroppedAndCounted(SplitKind.Single, value);

    [Theory]
    [InlineData("Cols2", "[1e400]")]
    [InlineData("Cols2", "[-1e400]")]
    [InlineData("Grid2x2", "[0.5,1e400]")]
    public void Deserialize_RatiosByKind_NumberNotAFiniteDouble_IsMarked_AndTheCheckDropsIt(string kind, string value) =>
        AssertMarkedThenDroppedAndCounted(Enum.Parse<SplitKind>(kind), value);

    [Fact]
    public void Deserialize_RatiosByKind_EmptyArray_StaysEmpty()
    {
        // 空の配列は印ではない (Single の正しい比)
        var w = WorkspaceJson.Deserialize(RatiosWorkspace("\"Single\":[]"));

        Assert.Equal(Array.Empty<double>(), w.Groups[0].RatiosByKind[SplitKind.Single]);
        var check = TndFinder.Core.Workspaces.WorkspaceCheck.Prepare(w);
        Assert.Equal(new[] { SplitKind.Single, SplitKind.Rows2 }, check.Workspace!.Groups[0].RatiosByKind.Keys);
        Assert.Equal(0, check.Repairs);
    }

    [Fact]
    public void RatiosByKind_InvalidMarker_SurvivesSerializeDeserialize()
    {
        // 検査の前の写し (PathReplacement.Apply) は印を持ったまま書いて読み直す。印は JSON の null として書かれ、null として戻る
        var w = new Workspace { Groups = { new GroupModel { RatiosByKind = { [SplitKind.Cols2] = null!, [SplitKind.Rows2] = new[] { 0.4 } } } } };

        string? json = null;
        var ex = Record.Exception(() => json = WorkspaceJson.Serialize(w));

        Assert.Null(ex);
        Assert.Contains("\"RatiosByKind\":{\"Cols2\":null,\"Rows2\":[0.4]}", json);
        var back = WorkspaceJson.Deserialize(json!).Groups[0].RatiosByKind;
        Assert.True(back.ContainsKey(SplitKind.Cols2));
        Assert.Null(back[SplitKind.Cols2]);
        Assert.Equal(new[] { 0.4 }, back[SplitKind.Rows2]);
    }

    [Theory]
    [InlineData("[0.5,")]
    [InlineData("[0.5 0.5]")]
    [InlineData("[0.5,}")]
    public void Deserialize_RatiosByKind_SyntaxError_StillThrows(string value)
    {
        // 文法の壊れた JSON は、今までどおり読めない (ほかの壊れた JSON と同じ)
        Assert.ThrowsAny<System.Text.Json.JsonException>(() =>
            WorkspaceJson.Deserialize("{\"Groups\":[{\"RatiosByKind\":{\"Grid2x2\":" + value + "}}]}"));
    }

    [Fact]
    public void Serialize_WritesSchemaVersionFirst_BecauseWorkspaceJsonSerializeDependsOnIt()
    {
        // WorkspaceJson.Serialize は先頭の {"SchemaVersion": の数を差し替える。項目の順が変わったら、保存のときではなくここで落ちる
        var json = System.Text.Json.JsonSerializer.Serialize(MakeWorkspace(), WorkspaceJson.Options);

        Assert.StartsWith("{\"SchemaVersion\":", json);
        Assert.StartsWith("{\"SchemaVersion\":", WorkspaceJson.Serialize(MakeWorkspace()));
    }
}
