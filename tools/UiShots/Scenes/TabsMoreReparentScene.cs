using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using TndFinder.App.Controls;

namespace UiShots.Scenes;

/// <summary>
/// tabs-more-reparent (0.4.2、職場 PC の「予期しない例外」): 「他 N ▾」(<see cref="TabStrip.MoreButton"/>) を持つタブバーで、タブを並べるパネルが作り直される操作をする。
/// 操作ごとにディスパッチャーを流し、(i) 未処理の例外 0 件、(ii) ボタンの見た目の親が今のパネル、(iii) 今のパネルの MoreButton がそのボタン、を主張する。
/// 窓・フォーカス・入力・クリップボード・本物の Popup には触れない。
/// </summary>
internal sealed class TabsMoreReparentScene : IScene
{
    public string Name => "tabs-more-reparent";

    public void Run(SceneContext context)
    {
        var unhandled = new List<string>();
        void OnUnhandled(object? s, DispatcherUnhandledExceptionEventArgs e)
        {
            unhandled.Add(e.Exception.GetType().Name + ": " + e.Exception.Message.Split('\n')[0]);
            e.Handled = true;
        }
        var dispatcher = Dispatcher.CurrentDispatcher;
        dispatcher.UnhandledException += OnUnhandled;
        try
        {
            using var setup = new TabsOverflowSetup(context);
            setup.SetMaxRows(1);
            var strip = setup.Strip;
            Isolation.Check(strip.RowPanel is { IsMoreShown: true }, $"準備: 「他 N ▾」が出ている (隠れた {strip.RowPanel?.HiddenCount})");
            var hidden0 = strip.RowPanel?.HiddenCount ?? -1;

            void Step(string label, Action act)
            {
                var before = unhandled.Count;
                act();
                Ui.WaitFor(300);
                Ui.Pump();
                var panel = VisualTreeUtil.FindDescendant<TabRowPanel>(strip.TabsHost);
                var parent = VisualTreeHelper.GetParent(strip.MoreButton);
                Isolation.Check(unhandled.Count == before,
                    $"{label}: 未処理の例外 0 件 ({unhandled.Count - before} 件{(unhandled.Count > before ? "、" + unhandled[before] : "")})");
                Isolation.Check(panel is not null && ReferenceEquals(parent, panel) && ReferenceEquals(panel.MoreButton, strip.MoreButton) && panel.IsMoreShown,
                    $"{label}: ボタンの見た目の親が今のパネル (親 {parent?.GetType().Name}#{parent?.GetHashCode()}、パネル #{panel?.GetHashCode()}、" +
                    $"パネルの MoreButton がボタン {ReferenceEquals(panel?.MoreButton, strip.MoreButton)}、「他 N ▾」を配置 {panel?.IsMoreShown})");
                // タブバーの控え (RowPanel) も今のパネルを指す (古いパネルの控えのままだと、ホバーの取り直しと設定の反映が木の外のパネルに行く)
                var row = strip.RowPanel;
                Isolation.Check(ReferenceEquals(row, panel) && panel?.HiddenCount == hidden0,
                    $"{label}: タブバーの RowPanel が今のパネル (RowPanel #{row?.GetHashCode()}、今のパネル #{panel?.GetHashCode()})、隠れた数は前と同じ ({panel?.HiddenCount} / {hidden0})");
            }

            {
                var p = strip.RowPanel!;
                var src = DependencyPropertyHelper.GetValueSource(p, TabRowPanel.MoreButtonProperty);
                Console.WriteLine($"  info 調べ: パネルの MoreButton の出どころ {src.BaseValueSource} (式 {src.IsExpression})");
            }
            var theme = context.ThemeService!;
            var original = context.Theme;
            Step("テーマをもう片方へ", () => theme.Apply(original == "dark" ? "Light" : "Dark"));
            Step("テーマを元へ", () => theme.Apply(original));
            var panelTemplate = strip.TabsHost.ItemsPanel;
            Step("ItemsPanel を別の物にして、流さずに元へ", () =>
            {
                strip.TabsHost.ItemsPanel = Plain();
                strip.TabsHost.ItemsPanel = panelTemplate;
            });
            Step("ItemsPanel を別の物にして、流してから元へ", () =>
            {
                strip.TabsHost.ItemsPanel = Plain();
                Ui.WaitFor(200);
                strip.TabsHost.ItemsPanel = panelTemplate;
            });
            Step("ItemsPanel を同じ中身の新しい物へ", () => strip.TabsHost.ItemsPanel = Copy());
            Console.WriteLine($"  info 調べ: TabsHost の Template の出どころ {DependencyPropertyHelper.GetValueSource(strip.TabsHost, System.Windows.Controls.Control.TemplateProperty).BaseValueSource}");
            Step("TabsHost の Template を新しい物へ", () => strip.TabsHost.Template = HostTemplate());
            {
                // 張り直したあと、設定の反映 (ApplyTabSettings → RowPanel?.InvalidateMeasure) を通す: 行の上限を 2 にすると、今のパネルの隠れた数が減る。
                // 見張り: MaxRows はパネルが結びで受けるので、控えが古いパネルのままでも今のパネルは測り直される (直す前から通る)
                setup.SetMaxRows(2);
                Ui.Pump();
                var now = VisualTreeUtil.FindDescendant<TabRowPanel>(strip.TabsHost);
                Isolation.Check(now is not null && ReferenceEquals(strip.RowPanel, now) && now.HiddenCount < hidden0 && now.IsMoreShown,
                    $"張り直したあと行の上限を 2 に: 今のパネルが測り直され、隠れた数が減る ({now?.HiddenCount} < {hidden0})、RowPanel が今のパネル {ReferenceEquals(strip.RowPanel, now)}");
                setup.SetMaxRows(1);
                Ui.Pump();
            }

            var main = context.Main;
            Console.WriteLine($"  info 親タブ {main.Groups.Count} 個");
            var home = main.ActiveGroup!;
            void SwitchTo(TndFinder.App.ViewModels.GroupViewModel g)
            {
                g.ActivateCommand.Execute(null);
                Ui.WaitUntil(() => ReferenceEquals(main.ActiveGroup, g) && Session.VisibleTabsSettled(main), 10_000);
                Ui.WaitFor(300);
            }
            if (main.Groups.Count >= 2)
            {
                var other = main.Groups.First(g => !ReferenceEquals(g, home));
                Step("隠れている間に ItemsPanel を差し替えて戻る", () =>
                {
                    SwitchTo(other);
                    Console.WriteLine($"  info 隠れている間: タブバーの IsVisible {strip.IsVisible}、木の中 {PresentationSource.FromVisual(strip) is not null}");
                    strip.TabsHost.ItemsPanel = Copy();
                    Ui.WaitFor(300);
                    SwitchTo(home);
                });
                Step("隠れている間に TabsHost の Template を差し替えて戻る", () =>
                {
                    SwitchTo(other);
                    strip.TabsHost.Template = HostTemplate();
                    Ui.WaitFor(300);
                    SwitchTo(home);
                });
                Step("隠れている間にテーマを切り替えて戻る", () =>
                {
                    SwitchTo(other);
                    theme.Apply(original == "dark" ? "Light" : "Dark");
                    Ui.WaitFor(300);
                    theme.Apply(original);
                    Ui.WaitFor(300);
                    SwitchTo(home);
                });
            }
        }
        finally
        {
            dispatcher.UnhandledException -= OnUnhandled;
        }
    }

    private const string Ns = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:c=\"clr-namespace:TndFinder.App.Controls;assembly=TndFinder\"";

    private static System.Windows.Controls.ItemsPanelTemplate Plain() =>
        (System.Windows.Controls.ItemsPanelTemplate)System.Windows.Markup.XamlReader.Parse($"<ItemsPanelTemplate {Ns}><StackPanel /></ItemsPanelTemplate>");

    private static System.Windows.Controls.ControlTemplate HostTemplate() =>
        (System.Windows.Controls.ControlTemplate)System.Windows.Markup.XamlReader.Parse(
            $"<ControlTemplate {Ns} TargetType=\"ItemsControl\"><Border Background=\"{{TemplateBinding Background}}\"><ItemsPresenter /></Border></ControlTemplate>");

    // TabStrip.xaml の ItemsPanelTemplate と同じ結び (MoreButton を含む)
    private static System.Windows.Controls.ItemsPanelTemplate Copy() =>
        (System.Windows.Controls.ItemsPanelTemplate)System.Windows.Markup.XamlReader.Parse(
            $"<ItemsPanelTemplate {Ns}><c:TabRowPanel Orientation=\"Horizontal\" SeparatorInset=\"0,7,0,7\" ActiveItem=\"{{Binding ActiveTab}}\"" +
            " ItemGap=\"{Binding TabGap, RelativeSource={RelativeSource AncestorType=c:TabStrip}}\"" +
            " SeparatorBrush=\"{Binding TabSeparatorBrush, RelativeSource={RelativeSource AncestorType=c:TabStrip}}\"" +
            " MaxRows=\"{Binding MaxRows, RelativeSource={RelativeSource AncestorType=c:TabStrip}}\"" +
            " MoreButton=\"{Binding MoreButton, RelativeSource={RelativeSource AncestorType=c:TabStrip}}\" /></ItemsPanelTemplate>");
}
