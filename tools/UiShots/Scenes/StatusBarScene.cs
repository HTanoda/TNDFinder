using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using TndFinder.App;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Network;
using TndFinder.Core.Theme;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// statusbar: ステータスバー (ui-refresh Task 4、設計書 5.9)。ドライブのバーが出ている (既定) ので、ネットワークの根は 5 つ (<see cref="BarFixture.Chips"/>) あっても
/// 接続の丸は出ない。部位の確認: 高さ 26・地 Base / 項目数 text-2 + 選択 text-1 / 右端にタブの総数 / 真ん中に丸が 1 つも描かれず、画素もすべて Base。
/// </summary>
internal sealed class StatusBarScene : IScene
{
    public string Name => "statusbar";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        main.StatusBar.HarnessChips = BarFixture.Chips();
        main.StatusBar.SelectionText = StatusBarViewModel.FormatSelection(2, 5000);
        main.StatusBar.RefreshChips();
        Ui.WaitFor(300);
        try
        {
            Isolation.Check(((FrameworkElement)context.Window.FindName("DriveBarView")!).IsVisible, "ドライブのバーが出ている");
            Isolation.Check(!main.StatusBar.ShowChips, "ShowChips = false (ドライブのバーが出ている間)");
            Isolation.Check(main.StatusBar.Chips.Count == 0, $"ネットワークの根が 5 つ供給されていても、ステータスバーの印は 0 個 ({main.StatusBar.Chips.Count})");
            StatusBarChecks.Frame(context, expectChips: false);
            context.Shoot();
            context.ShootRegion(new Rect(0, 774, 1280, 26), 2, "bottom");
        }
        finally
        {
            main.StatusBar.HarnessChips = null;
            main.StatusBar.SelectionText = "";
            main.StatusBar.RefreshChips();
        }
    }
}

/// <summary>statusbar 系の場面が共有する主張。</summary>
internal static class StatusBarChecks
{
    public static void Frame(SceneContext context, bool expectChips)
    {
        var window = context.Window;
        var main = context.Main;
        var root = (FrameworkElement)window.Content;
        var dark = context.Theme == "dark";
        var hc = context.HighContrast;
        var baseColor = hc ? Rgb(SystemColors.WindowColor) : Opaque(DesignTokens.Get(Token.Base, dark));
        var bar = (StatusBarView)window.FindName("StatusBarRow")!;
        var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;

        Isolation.Check(Math.Abs(bar.ActualHeight - 26) < 0.01, $"ステータスバーの高さ 26 ({bar.ActualHeight:0.##})");
        Isolation.Check(Math.Abs(Offset(bar, root).Y + bar.ActualHeight - root.ActualHeight) < 0.01, "ステータスバーは窓の下端にある");
        var bmp = Ui.RenderWindowContent(window, scale);
        CheckPixel(bmp, Local(bar, root, 2, 2), baseColor, "ステータスバーの左上 = Base");
        CheckPixel(bmp, Local(bar, root, bar.ActualWidth - 2, bar.ActualHeight - 2), baseColor, "ステータスバーの右下 = Base");

        var items = (TextBlock)bar.FindName("ItemsLabel")!;
        var tabs = (TextBlock)bar.FindName("TabsLabel")!;
        var chipsHost = (ItemsControl)bar.FindName("ChipsHost")!;
        var selectionRun = (Run)bar.FindName("SelectionRun")!;
        Isolation.Check(Math.Abs(items.FontSize - 12) < 0.01 && Math.Abs(tabs.FontSize - 12) < 0.01, "ステータスバーの文字は 12");
        Isolation.Check(SameColor(items.Foreground, "Tnd.Text2") && SameColor(tabs.Foreground, "Tnd.Text2"), "項目数・タブの総数 = Text2");
        Isolation.Check(SameColor(selectionRun.Foreground, "Tnd.Text1"), "選択 = Text1");
        CheckSelectionWording(selectionRun);
        Isolation.Check(tabs.Text.StartsWith("タブ ", StringComparison.Ordinal) && Offset(tabs, root).X + tabs.ActualWidth > root.ActualWidth - 16,
            $"右端にタブの総数 (「{tabs.Text}」、右端 {Offset(tabs, root).X + tabs.ActualWidth:0.#})");

        var shown = Descendants<ConnectionDot>(bar).Where(d => d.IsVisible && d.Shape.IsVisible).ToList();
        var expected = expectChips ? 4 : 0;
        Isolation.Check(shown.Count == expected, $"ステータスバーに描かれている丸は {expected} 個 ({shown.Count})");
        Isolation.Check(chipsHost.Items.Count == (expectChips ? 5 : 0), $"ステータスバーの印の項目は {(expectChips ? 5 : 0)} 個 ({chipsHost.Items.Count})");

        // 真ん中 (項目数の右 〜 タブの総数の左) の画素: 印が無ければ全部 Base
        if (!expectChips)
        {
            var from = Offset(items, root).X + items.ActualWidth + 8;
            var to = Offset(tabs, root).X - 8;
            var y0 = (int)Math.Round(Local(bar, root, 0, 2).Y);
            var y1 = (int)Math.Round(Local(bar, root, 0, bar.ActualHeight - 2).Y);
            var x0 = (int)Math.Round(Local(root, root, from, 0).X);
            var x1 = (int)Math.Round(Local(root, root, to, 0).X);
            var other = 0;
            for (var y = y0; y < y1; y++)
            {
                for (var x = x0; x < x1; x++)
                {
                    if (Ui.PixelAt(bmp, x, y) != baseColor)
                    {
                        other++;
                    }
                }
            }
            Isolation.Check(other == 0, $"ステータスバーの真ん中 ({x0}〜{x1 - 1}, {y0}〜{y1 - 1}) の画素はすべて Base (違う画素 {other} 個)");
        }
    }

    /// <summary>
    /// 選択の文言 (UI 仕様書「ステータスバー」、Task U-A 段階 3): 項目数のあとに間を空けて「M 個を選択 (X KB)」、大きさが無ければ「M 個を選択」だけ、
    /// 選択が無ければ空。KB は 1024 で割って切り上げ、桁区切りあり。画面の Run の文字が、場面が入れた文言のままであること。
    /// (App には単体テストのプロジェクトが無いので、文言はここで固定する。)
    /// </summary>
    private static void CheckSelectionWording(Run selectionRun)
    {
        var cases = new (int Selected, long Bytes, string Expected)[]
        {
            (2, 5000, "  2 個を選択 (5 KB)"),
            (4, 3_487_000, "  4 個を選択 (3,406 KB)"),
            (3, 0, "  3 個を選択"),
            (1_234, 1024L * 1024 * 3, "  1,234 個を選択 (3,072 KB)"),
            (0, 5000, ""),
        };
        var bad = cases.Where(c => StatusBarViewModel.FormatSelection(c.Selected, c.Bytes) != c.Expected)
            .Select(c => $"({c.Selected}, {c.Bytes}) →「{StatusBarViewModel.FormatSelection(c.Selected, c.Bytes)}」(期待「{c.Expected}」)").ToList();
        Isolation.Check(bad.Count == 0, $"選択の文言は「M 個を選択 (X KB)」/「M 個を選択」/ 空 ({cases.Length} 通り" + (bad.Count == 0 ? ")" : ": " + string.Join("、", bad) + ")"));
        Isolation.Check(selectionRun.Text == "  2 個を選択 (5 KB)", $"画面の選択の文字「{selectionRun.Text}」= 場面が入れた 2 個・5000 バイトの文言");
    }

    public static bool SameColor(Brush? brush, string key) =>
        brush is SolidColorBrush b && Application.Current.Resources[key] is SolidColorBrush r && b.Color == r.Color;
}
