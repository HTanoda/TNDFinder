using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using TndFinder.App.Controls;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Settings;
using TndFinder.Shell;
using static UiShots.Scenes.GroupViewsChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// top-address-focus (R09 Task 3、設計書 2026-12-03 の 5.2・8 章の 4・5、計画の Review Focus 5): 窓の上のアドレスの行での操作のあとのフォーカス。
/// 自分の窓を開き、設定「ペインごとのアドレス欄も出す」をオンにして走らせる。作業場は確認用のフォルダーの 2×2。
/// 主張: (1) 操作ごとの戻しはアクティブなペインの一覧へ 1 回、(2) 上の行の押下 (戻る・進む・段) は一覧へのフォーカスを積む、(3) 遅れた戻しは相手を確かめる、
/// (4) 上の行の欄へ入れたフォーカスを、あとから一覧へ奪わない、(5) ペインを替えたら一覧へ、(6) 上の行を押してもアクティブなペインは変わらない。
/// 一覧への頼みは、4 つのペインの一覧の差し込み口 (<see cref="FileListView.FocusRequestOverride"/>) で、どのペインに頼んだかを控えるだけ。
/// フォーカスの持ち主は <see cref="KeyBindingService.FocusedElementSource"/> に場面の答えを入れる。本物のフォーカス・メニュー・候補の一覧の Popup は出さない。
/// </summary>
internal sealed class TopAddressFocusScene : IScene
{
    public string Name => "top-address-focus";

    public void Run(SceneContext context)
    {
        using var session = Session.Open(context.Fixture, context.Log, context.Theme, configure: s => s.Features.PaneAddressRows = true);
        if (session is null)
        {
            return;
        }
        // 設定は Session ごと。場面の終わりに戻す物は無い
        var previousFallback = FileListView.HarnessFocusFallback;
        var previousSeam = FocusSeam.Fallback;
        var previousPressed = OverlayHost.MouseButtonsPressedOverride;
        var previousActive = OverlayHost.WindowActiveOverride;
        // 差し込み口を付けていない所へ来た頼みは、ここで受けて捨てる (本物のフォーカスへ落とさない)
        FileListView.HarnessFocusFallback = (_, _, _) => { };
        FocusSeam.Fallback = (_, _) => { };
        OverlayHost.MouseButtonsPressedOverride = () => false;
        OverlayHost.WindowActiveOverride = () => true;
        var rig = new Rig(context, session);
        try
        {
            Isolation.Check(session.Main.Settings.Features.PaneAddressRows && session.Main.ActiveGroup!.Panes.Count == 4,
                $"設定「ペインごとのアドレス欄も出す」をオンにして、2×2 の窓を作った (ペイン {session.Main.ActiveGroup!.Panes.Count})");
            // KeyBindingService をつなぐ前に (つなぐと、ペインの切り替えで一覧への頼みが別に積まれる)
            Step("(1) 操作ごとの戻し", rig.CheckOperations);
            Step("(3) 遅れた戻しの相手", rig.CheckLateReturn);
            rig.AttachKeys();
            Step("(2) 上の行の押下", rig.CheckPress);
            Step("(6) 上の行の押下とアクティブなペイン", rig.CheckPressKeepsPane);
            Step("(4) 入れたフォーカスを奪わない", rig.CheckKeepTopFocus);
            Step("(5) ペインを替えたら一覧へ", rig.CheckPaneChange);
            Step("(8) 同じペインの中でタブが替わったら一覧へ", rig.CheckTabChange);
            Step("(7) アクティブでないペインの中のキー", rig.CheckInactivePaneKeys);
            Isolation.CheckOffScreen(session.Window, "top-address-focus の終わり");
        }
        finally
        {
            rig.Dispose();
            FileListView.HarnessFocusFallback = previousFallback;
            FocusSeam.Fallback = previousSeam;
            OverlayHost.MouseButtonsPressedOverride = previousPressed;
            OverlayHost.WindowActiveOverride = previousActive;
        }
    }

    /// <summary>主張のまとまり 1 つ。例外は、そのまとまりの FAIL にして、次のまとまりへ進む。</summary>
    private static void Step(string label, Action check)
    {
        try
        {
            check();
        }
        catch (Exception ex)
        {
            Isolation.Check(false, $"{label}: 例外 {ex.GetType().Name}: {ex.Message}");
        }
    }

    private sealed class Rig : IDisposable
    {
        private readonly SceneContext _context;
        private readonly Session _session;
        private readonly TndFinder.App.MainWindow _window;
        private readonly MainViewModel _main;
        private readonly GroupViewModel _group;
        private readonly List<FileListView> _lists;
        private readonly BreadcrumbBar _bar;
        private readonly FilterField _filter;
        private readonly FrameworkElement _row;
        private readonly Popup _suggest;
        // 頼みの並び (口の中では控えるだけ。主張は外で): 「list:<ペインの添字>:<種類>」「strip」「top-filter」「top-edit」「edit」
        private readonly List<string> _events = new();
        private KeyBindingService? _keys;
        private IInputElement? _answer;
        private Action<TextBox>? _previousPaletteFocus;

        public Rig(SceneContext context, Session session)
        {
            _context = context;
            _session = session;
            _window = session.Window;
            _main = session.Main;
            _group = _main.ActiveGroup!;
            _lists = _group.Panes.Select(p => ListOf(ViewOf(_window, p)!)).ToList();
            for (var i = 0; i < _lists.Count; i++)
            {
                var index = i;
                _lists[i].FocusRequestOverride = (kind, _) => _events.Add($"list:{index}:{kind}");
            }
            _bar = AddressRows.TopBar(_window);
            _filter = AddressRows.TopFilter(_window);
            _row = AddressRows.TopRow(_window);
            _bar.NewItemFocusOverride = _ => { };
            _filter.FocusBoxOverride = box =>
            {
                _events.Add("top-filter");
                _answer = box;
            };
            FocusSeam.Fallback = (kind, target) =>
            {
                if (kind == "breadcrumb-edit")
                {
                    _events.Add(IsInside(target, _row) ? "top-edit" : "edit");
                    _answer = target;
                }
            };
            // 候補の一覧 (Popup) は画面外の窓でも利用者の画面に出うるので、上の行の Popup の束縛を外して出さない (ViewModel の候補はそのまま動く)。Dispose で結び直す
            _suggest = (Popup)_bar.FindName("SuggestPopup")!;
            BindingOperations.ClearBinding(_suggest, Popup.IsOpenProperty);
            _suggest.IsOpen = false;
        }

        public void Dispose()
        {
            foreach (var list in _lists)
            {
                list.FocusRequestOverride = null;
            }
            _bar.NewItemFocusOverride = null;
            _filter.FocusBoxOverride = null;
            Vm?.CancelEdit();
            Vm?.NewItem.Close();
            Ui.Pump();
            _suggest.ClearValue(Popup.IsOpenProperty);
            _suggest.SetBinding(Popup.IsOpenProperty, new Binding(nameof(BreadcrumbViewModel.IsSuggestionsOpen)) { Mode = BindingMode.OneWay });
            if (_keys is not null)
            {
                _window.Palette.Dismiss();
                _window.PaletteContent.FocusInputOverride = _previousPaletteFocus;
            }
        }

        private BreadcrumbViewModel? Vm => _main.ActivePane?.ActiveTab?.Breadcrumb;

        private int ActiveIndex => _group.Panes.IndexOf(_main.ActivePane!);

        private TextBox EditBox => (TextBox)_bar.FindName("EditBox")!;

        private Button Named(string name) => (Button)_bar.FindName(name)!;

        private static bool IsInside(DependencyObject? element, DependencyObject root)
        {
            for (var d = element; d is not null; d = d is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            {
                if (ReferenceEquals(d, root))
                {
                    return true;
                }
            }
            return false;
        }

        private void Settle()
        {
            Ui.WaitUntil(() => Session.VisibleTabsSettled(_main), 10_000);
            Ui.WaitFor(300);
        }

        /// <summary>操作のあと、積まれた仕事が済むのを待って、その操作の分の頼みだけを返す。</summary>
        private List<string> During(Action act, int wait = 400)
        {
            var mark = _events.Count;
            act();
            Ui.WaitFor(wait);
            return _events.Skip(mark).ToList();
        }

        private static List<string> ListRequests(IEnumerable<string> made) => made.Where(e => e.StartsWith("list:", StringComparison.Ordinal) || e == "strip").ToList();

        private static string Describe(IEnumerable<string> made) => string.Join(", ", made);

        /// <summary>頼みは、アクティブなペイン (<paramref name="index"/>) の一覧だけに 1 回。</summary>
        private static bool OnlyOnce(List<string> made, int index)
        {
            var lists = ListRequests(made);
            return lists.Count == 1 && lists[0].StartsWith($"list:{index}:", StringComparison.Ordinal);
        }

        private void Raise(UIElement target, Key key) => OverlayChecks.RaiseKey(target, _window, Keyboard.PreviewKeyDownEvent, key);

        // ---- 主張 1: 操作ごとの戻し (見張り。Task 2 で通る) ----

        public void CheckOperations()
        {
            var vm = Vm!;
            var tab = _main.ActivePane!.ActiveTab!;
            var index = ActiveIndex;
            var here = tab.IntendedPath!;
            void Expect(string label, List<string> made) =>
                Isolation.Check(OnlyOnce(made, index), $"(1) {label}: 一覧への頼みは、アクティブなペイン {index + 1} の一覧だけに 1 回 ([{Describe(made)}])");

            // 編集して Enter で移動を確定 (今の場所のまま確定する。移動の先を変えない)
            vm.BeginEdit();
            Ui.WaitFor(200);
            Expect("編集して Enter で確定", During(() => Raise(EditBox, Key.Enter)));
            Settle();

            // Esc: 候補が出ているときの 1 回目は 0 回、2 回目で 1 回 (候補は、今の場所の手前までを打って、履歴の候補で出す)
            vm.BeginEdit();
            Ui.WaitFor(200);
            vm.EditText = here[..^1];
            Ui.WaitFor(500);
            var open = vm.IsSuggestionsOpen;
            var first = During(() => Raise(EditBox, Key.Escape));
            var firstClosed = !vm.IsSuggestionsOpen && vm.IsEditing;
            Isolation.Check(open && firstClosed && ListRequests(first).Count == 0,
                $"(1) 候補が出ているときの 1 回目の Esc: 候補だけ閉じ (候補 {open} → {vm.IsSuggestionsOpen}、編集中 {vm.IsEditing})、一覧への頼みは 0 回 ([{Describe(first)}])");
            Expect("2 回目の Esc", During(() => Raise(EditBox, Key.Escape)));

            // 候補を選ぶ (↓ で今の場所の候補へ移して Enter。マウスで選ぶ経路は、候補の一覧の Popup を出さないので通らない)
            vm.BeginEdit();
            Ui.WaitFor(200);
            vm.EditText = here[..^1];
            Ui.WaitFor(500);
            var target = vm.Suggestions.ToList().FindIndex(s => string.Equals(s.TrimEnd('\\'), here.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
            for (var i = 0; target >= 0 && i < vm.Suggestions.Count && vm.SelectedSuggestionIndex != target; i++)
            {
                Raise(EditBox, Key.Down);
            }
            var chosen = target >= 0 && vm.SelectedSuggestionIndex == target;
            var count = vm.Suggestions.Count;
            var made = During(() => Raise(EditBox, Key.Enter));
            Isolation.Check(chosen && OnlyOnce(made, index),
                $"(1) 候補を選んで Enter: 今の場所の候補を選び ({chosen}、候補 {count} 個)、一覧への頼みはアクティブなペイン {index + 1} だけに 1 回 ([{Describe(made)}])");
            Settle();

            // 「+」で作る (作成はシェルに渡さない) と、「+」を Esc でやめる
            CheckNewItem(index, Expect);

            // 絞り込みの欄の Enter・↓・空の欄での Esc
            tab.List!.FilterText = "";
            Ui.Pump();
            foreach (var key in new[] { Key.Enter, Key.Down, Key.Escape })
            {
                Expect($"絞り込みの欄の {key}{(key == Key.Escape ? " (空の欄)" : "")}", During(() => Raise(_filter.Box, key)));
            }
        }

        private void CheckNewItem(int index, Action<string, List<string>> expect)
        {
            var newButton = Named("NewButton");
            var item = Vm!.NewItem;
            using var worker = new ShellStaWorker();
            var creates = new List<string>();
            var ops = new ShellFileOps(IntPtr.Zero, _context.Log, worker)
            {
                // 何も作らない。作れたと答えるだけ
                CreateOverrideForHarness = (dir, name, _) =>
                {
                    creates.Add(name);
                    return new ShellOpResult(ShellOpOutcome.Done, Path.Combine(dir, name));
                },
            };
            try
            {
                _main.Services!.UseFileOpsForHarness(ops);
                newButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Ui.WaitFor(300);
                if (!Isolation.Check(item.IsOpen && CreateIsolated(ops), "(1) 「+」が開き、作成の口は差し替え (シェルに渡らない)、ペインのフォルダーはハーネスの作業フォルダーの下"))
                {
                    return;
                }
                item.Name = $"新規_上の行_{_context.Theme}";
                var made = During(() =>
                {
                    ((Button)_bar.FindName("NewItemOkButton")!).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Ui.WaitUntil(() => !item.IsOpen, 5_000);
                });
                Isolation.Check(creates.Count == 1, $"(1) 「+」で作る: 作成の口が 1 回受けた ({creates.Count}。何も作らない)");
                expect("「+」で作る", made);

                newButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Ui.WaitFor(300);
                var opened = item.IsOpen;
                made = During(() => Raise(_bar.NewItemNameInput, Key.Escape));
                Isolation.Check(opened && !item.IsOpen, $"(1) 「+」を開いて Esc で閉じた ({opened} → {item.IsOpen})");
                expect("「+」を Esc でやめる", made);
            }
            finally
            {
                item.Close();
                _main.Services!.UseFileOpsForHarness(null);
                Ui.WaitFor(200);
            }
        }

        /// <summary>確定を流す前の隔離: 作成の口が差し替えで、アクティブなペインのフォルダーがハーネスの今回の作業フォルダーの下 (OverlayNewItemScene と同じ)。</summary>
        private bool CreateIsolated(ShellFileOps ops)
        {
            var folder = _main.ActivePane?.ActiveTab?.List?.FolderParsingName ?? "";
            var work = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetDirectoryName(_context.Fixture.Root)!));
            var temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            return ReferenceEquals(_main.Services!.FileOps, ops) && ops.CreateOverrideForHarness is not null
                && folder.Length > 0 && Path.GetFullPath(folder).StartsWith(work + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(work).StartsWith("TndFinder-UiShots-", StringComparison.Ordinal)
                && string.Equals(Path.GetDirectoryName(work), temp, StringComparison.OrdinalIgnoreCase);
        }

        // ---- 主張 3: 遅れた戻しの相手 ----

        public void CheckLateReturn()
        {
            var host = OverlayChecks.Host(_window);
            var first = _main.ActivePane!;
            var firstIndex = ActiveIndex;
            var other = _group.Panes.First(p => !ReferenceEquals(p, first));
            try
            {
                Named("NewButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Ui.WaitFor(300);
                var opened = host.IsOpen;
                var made = During(() =>
                {
                    // 利用者の閉じ方 (外側の押下。ボタンは押されていない) で閉じ、積まれた仕事が走る前に、別のペインをアクティブにする
                    host.PressOutside();
                    other.ActivateCommand.Execute(null);
                });
                var old = made.Count(e => e.StartsWith($"list:{firstIndex}:", StringComparison.Ordinal));
                Isolation.Check(opened && !host.IsOpen && ReferenceEquals(_main.ActivePane, other) && old == 0,
                    $"(3) 上の行の「+」を外側の押下で閉じ、戻しが走る前に別のペインをアクティブにした: 閉じた時のペイン {firstIndex + 1} の一覧への頼み {old} 回 (期待 0。頼み [{Describe(made)}])");
            }
            finally
            {
                Vm?.NewItem.Close();
                first.ActivateCommand.Execute(null);
                Settle();
            }
        }

        // ---- KeyBindingService をつなぐ ----

        public void AttachKeys()
        {
            _keys = new KeyBindingService(Keymap.Default, _main.Commands);
            // 起動の直後の形 (0.8.5 の Y01): つないだ時、キーボードのフォーカスは窓そのものに在る。アクティブなペインの一覧が 1 回受ける
            var mark = _events.Count;
            var active = ActiveIndex;
            _answer = _window;
            _keys.FocusedElementSource = () => _answer;
            _keys.Attach(_window, _main);
            _keys.TopAddressRow = _row;
            Ui.WaitFor(400);
            var atAttach = _events.Skip(mark).ToList();
            Isolation.Check(OnlyOnce(atAttach, active), $"(9) つないだ直後 (起動の直後の形): アクティブなペイン {active + 1} の一覧が 1 回受けた ([{Describe(atAttach)}])");
            _answer = null;
            TndFinder.App.App.RegisterPaletteCommands(_main.Commands, _window.ShowPalette);
            // Ctrl+1〜4 (製品の App と同じ中身。OverlayCommandsScene の型紙)
            for (var n = 1; n <= 4; n++)
            {
                var number = n;
                _main.Commands.Register(CommandIds.Pane(number), c => c.Main.ActivatePaneNumber(number));
            }
            _window.Palette.UseCommands(_main.Commands, () => _keys.Keymap);
            _previousPaletteFocus = _window.PaletteContent.FocusInputOverride;
            _window.PaletteContent.FocusInputOverride = _ => { };
            Settle();
        }

        // ---- 主張 2: 戻る・進む・段の押下 ----

        public void CheckPress()
        {
            var keys = _keys!;
            var index = ActiveIndex;
            var tree = (FrameworkElement)_window.FindName("FolderTreeView")!;
            var crumb = Descendants<Button>((FrameworkElement)_bar.FindName("CrumbItems")!).FirstOrDefault();
            Isolation.Check(crumb is not null, "(2) 上の行のパンくずの段のボタンが見つかる");
            foreach (var (label, source) in new (string, DependencyObject?)[] { ("戻る", Named("BackButton")), ("進む", Named("ForwardButton")), ("段", crumb) })
            {
                _answer = tree;
                var pending = false;
                var made = During(() =>
                {
                    keys.PreviewMouseDownCore(MouseButton.Left, source);
                    pending = keys.HasPendingFocusRequest;
                });
                Isolation.Check(pending && OnlyOnce(made, index),
                    $"(2) フォーカスがツリーのとき、上の行の{label}を押した: 一覧へのフォーカスを積み ({pending})、アクティブなペイン {index + 1} の一覧が 1 回受けた ([{Describe(made)}])");
            }
            _answer = _filter.Box;
            var inBox = During(() => keys.PreviewMouseDownCore(MouseButton.Left, Named("BackButton")));
            Isolation.Check(ListRequests(inBox).Count == 0,
                $"(2) フォーカスが上の行の絞り込みの欄のとき、上の行の戻るを押した: 一覧への頼みは 0 回 (欄に残る。頼み [{Describe(inBox)}])");
        }

        // ---- 主張 6: 上の行を押しても、アクティブなペインは変わらない (見張り) ----

        public void CheckPressKeepsPane()
        {
            var other = _group.Panes[1];
            other.ActivateCommand.Execute(null);
            Settle();
            var before = _main.ActivePane;
            _answer = _filter.Box;
            foreach (var source in new DependencyObject[] { Named("BackButton"), _filter.Box, (FrameworkElement)_bar.FindName("AddressArea")! })
            {
                _keys!.PreviewMouseDownCore(MouseButton.Left, source);
                Ui.WaitFor(200);
                Isolation.Check(ReferenceEquals(_main.ActivePane, before),
                    $"(6) 上の行 ({source.GetType().Name}) を押す前後で、アクティブなペインが同じ (ペイン {_group.Panes.IndexOf(before!) + 1} → {ActiveIndex + 1})");
            }
            _group.Panes[0].ActivateCommand.Execute(null);
            Settle();
        }

        // ---- 主張 4: 上の行の欄へ入れたフォーカスを、あとから一覧へ奪わない ----

        public void CheckKeepTopFocus()
        {
            var keys = _keys!;
            var pane = _main.ActivePane!;
            var strip = PaneChecks.StripOf(ViewOf(_window, pane)!);
            var host = OverlayChecks.Host(_window);
            strip.OverflowListControl.FocusBoxOverride = _ => { };
            strip.FocusListRequestOverride = () => _events.Add("strip");
            try
            {
                foreach (var (label, key, modifiers, last) in new[] { ("Ctrl+E", Key.E, ModifierKeys.Control, "top-filter"), ("Alt+D", Key.D, ModifierKeys.Alt, "top-edit") })
                {
                    pane.TabList.ToggleCommand.Execute(null);
                    Ui.WaitFor(300);
                    var opened = host.IsShowing(strip.OverflowListControl);
                    var input = strip.OverflowListControl.FilterInput;
                    _answer = input;
                    var handled = false;
                    var made = During(() => handled = keys.HandleKey(key, modifiers, input, false), 500);
                    var lists = ListRequests(made);
                    // Alt+D: 編集の欄へのフォーカスは Input の優先度で後から入る (BreadcrumbBar.OnEditStarted)。KeyBindingService の積んだ仕事 (Loaded) が先に走り、
                    // その時はまだ欄にフォーカスが無いので、一覧への頼みが 1 回、欄より前に出る (直す前と同じ。ペインの行の Alt+D も同じ順)。
                    // 奪わないことは「最後の相手が欄」で見る。brief は 0 回と書いた: 報告で裁定を仰ぐ (期待の 0 は Ctrl+E で見る)
                    var allowed = key == Key.E ? 0 : 1;
                    Isolation.Check(opened && handled && !pane.TabList.IsOpen && lists.Count <= allowed && made.LastOrDefault() == last,
                        $"(4) 「他 N ▾」の一覧を開いたまま {label}: 一覧は閉じ ({opened} → {pane.TabList.IsOpen})、積まれた仕事が全部済んだあと、最後の相手は {last}、一覧への頼み {lists.Count} 回 (期待 {allowed} 回以下) ([{Describe(made)}])");
                    Vm?.CancelEdit();
                    Ui.Pump();
                }
            }
            finally
            {
                strip.OverflowListControl.FocusBoxOverride = null;
                strip.FocusListRequestOverride = null;
                pane.TabList.Dismiss();
                Vm?.CancelEdit();
                Ui.WaitFor(200);
            }

            // 検索の窓から list.filter・nav.editAddress を実行 (PaletteScene の型紙。検索の窓の入力欄へのフォーカスは差し込み口で捨てる)
            var palette = _window.Palette;
            var view = _window.PaletteContent;
            foreach (var (id, last) in new[] { (CommandIds.ListFilter, "top-filter"), (CommandIds.NavEditAddress, "top-edit") })
            {
                try
                {
                    _answer = ListOf(ViewOf(_window, _main.ActivePane!)!).ListControl;
                    keys.HandleKey(Key.P, ModifierKeys.Control | ModifierKeys.Shift, (IInputElement)_answer, false);
                    Ui.WaitFor(300);
                    view.Input.Text = ">" + id;
                    Ui.WaitFor(200);
                    var row = palette.Rows.FirstOrDefault(r => r.CommandId == id);
                    if (!Isolation.Check(host.IsShowing(view) && row is { CanRun: true }, $"(4) 検索の窓に {id} の実行できる行が在る"))
                    {
                        continue;
                    }
                    var rows = palette.Rows.ToList();
                    palette.MoveCursor(rows.IndexOf(row!) - (palette.Cursor is { } c ? rows.IndexOf(c) : 0));
                    var made = During(() => view.HandleKey(Key.Enter, ModifierKeys.None), 500);
                    Isolation.Check(!host.IsOpen && made.LastOrDefault() == last,
                        $"(4) 検索の窓から {id}: 積まれた仕事が全部済んだあと、最後の相手は {last} ([{Describe(made)}])");
                }
                finally
                {
                    palette.Dismiss();
                    host.Close(view);
                    Vm?.CancelEdit();
                    Ui.WaitFor(200);
                }
            }
        }

        // ---- 主張 5: ペインを替えたら一覧へ (Review Focus 5) ----

        public void CheckPaneChange()
        {
            var keys = _keys!;
            _group.Panes[0].ActivateCommand.Execute(null);
            Settle();
            try
            {
                _answer = _filter.Box;
                var made = During(() => _group.Panes[2].ActivateCommand.Execute(null));
                Isolation.Check(ActiveIndex == 2 && OnlyOnce(made, 2),
                    $"(5) フォーカスが上の行の絞り込みの欄のまま、ペイン 3 をアクティブにした (ActivateCommand): ペイン 3 の一覧が 1 回受けた ([{Describe(made)}])");
                foreach (var (number, changes) in new[] { (2, true), (2, false), (1, true), (1, false) })
                {
                    _answer = _filter.Box;
                    var from = ActiveIndex + 1;
                    made = During(() => keys.HandleKey(Key.D0 + number, ModifierKeys.Control, _filter.Box, false));
                    var ok = ActiveIndex == number - 1 && (changes ? OnlyOnce(made, number - 1) : ListRequests(made).Count == 0);
                    Isolation.Check(ok,
                        $"(5) フォーカスが上の行の絞り込みの欄のまま、ペイン {from} で Ctrl+{number}: アクティブなペイン {ActiveIndex + 1}、一覧への頼み {(changes ? $"ペイン {number} に 1 回" : "0 回")} (頼み [{Describe(made)}])");
                }
            }
            finally
            {
                _group.Panes[0].ActivateCommand.Execute(null);
                Settle();
            }
        }

        // ---- 主張 8: 同じペインの中でタブが替わったら一覧へ (0.8.5 の Y01) ----

        /// <summary>
        /// アクティブなペインは同じまま、アクティブなタブが替わる (新しいタブが開いた・タブを閉じて隣へ移った)。一覧の中身が差し替わり、フォーカスのあった行は消えて、
        /// キーボードのフォーカスは窓へ落ちる (場面では、読み口の答えを窓にする)。そのペインの一覧が 1 回受ける。フォーカスがペインの中に残っているなら、頼まない。
        /// </summary>
        public void CheckTabChange()
        {
            ActivateFirst();
            var pane = _group.Panes[0];
            var original = pane.ActiveTab!;
            var count = pane.Tabs.Count;
            try
            {
                _answer = _window;
                var made = During(pane.NewTab, 600);
                var opened = pane.ActiveTab;
                Isolation.Check(!ReferenceEquals(opened, original) && ActiveIndex == 0 && OnlyOnce(made, 0),
                    $"(8) フォーカスが窓に落ちた形で、ペイン 1 に新しいタブが開いた: ペイン 1 の一覧が 1 回受けた ([{Describe(made)}])");
                _answer = _window;
                made = During(() => pane.CloseTab(pane.ActiveTab), 600);
                Isolation.Check(pane.Tabs.Count == count && !ReferenceEquals(pane.ActiveTab, opened) && OnlyOnce(made, 0),
                    $"(8) フォーカスが窓に落ちた形で、タブを閉じて隣のタブへ移った: ペイン 1 の一覧が 1 回受けた ([{Describe(made)}])");
                // 本物の形 (2 回目の直し): タブが替わった直後は、消えた行にフォーカスがまだ残って見え、WPF の見直し (Input の優先度) のあとで窓へ落ちる。
                // 読み口の答えを、Input の優先度の仕事で「ペインの中」から「窓」へ替える
                _answer = _lists[0];
                made = During(() =>
                {
                    pane.NewTab();
                    _window.Dispatcher.InvokeAsync(() => _answer = _window, System.Windows.Threading.DispatcherPriority.Input);
                }, 600);
                var late = OnlyOnce(made, 0);
                _answer = _window;
                During(() => pane.CloseTab(pane.ActiveTab), 600);
                Isolation.Check(late && pane.Tabs.Count == count,
                    $"(8) フォーカスが、配置のあとの見直しで窓へ落ちる形で、ペイン 1 に新しいタブが開いた: ペイン 1 の一覧が 1 回受けた ([{Describe(made)}])");
                // フォーカスがツリーに在る (ツリーから、ピン留めしたタブの代わりに新しいタブで開いた形): ツリーから奪わない
                _answer = (FrameworkElement)_window.FindName("FolderTreeView")!;
                made = During(pane.NewTab, 600);
                var keptTree = ListRequests(made).Count == 0;
                made = During(() => pane.CloseTab(pane.ActiveTab), 600);
                Isolation.Check(keptTree && ListRequests(made).Count == 0 && pane.Tabs.Count == count,
                    $"(8) フォーカスがツリーに在るなら、タブが替わっても頼まない (開いた時 {keptTree}、閉じた時 [{Describe(made)}])");
                _answer = _lists[0];
                made = During(pane.NewTab, 600);
                var none = ListRequests(made).Count == 0;
                made = During(() => pane.CloseTab(pane.ActiveTab), 600);
                Isolation.Check(none && ListRequests(made).Count == 0 && pane.Tabs.Count == count,
                    $"(8) フォーカスがペイン 1 の中に残っているなら、タブが替わっても頼まない (開いた時 {none}、閉じた時 [{Describe(made)}])");
                // 安全網 (Y01 の 3 回目): 矢印キーの時にフォーカスが窓に落ちていたら、その場で一覧へ。ペインの中・修飾つき・矢印でないキーでは頼まない
                var rescued = false;
                made = During(() => rescued = _keys!.RescueNavigationKey(Key.Down, ModifierKeys.None), 300);
                var inPane = _keys!.RescueNavigationKey(Key.Down, ModifierKeys.None);
                _answer = _window;
                made = During(() => rescued = _keys.RescueNavigationKey(Key.Down, ModifierKeys.None), 300);
                var others = _keys.RescueNavigationKey(Key.Down, ModifierKeys.Shift) || _keys.RescueNavigationKey(Key.A, ModifierKeys.None);
                Isolation.Check(!inPane && rescued && ListRequests(made).Count == 1 && !others,
                    $"(8) 矢印キーの時にフォーカスが窓に在れば、その場で一覧へ 1 回 (ペインの中 {inPane} (期待 False)、窓 {rescued}、頼み [{Describe(made)}]、Shift+↓・A {others} (期待 False))");
            }
            finally
            {
                _answer = null;
                while (pane.Tabs.Count > count)
                {
                    pane.CloseTab(pane.Tabs[^1]);
                }
                pane.ActivateTab(original);
                Settle();
            }
        }

        // ---- 主張 7: アクティブでないペインの中のキー (Task 7b の直し 1・2) ----

        /// <summary>ペイン A (1 つ目) をアクティブにして、落ち着くのを待つ。</summary>
        private void ActivateFirst()
        {
            _group.Panes[0].ActivateCommand.Execute(null);
            Settle();
        }

        public void CheckInactivePaneKeys()
        {
            var keys = _keys!;
            var a = _group.Panes[0];
            var b = _group.Panes[1];
            var bList = _lists[1].ListControl;
            try
            {
                CheckSpaceActivates(keys, b, bList);
                CheckHistoryFromBand(keys, b);
                foreach (var on in new[] { true, false })
                {
                    AddressRows.SetPaneRows(_main, _window, on);
                    Ui.WaitFor(300);
                    CheckChordsActivate(keys, a, b, bList, on);
                }
                AddressRows.SetPaneRows(_main, _window, true);
                Ui.WaitFor(300);
                CheckMouseFilter(keys, b, bList);
                CheckInactiveWatch(keys, a, b, bList);
            }
            finally
            {
                AddressRows.SetPaneRows(_main, _window, true);
                keys.Reload(Keymap.Default);
                _bar.MenuOpenOverride = null;
                b.ActiveTab?.Breadcrumb.CancelEdit();
                ActivateFirst();
            }
        }

        /// <summary>(7-1) B の一覧で Space: B がアクティブになり、上の行は B のタブ。WPF へ通し、一覧へは頼まない (フォーカスはもう B の中)。</summary>
        private void CheckSpaceActivates(KeyBindingService keys, PaneViewModel b, UIElement bList)
        {
            ActivateFirst();
            _answer = bList;
            var handled = true;
            var made = During(() => handled = keys.HandleKey(Key.Space, ModifierKeys.None, bList, false), 500);
            var bound = ReferenceEquals(_bar.DataContext, b.ActiveTab?.Breadcrumb);
            Isolation.Check(!handled && ReferenceEquals(_main.ActivePane, b) && bound && ListRequests(made).Count == 0,
                $"(7-1) アクティブでないペイン 2 の一覧で Space: 戻り値 {handled} (期待 False)、アクティブなペイン {ActiveIndex + 1} (期待 2)、上の行はペイン 2 のタブ ({bound})、一覧への頼み {ListRequests(made).Count} 回 (期待 0。頼み [{Describe(made)}])");
        }

        /// <summary>(7-2) B の不在の帯の「履歴から選ぶ」に Space → 一覧の ChooseFromHistory: 上の行に、B のタブの履歴のメニュー (差し込み口で受ける)。</summary>
        private void CheckHistoryFromBand(KeyBindingService keys, PaneViewModel b)
        {
            ActivateFirst();
            var tab = b.ActiveTab!;
            var home = tab.Model.IntendedPath!;
            var missing = Path.Combine(_context.Fixture.Root, "存在しない_7b");
            var opened = new List<ContextMenu>();
            _bar.MenuOpenOverride = (_, menu) => opened.Add(menu);
            try
            {
                if (!Isolation.Check(!Directory.Exists(missing) && !File.Exists(missing), "(7-2) 不在の帯の行き先は、作業フォルダーの下の、無い名前"))
                {
                    return;
                }
                _main.Service.Navigate(tab.Model, missing);
                var band = Ui.WaitUntil(() => tab.List is { ShowNotFoundActions: true }, 10_000);
                Ui.WaitFor(200);
                var button = band ? _lists[1].FindName("HistoryButton") as Button : null;
                Isolation.Check(band && button is { IsVisible: true }, $"(7-2) ペイン 2 のタブに不在の帯が出て、「履歴から選ぶ」が見える (帯 {band}、ボタン {button?.IsVisible})");
                IInputElement focus = button is { IsVisible: true } ? button : _lists[1].ListControl;
                _answer = focus;
                var handled = keys.HandleKey(Key.Space, ModifierKeys.None, focus, false);
                Ui.WaitFor(300);
                tab.List!.ChooseFromHistory();
                Ui.Pump();
                var paths = opened.LastOrDefault()?.Items.OfType<MenuItem>().Select(i => i.ToolTip as string).ToList() ?? new List<string?>();
                var ofB = paths.Contains(missing) && paths.Contains(home);
                Isolation.Check(!handled && ReferenceEquals(_main.ActivePane, b) && opened.Count == 1 && _bar.OpenHistoryMenu is not null && ofB,
                    $"(7-2) ペイン 2 の「履歴から選ぶ」で Space → ChooseFromHistory: アクティブなペイン {ActiveIndex + 1} (期待 2)、上の行が開いたメニュー {opened.Count} 個 (期待 1)、行はペイン 2 のタブの履歴 ({ofB}、{paths.Count} 行)");
            }
            finally
            {
                _bar.MenuOpenOverride = null;
                if (!string.Equals(tab.Model.IntendedPath, home, StringComparison.OrdinalIgnoreCase))
                {
                    _main.Service.Navigate(tab.Model, home);
                }
                Settle();
            }
        }

        /// <summary>(7-3) Alt+D・(7-4) Ctrl+E を B の一覧で: B がアクティブになり、上の行で編集に入る・上の行の欄へ頼む。積まれた仕事のあと、一覧へは頼まない (Ctrl+E)。</summary>
        private void CheckChordsActivate(KeyBindingService keys, PaneViewModel a, PaneViewModel b, UIElement bList, bool on)
        {
            var setting = on ? "設定オン" : "設定オフ";
            ActivateFirst();
            var aTab = a.ActiveTab!;
            var bTab = b.ActiveTab!;
            _answer = bList;
            var handled = false;
            var made = During(() => handled = keys.HandleKey(Key.D, ModifierKeys.Alt, bList, false), 500);
            var edits = made.Where(e => e is "top-edit" or "edit").ToList();
            Isolation.Check(handled && ReferenceEquals(_main.ActivePane, b) && bTab.Breadcrumb.IsEditing && edits.Count == 1 && edits[0] == "top-edit" && !aTab.Breadcrumb.IsEditing,
                $"(7-3) {setting}: ペイン 2 の一覧で Alt+D: アクティブなペイン {ActiveIndex + 1} (期待 2)、ペイン 2 のタブの上の行の ViewModel が編集中 ({bTab.Breadcrumb.IsEditing})、" +
                $"編集の欄への頼み {edits.Count} 回 (期待 1、上の行の中 {edits.FirstOrDefault() == "top-edit"})、ペイン 1 のタブは編集中でない ({!aTab.Breadcrumb.IsEditing}) ([{Describe(made)}])");
            bTab.Breadcrumb.CancelEdit();
            Ui.Pump();

            ActivateFirst();
            _answer = bList;
            made = During(() => handled = keys.HandleKey(Key.E, ModifierKeys.Control, bList, false), 500);
            var filters = made.Count(e => e == "top-filter");
            var boundList = ReferenceEquals(_filter.DataContext, bTab.List);
            Isolation.Check(handled && ReferenceEquals(_main.ActivePane, b) && filters == 1 && boundList && ListRequests(made).Count == 0,
                $"(7-4) {setting}: ペイン 2 の一覧で Ctrl+E: アクティブなペイン {ActiveIndex + 1} (期待 2)、上の行の欄への頼み {filters} 回 (期待 1。欄はペイン 2 の一覧 {boundList})、" +
                $"積まれた仕事のあと、一覧への頼み {ListRequests(made).Count} 回 (期待 0) ([{Describe(made)}])");
        }

        /// <summary>(7-6) マウスの形: X ボタン 1 を絞り込みに割り当て、アクティブでない B の上で押す (HandleMouse を直に呼ぶ)。</summary>
        private void CheckMouseFilter(KeyBindingService keys, PaneViewModel b, UIElement bList)
        {
            keys.Reload(Keymap.Default.Merge(new Keymap(new Dictionary<string, IReadOnlyList<string>> { [CommandIds.ListFilter] = new[] { "XButton1" } })));
            try
            {
                ActivateFirst();
                _answer = bList;
                var handled = false;
                var made = During(() => handled = keys.HandleMouse(MouseButton.XButton1, ModifierKeys.None, bList), 500);
                var filters = made.Count(e => e == "top-filter");
                Isolation.Check(handled && ReferenceEquals(_main.ActivePane, b) && filters == 1 && ListRequests(made).Count == 0,
                    $"(7-6) X ボタン 1 = 絞り込みを、アクティブでないペイン 2 の上で: アクティブなペイン {ActiveIndex + 1} (期待 2)、上の行の欄への頼み {filters} 回 (期待 1)、" +
                    $"積まれた仕事のあと、一覧への頼み {ListRequests(made).Count} 回 (期待 0) ([{Describe(made)}])");
            }
            finally
            {
                keys.Reload(Keymap.Default);
            }
        }

        /// <summary>(7-5) 見張り: 修飾キーだけ・Tab ではアクティブにしない。アクティブなペインの中・ツリー・上の行のキーでは、何も変わらない。</summary>
        private void CheckInactiveWatch(KeyBindingService keys, PaneViewModel a, PaneViewModel b, UIElement bList)
        {
            var tree = (UIElement)_window.FindName("FolderTreeView")!;
            var aList = _lists[0].ListControl;
            foreach (var (label, key, modifiers, focus) in new (string, Key, ModifierKeys, UIElement)[]
            {
                ("ペイン 2 の一覧で Ctrl だけ", Key.LeftCtrl, ModifierKeys.Control, bList),
                ("ペイン 2 の一覧で Tab", Key.Tab, ModifierKeys.None, bList),
                ("ペイン 1 (アクティブ) の一覧で Space", Key.Space, ModifierKeys.None, aList),
                ("ツリーで Space", Key.Space, ModifierKeys.None, tree),
                ("上の行の絞り込みの欄で Space", Key.Space, ModifierKeys.None, _filter.Box),
            })
            {
                ActivateFirst();
                _answer = focus;
                var made = During(() => keys.HandleKey(key, modifiers, focus, false));
                Isolation.Check(ReferenceEquals(_main.ActivePane, a) && ListRequests(made).Count == 0,
                    $"(7-5) {label}: アクティブなペインは 1 のまま ({ActiveIndex + 1})、一覧への頼み {ListRequests(made).Count} 回 (期待 0) ([{Describe(made)}])");
            }

            // アクティブでない B の一覧から、ほかのペインへ移るキー (ペイン 3。割当は今のキーの表から引く): 行き先のペインがアクティブになり、
            // 積まれた仕事のあと、一覧への頼みは行き先の一覧に 1 回だけ (先に B をアクティブにしても、B の一覧へは頼まない)
            var gesture = keys.Keymap.FirstGesture(CommandIds.Pane(3));
            var target = _group.Panes[2];
            ActivateFirst();
            _answer = bList;
            var chord = During(() => keys.HandleKey(Key.D3, ModifierKeys.Control, bList, false), 500);
            var toB = chord.Count(e => e.StartsWith("list:1:", StringComparison.Ordinal));
            Isolation.Check(gesture == "Ctrl+D3" && ReferenceEquals(_main.ActivePane, target) && OnlyOnce(chord, 2) && toB == 0,
                $"(7-5) ペイン 2 の一覧で Ctrl+3 (割当 {gesture}): アクティブなペイン {ActiveIndex + 1} (期待 3)、一覧への頼みはペイン 3 に 1 回だけ ({OnlyOnce(chord, 2)})、" +
                $"ペイン 2 の一覧へ {toB} 回 (期待 0) ([{Describe(chord)}])");
        }
    }
}
