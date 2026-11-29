using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TndFinder.App;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Network;
using TndFinder.Core.Theme;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// statusbar-no-drivebar: <c>features.driveBar</c> を false にしたとき (設計書 5.2)。ドライブのバーが消え、接続の丸がステータスバーに戻る:
/// 印は 5 つ (K: L: M: N: と UNC だけの根)、描かれる丸は 4 つ (接続 = 塗り ok、再接続中 = 塗り Caution、切断 = 輪郭 text-3、未確認 = 丸なし、UNC 接続 = 塗り ok)。
/// 設定は最後に戻す。
/// </summary>
internal sealed class StatusBarNoDriveBarScene : IScene
{
    public string Name => "statusbar-no-drivebar";

    public void Run(SceneContext context)
    {
        var window = context.Window;
        var main = context.Main;
        var root = (FrameworkElement)window.Content;
        var dark = context.Theme == "dark";
        var hc = context.HighContrast;
        main.StatusBar.HarnessChips = BarFixture.Chips();
        main.StatusBar.SelectionText = StatusBarViewModel.FormatSelection(2, 5000);
        main.Settings.Features.DriveBar = false;
        window.ApplyBarSettings();
        Ui.WaitFor(300);
        try
        {
            Isolation.Check(!((FrameworkElement)window.FindName("DriveBarView")!).IsVisible && !((FrameworkElement)window.FindName("DriveBarDivider")!).IsVisible,
                "ドライブのバーと区切りが消えている");
            Isolation.Check(main.StatusBar.ShowChips && main.StatusBar.Chips.Count == 5, $"ShowChips = true、印は 5 個 ({main.StatusBar.Chips.Count})");
            StatusBarChecks.Frame(context, expectChips: true);

            var bar = (StatusBarView)window.FindName("StatusBarRow")!;
            var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
            var bmp = Ui.RenderWindowContent(window, scale);
            var baseColor = hc ? Rgb(SystemColors.WindowColor) : Opaque(DesignTokens.Get(Token.Base, dark));
            var okColor = hc ? Rgb(SystemColors.WindowTextColor) : Opaque(DesignTokens.Get(Token.Ok, dark));
            var text3 = hc ? Rgb(SystemColors.GrayTextColor) : Opaque(DesignTokens.Get(Token.Text3, dark));
            var cautionColor = Rgb(((SolidColorBrush)Application.Current.Resources["SystemFillColorCautionBrush"]).Color);

            var chipsHost = (ItemsControl)bar.FindName("ChipsHost")!;
            var labels = chipsHost.Items.Cast<DriveChipViewModel>().Select(c => c.Label).ToList();
            Isolation.Check(labels.SequenceEqual(new[] { "K:", "L:", "M:", "N:", @"\\192.0.2.10\共有_サンプル課" }), "印の文字: " + string.Join(" ", labels));

            var dots = Descendants<ConnectionDot>(bar).ToList();
            Isolation.Check(dots.Count == 5, $"丸の部品は 5 個 ({dots.Count})");
            var kinds = dots.Select(d => d.Kind).ToList();
            Isolation.Check(kinds.SequenceEqual(new[] { DotKind.Ok, DotKind.Caution, DotKind.Outline, DotKind.None, DotKind.Ok }),
                "丸の種類 (K: L: M: N: UNC) = " + string.Join(" ", kinds));
            Isolation.Check(dots.Select(d => d.IsVisible).SequenceEqual(new[] { true, true, true, false, true }), "未確認の N: だけ丸が描かれず、場所も取らない");

            var shown = dots.Where(d => d.IsVisible).ToList();
            Isolation.Check(shown.All(d => Math.Abs(d.ActualWidth - 6) < 0.01 && Math.Abs(d.ActualHeight - 6) < 0.01), "丸の直径 6");
            CheckPixel(bmp, Local(shown[0], root, 3, 3), okColor, "K: 接続 = 塗り ok の中心の画素");
            CheckPixel(bmp, Local(shown[1], root, 3, 3), cautionColor, "L: 再接続中 = 塗り Caution の中心の画素");
            CheckPixel(bmp, Local(shown[2], root, 3, 3), baseColor, "M: 切断 = 輪郭だけ (中心はステータスバーの地 = Base)");
            Isolation.Check(shown[2].Shape.Fill is null && StatusBarChecks.SameColor(shown[2].Shape.Stroke, "Tnd.Text3"), "M: 切断 = 塗りなし・輪郭は Tnd.Text3");
            var ring = ToolbarScene.RingPixels(bmp, shown[2], root, scale).Where(p => p != baseColor).ToList();
            Isolation.Check(ring.Count > 0 && ring.Any(p => Near(p, text3, 70)), $"M: 輪郭の画素がある (地と違う画素 {ring.Count} 個)");
            CheckPixel(bmp, Local(shown[3], root, 3, 3), okColor, "UNC だけの根 接続 = 塗り ok の中心の画素");
            Isolation.Check(shown[0].Shape.Fill is not null && shown[1].Shape.Fill is not null && shown[2].Shape.Fill is null, "接続・再接続中は塗り、切断は輪郭だけ (形で区別できる)");

            context.Shoot();
            context.ShootRegion(new Rect(0, 774, 1280, 26), 2, "bottom");
        }
        finally
        {
            main.Settings.Features.DriveBar = true;
            window.ApplyBarSettings();
            main.StatusBar.HarnessChips = null;
            main.StatusBar.SelectionText = "";
            main.StatusBar.RefreshChips();
            Ui.WaitFor(200);
            Isolation.Check(((FrameworkElement)window.FindName("DriveBarView")!).IsVisible && !main.StatusBar.ShowChips && main.StatusBar.Chips.Count == 0,
                "設定を戻した: ドライブのバーが出て、ステータスバーの印は消える");
        }
    }
}
