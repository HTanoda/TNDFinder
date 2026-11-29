using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using TndFinder.App.Controls;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.Core.Listing;
using TndFinder.Core.Paths;
using TndFinder.Core.Settings;
using TndFinder.Core.Undo;
using TndFinder.Shell;
using static UiShots.Scenes.GroupViewsChecks;

namespace UiShots.Scenes;

/// <summary>
/// dated-folder (0.6.0 Task 2、設計書 2026-11-28-dated-folder-sibling-list-design.md の 5.1〜5.4・7 章): 日付付きの新しいフォルダー (Ctrl+Shift+D)。
/// 自分の窓を画面外にもう 1 つ開き、一覧のタブを今回の作業フォルダーの下の <c>dated-folder-&lt;テーマ&gt;</c> (中に「見積」「ひな形」「2024年度」) へ移す。
/// 作成はシェルに渡さない (<see cref="ShellFileOps.CreateOverrideForHarness"/>): 頼まれた名前を控え、差し替えが決めた名前のフォルダーを、
/// 作業フォルダーの中にだけ本物に作る。名前の編集の欄のフォーカスは <see cref="FileListView.FocusRenameBoxOverride"/> で受けるだけ (本物のフォーカスは入れない)。
/// キーは <see cref="KeyBindingService.HandleKey"/> を直に呼ぶ。背景のメニューは開かず、<see cref="FileListView.BackgroundPrepend"/> の並びを読む。
/// 主張の番号は計画の Task 2 の Step 2 の番号。
/// </summary>
internal sealed class DatedFolderScene : IScene
{
    private const string MenuText = "日付付きの新しいフォルダー";
    private const string SettingLabel = "日付付きの新しいフォルダーの、日付の書式";
    private const int Wait = 5_000;

    public string Name => "dated-folder";

    public void Run(SceneContext context)
    {
        using var session = context.OpenSession(customTitleBar: true);
        if (session is null)
        {
            return;
        }
        var main = session.Main;
        var services = main.Services;
        if (!Isolation.Check(services is { FileOps: null, Undo: null }, "日付付きの新しいフォルダー: 窓につないだ FileOps と ShellUndo は無い (ハーネスの差し替えだけを使う)"))
        {
            return;
        }
        var work = Path.GetDirectoryName(context.Fixture.Root)!;
        var dir = Path.Combine(work, "dated-folder-" + context.Theme + (context.HighContrast ? "-hc" : ""));
        // 作る前に確かめる (作業フォルダーの外なら、何も作らずに終える)
        if (!Isolation.Check(ConfirmChecks.IsInHarnessWorkFolder(context, Path.Combine(dir, "見積"), out var where),
                $"日付付きの新しいフォルダー: 対象はハーネスの今回の作業フォルダーの中 ({where})"))
        {
            return;
        }
        foreach (var n in new[] { "見積", "ひな形", "2024年度" })
        {
            Directory.CreateDirectory(Path.Combine(dir, n));
        }

        using var worker = new ShellStaWorker();
        var rig = new Rig(context, session, dir, new ShellFileOps(IntPtr.Zero, context.Log, worker));
        try
        {
            if (!rig.Start())
            {
                return;
            }
            CheckDatedKey(rig);
            CheckSelectionRange(rig);
            CheckBrokenFormat(rig);
            CheckPlainNewFolder(rig);
            CheckUndo(rig);
            CheckMenu(rig);
            CheckFilterAndFolded(rig);
            CheckSettingsRow(rig);
            CheckSettingsComboBinding(rig);
        }
        finally
        {
            rig.Stop();
        }
    }

    /// <summary>(1) Ctrl+Shift+D: 今日の頭で 1 回頼まれ、その行が選ばれて名前の編集に入り、欄の選択は空でキャレットは頭の後ろ。(9) その絵。</summary>
    private static void CheckDatedKey(Rig rig)
    {
        var prefix = rig.TodayPrefix();
        var handled = rig.Press(Key.D);
        var box = rig.AwaitEditing();
        Isolation.Check(handled && rig.Requested.SequenceEqual(new[] { prefix }),
            $"(1) Ctrl+Shift+D: 処理済み ({handled})、頼まれた名前「{string.Join("」「", rig.Requested)}」(期待「{prefix}」を 1 回)");
        rig.CheckEditing("(1) Ctrl+Shift+D", prefix, box, start: prefix.Length, length: 0);
        rig.Shoot("rename");
        rig.Reset();
    }

    /// <summary>(2) 出来た名前が頭で始まれば頭の後ろから、始まらなければ (今までどおり) 名前の全体を選ぶ。</summary>
    private static void CheckSelectionRange(Rig rig)
    {
        var prefix = rig.TodayPrefix();
        rig.Answer = _ => prefix + " (2)";
        rig.Press(Key.D);
        rig.CheckEditing("(2) 出来た名前「<頭> (2)」", prefix + " (2)", rig.AwaitEditing(), start: prefix.Length, length: 4);
        rig.Reset();
        rig.Answer = _ => "見積";
        rig.Press(Key.D);
        rig.CheckEditing("(2) 出来た名前「見積」(頭で始まらない)", "見積", rig.AwaitEditing(), start: 0, length: 2);
        rig.Reset();
    }

    /// <summary>(3) 使えない書式の設定: 既定の書式の頭で頼み、知らせの窓は出さず、設定の値は書き換えない。</summary>
    private static void CheckBrokenFormat(Rig rig)
    {
        var settings = rig.Main.Settings.List;
        var was = settings.DatedFolderPrefix;
        var notices = HarnessDialogs.Instance.NotifyCalls;
        try
        {
            settings.DatedFolderPrefix = "yyyy/MM/dd_";
            var expected = DatedFolderName.Prefix(null, rig.Today());
            Exception? thrown = null;
            try
            {
                rig.Press(Key.D);
            }
            catch (Exception ex)
            {
                thrown = ex;
            }
            rig.AwaitEditing();
            Isolation.Check(thrown is null && rig.Requested.SequenceEqual(new[] { expected }),
                $"(3) 書式「yyyy/MM/dd_」: 頼まれた名前「{string.Join("」「", rig.Requested)}」(期待 既定の書式の頭「{expected}」)、例外 {thrown?.GetType().Name ?? "なし"}");
            Isolation.Check(HarnessDialogs.Instance.NotifyCalls == notices && settings.DatedFolderPrefix == "yyyy/MM/dd_",
                $"(3) 知らせの窓 {HarnessDialogs.Instance.NotifyCalls - notices} 回 (期待 0)、設定の値「{settings.DatedFolderPrefix}」(期待 書き換えない)");
        }
        finally
        {
            settings.DatedFolderPrefix = was;
            rig.Reset();
        }
    }

    /// <summary>(4) 見張り: Ctrl+Shift+N は今までどおり「新しいフォルダー」で、名前の全体を選ぶ。</summary>
    private static void CheckPlainNewFolder(Rig rig)
    {
        rig.Press(Key.N);
        var box = rig.AwaitEditing();
        Isolation.Check(rig.Requested.SequenceEqual(new[] { "新しいフォルダー" }),
            $"(4) 見張り: Ctrl+Shift+N の頼まれた名前「{string.Join("」「", rig.Requested)}」(期待「新しいフォルダー」を 1 回)");
        // 名前の全体 (「新しいフォルダー」は 8 文字。計画の「7」は数え違い)
        rig.CheckEditing("(4) 見張り: Ctrl+Shift+N", "新しいフォルダー", box, start: 0, length: "新しいフォルダー".Length);
        rig.Reset();
    }

    /// <summary>(5) 「元に戻す」: 履歴の先頭は出来た名前の記録。一覧で Ctrl+Z → 戻す操作が 1 回、出来たフォルダーのパスで呼ばれる。</summary>
    private static void CheckUndo(Rig rig)
    {
        var prefix = rig.TodayPrefix();
        var undo = rig.Main.Services!.UndoService;
        rig.Press(Key.D);
        rig.AwaitEditing();
        var made = Path.Combine(rig.Dir, prefix);
        var top = undo.History.Top;
        Isolation.Check(top is { Kind: UndoKind.NewFolder } && top.FirstName == prefix,
            $"(5) Ctrl+Shift+D のあとの履歴の先頭: {top?.Kind.ToString() ?? "なし"}「{top?.FirstName}」(期待 NewFolder「{prefix}」)");
        rig.CancelEditing();
        var before = rig.UndoCalls.Count;
        var handled = rig.Press(Key.Z, ModifierKeys.Control);
        Ui.WaitUntil(() => rig.UndoCalls.Count > before && !undo.Running, Wait);
        Ui.WaitFor(200);
        var calls = rig.UndoCalls.Skip(before).ToList();
        Isolation.Check(handled && calls.Count == 1 && ReferenceEquals(calls[0], top) && calls[0].Items.Count == 1
                        && string.Equals(calls[0].Items[0].After, made, StringComparison.OrdinalIgnoreCase),
            $"(5) 一覧で Ctrl+Z: 処理済み ({handled})、戻す操作 {calls.Count} 回 (期待 1)、パス「{(calls.Count > 0 && calls[0].Items.Count > 0 ? Path.GetFileName(calls[0].Items[0].After) : "なし")}」(期待「{prefix}」)");
        rig.Reset();
    }

    /// <summary>(6) 背景のメニューの末尾: 区切りと「日付付きの新しいフォルダー」。選ぶと (1) と同じ。作れない所では灰色。先頭の 3 つは今までどおり (見張り)。</summary>
    private static void CheckMenu(Rig rig)
    {
        static string Describe(IReadOnlyList<CustomMenuItem> m, IEnumerable<CustomMenuItem> part) =>
            string.Join(" / ", part.Select(i => i.IsSeparator ? "―" : i.Text + (i.Enabled ? "" : " (無効)")));
        var menu = FileListView.BackgroundPrepend(rig.List, canPaste: false);
        var last = menu.Count >= 2 ? menu[^1] : null;
        Isolation.Check(menu.Count >= 2 && menu[^2].IsSeparator && last is { IsSeparator: false, Text: MenuText, Enabled: true },
            $"(6) 背景のメニューの末尾 2 つ: {Describe(menu, menu.TakeLast(2))} (期待 ― / {MenuText})");
        Isolation.Check(menu.Count >= 3 && menu[0].Text.StartsWith("元に戻す", StringComparison.Ordinal) && menu[1].IsSeparator && menu[2].Text == "表示",
            $"(6) 見張り: 先頭の 3 つ {Describe(menu, menu.Take(3))} (期待 元に戻す… / ― / 表示)");
        if (last is { Text: MenuText })
        {
            var prefix = rig.TodayPrefix();
            last.Invoke();
            var box = rig.AwaitEditing();
            Isolation.Check(rig.Requested.SequenceEqual(new[] { prefix }),
                $"(6) メニューの項目を選ぶ: 頼まれた名前「{string.Join("」「", rig.Requested)}」(期待「{prefix}」を 1 回)");
            rig.CheckEditing("(6) メニューの項目", prefix, box, start: prefix.Length, length: 0);
            rig.Reset();
        }
        var services = rig.Main.Services!;
        services.UseFileOpsForHarness(null);
        try
        {
            var off = FileListView.BackgroundPrepend(rig.List, canPaste: false);
            Isolation.Check(off.Count >= 1 && off[^1] is { Text: MenuText, Enabled: false },
                $"(6) 作れない (FileOps なし) ときの末尾: {Describe(off, off.TakeLast(1))} (期待 {MenuText} (無効))");
        }
        finally
        {
            services.UseFileOpsForHarness(rig.Ops);
        }
    }

    /// <summary>(7) Review Focus 1: 絞り込みに合わない → 選ばず編集に入らない (Ctrl+Shift+N と同じ)。畳んだグループの中に出来る → 開いて、頭の後ろから編集。</summary>
    private static void CheckFilterAndFolded(Rig rig)
    {
        var list = rig.List;
        // (a) 絞り込み「ひな形」
        list.FilterText = "ひな形";
        Ui.WaitUntil(() => list.Items.Count == 1, Wait);
        Ui.WaitFor(300);
        (int Requested, int Selected, int Editing) Outcome(Key key)
        {
            rig.Press(key);
            Ui.WaitUntil(() => rig.Requested.Count > 0, Wait);
            Ui.WaitFor(1_500);
            return (rig.Requested.Count, rig.Selects.Count, rig.All.Count(i => i.IsEditing));
        }
        var dated = Outcome(Key.D);
        rig.Reset();
        var plain = Outcome(Key.N);
        rig.Reset();
        Isolation.Check(dated == (1, 0, 0) && plain == (1, 0, 0),
            $"(7a) 絞り込み「ひな形」: Ctrl+Shift+D は頼み {dated.Requested}・選ばれた {dated.Selected}・編集 {dated.Editing}、"
            + $"Ctrl+Shift+N は頼み {plain.Requested}・選ばれた {plain.Selected}・編集 {plain.Editing} (期待 どちらも 1・0・0)");
        list.FilterText = "";
        Ui.WaitUntil(() => list.Items.Count >= 3, Wait);
        Ui.WaitFor(300);

        // (b) 名前でグループ化し、日付の頭の入るグループ (数字。「2024年度」と同じ) を畳む
        list.SetGroupBy(ListingColumns.Name);
        Ui.WaitUntil(() => list.Rows.OfType<GroupHeaderRow>().Any(), Wait);
        Ui.WaitFor(300);
        try
        {
            string? key = null;
            foreach (var row in list.Rows)
            {
                if (row is GroupHeaderRow h)
                {
                    key = h.Key;
                }
                else if (row is FileItemViewModel { Name: "2024年度" })
                {
                    break;
                }
            }
            if (!Isolation.Check(key is not null, $"(7b) 前提: 「2024年度」の入るグループが在る ({key ?? "無い"})"))
            {
                return;
            }
            list.ToggleGroup(key!);
            var folded = Ui.WaitUntil(() => list.Rows.OfType<GroupHeaderRow>().Any(h => h.Key == key && h.Collapsed), Wait);
            Ui.WaitFor(200);
            var prefix = rig.TodayPrefix();
            rig.Press(Key.D);
            var box = rig.AwaitEditing();
            var opened = list.Rows.OfType<GroupHeaderRow>().Any(h => h.Key == key && !h.Collapsed);
            Isolation.Check(folded && opened, $"(7b) 畳んだグループ「{key}」(畳めた {folded}) の中に出来た: グループが開いた ({opened})");
            rig.CheckEditing("(7b) 畳んだグループの中", prefix, box, start: prefix.Length, length: 0);
            rig.Reset();
        }
        finally
        {
            list.SetGroupBy(null);
            Ui.WaitUntil(() => !list.Rows.OfType<GroupHeaderRow>().Any(), Wait);
            Ui.WaitFor(200);
        }
    }

    /// <summary>(8) Review Focus 2: 設定画面の行。選ぶと値と保存、すぐの Ctrl+Shift+D は新しい書式。4 つに無い値は 5 つ目 (Ordinal で比べる)。</summary>
    private static void CheckSettingsRow(Rig rig)
    {
        var settings = rig.Main.Settings.List;
        var was = settings.DatedFolderPrefix;
        var today = rig.Today();
        ChoiceItem? Row() => rig.SettingsVm().Category("外観").Items.OfType<ChoiceItem>().SingleOrDefault(c => c.Label == SettingLabel);
        static string Texts(ChoiceItem c) => string.Join(" / ", c.Options.Select(o => o.Text));
        try
        {
            var row = Row();
            if (!Isolation.Check(row is not null, $"(8) 設定画面の「外観」に「{SettingLabel}」の行が在る"))
            {
                return;
            }
            var formats = new[] { "yyyyMMdd_", "yyyy-MM-dd_", "yyMMdd_", "yyyyMMdd" };
            var texts = formats.Select(f => $"{f} (今日なら {DatedFolderName.Prefix(f, today)})").ToArray();
            Isolation.Check(row!.Options.Select(o => o.Value).SequenceEqual(formats) && row.Options.Select(o => o.Text).SequenceEqual(texts),
                $"(8) 選べる物: {Texts(row)} (期待 {string.Join(" / ", texts)})");

            var saver = rig.Session.Saver;
            var writes = saver.WriteCount;
            row.Selected = row.Options.First(o => o.Value == "yyMMdd_");
            var pending = saver.IsPending;
            saver.Flush();
            Ui.WaitUntil(() => !saver.IsPending && saver.WriteCount > writes, 3_000);
            Ui.WaitFor(200);
            Isolation.Check(settings.DatedFolderPrefix == "yyMMdd_" && pending && saver.WriteCount == writes + 1
                            && rig.Session.Saved.Last?.List.DatedFolderPrefix == "yyMMdd_",
                $"(8) 「yyMMdd_」を選ぶ: 設定の値「{settings.DatedFolderPrefix}」、保存の頼み (待ち {pending}、書いた回数 {saver.WriteCount - writes} 回。期待 1)、保存した値「{rig.Session.Saved.Last?.List.DatedFolderPrefix}」");
            var expected = DatedFolderName.Prefix("yyMMdd_", rig.Today());
            rig.Press(Key.D);
            rig.AwaitEditing();
            Isolation.Check(rig.Requested.SequenceEqual(new[] { expected }),
                $"(8) すぐ Ctrl+Shift+D: 頼まれた名前「{string.Join("」「", rig.Requested)}」(期待「{expected}」)");
            rig.Reset();

            foreach (var custom in new[] { "yyyy年MM月dd日_", "yyyymmdd_" })
            {
                settings.DatedFolderPrefix = custom;
                var r = Row()!;
                Isolation.Check(r.Options.Count == 5 && r.Options[4].Value == custom && ReferenceEquals(r.Selected, r.Options[4])
                                && r.Options[4].Text == $"{custom} (今日なら {DatedFolderName.Prefix(custom, today)})",
                    $"(8) 値「{custom}」で作り直す: 選べる物 {r.Options.Count} 個 ({Texts(r)})、選ばれている物「{r.Selected?.Value}」(期待 5 つ目の「{custom}」)");
            }

            // 直しの 1 回目 F9: 設定画面を開いたまま、選べる物に無い値に変わった (取り込みのあとと同じ更新の入口 RefreshAll)
            settings.DatedFolderPrefix = DatedFolderName.DefaultFormat;
            var open = rig.SettingsVm();
            try
            {
                var live = open.Category("外観").Items.OfType<ChoiceItem>().Single(c => c.Label == SettingLabel);
                const string imported = "yyyy年MM月dd日_";
                settings.DatedFolderPrefix = imported;
                open.RefreshAll();
                Isolation.Check(live.Options.Count == 5 && live.Options[4].Value == imported && ReferenceEquals(live.Selected, live.Options[4])
                                && settings.DatedFolderPrefix == imported,
                    $"(8) 開いたまま値が「{imported}」に変わって読み直す: 選べる物 {live.Options.Count} 個 ({Texts(live)})、選ばれている物「{live.Selected?.Value}」(期待 5 つ目の「{imported}」)、設定の値「{settings.DatedFolderPrefix}」(期待 そのまま)");
            }
            finally
            {
                open.Detach();
            }
        }
        finally
        {
            settings.DatedFolderPrefix = was;
        }
    }

    /// <summary>
    /// 直しの 2 回目 G1: 設定画面と同じ束縛のコンボボックス (窓に出さない。フォーカス・ドロップダウンは使わない) を付けたまま、値が選べる物に無い書式に変わって
    /// 読み直す → 選べる物の入れ替えで、束縛が設定の値を上書きしない (保存の頼みも増えない)。
    /// </summary>
    private static void CheckSettingsComboBinding(Rig rig)
    {
        const string imported = "yyyy年MM月dd日_";
        var settings = rig.Main.Settings.List;
        var was = settings.DatedFolderPrefix;
        var saver = rig.Session.Saver;
        settings.DatedFolderPrefix = DatedFolderName.DefaultFormat;
        var vm = rig.SettingsVm();
        var combo = new ComboBox { DisplayMemberPath = nameof(ChoiceOption.Text) };
        try
        {
            var row = vm.Category("外観").Items.OfType<ChoiceItem>().Single(c => c.Label == SettingLabel);
            combo.DataContext = row;
            combo.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(nameof(ChoiceItem.Options)));
            combo.SetBinding(Selector.SelectedItemProperty, new Binding(nameof(ChoiceItem.Selected)) { Mode = BindingMode.TwoWay });
            Ui.Pump();
            // 束縛が効いていること (行の選ばれている物を替えると、コンボボックスが追う)
            row.Selected = row.Options[1];
            Ui.Pump();
            var follows = ReferenceEquals(combo.SelectedItem, row.Options[1]);
            row.Selected = row.Options[0];
            Ui.Pump();
            if (!Isolation.Check(follows && ReferenceEquals(combo.SelectedItem, row.Options[0]),
                    $"(8 G1) 前提: コンボボックスの束縛が効いている (行の 2 つ目を選ぶと追う {follows}、先頭に戻すと追う {ReferenceEquals(combo.SelectedItem, row.Options[0])})"))
            {
                return;
            }
            saver.Flush();
            Ui.WaitUntil(() => !saver.IsPending, 3_000);
            Ui.WaitFor(200);
            var writes = saver.WriteCount;

            settings.DatedFolderPrefix = imported;
            vm.RefreshAll();
            Ui.Pump();
            Ui.WaitFor(200);
            Isolation.Check(settings.DatedFolderPrefix == imported && !saver.IsPending && saver.WriteCount == writes,
                $"(8 G1) 束縛を付けたまま値が「{imported}」に変わって読み直す: 設定の値「{settings.DatedFolderPrefix}」(期待 そのまま)、保存の頼み (待ち {saver.IsPending}、書いた回数 {saver.WriteCount - writes}。期待 なし・0)");
            Isolation.Check(row.Options.Count == 5 && ReferenceEquals(row.Selected, row.Options[4]) && ReferenceEquals(combo.SelectedItem, row.Options[4]),
                $"(8 G1) 選べる物 {row.Options.Count} 個 (期待 5)、行の選ばれている物「{row.Selected?.Value}」、コンボボックスの選ばれている物「{(combo.SelectedItem as ChoiceOption)?.Value}」(期待 どちらも 5 つ目の「{imported}」)");
        }
        finally
        {
            BindingOperations.ClearAllBindings(combo);
            vm.Detach();
            settings.DatedFolderPrefix = was;
        }
    }

    /// <summary>場面の道具: 窓・一覧・差し替え・控え。主張は場面のメソッドが行う (差し替えの中では控えるだけ)。</summary>
    private sealed class Rig
    {
        private readonly SceneContext _context;
        private readonly List<string> _made = new();
        private readonly List<TextBox> _boxes = new();
        private KeyBindingService? _keys;
        private FileListView? _fileList;
        private string? _home;

        public Rig(SceneContext context, Session session, string dir, ShellFileOps ops)
        {
            _context = context;
            Session = session;
            Dir = dir;
            Ops = ops;
        }

        public Session Session { get; }

        public MainViewModel Main => Session.Main;

        public string Dir { get; }

        public ShellFileOps Ops { get; }

        public FileListViewModel List { get; private set; } = null!;

        /// <summary>差し替えが作る名前 (頼まれた名前から決める。既定は頼まれた名前のまま)。</summary>
        public Func<string, string> Answer { get; set; } = n => n;

        public List<string> Requested { get; } = new();

        public List<string> Selects { get; } = new();

        public List<UndoRecord> UndoCalls { get; } = new();

        public IEnumerable<FileItemViewModel> All => List.Items;

        public bool Start()
        {
            var main = Main;
            var pane = main.ActiveGroup!.Panes[0];
            var tab = pane.ActiveTab!;
            List = tab.List!;
            _home = tab.Model.IntendedPath;
            Ops.CreateOverrideForHarness = (parent, name, folder) =>
            {
                Requested.Add(name);
                var path = Path.Combine(parent, Answer(name));
                // 作業フォルダーの中だけに本物を作る (外なら作らずに失敗で返す)
                if (!ConfirmChecks.IsInHarnessWorkFolder(_context, path, out _) || !string.Equals(Path.GetDirectoryName(path), Dir, StringComparison.OrdinalIgnoreCase))
                {
                    return new ShellOpResult(ShellOpOutcome.Failed, null);
                }
                if (!Directory.Exists(path))
                {
                    Directory.CreateDirectory(path);
                    _made.Add(path);
                }
                return new ShellOpResult(ShellOpOutcome.Done, path);
            };
            Ops.UndoForHarness = (what, paths) => Task.FromResult<IReadOnlyList<UndoItem>>(what == "create" ? paths.Select(CreatedItem).ToArray() : Array.Empty<UndoItem>());
            main.Services!.UseFileOpsForHarness(Ops);
            main.Services.UndoService.ExecuteOverride = (record, _) =>
            {
                UndoCalls.Add(record);
                return Task.FromResult(Proceeded());
            };

            // 製品と同じ一覧と「元に戻す」の登録
            var registry = new CommandRegistry();
            TndFinder.App.App.RegisterListCommands(registry);
            TndFinder.App.App.RegisterEditCommands(registry);
            _keys = new KeyBindingService(Keymap.Default, registry);
            _keys.Attach(Session.Window, main);

            _fileList = ListOf(ViewOf(Session.Window, pane)!);
            _fileList.FocusRequestOverride = (_, _) => { };
            _fileList.FocusRenameBoxOverride = _boxes.Add;
            List.ItemsApplied += OnApplied;

            main.Service.Navigate(tab.Model, Dir);
            var settled = Ui.WaitUntil(() => List.IsActive && FileListViewModel.KeyOf(List.Path) == FileListViewModel.KeyOf(Dir)
                                              && List.Status == ListingStatus.Live && List.Items.Count >= 3, 10_000);
            Ui.WaitFor(400);
            return Isolation.Check(settled && List.CanModify, "日付付きの新しいフォルダー: 一覧が作業フォルダーを表示し、変更できる");
        }

        public void Stop()
        {
            if (List is null)
            {
                return;
            }
            Reset();
            List.ItemsApplied -= OnApplied;
            if (_fileList is not null)
            {
                _fileList.FocusRequestOverride = null;
                _fileList.FocusRenameBoxOverride = null;
            }
            Ops.CreateOverrideForHarness = null;
            Ops.UndoForHarness = null;
            Main.Services!.UndoService.ExecuteOverride = null;
            Main.Services.UseFileOpsForHarness(null);
            var tab = Main.ActiveGroup!.Panes[0].ActiveTab!;
            if (_home is not null && !string.Equals(tab.Model.IntendedPath, _home, StringComparison.Ordinal))
            {
                Main.Service.Navigate(tab.Model, _home);
            }
            Ui.WaitUntil(() => Session.VisibleTabsSettled(Main), 10_000);
        }

        public string TodayPrefix() => DatedFolderName.Prefix(Main.Settings.List.DatedFolderPrefix, Today());

        /// <summary>製品と同じ時計の今 (ローカル)。<c>FileListViewModel</c> の日付付きの新しいフォルダーと同じ求め方 (0 時をまたいでも食い違わない)。</summary>
        public DateTime Today() => Main.Services!.Clock.UtcNow.ToLocalTime().DateTime;

        /// <summary>一覧の上で Ctrl+Shift+&lt;key&gt; (既定) を押す。</summary>
        public bool Press(Key key, ModifierKeys modifiers = ModifierKeys.Control | ModifierKeys.Shift) =>
            _keys!.HandleKey(key, modifiers, _fileList!.ListControl, isRepeat: false);

        /// <summary>作成を頼み、名前の編集に入って欄へのフォーカスの頼みが来るまで待つ。来たら 200 ms 待って欄を返す (来なければ null)。</summary>
        public TextBox? AwaitEditing()
        {
            Ui.WaitUntil(() => Requested.Count > 0, 3_000);
            var got = Ui.WaitUntil(() => List.Items.Any(i => i.IsEditing) && _boxes.Count > 0, Wait);
            Ui.WaitFor(200);
            return got ? _boxes[^1] : null;
        }

        /// <summary>出来た名前の行が選ばれ、編集中で、欄の文字と選択が期待どおり。</summary>
        public void CheckEditing(string label, string name, TextBox? box, int start, int length)
        {
            var path = Path.Combine(Dir, name);
            var item = List.Items.FirstOrDefault(i => string.Equals(i.ParsingName, path, StringComparison.OrdinalIgnoreCase));
            var selected = Selects.Any(s => string.Equals(s, path, StringComparison.OrdinalIgnoreCase));
            Isolation.Check(item is { IsEditing: true } && selected,
                $"{label}: 「{name}」の行が選ばれた ({selected}。選ばれた行 {Selects.Count} 回)、編集中 ({item?.IsEditing.ToString() ?? "行が無い"})");
            Isolation.Check(box is not null && box.Text == name && box.SelectionStart == start && box.SelectionLength == length,
                $"{label}: 欄「{box?.Text ?? "(頼みが無い)"}」、SelectionStart {box?.SelectionStart} (期待 {start})、SelectionLength {box?.SelectionLength} (期待 {length})");
        }

        public void CancelEditing()
        {
            foreach (var i in List.Items.Where(i => i.IsEditing).ToList())
            {
                List.CancelRename(i);
            }
            Ui.Pump();
        }

        /// <summary>編集を閉じ、作ったフォルダーを消し、控えを空にして、一覧を読み直す。</summary>
        public void Reset()
        {
            CancelEditing();
            foreach (var p in _made)
            {
                if (ConfirmChecks.IsInHarnessWorkFolder(_context, p, out _) && Directory.Exists(p))
                {
                    Directory.Delete(p);
                }
            }
            var gone = _made.ToList();
            _made.Clear();
            if (gone.Count > 0)
            {
                List.Refresh();
                Ui.WaitUntil(() => List.Status == ListingStatus.Live
                                   && !List.Items.Any(i => gone.Contains(i.ParsingName, StringComparer.OrdinalIgnoreCase)), Wait);
                Ui.WaitFor(400);
            }
            Requested.Clear();
            Selects.Clear();
            _boxes.Clear();
            Answer = n => n;
        }

        public void Shoot(string part) => _context.Shoot(Session.Window, part);

        public SettingsViewModel SettingsVm() =>
            new(Main.Settings, new SettingsApplier(Main.Settings, Main, Session.Window, _context.ThemeService, null), Session.Saver, Main,
                () => Keymap.Default, null, new SettingsActions());

        private void OnApplied(object? sender, ItemsAppliedEventArgs e)
        {
            if (e.Select is { } s)
            {
                Selects.Add(s.ParsingName);
            }
        }

        private static UndoItem CreatedItem(string path) =>
            new(null, path, new UndoStamp(new ItemId(1, 1, DateTimeOffset.UnixEpoch), false, 16, DateTimeOffset.UnixEpoch, null, null)
                with { IsDirectory = true, ChildNames = UndoStamp.EmptyChildNames }, null);

        private static UndoExecution Proceeded() =>
            new(new UndoDecision(UndoOutcome.Proceed, new[] { 0 }, new[] { UndoVerdict.Go }),
                new UndoReport(1, null, 0, new Dictionary<UndoVerdict, int>(), 0, 0, 0, 0, 0, Array.Empty<string>(), Array.Empty<string>(), null, 0));
    }
}
