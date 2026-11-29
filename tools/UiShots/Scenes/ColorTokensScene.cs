using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Theme;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// color-tokens: 配色トークン (Core の <see cref="DesignTokens"/>) が、リソースと実際の画素の両方で表の値になっているか。
/// リソース: すべてのトークン (<c>Tnd.&lt;名前&gt;</c>) の色をアルファまで (半透明のトークンは半透明のブラシ)。画素: タイトルバーの行 = Chrome、
/// 帯 (左ペイン・ステータスバー) = Base、面 (ツールバーの行・ペインのカードの中) = Surface、アクティブなペインの枠 = Accent、
/// 非アクティブなペインの枠 = Surface の上の Stroke (薄くしない)。
/// ハイコントラスト (<c>--high-contrast</c>) では、リソースがシステムの色のブラシで、帯と面がシステムの Window の色になっていること。
/// 画像 (<c>color-tokens-&lt;テーマ&gt;.png</c>) も書く。
/// </summary>
internal sealed class ColorTokensScene : IScene
{
    public string Name => "color-tokens";

    public void Run(SceneContext context)
    {
        Ui.WaitFor(300);
        Check(context, BackgroundTheme.Default);
        context.Shoot();
    }

    /// <summary>
    /// リソースと画素を、背景の色のテーマ <paramref name="theme"/> の表の値で確かめる (既定のテーマはこの場面、ほかのテーマは background-themes の場面が呼ぶ)。
    /// 期待の色はトークン (<see cref="DesignTokens.Get(Token, bool, BackgroundTheme)"/>) と <see cref="Probe.Over"/> から計算する。
    /// </summary>
    public static void Check(SceneContext context, BackgroundTheme theme)
    {
        var dark = context.Theme == "dark";
        var hc = context.HighContrast;
        var window = context.Window;
        var root = (FrameworkElement)window.Content;

        CheckResources(dark, hc, theme);

        // 窓の DPI のデバイス px で撮る (縁の太さが整数の px になる)。画素の位置は DIP × scale
        var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
        Console.WriteLine($"  info 画素を読むときの倍率 {scale:0.##}");
        var bmp = Ui.RenderWindowContent(window, scale);
        var chrome = hc ? Rgb(SystemColors.WindowColor) : Opaque(DesignTokens.Get(Token.Chrome, dark, theme));
        var baseColor = hc ? Rgb(SystemColors.WindowColor) : Opaque(DesignTokens.Get(Token.Base, dark, theme));
        var surface = hc ? Rgb(SystemColors.WindowColor) : Opaque(DesignTokens.Get(Token.Surface, dark, theme));
        // 非アクティブなペインの内の輪 (半透明の Stroke) はカードの Surface の上に重なる
        var stroke = hc ? Rgb(SystemColors.WindowTextColor) : Over(DesignTokens.Get(Token.Stroke, dark, theme), surface);
        var accent = hc ? Rgb(SystemColors.HighlightColor) : Opaque(DesignTokens.Get(Token.Accent, dark, theme));

        // ---- タイトルバーの行 = Chrome、帯 = Base ----
        var groupBar = Descendants<GroupBar>(root).First();
        var groupAt = Local(groupBar, root, groupBar.ActualWidth - 4, 3);
        CheckPixel(bmp, groupAt, chrome, "タイトルバーの行 (親タブの行の右端の空き) = Chrome");
        var side = (FrameworkElement)window.FindName("SidePane")!;
        var sideAt = Local(side, root, side.ActualWidth - 3, side.ActualHeight - 3);
        CheckPixel(bmp, sideAt, baseColor, "左ペインの下の隅 = Base");
        var status = (FrameworkElement)window.FindName("StatusBarRow")!;
        CheckPixel(bmp, Local(status, root, 2, 2), baseColor, "ステータスバーの左上 = Base");

        // ---- 面 = Surface ----
        var toolbar = (FrameworkElement)window.FindName("ToolBarRow")!;
        CheckPixel(bmp, Local(toolbar, root, 2, 2), surface, "ツールバーの行 = Surface");

        // 見えているペインだけ (表示を残して隠している親タブのペインは描かれない。background-themes がほかの場面のあとで呼ぶと残っている)
        var panes = Descendants<PaneView>(root).Where(p => p.DataContext is PaneViewModel && p.IsVisible).ToList();
        Isolation.Check(panes.Count > 0, $"ペインが見つかる ({panes.Count} 件)");
        foreach (var pane in panes)
        {
            var vm = (PaneViewModel)pane.DataContext;
            var card = (FrameworkElement?)pane.FindName("Card");
            if (card is null)
            {
                Isolation.Check(false, "ペインのカード (Card) が見つかる");
                continue;
            }
            var label = vm.IsActive ? "アクティブなペイン" : "非アクティブなペイン";
            // カードの内側 (一覧の下の隅。項目の無い所) = Surface。非アクティブなペインも薄くしない (ui-refresh Task 5)
            Isolation.Check(pane.Opacity == 1, $"{label}の不透明度 1 ({pane.Opacity:0.##})");
            var inside = Local(card, root, card.ActualWidth - 8, card.ActualHeight - 8);
            CheckPixel(bmp, inside, surface, $"{label}のカードの中 = Surface");

            // 枠: カードの左の縁の外側 4 列のどこかに、枠の色がある (縁は 1〜4 デバイス px。非アクティブは内の輪が Stroke)
            var mid = Local(card, root, 0, card.ActualHeight / 2);
            var expectedEdge = vm.IsActive ? accent : stroke;
            var found = false;
            var seen = new List<string>();
            for (var dx = -1; dx <= 4; dx++)
            {
                var px = Ui.PixelAt(bmp, (int)Math.Round(mid.X) + dx, (int)Math.Round(mid.Y));
                seen.Add($"#{px:X6}");
                found |= Near(px, expectedEdge, 0);
            }
            Isolation.Check(found, $"{label}の枠 = {(vm.IsActive ? "Accent" : "Stroke")} #{expectedEdge:X6} (左の縁の 6 列 (デバイス px):{string.Join(" ", seen)})");
        }
    }

    private static void CheckResources(bool dark, bool hc, BackgroundTheme theme)
    {
        var app = Application.Current;
        var bad = new List<string>();
        foreach (var token in Enum.GetValues<Token>())
        {
            var key = ThemeService.KeyOf(token);
            if (app.Resources[key] is not SolidColorBrush brush)
            {
                bad.Add($"{key} (無い)");
                continue;
            }
            if (hc)
            {
                if (!ReferenceEquals(brush, ThemeService.HighContrastBrush(token)))
                {
                    bad.Add($"{key} (システムの色のブラシではない)");
                }
            }
            else if (Argb(brush.Color) != DesignTokens.Get(token, dark, theme) || !brush.IsFrozen)
            {
                // アルファまで比べる (半透明のトークンは半透明のブラシ、不透明のトークンは FF)
                bad.Add($"{key} (#{Argb(brush.Color):X8}、表 #{DesignTokens.Get(token, dark, theme):X8} / 凍結 {brush.IsFrozen})");
            }
        }
        Isolation.Check(bad.Count == 0, $"リソース {Enum.GetValues<Token>().Length} 個が{(hc ? "ハイコントラストの対応表どおり" : $"表の値 ({theme}) で凍結されている")}" + (bad.Count == 0 ? "" : ": " + string.Join(", ", bad)));
    }
}
